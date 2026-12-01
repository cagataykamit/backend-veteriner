using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Tenants;

/// <summary>
/// Kurucu klinik teklifi (2026-11-30): kodun ücretsiz ay ve fiyat kilidi koşulları, ödemesiz etkin dönem (deneme kısıtı yok),
/// kilitli fiyat ve kesintide kilidin düşmesi (<see cref="TenantSubscription.ContinuityGraceDays"/> pay).
/// </summary>
public sealed class FounderClinicOfferTests
{
    private static readonly DateTime SignupAt = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlyDictionary<SubscriptionPlanCode, long> Prices = new Dictionary<SubscriptionPlanCode, long>
    {
        [SubscriptionPlanCode.Basic] = 89_000,
        [SubscriptionPlanCode.Pro] = 179_000,
        [SubscriptionPlanCode.Premium] = 379_000,
    };

    private static TenantSubscription Trial(SubscriptionPlanCode plan = SubscriptionPlanCode.Basic)
        => TenantSubscription.StartTrial(Guid.NewGuid(), plan, SignupAt, 14);

    private static TenantSubscription Founder()
    {
        var sub = Trial();
        sub.GrantComplimentaryMonths(3, SignupAt);
        sub.LockPrices(Prices, 24, SignupAt);
        return sub;
    }

    [Fact]
    public void Code_Should_Carry_Free_Months_And_Price_Lock_With_Zero_Discount()
    {
        var partner = SalesPartner.Create("Vetinity", "kurucu@example.com", null, null, SignupAt);

        var code = DiscountCode.Create(partner.Id, "KURUCU10", 0m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, SignupAt, freeMonths: 3, priceLockMonths: 24).Value!;

        code.FreeMonths.Should().Be(3);
        code.PriceLockMonths.Should().Be(24);
        code.MaxRedemptions.Should().Be(10);
        code.IsRedeemable(partnerActive: true, redemptionCount: 9, SignupAt).Should().BeTrue();
        code.IsRedeemable(partnerActive: true, redemptionCount: 10, SignupAt).Should().BeFalse("ilk 10 klinik");

        var redemption = DiscountRedemption.Redeem(Guid.NewGuid(), "klinik@example.com", code, partner, 0, SignupAt).Value!;
        redemption.FreeMonths.Should().Be(3);
        redemption.PriceLockMonths.Should().Be(24);
        redemption.CalculateDiscountMinor(89_000, ChargeSpan.For(SignupAt, BillingPeriodKind.Monthly)).Should().Be(0);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(DiscountCode.MaxFreeMonths + 1, 0)]
    [InlineData(0, -1)]
    [InlineData(0, DiscountCode.MaxPriceLockMonths + 1)]
    public void Code_Should_Reject_Out_Of_Range_Terms(int freeMonths, int lockMonths)
    {
        var partner = SalesPartner.Create("Vetinity", null, null, null, SignupAt);

        DiscountCode.Create(partner.Id, "KURUCU10", 0m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, SignupAt, freeMonths, lockMonths)
            .Error.Code.Should().Be("DiscountCodes.Validation");
    }

    [Fact]
    public void Existing_Codes_Should_Default_To_No_Free_Months_Or_Lock()
    {
        var partner = SalesPartner.Create("Ali Ortak", null, null, null, SignupAt);

        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, new PlanCommissionRates(20m, 20m, 20m), null, null, null, SignupAt).Value!;

