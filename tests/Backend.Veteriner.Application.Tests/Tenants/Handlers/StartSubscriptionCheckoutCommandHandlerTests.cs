using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Billing;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.SalesPartners;
using Backend.Veteriner.Application.SalesPartners.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Billing;
using Backend.Veteriner.Application.Tenants.Commands.Checkout;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Backend.Veteriner.Application.Tests.Tenants.Handlers;

public sealed class StartSubscriptionCheckoutCommandHandlerTests
{
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IReadRepository<Tenant>> _tenants = new();
    private readonly Mock<IReadRepository<TenantSubscription>> _subscriptionsRead = new();
    private readonly Mock<IRepository<TenantSubscription>> _subscriptionsWrite = new();
    private readonly Mock<IRepository<ScheduledSubscriptionPlanChange>> _planChangesWrite = new();
    private readonly Mock<IReadRepository<ScheduledSubscriptionPlanChange>> _planChangesRead = new();
    private readonly Mock<IRepository<BillingCheckoutSession>> _checkoutSessionsWrite = new();
    private readonly Mock<IReadRepository<BillingCheckoutSession>> _checkoutSessionsRead = new();
    private readonly Mock<IBillingCheckoutProviderResolver> _resolver = new();
    private readonly Mock<IRepository<DiscountRedemption>> _redemptions = new();
    private readonly Mock<ISubscriptionCheckoutActivationService> _activation = new();
    private readonly Mock<IReadRepository<Clinic>> _clinics = new();
    private readonly Mock<IReadRepository<UserTenant>> _userTenants = new();
    private readonly Mock<IReadRepository<TenantInvite>> _invites = new();

    private StartSubscriptionCheckoutCommandHandler CreateHandler(BillingOptions billing)
        => new(
            _tenantContext.Object,
            _tenants.Object,
            _subscriptionsRead.Object,
            _subscriptionsWrite.Object,
            _planChangesWrite.Object,
            _planChangesRead.Object,
            _checkoutSessionsWrite.Object,
            _checkoutSessionsRead.Object,
            Options.Create(billing),
            _resolver.Object,
            new CheckoutPaymentReconciler(_resolver.Object, _activation.Object, NullLogger<CheckoutPaymentReconciler>.Instance),
            new SalesPartnerDiscountBilling(_redemptions.Object, NullLogger<SalesPartnerDiscountBilling>.Instance),
            new TenantPlanFeatureEvaluator(_subscriptionsRead.Object, _clinics.Object, _userTenants.Object, _invites.Object, TimeProvider.System),
            NullLogger<StartSubscriptionCheckoutCommandHandler>.Instance,
            TimeProvider.System);

