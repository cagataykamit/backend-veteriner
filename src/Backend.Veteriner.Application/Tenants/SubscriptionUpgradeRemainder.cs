using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Application.Tenants;

/// <summary>
/// Dönem içinde başlatılan yükseltmede yalnız kalan günlerin farkı çekilir. O dönem bittiyse bu tutar yeni dönemi karşılamaz:
/// ödeme paketi değiştirir, dönem açmaz; açık ödeme sayfası da yenileme için yeniden kullanılmaz.
/// </summary>
public static class SubscriptionUpgradeRemainder
{
    public static bool CoversOnlyEndedPeriod(TenantSubscription subscription, BillingCheckoutSession session, DateTime utcNow)
        => subscription.Status == TenantSubscriptionStatus.Active
           && subscription.PaidPeriodEndUtc is { } end
           && end <= utcNow
           && session.CreatedAtUtc < end
           && session.BillingPeriod == subscription.BillingPeriod
           // Stripe oranlı tutar çekmez; planın tam dönem fiyatını tahsil eder.
           && session.Provider != BillingProvider.Stripe
           && SubscriptionPlanChangeDecider.Decide(session.CurrentPlanCode, session.TargetPlanCode) == SubscriptionPlanChangeDecision.Upgrade;
}
