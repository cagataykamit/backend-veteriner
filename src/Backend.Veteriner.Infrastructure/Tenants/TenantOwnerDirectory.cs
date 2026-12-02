using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Owners;
using Backend.Veteriner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Tenants;

/// <summary>
/// Kiracı sahibi = kiracıya ilk katılan üye (eşitlikte kimlik sırası), platform yöneticileri hariç. Kiracı başına üye sayısı küçüktür;
/// seçim bellekte yapılır.
/// </summary>
public sealed class TenantOwnerDirectory : ITenantOwnerDirectory
{
    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;

    public TenantOwnerDirectory(AppDbContext db, ITenantScope tenantScope)
    {
        _db = db;
        _tenantScope = tenantScope;
    }

    public async Task<IReadOnlyDictionary<Guid, TenantOwnerDto>> GetOwnersAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken ct)
    {
        if (tenantIds.Count == 0)
            return new Dictionary<Guid, TenantOwnerDto>();

        using var system = _tenantScope.AsSystem();
        var ids = tenantIds.Distinct().ToList();
        var admins = TenantClosureFacts.PlatformAdminUserIds(_db);
        var members = await _db.UserTenants.AsNoTracking()
            .Where(ut => ids.Contains(ut.TenantId) && !admins.Contains(ut.UserId))
            .Select(ut => new { ut.TenantId, ut.Id, ut.CreatedAtUtc, ut.User!.DisplayName, ut.User.Email })
            .ToListAsync(ct);

        return members
            .GroupBy(m => m.TenantId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var first = g.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id).First();
                    return new TenantOwnerDto(string.IsNullOrWhiteSpace(first.DisplayName) ? null : first.DisplayName, first.Email);
                });
    }
}
