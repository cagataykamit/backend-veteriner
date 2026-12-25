using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Billing;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.SalesPartners;
using Backend.Veteriner.Application.Tenants.Contracts.Dtos;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.Tenants.Commands.Checkout;

public sealed class StartSubscriptionCheckoutCommandHandler
    : IRequestHandler<StartSubscriptionCheckoutCommand, Result<SubscriptionCheckoutSessionDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<TenantSubscription> _subscriptionsRead;
    private readonly IRepository<TenantSubscription> _subscriptionsWrite;
    private readonly IRepository<ScheduledSubscriptionPlanChange> _planChangesWrite;
    private readonly IReadRepository<ScheduledSubscriptionPlanChange> _planChangesRead;
    private readonly IRepository<BillingCheckoutSession> _checkoutSessionsWrite;
    private readonly IReadRepository<BillingCheckoutSession> _checkoutSessionsRead;
    private readonly IOptions<BillingOptions> _billingOptions;
    private readonly IBillingCheckoutProviderResolver _checkoutProviderResolver;
    private readonly ICheckoutPaymentReconciler _paymentReconciler;
    private readonly ISalesPartnerDiscountBilling _partnerDiscounts;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly ILogger<StartSubscriptionCheckoutCommandHandler> _logger;
    private readonly TimeProvider _timeProvider;

    public StartSubscriptionCheckoutCommandHandler(
        ITenantContext tenantContext,
        IReadRepository<Tenant> tenants,
        IReadRepository<TenantSubscription> subscriptionsRead,
        IRepository<TenantSubscription> subscriptionsWrite,
        IRepository<ScheduledSubscriptionPlanChange> planChangesWrite,
        IReadRepository<ScheduledSubscriptionPlanChange> planChangesRead,
        IRepository<BillingCheckoutSession> checkoutSessionsWrite,
        IReadRepository<BillingCheckoutSession> checkoutSessionsRead,
        IOptions<BillingOptions> billingOptions,
        IBillingCheckoutProviderResolver checkoutProviderResolver,
        ICheckoutPaymentReconciler paymentReconciler,
        ISalesPartnerDiscountBilling partnerDiscounts,
        TenantPlanFeatureEvaluator planFeatures,
        ILogger<StartSubscriptionCheckoutCommandHandler> logger,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _tenants = tenants;
        _subscriptionsRead = subscriptionsRead;
        _subscriptionsWrite = subscriptionsWrite;
        _planChangesWrite = planChangesWrite;
        _planChangesRead = planChangesRead;
        _checkoutSessionsWrite = checkoutSessionsWrite;
        _checkoutSessionsRead = checkoutSessionsRead;
        _billingOptions = billingOptions;
        _checkoutProviderResolver = checkoutProviderResolver;
        _paymentReconciler = paymentReconciler;
        _partnerDiscounts = partnerDiscounts;
        _planFeatures = planFeatures;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<SubscriptionCheckoutSessionDto>> Handle(StartSubscriptionCheckoutCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } resolvedTenantId || resolvedTenantId != request.TenantId)
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Tenants.AccessDenied",
                "Bu kiracı için checkout başlatma yetkisi yok.");
        }

        if (!SubscriptionPlanCatalog.TryParseApiCode(request.TargetPlanCode, out var targetPlanCode))
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Subscriptions.PlanCodeInvalid",
                "Hedef plan kodu geçersiz.");
        }

        if (!TryParseBillingPeriod(request.BillingPeriod, out var billingPeriod))
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Subscriptions.Checkout.Validation.BillingPeriodInvalid",
                "billingPeriod Monthly ya da Yearly olmalı.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(request.TenantId), ct);
        if (tenant is null)
            return Result<SubscriptionCheckoutSessionDto>.Failure("Tenants.NotFound", "Tenant bulunamadı.");
        if (!tenant.IsActive)
            return Result<SubscriptionCheckoutSessionDto>.Failure("Tenants.TenantInactive", "Pasif kiracı için checkout başlatılamaz.");

        var sub = await _subscriptionsRead.FirstOrDefaultAsync(new TenantSubscriptionByTenantIdSpec(request.TenantId), ct);
        if (sub is null)
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Subscriptions.NotFound",
                "Bu kiracı için abonelik kaydı bulunamadı.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Açık oturum her şeyden önce sağlayıcıyla uzlaştırılır: ödemesi alınmış ama webhook'u gelmemişse burada etkinleşir ve
        // istek başka bir şeye dokunmadan döner. Böylece ödenmiş oturum yeni başlatmada iptal edilmez (para alınıp paket açılmazdı).
        var openSession = await _checkoutSessionsRead.FirstOrDefaultAsync(new OpenBillingCheckoutSessionByTenantSpec(request.TenantId, now), ct);
        CheckoutPageState? openPageState = null;
        if (openSession is not null && openSession.IsOpen(now))
        {
            openPageState = await _paymentReconciler.ReconcileAsync(openSession, request.TenantId, ct);
            if (openPageState == CheckoutPageState.Paid)
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Subscriptions.CheckoutAlreadyPaid",
                    "Önceki ödemeniz alınmış ve aboneliğinize işlendi. Sayfayı yenileyin.");
            }
        }

        var effective = TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus(sub, now);
        if (effective == TenantSubscriptionStatus.Cancelled)
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Subscriptions.TenantCancelled",
                "İptal edilmiş abonelik için checkout başlatılamaz.");
        }

        var isExpiredReadOnly = effective == TenantSubscriptionStatus.ReadOnly;
        var decision = SubscriptionPlanChangeDecider.Decide(sub.PlanCode, targetPlanCode);

        // Dönem (BILL-001): verilmezse ücretli abonelikte mevcut dönem, hiç ödeme yoksa aylık. Etkin ücretli dönemde
        // aylıktan yıllığa hemen geçilir (kalan günler düşülür); yıllıktan aylığa yalnız dönem bitince (yenilemede).
        var requestedPeriod = billingPeriod ?? (sub.ActivatedAtUtc is null ? BillingPeriodKind.Monthly : sub.BillingPeriod);
        var inPaidPeriod = !isExpiredReadOnly && sub.Status == TenantSubscriptionStatus.Active;
        var switchesToYearly = inPaidPeriod && sub.BillingPeriod == BillingPeriodKind.Monthly && requestedPeriod == BillingPeriodKind.Yearly;
        if (inPaidPeriod && sub.BillingPeriod == BillingPeriodKind.Yearly && requestedPeriod == BillingPeriodKind.Monthly)
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Subscriptions.PeriodChangeAtPeriodEnd",
                "Yıllık dönemden aylığa dönem bitince geçilir.");
        }

        // Kurucu klinik ücretsiz dönemi: ödeme alınmamışsa yükseltme ödemesizdir; aynı paket için isterse ödeme (aylık ya da
        // yıllık) yapılır ve ödenen dönem ücretsiz dönemin bittiği gün başlar (kural TenantSubscription.ActivatePaidPlan'da).
        var freePlanChange = sub.IsInComplimentaryPeriod(now) && !sub.HasPaidAfterComplimentary;
        var prepaysAfterFreePeriod = freePlanChange && decision == SubscriptionPlanChangeDecision.Same;

        if (!isExpiredReadOnly)
        {
            if (decision == SubscriptionPlanChangeDecision.Same && !switchesToYearly && !prepaysAfterFreePeriod)
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Subscriptions.SamePlanAlreadyActive",
                    "Kiracı zaten seçilen planda.");
            }

            if (decision == SubscriptionPlanChangeDecision.Downgrade)
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Subscriptions.DowngradeMustBeScheduled",
                    "Downgrade için checkout açılmaz; plan değişikliği schedule edilmelidir.");
            }
        }

        // Seçenek A (ADR-035 2026-11-08): hedef paket aktif klinik ve kullanıcı sayısına sığmalı. Denemede paket değişimi ve
        // ücretliye geçiş (yenileme dahil) aynı kuraldan geçer; denemede açılmış fazla klinik silinmez, ödeme öncesi azaltılır.
        var fits = await _planFeatures.EnsureFitsPlanAsync(request.TenantId, targetPlanCode, ct);
        if (!fits.IsSuccess)
            return Result<SubscriptionCheckoutSessionDto>.Failure(fits.Error);

        var appliesWithoutPayment = (sub.Status == TenantSubscriptionStatus.Trialing && !isExpiredReadOnly)
            || (freePlanChange && !prepaysAfterFreePeriod);

        // Ücretli abonelik henüz açılmadıysa (BillingOptions.PaymentsEnabled) ödeme gerektiren her yol burada durur; zamanlanmış
        // plan değişikliği iptal edilmeden önce, böylece reddedilen istek hiçbir şeyi değiştirmez.
        if (!appliesWithoutPayment && !_billingOptions.Value.PaymentsEnabled)
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Billing.PaymentsDisabled",
                "Ücretli abonelik yakında açılacak. Şimdilik ödeme alınmıyor.");
        }

        var openPlanChange = await _planChangesRead.FirstOrDefaultAsync(new OpenScheduledPlanChangeByTenantSpec(request.TenantId), ct);
        if (openPlanChange is not null)
        {
            openPlanChange.Cancel(now);
            await _planChangesWrite.UpdateAsync(openPlanChange, ct);
            await _planChangesWrite.SaveChangesAsync(ct);
        }

        // Trial vaadi (14 gün ücretsiz): deneme dönemindeki kiracı için plan yükseltmesi asla ödeme
        // farkı hesaplamaz ve checkout başlatmaz (Model A / Seçenek A). Seçilen plan doğrudan
        // subscription üzerine yazılır; trial status/tarihleri değişmez. Bkz. StartSubscriptionCheckoutCommandHandlerTests
        // (Trial_*) ve TenantSubscription.ChangePlanDuringTrial.
        // Süresi dolmuş trial (effective ReadOnly) bu yola girmez; yenileme checkout'u ödeme ile devam eder.
        // Kurucu klinik ücretsiz döneminde (ödeme alınmamışsa) yükseltme de ödemesizdir (aynı yol).
        if (appliesWithoutPayment)
        {
            return await ApplyTrialPlanChangeAsync(request.TenantId, sub, targetPlanCode, now, ct);
        }

        if (requestedPeriod == BillingPeriodKind.Yearly
            && BillingCheckoutProviderResolution.Resolve(_billingOptions.Value) is { IsSuccess: true, Value: BillingProvider.Stripe })
        {
            return Result<SubscriptionCheckoutSessionDto>.Failure(
                "Billing.YearlyNotSupportedByProvider",
                "Yıllık ödeme bu ödeme sağlayıcısında desteklenmiyor.");
        }

        string? chargeCurrency = null;
        long? proratedChargeMinor = null;
        // Tutarın karşılık geldiği süre: kod indiriminin pencere payı buradan (ADR-037 2026-12-01 eki).
        ChargeSpan? chargeSpan = null;
        decimal? prorationRatio = null;
        var prices = _billingOptions.Value;
        // Süresi dolmuş deneme/ücretli dönemde (effective ReadOnly) açık bir dönem kalmadığı için plan yönü ne olursa olsun
        // hedef planın seçilen dönem fiyatı tam çekilir (BILL-003, BILL-001); oranlama yalnız etkin ücretli dönem içinde.
        // Ücretsiz dönemde yapılan ödeme de tam dönem fiyatıdır (dönem ücretsiz dönemin sonunda başlar).
        if (isExpiredReadOnly || prepaysAfterFreePeriod)
        {
            if (!SubscriptionPlanPrices.TryGetMonthlyPriceMinor(prices, sub, targetPlanCode, now, out var targetPriceMinor))
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Billing.PlanPriceNotConfigured",
                    "Yenileme için hedef plan fiyatı (minor unit) yapılandırılmalı.");
            }

            chargeCurrency = SubscriptionPlanPrices.Currency(prices);
            proratedChargeMinor = Math.Max(1, SubscriptionPricing.PeriodPriceMinor(targetPriceMinor, requestedPeriod));
            // Ücretsiz dönemde ödenen dönem ücretsiz dönem bitince başlar (TenantSubscription.ActivatePaidPlan).
            chargeSpan = ChargeSpan.For(prepaysAfterFreePeriod ? sub.ComplimentaryUntilUtc!.Value : now, requestedPeriod);
            prorationRatio = 1.0m;
        }
        else if (switchesToYearly)
        {
            if (!SubscriptionPlanPrices.TryGetMonthlyPriceMinor(prices, sub, sub.PlanCode, now, out var currentPriceMinor)
                || !SubscriptionPlanPrices.TryGetMonthlyPriceMinor(prices, sub, targetPlanCode, now, out var targetPriceMinor))
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Billing.PlanPriceNotConfigured",
                    "Dönem değişimi için plan fiyatları (minor unit) yapılandırılmalı.");
            }

            var window = TenantSubscriptionPeriodCalculator.ResolveCurrentWindow(sub, now);
            var periodSwitch = SubscriptionProrationCalculator.CalculatePeriodSwitch(
                now,
                window.PeriodStartUtc,
                window.PeriodEndUtc,
                SubscriptionPricing.PeriodPriceMinor(currentPriceMinor, sub.BillingPeriod),
                SubscriptionPricing.PeriodPriceMinor(targetPriceMinor, requestedPeriod));

            chargeCurrency = SubscriptionPlanPrices.Currency(prices);
            proratedChargeMinor = Math.Max(1, periodSwitch.ProratedChargeMinor);
            chargeSpan = ChargeSpan.For(sub.IsInComplimentaryPeriod(now) ? sub.ComplimentaryUntilUtc!.Value : now, requestedPeriod);
            prorationRatio = periodSwitch.ProrationRatio;
        }
        else if (decision == SubscriptionPlanChangeDecision.Upgrade)
        {
            if (!SubscriptionPlanPrices.TryGetMonthlyPriceMinor(prices, sub, sub.PlanCode, now, out var currentPriceMinor)
                || !SubscriptionPlanPrices.TryGetMonthlyPriceMinor(prices, sub, targetPlanCode, now, out var targetPriceMinor))
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Billing.PlanPriceNotConfigured",
                    "Proration için plan fiyatları (minor unit) yapılandırılmalı.");
            }

            // Yükseltme mevcut dönem içinde, dönem türünün fiyatıyla oranlanır (yıllıkta yıllık fark × kalan oran).
            var period = TenantSubscriptionPeriodCalculator.ResolveCurrentWindow(sub, now);
            var proration = SubscriptionProrationCalculator.Calculate(
                now,
                period.PeriodStartUtc,
                period.PeriodEndUtc,
                SubscriptionPricing.PeriodPriceMinor(currentPriceMinor, sub.BillingPeriod),
                SubscriptionPricing.PeriodPriceMinor(targetPriceMinor, sub.BillingPeriod));

            if (proration.PriceDiffMinor <= 0)
            {
                return Result<SubscriptionCheckoutSessionDto>.Failure(
                    "Subscriptions.UpgradePriceDiffInvalid",
                    "Upgrade fiyat farkı hesaplanamadı.");
            }

            chargeCurrency = SubscriptionPlanPrices.Currency(prices);
            proratedChargeMinor = Math.Max(1, proration.ProratedChargeMinor);
            // Yükseltme farkı dönemin kalanına karşılık gelir (dönem henüz başlamadıysa tamamına).
            chargeSpan = new ChargeSpan(period.PeriodStartUtc > now ? period.PeriodStartUtc : now, period.PeriodEndUtc, sub.BillingPeriod);
            prorationRatio = proration.ProrationRatio;
        }

        // Satış ortağı kodu indirimi (ADR-037): sağlayıcıya indirimli (net) tutar gider; brüt ve indirim oturuma yazılır,
        // tahsilat olayında komisyon bu kayıttan hesaplanır.
        long? grossChargeMinor = proratedChargeMinor;
        long? discountMinor = null;
        if (proratedChargeMinor is > 0)
        {
            var price = await _partnerDiscounts.PriceAsync(request.TenantId, proratedChargeMinor.Value, chargeSpan ?? ChargeSpan.For(now, requestedPeriod), ct);
            proratedChargeMinor = price.NetAmountMinor;
            discountMinor = price.CodeDiscountMinor > 0 ? price.CodeDiscountMinor : null;
        }

        var existingOpen = openSession;

        // Süresi dolmuş oturumlar DB'de Pending/RedirectReady kalabilir veya spec dışı yarış durumunda
        // gelirse Iyzico'da "geçersiz token" ile reuse edilmesin: Expired yap, yeni session aç.
        if (existingOpen is not null
            && !existingOpen.IsOpen(now)
            && (existingOpen.Status == BillingCheckoutSessionStatus.Pending
                || existingOpen.Status == BillingCheckoutSessionStatus.RedirectReady))
        {
            existingOpen.MarkExpired(now);
            await _checkoutSessionsWrite.UpdateAsync(existingOpen, ct);
            await _checkoutSessionsWrite.SaveChangesAsync(ct);
            existingOpen = null;
        }

        // Aynı hedef için açık oturum, sağlayıcı sayfası hâlâ ödenebiliyorsa (başta sorulan durum) yeniden kullanılır; iyzico
        // ödemesi tamamlanan sayfayı "geçersiz token" ile kapatır, ödenemeyen sayfa yenilenir.
        if (existingOpen is not null
            && existingOpen.TargetPlanCode == targetPlanCode
            && existingOpen.BillingPeriod == requestedPeriod
            && existingOpen.IsOpen(now)
            && openPageState == CheckoutPageState.Payable
            && !SubscriptionUpgradeRemainder.CoversOnlyEndedPeriod(sub, existingOpen, now))
        {
            return Result<SubscriptionCheckoutSessionDto>.Success(
                Map(existingOpen, now, chargeCurrency, proratedChargeMinor, prorationRatio, discountMinor));
        }

        if (existingOpen is not null)
        {
            existingOpen.MarkCancelled(now);
            await _checkoutSessionsWrite.UpdateAsync(existingOpen, ct);
            await _checkoutSessionsWrite.SaveChangesAsync(ct);
        }

        var billingOpts = _billingOptions.Value;
        var resolved = BillingCheckoutProviderResolution.Resolve(billingOpts);
        if (!resolved.IsSuccess)
        {
            _logger.LogWarning(
                "Subscription checkout başlatılamadı: {Code} — {Message}",
                resolved.Error.Code,
                resolved.Error.Message);
            return Result<SubscriptionCheckoutSessionDto>.Failure(resolved.Error.Code, resolved.Error.Message);
        }

        var providerKind = resolved.Value!;
        _logger.LogInformation(
            "Subscription checkout başlatılıyor: Tenant {TenantId}, hedef plan {TargetPlan}, billing provider {Provider}.",
            request.TenantId,
            request.TargetPlanCode,
            providerKind);

        var expiresAt = now.AddMinutes(SubscriptionCheckoutDefaults.SessionTtlMinutes);
        var session = BillingCheckoutSession.CreatePending(
            request.TenantId,
            sub.PlanCode,
            targetPlanCode,
            providerKind,
            now,
            expiresAt,
            requestedPeriod);
        if (grossChargeMinor is > 0)
            session.RecordPricing(grossChargeMinor.Value, discountMinor ?? 0);

        await _checkoutSessionsWrite.AddAsync(session, ct);
        await _checkoutSessionsWrite.SaveChangesAsync(ct);

        var billingProvider = _checkoutProviderResolver.Resolve(providerKind);
        var prepare = await billingProvider.PrepareCheckoutAsync(session, chargeCurrency, proratedChargeMinor, prorationRatio, ct);
        if (!prepare.IsSuccess)
        {
            await _checkoutSessionsWrite.DeleteAsync(session, ct);
            await _checkoutSessionsWrite.SaveChangesAsync(ct);
            return Result<SubscriptionCheckoutSessionDto>.Failure(prepare.Error.Code, prepare.Error.Message);
        }

        var prepared = prepare.Value!;
        chargeCurrency = prepared.ChargeCurrencyCode ?? chargeCurrency;
        proratedChargeMinor = prepared.ChargeAmountMinor ?? proratedChargeMinor;
        prorationRatio = prepared.ProrationRatio ?? prorationRatio;
        var afterPrepare = _timeProvider.GetUtcNow().UtcDateTime;
        if (!string.IsNullOrWhiteSpace(prepared.CheckoutUrl))
        {
            session.SetRedirectReady(prepared.CheckoutUrl, prepared.ExternalReference, afterPrepare);
            await _checkoutSessionsWrite.UpdateAsync(session, ct);
            await _checkoutSessionsWrite.SaveChangesAsync(ct);
        }

        return Result<SubscriptionCheckoutSessionDto>.Success(
            Map(session, afterPrepare, chargeCurrency, proratedChargeMinor, prorationRatio, discountMinor));
    }

    /// <summary>
    /// Trial dönemindeki plan yükseltmesini ücretsiz uygular (Model A / Seçenek A): checkout session
    /// oluşturulmaz, ödeme farkı hesaplanmaz. Trial status ve tarihleri değişmez.
    /// </summary>
    private async Task<Result<SubscriptionCheckoutSessionDto>> ApplyTrialPlanChangeAsync(
        Guid tenantId,
        TenantSubscription sub,
        SubscriptionPlanCode targetPlanCode,
        DateTime now,
        CancellationToken ct)
    {
        var previousPlanCode = sub.PlanCode;

        // Trial'da önceden (hatalı akışla) açılmış bir checkout session kalmışsa iptal edilir;
        // trial döneminde açık/ödeme bekleyen bir session bulunmamalıdır.
        var openCheckout = await _checkoutSessionsRead.FirstOrDefaultAsync(
            new OpenBillingCheckoutSessionByTenantSpec(tenantId, now), ct);
        if (openCheckout is not null && openCheckout.IsOpen(now))
        {
            openCheckout.MarkCancelled(now);
            await _checkoutSessionsWrite.UpdateAsync(openCheckout, ct);
            await _checkoutSessionsWrite.SaveChangesAsync(ct);
        }

        sub.ChangePlanDuringTrial(targetPlanCode, now);
        await _subscriptionsWrite.UpdateAsync(sub, ct);
        await _subscriptionsWrite.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Trial dönemindeki kiracı için plan değişikliği ücretsiz uygulandı: Tenant {TenantId}, {CurrentPlan} -> {TargetPlan}. Checkout session oluşturulmadı.",
            tenantId,
            SubscriptionPlanCatalog.ToApiCode(previousPlanCode),
            SubscriptionPlanCatalog.ToApiCode(targetPlanCode));

        var dto = new SubscriptionCheckoutSessionDto(
            CheckoutSessionId: null,
            TenantId: tenantId,
            CurrentPlanCode: SubscriptionPlanCatalog.ToApiCode(previousPlanCode),
            TargetPlanCode: SubscriptionPlanCatalog.ToApiCode(targetPlanCode),
            Status: null,
            Provider: null,
            CheckoutUrl: null,
            CanContinue: false,
            ExpiresAtUtc: null,
            ChargeCurrencyCode: null,
            ProratedChargeMinor: 0,
            ProrationRatio: null,
            TrialPlanChangeApplied: true);

        return Result<SubscriptionCheckoutSessionDto>.Success(dto);
    }

    private static SubscriptionCheckoutSessionDto Map(
        BillingCheckoutSession session,
        DateTime utcNow,
        string? chargeCurrency = null,
        long? proratedChargeMinor = null,
        decimal? prorationRatio = null,
        long? discountAmountMinor = null)
    {
        return new SubscriptionCheckoutSessionDto(
            session.Id,
            session.TenantId,
            SubscriptionPlanCatalog.ToApiCode(session.CurrentPlanCode),
            SubscriptionPlanCatalog.ToApiCode(session.TargetPlanCode),
            session.Status,
            session.Provider,
            session.CheckoutUrl,
            session.IsOpen(utcNow),
            session.ExpiresAtUtc,
            chargeCurrency,
            proratedChargeMinor,
            prorationRatio,
            TrialPlanChangeApplied: false,
            DiscountAmountMinor: discountAmountMinor,
            BillingPeriod: session.BillingPeriod.ToString());
    }

    /// <summary>Boş değer geçerlidir (<c>null</c>: varsayılan dönem). Ad büyük/küçük harf duyarsız; sayısal değer (<c>"1"</c>) geçersiz.</summary>
    private static bool TryParseBillingPeriod(string? value, out BillingPeriodKind? period)
    {
        period = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        if (int.TryParse(value, out _)
            || !Enum.TryParse<BillingPeriodKind>(value.Trim(), ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed))
            return false;

        period = parsed;
        return true;
    }
}

