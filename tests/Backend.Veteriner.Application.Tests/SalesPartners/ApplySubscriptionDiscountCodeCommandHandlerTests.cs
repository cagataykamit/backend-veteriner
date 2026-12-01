using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.SalesPartners;
using Backend.Veteriner.Application.SalesPartners.Commands.ApplySubscriptionCode;
using Backend.Veteriner.Application.SalesPartners.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Moq;

namespace Backend.Veteriner.Application.Tests.SalesPartners;

/// <summary>
/// Abonelik sayfasında sonradan girilen kod (ADR-037 §4): kurucu klinik kodu kayıttaki gibi ücretsiz dönem ve fiyat kilidini
/// aboneliğe yazar (kural tek yerde: <see cref="DiscountCodeRedemptionService.ApplySubscriptionBenefits"/>).
/// </summary>
public sealed class ApplySubscriptionDiscountCodeCommandHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IRepository<TenantSubscription>> _subscriptions = new();
    private readonly Mock<IReadRepository<DiscountCode>> _codes = new();
    private readonly Mock<IReadRepository<SalesPartner>> _partners = new();
    private readonly Mock<IReadRepository<DiscountRedemption>> _redemptionsRead = new();
    private readonly Mock<IRepository<DiscountRedemption>> _redemptionsWrite = new();

    private readonly BillingOptions _billing = new()
    {
        PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 89_000, ["Pro"] = 179_000, ["Premium"] = 379_000 },
    };

    public ApplySubscriptionDiscountCodeCommandHandlerTests()
        => _tenantContext.SetupGet(x => x.TenantId).Returns(TenantId);

    private ApplySubscriptionDiscountCodeCommandHandler CreateHandler()
        => new(
            _tenantContext.Object,
            Mock.Of<IClientContext>(),
            Mock.Of<IUserReadRepository>(),
            _subscriptions.Object,
            new DiscountCodeRedemptionService(_codes.Object, _partners.Object, Mock.Of<ITenantScope>(), _redemptionsRead.Object, Options.Create(_billing)),
            _redemptionsWrite.Object,
            TimeProvider.System);

    private void SetupCode(int freeMonths, int lockMonths)
    {
        var partner = SalesPartner.Create("Vetinity", "kurucu@example.com", null, null, DateTime.UtcNow);
        var code = DiscountCode.Create(partner.Id, "KURUCU10", 0m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, DateTime.UtcNow, freeMonths, lockMonths).Value!;
        _codes.Setup(r => r.FirstOrDefaultAsync(It.IsAny<DiscountCodeByNormalizedCodeSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscountCodeByNormalizedCodeSpec spec, CancellationToken _) => spec.Evaluate([code]).FirstOrDefault());
        _partners.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SalesPartnerByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(partner);
    }

    private TenantSubscription SetupTrial(DateTime trialStart)
    {
        var sub = TenantSubscription.StartTrial(TenantId, SubscriptionPlanCode.Basic, trialStart, 14);
        _subscriptions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        return sub;
    }

    [Fact]
    public async Task Founder_Code_Applied_During_Trial_Should_Grant_Free_Period_And_Lock_Prices()
    {
        SetupCode(freeMonths: 3, lockMonths: 24);
        var sub = SetupTrial(DateTime.UtcNow.AddDays(-5));

        var result = await CreateHandler().Handle(new ApplySubscriptionDiscountCodeCommand(TenantId, "KURUCU10"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.FreeMonths.Should().Be(3);
        result.Value.PriceLockMonths.Should().Be(24);
        sub.Status.Should().Be(TenantSubscriptionStatus.Active);
        sub.ComplimentaryUntilUtc.Should().Be(sub.TrialEndsAtUtc!.Value.AddMonths(3), "denemenin kalanı korunur");
        sub.LockedMonthlyPriceMinor(SubscriptionPlanCode.Basic, DateTime.UtcNow).Should().Be(89_000);
        _subscriptions.Verify(r => r.UpdateAsync(sub, It.IsAny<CancellationToken>()), Times.Once);
        _redemptionsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Ordinary_Code_Should_Leave_Subscription_Unchanged()
    {
        SetupCode(freeMonths: 0, lockMonths: 0);
        var sub = SetupTrial(DateTime.UtcNow.AddDays(-5));

        var result = await CreateHandler().Handle(new ApplySubscriptionDiscountCodeCommand(TenantId, "KURUCU10"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        sub.Status.Should().Be(TenantSubscriptionStatus.Trialing);
        sub.ComplimentaryUntilUtc.Should().BeNull();
        sub.PriceLockUntilUtc.Should().BeNull();
    }

    [Fact]
    public async Task Code_Should_Be_Refused_After_First_Activation()
    {
        SetupCode(freeMonths: 3, lockMonths: 24);
        var sub = SetupTrial(DateTime.UtcNow.AddDays(-20));
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-6));

        var result = await CreateHandler().Handle(new ApplySubscriptionDiscountCodeCommand(TenantId, "KURUCU10"), CancellationToken.None);

        result.Error.Should().Be(SalesPartnerErrors.ApplyNotOpen);
        sub.ComplimentaryUntilUtc.Should().BeNull();
    }
}
