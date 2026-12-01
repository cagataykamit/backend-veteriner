using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.SalesPartners;

/// <summary>
/// ADR-037 2026-12-01 ikinci eki: komisyon paket başına (varsayılan Temel %20, Profesyonel %15, Kurumsal %10), her tahsilat kendi
/// paketinin oranıyla; süresi indirim süresinden bağımsız 12 ay; yıllıkta tutarın tamamına.
/// </summary>
public sealed class PlanCommissionTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private static DiscountRedemption Redeem(int discountMonths = DiscountCode.DefaultDiscountMonths, decimal discount = 10m)
    {
        var partner = SalesPartner.Create("Ali Ortak", "ortak@example.com", null, null, Now);
        var code = DiscountCode.Create(partner.Id, "ISIK10", discount, PlanCommissionRates.Default, null, null, null, Now,
            discountMonths: discountMonths).Value!;
        return DiscountRedemption.Redeem(Guid.NewGuid(), "klinik@example.com", code, partner, 0, Now).Value!;
    }

    private static DiscountRedemptionCollection? Collect(
        DiscountRedemption redemption, SubscriptionPlanCode plan, long gross, DateTime at, BillingPeriodKind period = BillingPeriodKind.Monthly)
    {
        var span = ChargeSpan.For(at, period);
        return redemption.RecordCollection(Guid.NewGuid(), period, plan, gross, redemption.CalculateDiscountMinor(gross, span), span, at);
    }

    [Fact]
    public void Default_Rates_Should_Be_20_15_10_And_Selected_By_Plan()
    {
        var rates = PlanCommissionRates.Default;

        rates.For(SubscriptionPlanCode.Basic).Should().Be(20m);
        rates.For(SubscriptionPlanCode.Pro).Should().Be(15m);
        rates.For(SubscriptionPlanCode.Premium).Should().Be(10m);
    }

    [Theory]
    [InlineData(20, 15, 100.01)]
    [InlineData(20, -0.5, 10)]
    [InlineData(20.555, 15, 10)]
    public void Code_Should_Reject_Any_Out_Of_Range_Plan_Rate(decimal basic, decimal pro, decimal premium)
        => DiscountCode.Create(Guid.NewGuid(), "KOD10", 10m, new PlanCommissionRates(basic, pro, premium), null, null, null, Now)
            .Error.Code.Should().Be("DiscountCodes.Validation");

    [Fact]
    public void Code_Update_Should_Not_Change_Rates_Copied_To_Existing_Redemption()
    {
        var partner = SalesPartner.Create("Ali Ortak", null, null, null, Now);
        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, PlanCommissionRates.Default, null, null, null, Now).Value!;
        var redemption = DiscountRedemption.Redeem(Guid.NewGuid(), null, code, partner, 0, Now).Value!;

        code.UpdateTerms(10m, new PlanCommissionRates(25m, 18m, 12m), null, null, null, Now).IsSuccess.Should().BeTrue();

        code.CommissionRates.Should().Be(new PlanCommissionRates(25m, 18m, 12m));
        redemption.CommissionRates.Should().Be(PlanCommissionRates.Default);
    }

    [Fact]
    public void Each_Collection_Should_Use_Its_Own_Plan_Rate_On_Net_Amount()
    {
        var redemption = Redeem();

        var basic = Collect(redemption, SubscriptionPlanCode.Basic, 99_900, Now)!;
        var pro = Collect(redemption, SubscriptionPlanCode.Pro, 179_000, Now.AddMonths(1))!;
        var premium = Collect(redemption, SubscriptionPlanCode.Premium, 299_000, Now.AddMonths(2))!;

        basic.PlanCode.Should().Be(SubscriptionPlanCode.Basic);
        basic.CommissionPercent.Should().Be(20m);
        basic.CommissionAmountMinor.Should().Be(17_982, "net 89.910 × %20");

        pro.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
        pro.CommissionPercent.Should().Be(15m);
        pro.CommissionAmountMinor.Should().Be(24_165, "net 161.100 × %15");

        premium.CommissionPercent.Should().Be(10m);
        premium.CommissionAmountMinor.Should().Be(26_910, "net 269.100 × %10");
    }

    [Fact]
    public void Commission_Should_Stop_After_12_Months_Even_When_Discount_Lasts_24()
    {
        var redemption = Redeem(discountMonths: 24, discount: 20m);

        for (var month = 0; month < 24; month++)
            Collect(redemption, SubscriptionPlanCode.Basic, 89_000, Now.AddMonths(month)).Should().NotBeNull();

        var collections = redemption.Collections.OrderBy(c => c.CollectedAtUtc).ToList();
        collections.Take(12).Should().OnlyContain(c => c.CommissionPercent == 20m && c.CommissionAmountMinor == 14_240);
        collections.Skip(12).Should().OnlyContain(c => c.DiscountAmountMinor == 17_800 && c.CommissionPercent == 0m && c.CommissionAmountMinor == 0,
            "13–24. ay indirim sürer, komisyon 12 ayda biter");
    }

    [Fact]
    public void Commission_Should_Continue_To_12_Months_When_Discount_Is_Shorter()
    {
        var redemption = Redeem(discountMonths: 6);

        for (var month = 0; month < 12; month++)
            Collect(redemption, SubscriptionPlanCode.Basic, 99_900, Now.AddMonths(month)).Should().NotBeNull();

        Collect(redemption, SubscriptionPlanCode.Basic, 99_900, Now.AddMonths(12)).Should().BeNull("ne indirim ne komisyon süresinde");

        var collections = redemption.Collections.OrderBy(c => c.CollectedAtUtc).ToList();
        collections.Take(6).Should().OnlyContain(c => c.DiscountAmountMinor == 9_990 && c.CommissionAmountMinor == 17_982);
        collections.Skip(6).Should().OnlyContain(c => c.DiscountAmountMinor == 0 && c.CommissionAmountMinor == 19_980,
            "7–12. ay indirimsiz, komisyon brüt = net üzerinden");
    }

    [Fact]
    public void Yearly_Within_12_Months_Should_Earn_Full_Rate_On_Whole_Amount()
    {
        var redemption = Redeem();

        for (var month = 0; month < 6; month++)
            Collect(redemption, SubscriptionPlanCode.Pro, 179_000, Now.AddMonths(month));

        // 7. ayda yıllığa geçiş: indirim pencerede kalan 6 ay oranında, komisyon tutarın tamamına (oranlama yok).
        var yearly = Collect(redemption, SubscriptionPlanCode.Pro, 1_790_000, Now.AddMonths(6), BillingPeriodKind.Yearly)!;

        yearly.DiscountAmountMinor.Should().BeInRange(88_000, 91_000, "%10 × yaklaşık yarı yıl");
        yearly.CommissionPercent.Should().Be(15m);
        yearly.CommissionAmountMinor.Should().Be((long)Math.Round(yearly.NetAmountMinor * 0.15m, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public void Second_Yearly_Should_Earn_No_Commission()
    {
        var redemption = Redeem();

        Collect(redemption, SubscriptionPlanCode.Basic, 999_000, Now, BillingPeriodKind.Yearly)!.CommissionAmountMinor.Should().Be(179_820);
        Collect(redemption, SubscriptionPlanCode.Basic, 999_000, Now.AddMonths(12), BillingPeriodKind.Yearly).Should().BeNull();
    }
}
