using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Queries.GetSubscriptionSummary;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Moq;

namespace Backend.Veteriner.Application.Tests.Tenants.Handlers;

public sealed class GetTenantSubscriptionSummaryQueryHandlerTests
{
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<ICurrentUserPermissionChecker> _permissions = new();
    private readonly Mock<IReadRepository<Tenant>> _tenants = new();
    private readonly Mock<IReadRepository<TenantSubscription>> _subscriptions = new();
    private readonly Mock<IReadRepository<ScheduledSubscriptionPlanChange>> _planChanges = new();
    private readonly Mock<IReadRepository<DiscountRedemption>> _redemptions = new();

    private GetTenantSubscriptionSummaryQueryHandler CreateHandler(BillingOptions? billing = null)
    {
        var eval = new TenantSubscriptionEffectiveWriteEvaluator(_tenants.Object, _subscriptions.Object, TimeProvider.System);
        return new(_tenantContext.Object, _permissions.Object, _tenants.Object, _subscriptions.Object, _planChanges.Object, eval, TimeProvider.System,
            Options.Create(billing ?? new BillingOptions()), PlanFeatureTestFactory.ForPlan(SubscriptionPlanCode.Basic), _redemptions.Object);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantContextMissing()
    {
        _tenantContext.SetupGet(x => x.TenantId).Returns((Guid?)null);
        var handler = CreateHandler();

        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.ContextMissing");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_NoSubscriptionOrTenantReadPermission()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(false);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(false);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Auth.PermissionDenied");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_CrossTenant_Without_TenantsRead()
    {
        var jwtTenant = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        _tenantContext.SetupGet(x => x.TenantId).Returns(jwtTenant);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(false);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(otherTenant), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.AccessDenied");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantNotFound()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(false);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Tenant?)null);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_SubscriptionNotFound()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TenantSubscription?)null);
        _planChanges.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_SameTenant_And_SubscriptionsRead()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(false);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Manage)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChanges.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TenantId.Should().Be(tid);
        result.Value.PlanCode.Should().Be("Basic");
        result.Value.CanManageSubscription.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_Should_Return_PlanPrices_From_Billing_Configuration()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var billing = new BillingOptions
        {
            PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 149_000, ["Pro"] = 249_000 },
        };

