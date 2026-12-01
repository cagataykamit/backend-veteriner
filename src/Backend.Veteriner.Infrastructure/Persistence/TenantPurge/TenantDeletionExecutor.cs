using Backend.Veteriner.Application.Tenants.Closure;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

public sealed record TenantDeletionExecution(
    bool Succeeded, string? Failure, TenantPurgeBackupManifest? Backup, TenantPurgeReport? Report)
{
    public static TenantDeletionExecution Fail(string message) => new(false, message, null, null);
}

/// <summary>
/// Onaylı kalıcı silme talebini yürütür (ADR-058 K5; DbMigrator <c>purge-tenant --request</c>). Sıra: koşulları API ile aynı kapıdan
/// (<see cref="TenantDeletionGate"/>, <see cref="TenantDeletionPolicy"/>) yeniden denetle → zorunlu yedek (<see cref="TenantPurgeBackup"/>)
/// → yedeği talebe yaz → <see cref="TenantPurger"/> ile sil → talebi tamamla ve denetim kaydını yaz. Yedek alınamazsa hiçbir şey silinmez.
/// Kiracı satırı yoksa (önceki çalıştırma komut DB'yi silip sonra durdu) yedek yeniden alınmaz, kalanlar silinir. Sistem kapsamında çağrılır.
/// </summary>
public sealed class TenantDeletionExecutor
{
    public const string AuditAction = "Tenants.Deletion.Execute";

    private readonly AppDbContext _db;
    private readonly QueryDbContext _queryDb;
    private readonly TenantDeletionGate _gate;
    private readonly ITenantClosureFacts _facts;
    private readonly TenantPurgeBackup _backup;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TenantDeletionExecutor> _logger;

    public TenantDeletionExecutor(
        AppDbContext db,
        QueryDbContext queryDb,
        TenantDeletionGate gate,
        ITenantClosureFacts facts,
        TenantPurgeBackup backup,
        TimeProvider timeProvider,
        ILogger<TenantDeletionExecutor> logger)
    {
        _db = db;
        _queryDb = queryDb;
        _gate = gate;
        _facts = facts;
        _backup = backup;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <param name="tenantDirectory">Kiracının dosya dizini; <c>null</c> dosyaların atlandığını gösterir (<c>--skip-files</c>).</param>
    public async Task<TenantDeletionExecution> ExecuteAsync(
        Guid requestId, string? confirmName, string? byEmail, string? tenantDirectory, TenantPurgeOptions options, CancellationToken ct)
    {
        var request = await _db.TenantDeletionRequests.SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
            return TenantDeletionExecution.Fail("Silme talebi bulunamadı.");
        if (request.Status == TenantDeletionRequestStatus.Completed)
            return TenantDeletionExecution.Fail($"Talep zaten tamamlandı ({request.CompletedAtUtc:u}).");
        if (request.Status != TenantDeletionRequestStatus.Approved)
            return TenantDeletionExecution.Fail("Talep onaylı değil; önce panelde onaylanmalı.");

        var actor = await FindPlatformAdminAsync(byEmail, ct);
        if (actor is null)
            return TenantDeletionExecution.Fail("--by etkin bir platform yöneticisinin e-postası olmalı.");

        if (!TenantDeletionPolicy.NameConfirmed(request.TenantName, confirmName))
            return TenantDeletionExecution.Fail($"Onay gerekli: --confirm \"{request.TenantName}\" (kiracı adı birebir, tırnak içinde).");

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var tenant = await _db.Tenants.SingleOrDefaultAsync(t => t.Id == request.TargetTenantId, ct);
        TenantPurgeBackupManifest? manifest = null;
        if (tenant is not null)
        {
            var refused = await RefusalAsync(request, tenant, now, ct);
            if (refused is not null)
                return TenantDeletionExecution.Fail(refused);

            try
            {
                manifest = await _backup.TakeAsync(tenant.Id, request.Id, tenantDirectory, options, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Tenant deletion backup failed. Request={RequestId}", request.Id);
                return TenantDeletionExecution.Fail($"Yedek alınamadı; hiçbir şey silinmedi. {ex.Message}");
            }

            var recorded = request.RecordBackup(manifest.Directory, manifest.TakenAtUtc);
            if (!recorded.IsSuccess)
                return TenantDeletionExecution.Fail(recorded.Error.Message);
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("Tenant deletion backup taken. Request={RequestId} Directory={Directory}", request.Id, manifest.Directory);
        }
        else if (request.BackupTakenAtUtc is null)
        {
            return TenantDeletionExecution.Fail("Kiracı satırı yok ama talepte yedek kaydı da yok; elle incelenmeli.");
        }

        var report = await TenantPurger.PurgeAsync(_db, _queryDb, request.TargetTenantId, tenantDirectory, _logger, ct);

        var completed = request.Complete(actor.Id, actor.DisplayName ?? actor.Email, report.TotalRows, _timeProvider.GetUtcNow().UtcDateTime);
        if (!completed.IsSuccess)
            return TenantDeletionExecution.Fail(completed.Error.Message);

        _db.AuditLogs.Add(new AuditLog(
            actorUserId: actor.Id,
            action: AuditAction,
            targetType: nameof(TenantDeletionRequest),
            targetId: $"TenantId={request.TargetTenantId};RequestId={request.Id};Rows={report.TotalRows}",
            success: true,
            failureReason: null,
            route: "dbmigrator purge-tenant",
            httpMethod: null,
            ipAddress: null,
            userAgent: null,
            correlationId: null,
            requestName: "PurgeTenant",
            requestPayload: $"{{\"backupDirectory\":{System.Text.Json.JsonSerializer.Serialize(request.BackupDirectory)}}}",
            occurredAtUtc: request.CompletedAtUtc!.Value));
        await _db.SaveChangesAsync(ct);

        return new TenantDeletionExecution(true, null, manifest, report);
    }

    /// <summary>Panelle aynı koşullar; ek olarak onay süresi ve talep anındaki kapanışın değişmemiş olması.</summary>
    private async Task<string?> RefusalAsync(TenantDeletionRequest request, Tenant tenant, DateTime now, CancellationToken ct)
    {
        if (TenantPurgeRules.IsProtectedTenant(tenant.Name))
            return $"'{tenant.Name}' kiracısı silinemez.";
        if (request.IsApprovalExpiredAt(now))
            return $"Onayın süresi doldu ({request.ApprovalExpiresAtUtc:u}); panelde yeni talep açılmalı.";
        if (tenant.ClosedAtUtc != request.TenantClosedAtUtc)
            return "Kiracı talepten sonra yeniden açılmış ya da yeniden kapatılmış; talep geçersiz.";
        if (!TenantDeletionPolicy.NameConfirmed(tenant.Name, request.TenantName))
            return "Kiracının adı talepten sonra değişmiş; talep geçersiz.";

        var (eligibility, lastActivity) = await _gate.EvaluateAsync(tenant, ignoreRequestId: request.Id, now, ct);
        return eligibility.IsEligible
            ? null
            : $"Silme koşulları sağlanmıyor: {string.Join(", ", eligibility.Blockers)}"
              + (lastActivity is { } at ? $" (son etkinlik {at:u})" : string.Empty);
    }

    private async Task<User?> FindPlatformAdminAsync(string? email, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        var normalized = email.Trim().ToLowerInvariant();
        var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email.ToLower() == normalized, ct);
        if (user is null)
            return null;

        var admins = await _facts.GetPlatformAdminUserIdsAsync(ct);
        return admins.Contains(user.Id) ? user : null;
    }
}
