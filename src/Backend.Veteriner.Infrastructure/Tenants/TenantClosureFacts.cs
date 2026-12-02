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
        => (await GetLastActivityByTenantAsync([tenantId], ct)).TryGetValue(tenantId, out var last) ? last : null;

    /// <summary>
    /// Son etkinliğin tek tanımı: kiracının personel oturumları (yenileme belirtecinin oluşturulması ya da kullanımı) ve kiracı üyesi
    /// personelin başarılı denetim kayıtları; platform yöneticileri sayılmaz. Kiracı başına gruplanmış iki sorgu.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, DateTime>> GetLastActivityByTenantAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken ct)
    {
        if (tenantIds.Count == 0)
            return new Dictionary<Guid, DateTime>();

        // Platform yönetimi: kiracının etkinliği başka kiracının (platform) oturumundan okunur.
        using var system = _tenantScope.AsSystem();
        var ids = tenantIds.Distinct().ToList();
        var admins = PlatformAdminUserIds(_db);

        var sessions = await _db.RefreshTokens.AsNoTracking()
            .Where(t => t.TenantId != null && ids.Contains(t.TenantId.Value) && !admins.Contains(t.UserId))
            .GroupBy(t => t.TenantId!.Value)
            .Select(g => new { TenantId = g.Key, Created = g.Max(t => t.CreatedAtUtc), Used = g.Max(t => t.LastUsedAtUtc) })
            .ToListAsync(ct);

        var audits = await (
                from ut in _db.UserTenants.AsNoTracking()
                where ids.Contains(ut.TenantId) && !admins.Contains(ut.UserId)
                join a in _db.AuditLogs.AsNoTracking() on (Guid?)ut.UserId equals a.ActorUserId
                where a.Success
                group a by ut.TenantId into g
                select new { TenantId = g.Key, Last = g.Max(a => a.OccurredAtUtc) })
            .ToListAsync(ct);

        var result = new Dictionary<Guid, DateTime>();
        void Take(Guid tenantId, DateTime? value)
        {
            if (value is { } v && (!result.TryGetValue(tenantId, out var current) || v > current))
                result[tenantId] = v;
        }

        foreach (var s in sessions)
        {
            Take(s.TenantId, s.Created);
            Take(s.TenantId, s.Used);
        }

        foreach (var a in audits)
            Take(a.TenantId, a.Last);

        return result;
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