        code.FreeMonths.Should().Be(0);
        code.PriceLockMonths.Should().Be(0);
    }

    [Fact]
    public void Complimentary_Period_Should_Be_Active_Without_Trial_And_End_Three_Months_After_Trial()
    {
        var sub = Trial();

        sub.GrantComplimentaryMonths(3, SignupAt);

        sub.Status.Should().Be(TenantSubscriptionStatus.Active, "deneme kısıtları ücretsiz dönemde uygulanmaz");
        sub.ActivatedAtUtc.Should().Be(SignupAt);
        sub.ComplimentaryUntilUtc.Should().Be(SignupAt.AddDays(14).AddMonths(3), "14 günlük denemeye ek olarak 3 ay");
        sub.PaidPeriodEndUtc.Should().Be(sub.ComplimentaryUntilUtc);
        sub.IsInComplimentaryPeriod(SignupAt.AddMonths(3)).Should().BeTrue();
        sub.IsInComplimentaryPeriod(sub.ComplimentaryUntilUtc!.Value).Should().BeFalse();
    }

    [Fact]
    public void Complimentary_Period_Should_Start_From_Now_When_Trial_Already_Ended()
    {
        var sub = Trial();
        var late = SignupAt.AddDays(20);

        sub.GrantComplimentaryMonths(3, late);

        sub.ComplimentaryUntilUtc.Should().Be(late.AddMonths(3));
    }

    [Fact]
    public void Complimentary_Period_Should_Only_Be_Granted_Before_First_Activation()
    {
        var sub = Trial();
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, SignupAt.AddDays(14));

        var act = () => sub.GrantComplimentaryMonths(3, SignupAt.AddDays(15));

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Plan_Change_Should_Be_Free_During_Complimentary_Period()
    {
        var sub = Founder();

        sub.ChangePlanDuringTrial(SubscriptionPlanCode.Pro, SignupAt.AddMonths(1));

        sub.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
        sub.ComplimentaryUntilUtc.Should().Be(SignupAt.AddDays(14).AddMonths(3), "dönem değişmez");
    }

    [Theory]
    [InlineData(BillingPeriodKind.Monthly, 1)]
    [InlineData(BillingPeriodKind.Yearly, 12)]
    public void Payment_During_Complimentary_Period_Should_Start_When_Free_Period_Ends(BillingPeriodKind period, int paidMonths)
    {
        // "Ücretsiz dönemde isterse ödeme yapsın insanlar" (2026-11-29): 1. ayda ödeyen klinik kalan ücretsiz günleri kaybetmez.
        var sub = Founder();
        var freeUntil = sub.ComplimentaryUntilUtc!.Value;
        var paidAt = SignupAt.AddMonths(1);

        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, period, paidAt);

        sub.ActivatedAtUtc.Should().Be(freeUntil, "ödenen dönem ücretsiz dönemin bittiği gün başlar");
        sub.BillingPeriod.Should().Be(period);
        sub.PaidPeriodEndUtc.Should().Be(freeUntil.AddMonths(paidMonths));
        sub.IsInComplimentaryPeriod(paidAt).Should().BeTrue("ücretsiz günler sürer");
        sub.HasPaidAfterComplimentary.Should().BeTrue();
        sub.Status.Should().Be(TenantSubscriptionStatus.Active);
        sub.PriceLockUntilUtc.Should().Be(SignupAt.AddMonths(24), "kilit kayıt gününden 2 yıl, değişmez");
        sub.HasActivePriceLock(freeUntil.AddMonths(paidMonths).AddDays(-1)).Should().BeTrue();
    }

    [Fact]
    public void After_Payment_During_Free_Period_Upgrade_Should_Need_Payment_And_Keep_Anchor()
    {
        var sub = Founder();
        var freeUntil = sub.ComplimentaryUntilUtc!.Value;
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, SignupAt.AddMonths(1));

        var freeChange = () => sub.ChangePlanDuringTrial(SubscriptionPlanCode.Pro, SignupAt.AddMonths(2));
        freeChange.Should().Throw<InvalidOperationException>("ödenmiş dönemde yükseltme farkı ödenir");

        sub.ActivatePaidPlan(SubscriptionPlanCode.Pro, BillingPeriodKind.Monthly, SignupAt.AddMonths(2));
        sub.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
        sub.ActivatedAtUtc.Should().Be(freeUntil);
        sub.PaidPeriodEndUtc.Should().Be(freeUntil.AddMonths(1));
    }

    [Fact]
    public void Renewal_After_Prepaid_Period_Should_Continue_Normally()
    {
        var sub = Founder();
        var freeUntil = sub.ComplimentaryUntilUtc!.Value;
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, SignupAt.AddMonths(1));
        var renewAt = freeUntil.AddMonths(1).AddDays(2);

        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, renewAt);

        sub.ActivatedAtUtc.Should().Be(renewAt);
        sub.PaidPeriodEndUtc.Should().Be(renewAt.AddMonths(1));
        sub.HasActivePriceLock(renewAt).Should().BeTrue();
    }

    [Fact]
    public void First_Payment_After_Complimentary_Period_Should_Start_Monthly_Period_And_Keep_Lock()
    {
        var sub = Founder();
        var paidAt = sub.ComplimentaryUntilUtc!.Value.AddDays(2);

        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, paidAt);

        sub.IsInComplimentaryPeriod(paidAt).Should().BeFalse();
        sub.ActivatedAtUtc.Should().Be(paidAt);
        sub.PaidPeriodEndUtc.Should().Be(paidAt.AddMonths(1));
        sub.HasActivePriceLock(paidAt).Should().BeTrue("pay süresi içinde ödendi");
        sub.PriceLockUntilUtc.Should().Be(SignupAt.AddMonths(24));
    }

    [Fact]
    public void Locked_Price_Should_Apply_For_Every_Plan_Until_Lock_Ends()
    {
        var sub = Founder();

        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, SignupAt.AddMonths(2)).Should().Be(89_000);
        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Premium, SignupAt.AddMonths(2)).Should().Be(379_000);

        // Kesintisiz aylık yenilemelerle 2 yılın sonuna kadar sabit; 2 yıl dolunca katalog fiyatı.
        var paidAt = sub.ComplimentaryUntilUtc!.Value;
        while (paidAt < SignupAt.AddMonths(25))
        {
            sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, paidAt);
            sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, paidAt).Should().Be(paidAt < SignupAt.AddMonths(24) ? 89_000 : null);
            paidAt = sub.PaidPeriodEndUtc!.Value.AddDays(1);
        }
    }

    [Fact]
    public void Unpaid_After_Complimentary_Period_Should_Lapse()
    {
        var sub = Founder();

        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, SignupAt.AddMonths(5)).Should().BeNull("ücretsiz dönemden sonra ödenmedi");
    }

    [Fact]
    public void Lapse_Beyond_Grace_Should_Drop_Lock_Permanently()
    {
        var sub = Founder();
        var end = sub.ComplimentaryUntilUtc!.Value;

        sub.HasActivePriceLock(end.AddDays(TenantSubscription.ContinuityGraceDays - 1)).Should().BeTrue();
        sub.HasActivePriceLock(end.AddDays(TenantSubscription.ContinuityGraceDays)).Should().BeFalse("abonelik kesildi");

        var latePayment = end.AddDays(TenantSubscription.ContinuityGraceDays + 3);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, latePayment);

        sub.PriceLockUntilUtc.Should().BeNull();
        sub.LockedMonthlyPrices.Should().BeNull();
        sub.HasActivePriceLock(latePayment.AddDays(1)).Should().BeFalse("kilit geri gelmez");
    }

    [Fact]
    public void Monthly_Renewals_Within_Grace_Should_Keep_Lock()
    {
        var sub = Founder();
        var paidAt = sub.ComplimentaryUntilUtc!.Value;
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, paidAt);

        for (var i = 0; i < 6; i++)
        {
            // Aynı paket dönem bitmeden yenilenemez; dönem bitince pay süresi içinde ödenir.
            paidAt = sub.PaidPeriodEndUtc!.Value.AddDays(3);
            sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, paidAt);
        }

        sub.HasActivePriceLock(paidAt).Should().BeTrue();
        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, paidAt).Should().Be(89_000);
    }

    [Fact]
    public void Lock_Should_Ignore_Unpriced_Plans_And_Skip_When_No_Price()
    {
        var sub = Trial();

        sub.LockPrices(new Dictionary<SubscriptionPlanCode, long>(), 24, SignupAt);
        sub.PriceLockUntilUtc.Should().BeNull();

        sub.LockPrices(new Dictionary<SubscriptionPlanCode, long> { [SubscriptionPlanCode.Pro] = 179_000, [SubscriptionPlanCode.Basic] = 0 }, 24, SignupAt);
        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Pro, SignupAt).Should().Be(179_000);
        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, SignupAt).Should().BeNull();
    }
}