    private static BillingOptions CreateBillingOptions()
        => new()
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 10_000L,
                ["Pro"] = 20_000L,
                ["Premium"] = 30_000L,
            },
        };

    private static Tenant CreateTenant(Guid tenantId)
    {
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tenantId);
        return tenant;
    }

    private static TenantSubscription CreateExpiredReadOnlyPaidSubscription(
        Guid tenantId,
        SubscriptionPlanCode planCode)
    {
        var sub = TenantSubscription.StartTrial(tenantId, planCode, DateTime.UtcNow.AddDays(-60), 14);
        sub.ActivatePaidPlan(planCode, DateTime.UtcNow.AddDays(-46));
        typeof(TenantSubscription).GetProperty(nameof(TenantSubscription.Status))!
            .SetValue(sub, TenantSubscriptionStatus.ReadOnly);
        return sub;
    }

    private void SetupCheckoutInfrastructure(
        Guid tenantId,
        Tenant tenant,
        TenantSubscription sub,
        BillingCheckoutSession? existingOpenSession = null)
    {
        _tenantContext.SetupGet(x => x.TenantId).Returns(tenantId);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingOpenSession);
    }

    private long? _chargedMinor;

    private void SetupManualCheckoutProvider(long chargeMinor = 30_000L)
    {
        var manualProvider = new Mock<IBillingCheckoutProvider>();
        manualProvider.SetupGet(x => x.Provider).Returns(BillingProvider.Manual);
        manualProvider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, string?, long?, decimal?, CancellationToken>((_, _, amount, _, _) => _chargedMinor = amount)
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult("https://checkout/new", "ext-new", "TRY", chargeMinor, 1.0m)));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(manualProvider.Object);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantMismatch()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        _tenantContext.SetupGet(x => x.TenantId).Returns(a);

        var billing = new BillingOptions { DefaultCheckoutProvider = "Manual" };
        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(b, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.AccessDenied");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_SubscriptionCancelled()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);
        typeof(TenantSubscription).GetProperty(nameof(TenantSubscription.Status))!
            .SetValue(sub, TenantSubscriptionStatus.Cancelled);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);

        var billing = new BillingOptions { DefaultCheckoutProvider = "Manual" };
        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.TenantCancelled");
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ManualUpgrade_And_PricesConfigured()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        // Paid/active tenant: trial dönemindeki tenantlar artık proration/checkout akışına girmiyor
        // (bkz. Trial_* testleri); bu test var olan ücretli abonelikte upgrade proration davranışını korur.
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-16));

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCheckoutSession?)null);

        var manualProvider = new Mock<IBillingCheckoutProvider>();
        manualProvider.SetupGet(x => x.Provider).Returns(BillingProvider.Manual);
        manualProvider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult(null, null, "TRY", 1000L, 0.5m)));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(manualProvider.Object);

        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 10_000L,
                ["Pro"] = 20_000L,
            },
        };

        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Pro");
        result.Value.CurrentPlanCode.Should().Be("Basic");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReuseOpenCheckout_When_SameTarget_And_NotExpired()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-16));

        var created = DateTime.UtcNow.AddMinutes(-10);
        var expires = DateTime.UtcNow.AddHours(2);
        var session = BillingCheckoutSession.CreatePending(
            tid,
            SubscriptionPlanCode.Basic,
            SubscriptionPlanCode.Pro,
            BillingProvider.Manual,
            created,
            expires);
        session.SetRedirectReady("https://checkout/reuse", "ext-1", created.AddMinutes(1));

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        var provider = SetupPageStateProvider(CheckoutPageState.Payable);

        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 10_000L,
                ["Pro"] = 20_000L,
            },
        };

        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CheckoutSessionId.Should().Be(session.Id);
        result.Value.CheckoutUrl.Should().Be("https://checkout/reuse");
        provider.Verify(x => x.GetCheckoutPageStateAsync(session, It.IsAny<CancellationToken>()), Times.Once);
        provider.Verify(
            x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _checkoutSessionsWrite.Verify(x => x.UpdateAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_NotReuseProratedCheckout_When_PeriodEndedMeanwhile()
    {
        // Açık sayfadaki tutar biten dönemin farkıdır; yenileme tam dönem fiyatıyla yeni oturumda ödenir.
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var activatedAt = DateTime.UtcNow.AddMinutes(-5).AddMonths(-1);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, activatedAt.AddDays(-14), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, activatedAt);
        var created = sub.PaidPeriodEndUtc!.Value.AddMinutes(-10);
        var session = BillingCheckoutSession.CreatePending(
            tid, SubscriptionPlanCode.Basic, SubscriptionPlanCode.Pro, BillingProvider.Manual, created, DateTime.UtcNow.AddMinutes(15));
        session.SetRedirectReady("https://checkout/reuse", "ext-1", created);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        var provider = SetupPageStateProvider(CheckoutPageState.Payable);
        provider.Setup(x => x.PrepareCheckoutAsync(
                It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult(null, null, "TRY", 20_000L, 1.0m)));

        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Basic"] = 10_000L, ["Pro"] = 20_000L },
        };

        var result = await CreateHandler(billing).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CheckoutSessionId.Should().NotBe(session.Id);
        session.Status.Should().Be(BillingCheckoutSessionStatus.Cancelled);
        provider.Verify(
            x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), 20_000L, It.IsAny<decimal?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_Should_CancelAndCreateNew_When_OpenCheckoutSameTarget_ButProviderPageNoLongerPayable()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-16));
        var created = DateTime.UtcNow.AddMinutes(-3);
        var session = BillingCheckoutSession.CreatePending(
            tid,
            SubscriptionPlanCode.Basic,
            SubscriptionPlanCode.Pro,
            BillingProvider.Manual,
            created,
            created.AddMinutes(30));
        session.SetRedirectReady("https://checkout/dead", "ext-dead", created);
        SetupCheckoutInfrastructure(tid, tenant, sub, session);
        SetupPageStateProvider(CheckoutPageState.Unusable);

        var result = await CreatePricedManualHandler().Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CheckoutSessionId.Should().NotBe(session.Id);
        result.Value.CheckoutUrl.Should().Be("https://checkout/new");
        session.Status.Should().Be(BillingCheckoutSessionStatus.Cancelled);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Pro")]
    [InlineData("Premium")]
    public async Task Handle_Should_ActivatePaidOpenSession_AndNotCancelIt_EvenForDifferentTarget(string requestedPlan)
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-16));
        var created = DateTime.UtcNow.AddMinutes(-3);
        var session = BillingCheckoutSession.CreatePending(
            tid,
            SubscriptionPlanCode.Basic,
            SubscriptionPlanCode.Pro,
            BillingProvider.Manual,
            created,
            created.AddMinutes(30));
        session.SetRedirectReady("https://checkout/paid", "ext-paid", created);
        SetupCheckoutInfrastructure(tid, tenant, sub, session);
        SetupPageStateProvider(CheckoutPageState.Paid);

        var result = await CreatePricedManualHandler().Handle(new StartSubscriptionCheckoutCommand(tid, requestedPlan), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.CheckoutAlreadyPaid");
        _activation.Verify(
            x => x.TryActivateAsync(session.Id, tid, BillingProvider.Manual, null, BillingActivationSource.ProviderVerified, It.IsAny<CancellationToken>()),
            Times.Once);
        session.Status.Should().NotBe(BillingCheckoutSessionStatus.Cancelled, "ödemesi alınmış oturum iptal edilirse ödeme boşa gider");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _planChangesRead.Verify(
            x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "ödeme işlendiğinde istek başka hiçbir şeye dokunmaz");
    }

    private StartSubscriptionCheckoutCommandHandler CreatePricedManualHandler()
        => CreateHandler(new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Basic"] = 10_000L, ["Pro"] = 20_000L },
        });

    /// <summary>Manual sağlayıcı: açık oturumun sayfa durumu ve yeni oturum hazırlığı.</summary>
    private Mock<IBillingCheckoutProvider> SetupPageStateProvider(CheckoutPageState pageState)
    {
        var provider = new Mock<IBillingCheckoutProvider>();
        provider.SetupGet(x => x.Provider).Returns(BillingProvider.Manual);
        provider.Setup(x => x.GetCheckoutPageStateAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(pageState);
        provider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult("https://checkout/new", "ext-new", "TRY", 10_000L, 1.0m)));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(provider.Object);
        return provider;
    }

    [Fact]
    public async Task Handle_Should_MarkExpiredAndCreateNew_When_OpenCheckoutSameTarget_ButExpired()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-16));

        var created = DateTime.UtcNow.AddHours(-4);
        var expires = created.AddMinutes(30);
        var stale = BillingCheckoutSession.CreatePending(
            tid,
            SubscriptionPlanCode.Basic,
            SubscriptionPlanCode.Pro,
            BillingProvider.Manual,
            created,
            expires);
        stale.SetRedirectReady("https://iyzico/old-token", "tok-old", created.AddMinutes(1));

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stale);

        var manualProvider = new Mock<IBillingCheckoutProvider>();
        manualProvider.SetupGet(x => x.Provider).Returns(BillingProvider.Manual);
        manualProvider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult("https://iyzico/new-token", "tok-new", "TRY", 1000L, 0.5m)));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(manualProvider.Object);

        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 10_000L,
                ["Pro"] = 20_000L,
            },
        };

        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.CheckoutSessionId.Should().NotBe(stale.Id);
        result.Value.CheckoutUrl.Should().Be("https://iyzico/new-token");
        stale.Status.Should().Be(BillingCheckoutSessionStatus.Expired);
        _checkoutSessionsWrite.Verify(x => x.UpdateAsync(stale, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
        manualProvider.Verify(
            x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // BILLING-LIVE-1: Trial dönemindeki tenant plan yükseltirse ödeme farkı hesaplanmamalı ve
    // checkout session oluşturulmamalıdır (public vaat: 14 gün ödeme alınmaz).
    [Theory]
    [InlineData("Pro")]
    [InlineData("Premium")]
    public async Task Handle_Should_ApplyPlanDirectly_Without_Checkout_Or_Proration_When_TenantIsTrialing(string targetPlan)
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var trialStart = DateTime.UtcNow.AddDays(-7);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, trialStart, 14);
        var expectedTrialEnd = sub.TrialEndsAtUtc;

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCheckoutSession?)null);

        // Fiyat yapılandırılmış olsa bile trial'da kullanılmamalı (proration asla hesaplanmamalı).
        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 10_000L,
                ["Pro"] = 20_000L,
                ["Premium"] = 30_000L,
            },
        };

        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, targetPlan), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeTrue();
        result.Value.CheckoutSessionId.Should().BeNull();
        result.Value.CheckoutUrl.Should().BeNull();
        result.Value.CanContinue.Should().BeFalse();
        result.Value.Status.Should().BeNull();
        result.Value.ProratedChargeMinor.Should().Be(0);
        result.Value.ProrationRatio.Should().BeNull();
        result.Value.ChargeCurrencyCode.Should().BeNull();
        result.Value.TargetPlanCode.Should().Be(targetPlan);
        result.Value.CurrentPlanCode.Should().Be("Basic");

        sub.PlanCode.Should().Be(Enum.Parse<SubscriptionPlanCode>(targetPlan));
        sub.Status.Should().Be(TenantSubscriptionStatus.Trialing);
        sub.TrialStartsAtUtc.Should().Be(trialStart);
        sub.TrialEndsAtUtc.Should().Be(expectedTrialEnd);

        _subscriptionsWrite.Verify(x => x.UpdateAsync(sub, It.IsAny<CancellationToken>()), Times.Once);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _resolver.Verify(x => x.Resolve(It.IsAny<BillingProvider>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_CancelOpenCheckoutSession_When_TrialUpgradeAppliedDirectly()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);

        var staleSession = BillingCheckoutSession.CreatePending(
            tid,
            SubscriptionPlanCode.Basic,
            SubscriptionPlanCode.Pro,
            BillingProvider.Manual,
            DateTime.UtcNow.AddMinutes(-5),
            DateTime.UtcNow.AddMinutes(25));

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);
        _planChangesRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenScheduledPlanChangeByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScheduledSubscriptionPlanChange?)null);
        _checkoutSessionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<OpenBillingCheckoutSessionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(staleSession);
        SetupPageStateProvider(CheckoutPageState.Payable);

        var billing = new BillingOptions { DefaultCheckoutProvider = "Manual" };
        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeTrue();
        staleSession.Status.Should().Be(BillingCheckoutSessionStatus.Cancelled);
        _checkoutSessionsWrite.Verify(x => x.UpdateAsync(staleSession, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TrialTenant_RequestsSamePlan_NoOp()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("T", DateTime.UtcNow);
        typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);

        _tenantContext.SetupGet(x => x.TenantId).Returns(tid);
        _tenants.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _subscriptionsRead.Setup(x => x.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(sub);

        var billing = new BillingOptions { DefaultCheckoutProvider = "Manual" };
        var handler = CreateHandler(billing);
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.SamePlanAlreadyActive");
        _subscriptionsWrite.Verify(x => x.UpdateAsync(It.IsAny<TenantSubscription>(), It.IsAny<CancellationToken>()), Times.Never);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ExpiredReadOnly_RequestsSamePlanRenewal()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(30_000L);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Premium");
        result.Value.CurrentPlanCode.Should().Be("Premium");
        result.Value.ProratedChargeMinor.Should().Be(30_000L);
        result.Value.ProrationRatio.Should().Be(1.0m);
        result.Value.TrialPlanChangeApplied.Should().BeFalse();
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_Reject_Paid_Checkout_Without_Side_Effects_When_Payments_Disabled()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(30_000L);
        var billing = new BillingOptions
        {
            PaymentsEnabled = false,
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = CreateBillingOptions().PlanPricesMinor,
        };

        var result = await CreateHandler(billing).Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Billing.PaymentsDisabled");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _planChangesWrite.Verify(x => x.UpdateAsync(It.IsAny<ScheduledSubscriptionPlanChange>(), It.IsAny<CancellationToken>()), Times.Never);
        _resolver.Verify(x => x.Resolve(It.IsAny<BillingProvider>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_Still_Apply_Trial_Plan_Change_When_Payments_Disabled()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-3), 14);
        SetupCheckoutInfrastructure(tid, tenant, sub);

        var result = await CreateHandler(new BillingOptions { PaymentsEnabled = false, DefaultCheckoutProvider = "Manual" })
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeTrue("deneme vaadi ödeme şalterinden bağımsız");
        sub.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ExpiredReadOnly_RequestsLowerPlan()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(10_000L);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Basic");
        result.Value.CurrentPlanCode.Should().Be("Premium");
        result.Value.ProratedChargeMinor.Should().Be(10_000L);
        result.Value.ProrationRatio.Should().Be(1.0m);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ExpiredReadOnly_RequestsHigherPlan()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Basic);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider();

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Pro");
        result.Value.CurrentPlanCode.Should().Be("Basic");
        // BILL-003: dolmuş ücretli dönemde yükseltme oranlanmaz, hedef planın tam fiyatı çekilir.
        _chargedMinor.Should().Be(20_000L);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Basic", 10_000L)]
    [InlineData("Pro", 20_000L)]
    [InlineData("Premium", 30_000L)]
    public async Task Handle_Should_Charge_Full_Target_Price_When_ExpiredTrial_Selects_Plan(string targetPlan, long expectedMinor)
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(
            tid,
            SubscriptionPlanCode.Basic,
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            trialDays: 14);
        SetupCheckoutInfrastructure(tid, tenant, sub);

        long? chargedMinor = null;
        var provider = new Mock<IBillingCheckoutProvider>();
        provider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, string?, long?, decimal?, CancellationToken>((_, _, amount, _, _) => chargedMinor = amount)
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult("https://checkout/new", "ext-new")));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(provider.Object);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, targetPlan), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        chargedMinor.Should().Be(expectedMinor, "süresi dolmuş denemede oranlama yok; tam plan fiyatı");
        result.Value!.ProratedChargeMinor.Should().Be(expectedMinor);
        result.Value.ProrationRatio.Should().Be(1.0m);
    }

    [Fact]
    public async Task Handle_Should_Apply_Partner_Discount_To_Full_Price_When_ExpiredTrial_Upgrades()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(
            tid,
            SubscriptionPlanCode.Basic,
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            trialDays: 14);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider();

        var partner = SalesPartner.Create("Ortak", null, null, null, DateTime.UtcNow);
        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, new PlanCommissionRates(20m, 20m, 20m), null, null, null, DateTime.UtcNow).Value!;
        var redemption = DiscountRedemption.Redeem(tid, "klinik@example.com", code, partner, 0, DateTime.UtcNow).Value!;
        _redemptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<DiscountRedemptionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(redemption);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.DiscountAmountMinor.Should().Be(3_000L);
        _chargedMinor.Should().Be(27_000L);
    }

    [Fact]
    public async Task Handle_Should_Charge_Full_Target_Price_When_ExpiredPaidPeriod_Upgrades()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Basic);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(20_000L, "dolmuş ücretli dönemde oranlama yok");
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ActivePaid_PeriodExpired_RequestsSamePlanRenewal()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        // Status alanı persiste edilmiş şekilde "Active" kalır (gerçek DB davranışı); süresi dolmuş
        // olması effective status hesaplamasıyla (ActivatedAtUtc.AddMonths(1) <= now) ReadOnly'e döner.
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-60), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-46));

        sub.Status.Should().Be(TenantSubscriptionStatus.Active);

        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(30_000L);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Premium");
        result.Value.CurrentPlanCode.Should().Be("Premium");
        result.Value.ProratedChargeMinor.Should().Be(30_000L);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ActivePaid_RequestsSamePlan()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-16));

        SetupCheckoutInfrastructure(tid, tenant, sub);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.SamePlanAlreadyActive");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ActivePaid_RequestsDowngrade()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-16));

        SetupCheckoutInfrastructure(tid, tenant, sub);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.DowngradeMustBeScheduled");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnSuccess_When_ExpiredTrialEffectiveReadOnly_RequestsSamePlanRenewal()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = TenantSubscription.StartTrial(
            tid,
            SubscriptionPlanCode.Basic,
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            trialDays: 0);

        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(10_000L);

        var handler = CreateHandler(CreateBillingOptions());
        var result = await handler.Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetPlanCode.Should().Be("Basic");
        result.Value.TrialPlanChangeApplied.Should().BeFalse();
        result.Value.CheckoutSessionId.Should().NotBeNull();
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
        _subscriptionsWrite.Verify(x => x.UpdateAsync(It.IsAny<TenantSubscription>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_Charge_Discounted_Amount_And_Record_Pricing_When_Tenant_Has_Partner_Code()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, tenant, sub);

        var partner = SalesPartner.Create("Ortak", null, null, null, DateTime.UtcNow);
        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, new PlanCommissionRates(20m, 20m, 20m), null, null, null, DateTime.UtcNow).Value!;
        var redemption = DiscountRedemption.Redeem(tid, "klinik@example.com", code, partner, 0, DateTime.UtcNow).Value!;
        _redemptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<DiscountRedemptionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(redemption);

        long? chargedMinor = null;
        BillingCheckoutSession? created = null;
        var provider = new Mock<IBillingCheckoutProvider>();
        provider
            .Setup(x => x.PrepareCheckoutAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<string?>(), It.IsAny<long?>(), It.IsAny<decimal?>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, string?, long?, decimal?, CancellationToken>((s, _, amount, _, _) =>
            {
                created = s;
                chargedMinor = amount;
            })
            .ReturnsAsync(Result<CheckoutPrepareResult>.Success(new CheckoutPrepareResult("https://checkout/new", "ext-new")));
        _resolver.Setup(x => x.Resolve(BillingProvider.Manual)).Returns(provider.Object);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        chargedMinor.Should().Be(27_000L, "30.000 kuruş yenileme fiyatına %10 kod indirimi");
        result.Value!.ProratedChargeMinor.Should().Be(27_000L);
        result.Value.DiscountAmountMinor.Should().Be(3_000L);
        created!.GrossAmountMinor.Should().Be(30_000L);
        created.DiscountAmountMinor.Should().Be(3_000L);
    }

    [Fact]
    public async Task Handle_Should_Record_Gross_Without_Discount_When_Tenant_Has_No_Code()
    {
        var tid = Guid.NewGuid();
        var tenant = CreateTenant(tid);
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, tenant, sub);
        SetupManualCheckoutProvider(30_000L);

        BillingCheckoutSession? created = null;
        _checkoutSessionsWrite.Setup(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, CancellationToken>((s, _) => created = s)
            .ReturnsAsync((BillingCheckoutSession s, CancellationToken _) => s);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Premium"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.DiscountAmountMinor.Should().BeNull();
        created!.GrossAmountMinor.Should().Be(30_000L);
        created.DiscountAmountMinor.Should().Be(0L);
    }

    [Fact]
    public async Task Handle_Should_Charge_Ten_Months_And_Mark_Session_Yearly_When_Expired_Renews_Yearly()
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();
        BillingCheckoutSession? created = null;
        _checkoutSessionsWrite.Setup(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, CancellationToken>((s, _) => created = s)
            .ReturnsAsync((BillingCheckoutSession s, CancellationToken _) => s);

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Premium", "Yearly"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(300_000L, "yıllık fiyat 10 aylık tutardır (2 ay hediye)");
        created!.BillingPeriod.Should().Be(BillingPeriodKind.Yearly);
        result.Value!.BillingPeriod.Should().Be("Yearly");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("Weekly")]
    public async Task Handle_Should_Reject_Unrecognized_Billing_Period_Before_Any_Write(string billingPeriod)
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Premium", billingPeriod), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.Checkout.Validation.BillingPeriodInvalid");
        _checkoutSessionsWrite.Verify(
            x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_Accept_Billing_Period_Case_Insensitively()
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Premium);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Premium", " yearly "), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.BillingPeriod.Should().Be("Yearly");
    }

    [Fact]
    public async Task Handle_Should_Renew_In_Current_Yearly_Period_When_Period_Not_Given()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-400), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Yearly, DateTime.UtcNow.AddDays(-380));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(100_000L);
        result.Value!.BillingPeriod.Should().Be("Yearly");
    }

    [Fact]
    public async Task Handle_Should_Charge_Yearly_Price_Minus_Unused_Month_When_ActiveMonthly_Switches_To_Yearly()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Premium, DateTime.UtcNow.AddDays(-16));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Premium", "Yearly"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().BeInRange(300_000L - 30_000L, 300_000L - 1, "kalan aylık günler yıllık fiyattan düşülür");
        result.Value!.BillingPeriod.Should().Be("Yearly");
    }

    [Fact]
    public async Task Handle_Should_Prorate_Upgrade_With_Yearly_Prices_When_ActiveYearly()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Yearly, DateTime.UtcNow.AddDays(-16));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().BeInRange(90_000L, 100_000L, "yıllık fark (200.000 - 100.000) kalan oranla çarpılır");
        result.Value!.BillingPeriod.Should().Be("Yearly");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ActiveYearly_Requests_Monthly()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-30), 14);
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Yearly, DateTime.UtcNow.AddDays(-16));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Pro", "Monthly"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Subscriptions.PeriodChangeAtPeriodEnd");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_Yearly_Requested_With_Stripe()
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Basic);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        var billing = new BillingOptions
        {
            DefaultCheckoutProvider = "Stripe",
            PlanPricesMinor = CreateBillingOptions().PlanPricesMinor,
            Stripe = new StripeBillingOptions
            {
                SecretKey = "sk_test_x",
                SuccessUrl = "https://x/ok",
                CancelUrl = "https://x/cancel",
                SubscriptionPriceIds = new Dictionary<string, string> { ["Basic"] = "p1", ["Pro"] = "p2", ["Premium"] = "p3" },
            },
        };

        var result = await CreateHandler(billing)
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Basic", "Yearly"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Billing.YearlyNotSupportedByProvider");
    }

    [Fact]
    public async Task Handle_Should_Not_Reuse_Open_Checkout_When_Period_Differs()
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Basic);
        var monthlyOpen = BillingCheckoutSession.CreatePending(
            tid, SubscriptionPlanCode.Basic, SubscriptionPlanCode.Basic, BillingProvider.Manual, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(30));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub, monthlyOpen);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions())
            .Handle(new StartSubscriptionCheckoutCommand(tid, "Basic", "Yearly"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        monthlyOpen.Status.Should().Be(BillingCheckoutSessionStatus.Cancelled);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Trial_PlanChange_Should_Be_Rejected_When_Trial_Clinics_And_Users_Do_Not_Fit_Target()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        _clinics.Setup(x => x.CountAsync(It.IsAny<ISpecification<Clinic>>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);
        _userTenants.Setup(x => x.CountAsync(It.IsAny<ISpecification<UserTenant>>(), It.IsAny<CancellationToken>())).ReturnsAsync(5);
        _invites.Setup(x => x.CountAsync(It.IsAny<ISpecification<TenantInvite>>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(TenantPlanFeatureEvaluator.PlanLimitsExceededCode);
        result.Error.Extensions!["maxActiveClinics"].Should().Be(1);
        result.Error.Extensions!["maxUsers"].Should().Be(5);
        result.Error.Extensions!["activeClinicCount"].Should().Be(2);
        result.Error.Extensions!["memberCount"].Should().Be(5);
        result.Error.Extensions!["pendingInviteCount"].Should().Be(1);
        result.Error.Extensions!["excessClinicCount"].Should().Be(1);
        result.Error.Extensions!["excessUserCount"].Should().Be(1);
        sub.PlanCode.Should().Be(SubscriptionPlanCode.Basic);
        _subscriptionsWrite.Verify(x => x.UpdateAsync(It.IsAny<TenantSubscription>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Trial_PlanChange_Should_Apply_When_Usage_Fits_Target()
    {
        var tid = Guid.NewGuid();
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        _clinics.Setup(x => x.CountAsync(It.IsAny<ISpecification<Clinic>>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _userTenants.Setup(x => x.CountAsync(It.IsAny<ISpecification<UserTenant>>(), It.IsAny<CancellationToken>())).ReturnsAsync(3);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeTrue();
        sub.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
    }

    [Fact]
    public async Task Renewal_Of_Expired_Subscription_Should_Apply_Same_Fit_Rule()
    {
        var tid = Guid.NewGuid();
        var sub = CreateExpiredReadOnlyPaidSubscription(tid, SubscriptionPlanCode.Basic);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        _clinics.Setup(x => x.CountAsync(It.IsAny<ISpecification<Clinic>>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);

        var result = await CreatePricedManualHandler().Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(TenantPlanFeatureEvaluator.PlanLimitsExceededCode);
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Kurucu klinik: kayıtta ücretsiz dönem (14 gün + 3 ay) ve o günkü fiyatlarla 24 ay kilit.</summary>
    private static TenantSubscription FounderSubscription(Guid tid, DateTime signupAt, SubscriptionPlanCode plan = SubscriptionPlanCode.Basic)
    {
        var sub = TenantSubscription.StartTrial(tid, plan, signupAt, 14);
        sub.GrantComplimentaryMonths(3, signupAt);
        sub.LockPrices(new Dictionary<SubscriptionPlanCode, long>
        {
            [SubscriptionPlanCode.Basic] = 10_000L,
            [SubscriptionPlanCode.Pro] = 20_000L,
            [SubscriptionPlanCode.Premium] = 30_000L,
        }, 24, signupAt);
        return sub;
    }

    private static BillingOptions RaisedPrices()
        => new()
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                ["Basic"] = 15_000L,
                ["Pro"] = 25_000L,
                ["Premium"] = 40_000L,
            },
        };

    [Fact]
    public async Task Founder_Upgrade_During_Complimentary_Period_Should_Be_Free()
    {
        var tid = Guid.NewGuid();
        var sub = FounderSubscription(tid, DateTime.UtcNow.AddDays(-30));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeTrue();
        result.Value.ProratedChargeMinor.Should().Be(0);
        sub.PlanCode.Should().Be(SubscriptionPlanCode.Pro);
        _chargedMinor.Should().BeNull("ücretsiz dönemde ödeme başlatılmaz");
        _checkoutSessionsWrite.Verify(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, 10_000L, BillingPeriodKind.Monthly)]
    [InlineData("Monthly", 10_000L, BillingPeriodKind.Monthly)]
    [InlineData("Yearly", 100_000L, BillingPeriodKind.Yearly)]
    public async Task Founder_May_Pay_During_Complimentary_Period_At_Full_Locked_Price(string? period, long expectedCharge, BillingPeriodKind expectedPeriod)
    {
        // "Ücretsiz dönemde isterse ödeme yapsın insanlar" (2026-11-29): aylık ya da yıllık; dönem ücretsiz dönemin sonunda başlar.
        var tid = Guid.NewGuid();
        var sub = FounderSubscription(tid, DateTime.UtcNow.AddDays(-30));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();
        BillingCheckoutSession? created = null;
        _checkoutSessionsWrite.Setup(x => x.AddAsync(It.IsAny<BillingCheckoutSession>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCheckoutSession, CancellationToken>((s, _) => created = s)
            .ReturnsAsync((BillingCheckoutSession s, CancellationToken _) => s);

        var result = await CreateHandler(RaisedPrices()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic", period), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeFalse();
        _chargedMinor.Should().Be(expectedCharge, "tam dönem fiyatı, kilitli aylık 10.000 üzerinden");
        created!.BillingPeriod.Should().Be(expectedPeriod);
    }

    [Fact]
    public async Task Founder_Upgrade_After_Paying_During_Free_Period_Should_Charge_Full_Difference()
    {
        var tid = Guid.NewGuid();
        var sub = FounderSubscription(tid, DateTime.UtcNow.AddDays(-30));
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, DateTime.UtcNow.AddDays(-1));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Pro"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TrialPlanChangeApplied.Should().BeFalse("ödenmiş dönemde yükseltme ödemesiz değil");
        _chargedMinor.Should().Be(10_000L, "ödenen dönem henüz başlamadı: farkın tamamı (20.000 - 10.000)");
    }

    [Fact]
    public async Task Founder_Same_Plan_After_Paying_During_Free_Period_Should_Be_Already_Active()
    {
        var tid = Guid.NewGuid();
        var sub = FounderSubscription(tid, DateTime.UtcNow.AddDays(-30));
        sub.ActivatePaidPlan(SubscriptionPlanCode.Basic, BillingPeriodKind.Monthly, DateTime.UtcNow.AddDays(-1));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.Error.Code.Should().Be("Subscriptions.SamePlanAlreadyActive");
    }

    [Fact]
    public async Task Founder_Renewal_After_Complimentary_Period_Should_Charge_Locked_Price_When_Catalog_Rises()
    {
        var tid = Guid.NewGuid();
        var signupAt = DateTime.UtcNow.AddMonths(-3).AddDays(-16);
        var sub = FounderSubscription(tid, signupAt);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(RaisedPrices()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(10_000L, "kayıttaki fiyat 2 yıl sabit; katalog 15.000'e çıktı");
    }

    [Fact]
    public async Task Founder_Renewal_After_Lapse_Should_Charge_Catalog_Price()
    {
        var tid = Guid.NewGuid();
        var signupAt = DateTime.UtcNow.AddMonths(-4).AddDays(-14);
        var sub = FounderSubscription(tid, signupAt);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();

        var result = await CreateHandler(RaisedPrices()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(15_000L, "ücretsiz dönemden sonra pay süresi içinde ödenmedi; kilit düştü");
    }

    [Fact]
    public async Task Locked_Price_Should_Not_Exceed_Lower_Catalog_Price()
    {
        var tid = Guid.NewGuid();
        var signupAt = DateTime.UtcNow.AddMonths(-3).AddDays(-16);
        var sub = FounderSubscription(tid, signupAt);
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();
        var lower = new BillingOptions
        {
            DefaultCheckoutProvider = "Manual",
            PlanPricesMinor = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Basic"] = 8_000L, ["Pro"] = 20_000L, ["Premium"] = 30_000L },
        };

        var result = await CreateHandler(lower).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(8_000L, "katalog düşerse düşük fiyat");
    }

    /// <summary>Kurucu klinik (2026-12-01): fiyat kilidi yok, 24 ay %20 indirim; kurucu kodunun kullanımı.</summary>
    private void SetupFounderDiscount(Guid tid)
    {
        var partner = SalesPartner.Create("Vetinity", "kurucu@example.com", null, null, DateTime.UtcNow.AddMonths(-2));
        var code = DiscountCode.Create(partner.Id, "ONCU10", 20m, new PlanCommissionRates(0m, 0m, 0m), null, null, 10, DateTime.UtcNow.AddMonths(-2), freeMonths: 3, priceLockMonths: 0,
            discountMonths: 24).Value!;
        var redemption = DiscountRedemption.Redeem(tid, "klinik@example.com", code, partner, 0, DateTime.UtcNow.AddMonths(-1)).Value!;
        _redemptions.Setup(x => x.FirstOrDefaultAsync(It.IsAny<DiscountRedemptionByTenantSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(redemption);
    }

    private static TenantSubscription FounderWithoutLock(Guid tid, DateTime signupAt)
    {
        var sub = TenantSubscription.StartTrial(tid, SubscriptionPlanCode.Basic, signupAt, 14);
        sub.GrantComplimentaryMonths(3, signupAt);
        return sub;
    }

    [Theory]
    [InlineData("Monthly", 8_000L)]
    [InlineData("Yearly", 80_000L)]
    public async Task Founder_Discount_Should_Apply_20_Percent_To_Payment_During_Free_Period(string period, long expectedCharge)
    {
        var tid = Guid.NewGuid();
        var sub = FounderWithoutLock(tid, DateTime.UtcNow.AddDays(-30));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();
        SetupFounderDiscount(tid);

        var result = await CreateHandler(CreateBillingOptions()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic", period), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(expectedCharge, "liste fiyatından %20 indirim (aylık 10.000, yıllık 100.000)");
        result.Value!.DiscountAmountMinor.Should().Be(expectedCharge / 4);
    }

    [Fact]
    public async Task Founder_Discount_Should_Follow_Raised_List_Price()
    {
        // Zam yapılırsa kurucu kliniğin fiyatı da artar; hep %20 altında öder (kilit yok).
        var tid = Guid.NewGuid();
        var sub = FounderWithoutLock(tid, DateTime.UtcNow.AddDays(-30));
        SetupCheckoutInfrastructure(tid, CreateTenant(tid), sub);
        SetupManualCheckoutProvider();
        SetupFounderDiscount(tid);

        var result = await CreateHandler(RaisedPrices()).Handle(new StartSubscriptionCheckoutCommand(tid, "Basic"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _chargedMinor.Should().Be(12_000L, "15.000 liste fiyatının %80'i");
    }
}
