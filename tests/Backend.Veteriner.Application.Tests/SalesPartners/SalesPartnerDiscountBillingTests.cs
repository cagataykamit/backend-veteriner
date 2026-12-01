using AwesomeAssertions;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.SalesPartners;
using Backend.Veteriner.Application.SalesPartners.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Backend.Veteriner.Application.Tests.SalesPartners;

/// <summary>ADR-037 2026-12-01 ikinci eki: tahsilatın paketi checkout oturumunun hedef paketidir (yükseltme farkında yeni paket).</summary>
public sealed class SalesPartnerDiscountBillingTests
{
    [Theory]
    [InlineData(SubscriptionPlanCode.Basic, SubscriptionPlanCode.Basic, 20)]
    [InlineData(SubscriptionPlanCode.Basic, SubscriptionPlanCode.Pro, 15)]
    [InlineData(SubscriptionPlanCode.Pro, SubscriptionPlanCode.Premium, 10)]
    public async Task RecordCollectionAsync_Should_Use_Target_Plan_Rate(
        SubscriptionPlanCode current, SubscriptionPlanCode target, decimal expectedPercent)
    {
        var now = DateTime.UtcNow;
        var tenantId = Guid.NewGuid();
        var partner = SalesPartner.Create("Ortak", null, null, null, now);
        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, PlanCommissionRates.Default, null, null, null, now).Value!;
        var redemption = DiscountRedemption.Redeem(tenantId, null, code, partner, 0, now).Value!;

        var redemptions = new Mock<IRepository<DiscountRedemption>>();
        redemptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<DiscountRedemptionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(redemption);

        var session = BillingCheckoutSession.CreatePending(tenantId, current, target, BillingProvider.Iyzico, now, now.AddMinutes(30));
        session.RecordPricing(100_000, 10_000);

        await new SalesPartnerDiscountBilling(redemptions.Object, NullLogger<SalesPartnerDiscountBilling>.Instance)
            .RecordCollectionAsync(session, ChargeSpan.For(now, BillingPeriodKind.Monthly), now, CancellationToken.None);

        var collection = redemption.Collections.Single();
        collection.PlanCode.Should().Be(target);
        collection.CommissionPercent.Should().Be(expectedPercent);
        collection.CommissionAmountMinor.Should().Be((long)(90_000 * expectedPercent / 100m));
    }
}