        var result = await CreateHandler(billing).Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var plans = result.Value!.AvailablePlans.ToDictionary(p => p.Code);
        plans["Basic"].MonthlyPriceMinor.Should().Be(149_000);
        plans["Basic"].YearlyPriceMinor.Should().Be(1_490_000, "yıllık = 10 aylık ücret (SubscriptionPricing.YearlyBilledMonths)");
        plans["Pro"].MonthlyPriceMinor.Should().Be(249_000);
        plans["Premium"].MonthlyPriceMinor.Should().BeNull("fiyatı yapılandırılmamış plan fiyatsız döner");
        plans["Premium"].YearlyPriceMinor.Should().BeNull();
        result.Value.PaymentsEnabled.Should().BeTrue("şalter varsayılanı açık");
    }

    [Fact]
    public async Task Handle_Should_Hide_Prices_When_Payments_Disabled()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var billing = new BillingOptions
        {
            PaymentsEnabled = false,
            PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 149_000, ["Pro"] = 249_000, ["Premium"] = 399_000 },
        };

        var result = await CreateHandler(billing).Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.PaymentsEnabled.Should().BeFalse();
        result.Value.AvailablePlans.Should().HaveCount(SubscriptionPlanCatalog.All.Count, "paketler görünür, yalnız fiyat gizli");
        result.Value.AvailablePlans.Should().OnlyContain(p => p.MonthlyPriceMinor == null && p.YearlyPriceMinor == null
            && p.DiscountedMonthlyPriceMinor == null && p.DiscountedYearlyPriceMinor == null);
    }

    [Fact]
    public async Task Handle_Should_Return_Founder_Free_Period_Price_Lock_And_Locked_Prices()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var signupAt = DateTime.UtcNow.AddDays(-10);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, signupAt, 14);
        sub.GrantComplimentaryMonths(3, signupAt);
        sub.LockPrices(new Dictionary<SubscriptionPlanCode, long> { [SubscriptionPlanCode.Basic] = 89_000, [SubscriptionPlanCode.Pro] = 179_000 }, 24, signupAt);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        var raised = new BillingOptions
        {
            PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 99_000, ["Pro"] = 199_000, ["Premium"] = 399_000 },
        };

        var result = await CreateHandler(raised).Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value!;
        dto.Status.Should().Be(TenantSubscriptionStatus.Active);
        dto.IsReadOnly.Should().BeFalse();
        dto.ComplimentaryUntilUtc.Should().Be(sub.ComplimentaryUntilUtc);
        dto.CurrentPeriodEndUtc.Should().Be(sub.ComplimentaryUntilUtc!.Value, "ücretsiz dönemin sonu");
        dto.PriceLockedUntilUtc.Should().Be(signupAt.AddMonths(24));
        var plans = dto.AvailablePlans.ToDictionary(p => p.Code);
        plans["Basic"].MonthlyPriceMinor.Should().Be(89_000, "kilitli fiyat");
        plans["Pro"].MonthlyPriceMinor.Should().Be(179_000);
        plans["Premium"].MonthlyPriceMinor.Should().Be(399_000, "kilitte olmayan paket katalog fiyatıyla");
        dto.PaidPeriodStartsAtUtc.Should().BeNull("ödeme yapılmadı");
    }

    [Fact]
    public async Task Handle_Should_Show_Paid_Period_Starting_After_Free_Period_When_Founder_Paid_Early()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var signupAt = DateTime.UtcNow.AddDays(-30);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, signupAt, 14);
        sub.GrantComplimentaryMonths(3, signupAt);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Yearly, DateTime.UtcNow.AddDays(-1));
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);

        var result = await CreateHandler().Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        var dto = result.Value!;
        var freeUntil = sub.ComplimentaryUntilUtc!.Value;
        dto.ComplimentaryUntilUtc.Should().Be(freeUntil, "ücretsiz günler sürer");
        dto.PaidPeriodStartsAtUtc.Should().Be(freeUntil);
        dto.BillingPeriod.Should().Be("Yearly");
        dto.CurrentPeriodStartUtc.Should().Be(freeUntil);
        dto.CurrentPeriodEndUtc.Should().Be(freeUntil.AddYears(1));
        dto.IsReadOnly.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_Should_Return_Discounted_Prices_For_Founder_Code()
    {
        // Kurucu klinik (2026-12-01): 24 ay %20; ücretsiz dönemde ilk ödemenin dönemi için indirimli tutar.
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var signupAt = DateTime.UtcNow.AddDays(-10);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, signupAt, 14);
        sub.GrantComplimentaryMonths(3, signupAt);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        var partner = SalesPartner.Create("Vetinity", null, null, null, signupAt);
        var code = DiscountCode.Create(partner.Id, "ONCU10", 20m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, signupAt, freeMonths: 3, discountMonths: 24).Value!;
        _redemptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<ISpecification<DiscountRedemption>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DiscountRedemption.Redeem(tid, null, code, partner, 0, signupAt).Value!);
        var billing = new BillingOptions { PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 89_000, ["Pro"] = 179_000 } };

        var result = await CreateHandler(billing).Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        var plans = result.Value!.AvailablePlans.ToDictionary(p => p.Code);
        plans["Basic"].MonthlyPriceMinor.Should().Be(89_000, "liste fiyatı");
        plans["Basic"].DiscountedMonthlyPriceMinor.Should().Be(71_200);
        plans["Basic"].DiscountedYearlyPriceMinor.Should().Be(712_000);
        plans["Pro"].DiscountedMonthlyPriceMinor.Should().Be(143_200);
        plans["Premium"].DiscountedMonthlyPriceMinor.Should().BeNull("fiyatsız paket");
        result.Value.PriceLockedUntilUtc.Should().BeNull("kurucu teklifinde fiyat kilidi yok");
    }

    [Fact]
    public async Task Handle_Should_Return_No_Discounted_Prices_Without_Code()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var billing = new BillingOptions { PlanPricesMinor = new Dictionary<string, long> { ["Basic"] = 89_000 } };

        var result = await CreateHandler(billing).Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.Value!.AvailablePlans.Should().OnlyContain(p => p.DiscountedMonthlyPriceMinor == null && p.DiscountedYearlyPriceMinor == null);
    }

    [Fact]
    public async Task Handle_Should_SetCanManageSubscriptionFalse_When_MissingSubscriptionsManage()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Acme", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(true);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(false);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Manage)).Returns(false);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChanges.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(tid), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CanManageSubscription.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_Should_Allow_CrossTenant_When_TenantsRead()
    {
        var jwtTenant = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var tenant = new Tenant("Other", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, otherTenantId);
        var sub = TenantSubscription.StartTrial(otherTenantId, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);

        _tenantContext.SetupGet(x => x.TenantId).Returns(jwtTenant);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Read)).Returns(false);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Tenants.Read)).Returns(true);
        _permissions.Setup(x => x.HasPermission(PermissionCatalog.Subscriptions.Manage)).Returns(false);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChanges.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);

        var handler = CreateHandler();
        var result = await handler.Handle(new GetTenantSubscriptionSummaryQuery(otherTenantId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TenantId.Should().Be(otherTenantId);
    }
}
