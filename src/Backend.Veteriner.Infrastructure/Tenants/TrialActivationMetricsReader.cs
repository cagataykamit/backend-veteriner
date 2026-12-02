using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Activation;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Tenants;

/// <summary>
/// Deneme kohortu: dönemde başlayan, iç hesap olmayan kiracıların abonelikleri + aktivasyon kaydı (sol birleşim) + ilk doğrulanmış
/// tahsilat. Yalnız okur.
/// </summary>
public sealed class TrialActivationMetricsReader : ITrialActivationMetricsReader
{
    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;

    public TrialActivationMetricsReader(AppDbContext db, ITenantScope tenantScope)
    {
        _db = db;
        _tenantScope = tenantScope;
    }

    public async Task<IReadOnlyList<TrialCohortRow>> ListCohortAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        // Platform yönetimi metriği: tüm kiracıların deneme kohortu (ADR-040, kiracılar arası).
        using var system = _tenantScope.AsSystem();
        var collections = _db.BillingCheckoutSessions.AsNoTracking().Where(BillingCheckoutSession.IsVerifiedCollection);
        var rows = await (
            from s in _db.TenantSubscriptions.AsNoTracking()
            where s.TrialStartsAtUtc != null && s.TrialStartsAtUtc >= fromUtc && s.TrialStartsAtUtc < toUtc
            join t in _db.Tenants.AsNoTracking() on s.TenantId equals t.Id
            where !t.IsInternal
            join a0 in _db.TenantActivations.AsNoTracking() on s.TenantId equals a0.TenantId into activations
            from a in activations.DefaultIfEmpty()
            orderby s.TrialStartsAtUtc
            select new TrialCohortRow(
                s.TenantId,
                s.TrialStartsAtUtc!.Value,
                collections.Where(c => c.TenantId == s.TenantId).Min(c => c.CompletedAtUtc),
                a != null ? a.ExampleClinicLoadedAtUtc : null,
                a != null ? a.FirstActionAtUtc : null,
                a != null ? a.FirstActionKind : null))
            .ToListAsync(ct);

        return rows;
    }
}
