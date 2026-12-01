using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Domain.SalesPartners;

/// <summary>
/// Çekilen tutarın karşılık geldiği hizmet süresi (ADR-037 2026-12-01 eki): kod indiriminin pencere payı bu süreden hesaplanır
/// (<see cref="DiscountRedemption.DiscountShare"/>). Tam dönem ödemesinde dönemin kendisi, yükseltme farkında dönemin kalanı.
/// </summary>
public readonly record struct ChargeSpan(DateTime StartUtc, DateTime EndUtc, BillingPeriodKind Period)
{
    /// <summary>Başlangıcından itibaren tam dönem (aylık 1 ay, yıllık 1 yıl).</summary>
    public static ChargeSpan For(DateTime periodStartUtc, BillingPeriodKind period)
        => new(periodStartUtc, BillingPeriods.EndOf(periodStartUtc, period), period);
}
