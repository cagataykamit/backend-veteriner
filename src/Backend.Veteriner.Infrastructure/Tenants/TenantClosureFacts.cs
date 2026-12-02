using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Closure;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Tenants;

/// <summary>
/// Kiracı kapatma ve kalıcı silme için kiracılar arası okumalar (ADR-058 K3, K4). Denetim kaydında kiracı sütunu yoktur; etkinlik
/// kiracı üyesi kullanıcının kaydıyla bulunur (kullanıcı tek kiracılıdır). Platform yöneticileri etkinlikte sayılmaz.
/// </summary>
public sealed class TenantClosureFacts : ITenantClosureFacts
{
    public const string SessionRevokeReason = "tenant_closed";

    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;

    public TenantClosureFacts(AppDbContext db, ITenantScope tenantScope)
    {
        _db = db;
        _tenantScope = tenantScope;
    }

    public async Task<DateTime?> GetLastActivityAtUtcAsync(Guid tenantId, CancellationToken ct)
    {
        // Platform yönetimi: kapatılacak kiracının etkinliği başka kiracının (platform) oturumundan okunur.
        using var system = _tenantScope.AsSystem();
        var admins = PlatformAdminUserIds(_db);
        var members = _db.UserTenants.AsNoTracking()
            .Where(ut => ut.TenantId == tenantId && !admins.Contains(ut.UserId))
            .Select(ut => ut.UserId);

        var tokens = _db.RefreshTokens.AsNoTracking().Where(t => t.TenantId == tenantId && !admins.Contains(t.UserId));
        var lastCreated = await tokens.MaxAsync(t => (DateTime?)t.CreatedAtUtc, ct);
        var lastUsed = await tokens.MaxAsync(t => t.LastUsedAtUtc, ct);
        var lastAudit = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.Success && a.ActorUserId != null && members.Contains(a.ActorUserId.Value))
            .MaxAsync(a => (DateTime?)a.OccurredAtUtc, ct);

        return new[] { lastCreated, lastUsed, lastAudit }.Max();
    }

    public async Task<IReadOnlyCollection<Guid>> GetPlatformAdminUserIdsAsync(CancellationToken ct)
        => await PlatformAdminUserIds(_db).Distinct().ToListAsync(ct);

    public async Task<int> RevokeTenantSessionsAsync(Guid tenantId, DateTime utcNow, CancellationToken ct)
    {
        using var system = _tenantScope.AsSystem();
        return await _db.RefreshTokens
            .Where(t => t.TenantId == tenantId && t.RevokedAtUtc == null && t.ExpiresAtUtc > utcNow)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, utcNow)
                .SetProperty(t => t.RevokeReason, SessionRevokeReason), ct);
    }

    /// <summary>Platform yöneticisi kullanıcıları; kiracı üyeliğinde, etkinlikte ve sahiplikte sayılmazlar.</summary>
    internal static IQueryable<Guid> PlatformAdminUserIds(AppDbContext db)
        => db.UserOperationClaims.AsNoTracking()
            .Where(uc => uc.OperationClaim!.Name == AdminClaimSeeder.PlatformAdminClaimName)
            .Select(uc => uc.UserId);
}
