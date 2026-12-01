using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.SalesPartners;

/// <summary>
/// ADR-037 2026-12-01 eki: indirim süresi koda özel (varsayılan 12, en çok 36 ay), pencere ilk tahsilatın ücretli döneminde açılır,
/// yıllık ödemede indirim pencere içinde kalan süre oranında. Kurucu klinik: 24 ay %20 (ADR-035 2026-12-01 eki).
/// </summary>
public sealed class DiscountDurationTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private static DiscountRedemption Redeem(decimal discount, int discountMonths, decimal commission = 0m)
    {
        var partner = SalesPartner.Create("Vetinity", "kurucu@example.com", null, null, Now);
        var code = DiscountCode.Create(partner.Id, "ONCU10", discount, new PlanCommissionRates(commission, commission, commission), null, null, 10, Now, freeMonths: 3, priceLockMonths: 0,
            discountMonths: discountMonths).Value!;
        return DiscountRedemption.Redeem(Guid.NewGuid(), "klinik@example.com", code, partner, 0, Now).Value!;
    }

    [Fact]
    public void Code_Should_Default_To_12_Months_And_Validate_Range()
    {
        var partner = SalesPartner.Create("Ortak", null, null, null, Now);

        DiscountCode.Create(partner.Id, "ISIK10", 10m, new PlanCommissionRates(20m, 20m, 20m), null, null, null, Now).Value!.DiscountMonths.Should().Be(12);
        DiscountCode.Create(partner.Id, "ONCU10", 20m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, Now, discountMonths: 24).Value!.DiscountMonths.Should().Be(24);
        DiscountCode.Create(partner.Id, "YANLIS1", 20m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, Now, discountMonths: 0).Error.Code.Should().Be("DiscountCodes.Validation");
        DiscountCode.Create(partner.Id, "YANLIS2", 20m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, Now, discountMonths: DiscountCode.MaxDiscountMonths + 1)
            .Error.Code.Should().Be("DiscountCodes.Validation");
    }

    [Fact]
    public void Redemption_Should_Copy_Duration()
        => Redeem(20m, 24).DiscountMonths.Should().Be(24);

    [Fact]
    public void Founder_Monthly_Should_Be_Discounted_For_24_Months_From_First_Paid_Period()
    {
        var redemption = Redeem(20m, 24);

        for (var month = 0; month < 24; month++)
        {
            var at = Now.AddMonths(month);
            var discount = redemption.CalculateDiscountMinor(89_000, ChargeSpan.For(at, BillingPeriodKind.Monthly));
            discount.Should().Be(17_800, $"{month + 1}. ay %20");
            redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Monthly, SubscriptionPlanCode.Basic, 89_000, discount, ChargeSpan.For(at, BillingPeriodKind.Monthly), at)
                .Should().NotBeNull();
        }

        redemption.WindowEndsAtUtc.Should().Be(Now.AddMonths(24));
        redemption.CalculateDiscountMinor(89_000, ChargeSpan.For(Now.AddMonths(24), BillingPeriodKind.Monthly)).Should().Be(0, "25. ay liste fiyatı");
    }

    [Fact]
    public void Founder_Yearly_Should_Discount_Both_Years_Within_24_Months_And_Not_The_Third()
    {
        var redemption = Redeem(20m, 24);
        var yearly = 890_000L;

        var first = ChargeSpan.For(Now, BillingPeriodKind.Yearly);
        var d1 = redemption.CalculateDiscountMinor(yearly, first);
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Yearly, SubscriptionPlanCode.Basic, yearly, d1, first, Now);
        var second = ChargeSpan.For(Now.AddYears(1), BillingPeriodKind.Yearly);
        var third = ChargeSpan.For(Now.AddYears(2), BillingPeriodKind.Yearly);

        d1.Should().Be(178_000);
        redemption.CalculateDiscountMinor(yearly, second).Should().Be(178_000, "ikinci yıl da pencere içinde");
        redemption.CalculateDiscountMinor(yearly, third).Should().Be(0, "24 ay doldu");
    }

    [Fact]
    public void Twelve_Month_Code_Should_Keep_One_Discounted_Yearly_Payment()
    {
        var redemption = Redeem(10m, 12);
        var first = ChargeSpan.For(Now, BillingPeriodKind.Yearly);
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Yearly, SubscriptionPlanCode.Basic, 999_000, 99_900, first, Now);

        redemption.CalculateDiscountMinor(999_000, ChargeSpan.For(Now.AddYears(1), BillingPeriodKind.Yearly)).Should().Be(0);
    }

    [Fact]
    public void Yearly_Crossing_Window_End_Should_Be_Discounted_Only_For_The_Part_Inside()
    {
        // 12 aylık kod: 3 aylık ödemeden sonra yıllığa geçiş; yılın yaklaşık 9 ayı pencere içinde.
        var redemption = Redeem(10m, 12);
        var monthly = ChargeSpan.For(Now, BillingPeriodKind.Monthly);
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Monthly, SubscriptionPlanCode.Basic, 99_900, 9_990, monthly, Now);
        var yearly = ChargeSpan.For(Now.AddMonths(3), BillingPeriodKind.Yearly);

        var share = redemption.DiscountShare(yearly);
        var discount = redemption.CalculateDiscountMinor(999_000, yearly);

        share.Should().BeApproximately(0.75m, 0.01m);
        discount.Should().BeInRange(74_000, 75_500, "≈ %10 × 9/12");
    }

    [Fact]
    public void Window_Should_Open_At_Paid_Period_Start_When_Founder_Pays_During_Free_Period()
    {
        // Ücretsiz dönemde ödeme: ödenen dönem ücretsiz dönem bitince başlar; 24 ay da o gün başlar.
        var redemption = Redeem(20m, 24);
        var freeEnd = Now.AddMonths(3);
        var span = ChargeSpan.For(freeEnd, BillingPeriodKind.Yearly);

        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Yearly, SubscriptionPlanCode.Basic, 890_000, 178_000, span, Now);

        redemption.WindowStartsAtUtc.Should().Be(freeEnd);
        redemption.WindowEndsAtUtc.Should().Be(freeEnd.AddMonths(24));
    }

    [Fact]
    public void Upgrade_Difference_Should_Use_Remaining_Period_Share()
    {
        // Yıllık dönemin son yarısı pencere dışındaysa yükseltme farkına da o oranda indirim.
        var redemption = Redeem(20m, 12);
        var yearlyStart = Now;
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Yearly, SubscriptionPlanCode.Basic, 890_000, 178_000, ChargeSpan.For(yearlyStart, BillingPeriodKind.Yearly), Now);
        var remainder = new ChargeSpan(Now.AddMonths(6), Now.AddMonths(12), BillingPeriodKind.Yearly);

        redemption.CalculateDiscountMinor(100_000, remainder).Should().Be(20_000, "kalan 6 ayın tamamı pencere içinde");
        redemption.CalculateDiscountMinor(100_000, new ChargeSpan(Now.AddMonths(12), Now.AddMonths(18), BillingPeriodKind.Yearly)).Should().Be(0);
    }
}
