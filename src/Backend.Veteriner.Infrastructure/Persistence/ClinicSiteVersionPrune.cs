using Ardalis.Specification.EntityFrameworkCore;
using Backend.Veteriner.Application.ClinicSites;
using Backend.Veteriner.Domain.ClinicSites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence;

/// <summary>
/// Saklama sınırını (<see cref="ClinicSite.MaxRetainedVersions"/>) aşan eski site sürümlerinin tek seferlik temizliği (DbMigrator
/// <c>prune-site-versions</c>). Yayın aynı kuralı her yayında uygular; bu komut sınır düşmeden önce birikmiş, yeniden
/// yayınlanmayan sitelerin fazlasını siler. Tekrar çalıştırılabilir. Yayındaki sürüm en yenisi olduğundan hep kalır; görsellere
/// dokunulmaz. Kiracı filtresini aşmak için sistem kapsamında çalıştırılır.
/// </summary>
public static class ClinicSiteVersionPrune
{
    public sealed record SiteResult(Guid TenantId, Guid SiteId, string Slug, int Total, int Removed);

    /// <returns>Fazla sürümü olan siteler; <paramref name="dryRun"/> ise silinecekler (veritabanına yazılmaz).</returns>
    public static async Task<IReadOnlyList<SiteResult>> RunAsync(AppDbContext db, bool dryRun, ILogger logger, CancellationToken ct = default)
    {
        var keep = ClinicSite.MaxRetainedVersions;
        var crowded = await db.ClinicSiteVersions
            .GroupBy(v => v.SiteId)
            .Where(g => g.Count() > keep)
            .Select(g => new { SiteId = g.Key, Total = g.Count() })
            .ToListAsync(ct);
        var siteIds = crowded.Select(c => c.SiteId).ToList();
        var sites = await db.ClinicSites.AsNoTracking()
            .Where(s => siteIds.Contains(s.Id))
            .OrderBy(s => s.Slug)
            .Select(s => new { s.Id, s.TenantId, s.Slug })
            .ToListAsync(ct);

        var results = new List<SiteResult>(sites.Count);
        foreach (var site in sites)
        {
            var stale = await db.ClinicSiteVersions
                .WithSpecification(new ClinicSiteVersionsBeyondLimitSpec(site.TenantId, site.Id, keep))
                .ToListAsync(ct);
            results.Add(new SiteResult(site.TenantId, site.Id, site.Slug, crowded.Single(c => c.SiteId == site.Id).Total, stale.Count));
            logger.LogInformation("Site versions {Mode}: SiteId={SiteId} Removed={Removed}", dryRun ? "dry-run" : "pruned", site.Id, stale.Count);
            if (!dryRun)
                db.ClinicSiteVersions.RemoveRange(stale);
        }

        if (!dryRun && results.Count > 0)
            await db.SaveChangesAsync(ct);

        return results;
    }
}
