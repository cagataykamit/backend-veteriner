using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Application.Tenants;

public sealed record TenantSubscriptionPeriodWindow(
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    DateTime BillingCycleAnchorUtc);

public static class TenantSubscriptionPeriodCalculator
{
    public static TenantSubscriptionPeriodWindow ResolveCurrentWindow(TenantSubscription sub, DateTime utcNow)
    {
        var now = EnsureUtc(utcNow);

        if (sub.Status == TenantSubscriptionStatus.Trialing && sub.TrialStartsAtUtc is { } trialStart && sub.TrialEndsAtUtc is { } trialEnd)
        {
            return new TenantSubscriptionPeriodWindow(EnsureUtc(trialStart), EnsureUtc(trialEnd), EnsureUtc(trialStart));
        }

        // Ücretli (Active/ReadOnly/Cancelled) abonelikte dönem otomatik ileri sarılmaz: paid period
        // her zaman ActivatedAtUtc ile başlar ve dönem türüne göre (aylık/yıllık, BillingPeriods) biter. Dönem sonu
        // geçmişte kalsa bile (ödeme alınmadıysa) effective status ReadOnly'e döner; period pencereni
        // ileri sarmak bu durumu maskeler ve ücretsiz sonsuz erişime yol açardı.
        var anchor = EnsureUtc(sub.ActivatedAtUtc ?? sub.TrialStartsAtUtc ?? now);
        var periodStart = anchor;
        // Bitiş domain kuralından (kurucu klinik ücretsiz dönemi dahil); hiç etkinleşmemişse dönem türüne göre.
        var periodEnd = sub.PaidPeriodEndUtc is { } paidEnd ? EnsureUtc(paidEnd) : BillingPeriods.EndOf(periodStart, sub.BillingPeriod);

        return new TenantSubscriptionPeriodWindow(periodStart, periodEnd, anchor);
    }

    private static DateTime EnsureUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
