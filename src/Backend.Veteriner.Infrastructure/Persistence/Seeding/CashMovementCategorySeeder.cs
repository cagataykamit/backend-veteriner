using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence.Seeding;

/// <summary>
/// Varsayılan gelir/gider türleri (M1, 2026-12-03): hiç türü olmayan kiracıya <see cref="CashMovementCategory.DefaultNames"/> eklenir.
/// İdempotent; türü olan kiracıya dokunmaz (klinik adı değiştirmiş ya da pasife almış olabilir). Kayıtla açılan kiracı türleri açılışta
/// alır; bu adım başka yoldan açılanları (platform yönetimi, tohum, tanıtım) tamamlar. Platform kiracısı boş tutulur. Kiracılar arası
/// çalışır: çağıran sistem kapsamındadır (DbMigrator, ADR-040).
/// </summary>
public static class CashMovementCategorySeeder
{
    public static async Task<int> SeedAsync(AppDbContext db, ILogger? logger = null, CancellationToken ct = default)
    {
        var tenantIds = await db.Tenants
            .Where(t => t.Name != Tenant.PlatformTenantName && !db.CashMovementCategories.Any(c => c.TenantId == t.Id))
            .Select(t => t.Id)
            .ToListAsync(ct);

        if (tenantIds.Count == 0)
            return 0;

        var nowUtc = TimeProvider.System.GetUtcNow().UtcDateTime;
        foreach (var tenantId in tenantIds)
            db.CashMovementCategories.AddRange(CashMovementCategory.CreateDefaults(tenantId, nowUtc));

        await db.SaveChangesAsync(ct);
        logger?.LogInformation("Varsayılan gelir/gider türleri {Count} kiracıya eklendi.", tenantIds.Count);
        return tenantIds.Count;
    }

    /// <summary>Tek kiracı için aynı kural (tanıtım kliniği); kaydetmeyi çağıran yapar.</summary>
    public static async Task EnsureForTenantAsync(AppDbContext db, Guid tenantId, DateTime nowUtc, CancellationToken ct)
    {
        if (!await db.CashMovementCategories.AnyAsync(c => c.TenantId == tenantId, ct))
            db.CashMovementCategories.AddRange(CashMovementCategory.CreateDefaults(tenantId, nowUtc));
    }
}
