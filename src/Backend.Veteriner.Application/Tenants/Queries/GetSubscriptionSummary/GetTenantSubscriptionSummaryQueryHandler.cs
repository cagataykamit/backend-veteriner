using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Billing;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.SalesPartners.Specs;
using Backend.Veteriner.Application.Tenants.Contracts.Dtos;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace Backend.Veteriner.Application.Tenants.Queries.GetSubscriptionSummary;

public sealed class GetTenantSubscriptionSummaryQueryHandler
    : IRequestHandler<GetTenantSubscriptionSummaryQuery, Result<TenantSubscriptionSummaryDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<TenantSubscription> _subscriptions;
    private readonly IReadRepository<ScheduledSubscriptionPlanChange> _planChanges;
    private readonly TenantSubscriptionEffectiveWriteEvaluator _effectiveWriteEvaluator;
    private readonly ILogger<GetTenantSubscriptionSummaryQueryHandler> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<BillingOptions> _billingOptions;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly IReadRepository<DiscountRedemption> _redemptions;

    public GetTenantSubscriptionSummaryQueryHandler(
        ITenantContext tenantContext,
        ICurrentUserPermissionChecker permissions,
        IReadRepository<Tenant> tenants,
        IReadRepository<TenantSubscription> subscriptions,
        IReadRepository<ScheduledSubscriptionPlanChange> planChanges,
        TenantSubscriptionEffectiveWriteEvaluator effectiveWriteEvaluator,
        TimeProvider timeProvider,
        IOptions<BillingOptions> billingOptions,
        TenantPlanFeatureEvaluator planFeatures,
        IReadRepository<DiscountRedemption> redemptions,
        ILogger<GetTenantSubscriptionSummaryQueryHandler>? logger = null)
    {
        _tenantContext = tenantContext;
        _permissions = permissions;
        _tenants = tenants;
        _subscriptions = subscriptions;
        _planChanges = planChanges;
        _effectiveWriteEvaluator = effectiveWriteEvaluator;
        _logger = logger ?? NullLogger<GetTenantSubscriptionSummaryQueryHandler>.Instance;
        _timeProvider = timeProvider;
        _billingOptions = billingOptions;
        _planFeatures = planFeatures;
        _redemptions = redemptions;
    }

    public async ValueTask<Result<TenantSubscriptionSummaryDto>> Handle(
        GetTenantSubscriptionSummaryQuery request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } jwtTenantId)
        {
            return Result<TenantSubscriptionSummaryDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var hasSubsRead = _permissions.HasPermission(PermissionCatalog.Subscriptions.Read);
        var hasTenantsRead = _permissions.HasPermission(PermissionCatalog.Tenants.Read);
        if (!hasSubsRead && !hasTenantsRead)
        {
            return Result<TenantSubscriptionSummaryDto>.Failure(
                "Auth.PermissionDenied",
                "Abonelik özeti için Subscriptions.Read veya Tenants.Read yetkisi gerekir.");
        }

        if (request.TenantId != jwtTenantId && !hasTenantsRead)
        {
            return Result<TenantSubscriptionSummaryDto>.Failure(
                "Tenants.AccessDenied",
                "Bu kiracının abonelik özetine erişim yok.");
        }

        var totalSw = Stopwatch.StartNew();
        var stepSw = Stopwatch.StartNew();
        var querySteps = 0;
        var slowestStep = string.Empty;
        long slowestMs = 0;

        void MarkStep(string name)
        {
            querySteps++;
            var elapsed = stepSw.ElapsedMilliseconds;
            if (elapsed > slowestMs)
            {
                slowestMs = elapsed;
                slowestStep = name;
            }

            stepSw.Restart();
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(request.TenantId), ct);
        MarkStep("tenantLookup");
        if (tenant is null)
            return Result<TenantSubscriptionSummaryDto>.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        var sub = await _subscriptions.FirstOrDefaultAsync(
            new TenantSubscriptionByTenantIdSpec(request.TenantId), ct);
        MarkStep("subscriptionLookup");
        if (sub is null)
        {
            return Result<TenantSubscriptionSummaryDto>.Failure(
                "Subscriptions.NotFound",
                "Bu kiracı için abonelik kaydı bulunamadı.");
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var effectiveStatus = TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus(sub, utcNow);
        int? daysRemaining = null;
        if (sub.Status == TenantSubscriptionStatus.Trialing && sub.TrialEndsAtUtc is { } trialEnd)
        {
            var span = trialEnd - utcNow;
            daysRemaining = span.TotalDays <= 0 ? 0 : (int)Math.Ceiling(span.TotalDays);
        }

        var isReadOnly = !TenantSubscriptionEffectiveWriteEvaluator.WriteAllowed(effectiveStatus);
        var canManage = _permissions.HasPermission(PermissionCatalog.Subscriptions.Manage);
        var period = TenantSubscriptionPeriodCalculator.ResolveCurrentWindow(sub, utcNow);

        var planCodeStr = SubscriptionPlanCatalog.ToApiCode(sub.PlanCode);
        var planName = SubscriptionPlanCatalog.GetName(sub.PlanCode);
        // Kod indirimi (ADR-037; kurucu klinik 24 ay %20): bir sonraki ödemenin dönemi için indirimli tutar; indirim yoksa null.
        var redemption = await _redemptions.FirstOrDefaultAsync(new DiscountRedemptionByTenantSpec(request.TenantId), ct);
        MarkStep("discountLookup");
        var nextPeriodStart = NextPaidPeriodStart(sub, effectiveStatus, utcNow);
        long? Discounted(long? price, BillingPeriodKind period)
        {
            if (price is not { } amount || redemption is null)
                return null;

            var breakdown = SubscriptionPricing.ForAmount(amount, redemption, ChargeSpan.For(nextPeriodStart, period));
            return breakdown.CodeDiscountMinor > 0 ? breakdown.NetAmountMinor : null;
        }

        var paymentsEnabled = _billingOptions.Value.PaymentsEnabled;
        var available = SubscriptionPlanCatalog.All
            .Select(p =>
            {
                // Ücretli abonelik açılmadıysa fiyat gösterilmez (BillingOptions.PaymentsEnabled); panel "yakında" kartını gösterir.
                var monthly = paymentsEnabled ? SubscriptionPlanPrices.PeriodPriceMinorOrNull(_billingOptions.Value, sub, p.Code, BillingPeriodKind.Monthly, utcNow) : null;
                var yearly = paymentsEnabled ? SubscriptionPlanPrices.PeriodPriceMinorOrNull(_billingOptions.Value, sub, p.Code, BillingPeriodKind.Yearly, utcNow) : null;
                return new SubscriptionPlanOptionDto(
                    SubscriptionPlanCatalog.ToApiCode(p.Code),
                    p.Name,
                    p.Description,
                    p.MaxUsers,
                    monthly,
                    yearly,
                    Discounted(monthly, BillingPeriodKind.Monthly),
                    Discounted(yearly, BillingPeriodKind.Yearly));
            })
            .ToList();

        var pending = await _planChanges.FirstOrDefaultAsync(new OpenScheduledPlanChangeByTenantSpec(request.TenantId), ct);
        MarkStep("pendingPlanChangeLookup");
        PendingSubscriptionPlanChangeDto? pendingDto = null;
        if (pending is not null)
        {
            pendingDto = new PendingSubscriptionPlanChangeDto(
                pending.Id,
                SubscriptionPlanCatalog.ToApiCode(pending.CurrentPlanCode),
                SubscriptionPlanCatalog.ToApiCode(pending.TargetPlanCode),
                pending.ChangeType,
                pending.Status,
                pending.RequestedAtUtc,
                pending.EffectiveAtUtc,
                pending.Reason);
        }

        // Dönem sonunda sığmadığı için uygulanmayan düşürme (ADR-035 2026-11-08): en son kayıt ise nedeni bugünkü sayılarla döner.
        PendingSubscriptionPlanChangeDto? rejectedDto = null;
        if (pending is null
            && await _planChanges.FirstOrDefaultAsync(new LatestPlanChangeByTenantSpec(request.TenantId), ct) is { Status: SubscriptionPlanChangeStatus.Rejected } rejected)
        {
            var fit = await _planFeatures.GetPlanFitAsync(request.TenantId, rejected.TargetPlanCode, ct);
            rejectedDto = new PendingSubscriptionPlanChangeDto(
                rejected.Id,
                SubscriptionPlanCatalog.ToApiCode(rejected.CurrentPlanCode),
                SubscriptionPlanCatalog.ToApiCode(rejected.TargetPlanCode),
                rejected.ChangeType,
                rejected.Status,
                rejected.RequestedAtUtc,
                rejected.EffectiveAtUtc,
                rejected.Reason,
                SubscriptionPlanFitDto.From(fit));
        }
        MarkStep("rejectedPlanChangeLookup");

        var dto = new TenantSubscriptionSummaryDto(
            tenant.Id,
            tenant.Name,
            planCodeStr,
            planName,
            effectiveStatus,
            sub.TrialStartsAtUtc,
            sub.TrialEndsAtUtc,
            daysRemaining,
            isReadOnly,
            canManage,
            period.PeriodStartUtc,
            period.PeriodEndUtc,
            period.BillingCycleAnchorUtc,
            period.PeriodEndUtc,
            pendingDto,
            available,
            sub.BillingPeriod.ToString(),
            rejectedDto,
            sub.IsInComplimentaryPeriod(utcNow) ? sub.ComplimentaryUntilUtc : null,
            sub.HasActivePriceLock(utcNow) ? sub.PriceLockUntilUtc : null,
            sub.IsInComplimentaryPeriod(utcNow) && sub.HasPaidAfterComplimentary ? sub.ActivatedAtUtc : null,
            paymentsEnabled);

        _logger.LogInformation(
            "Tenant subscription summary generated. TenantId={TenantId} QuerySteps={QuerySteps} SlowestStep={SlowestStep} SlowestStepMs={SlowestStepMs} TotalElapsedMs={TotalElapsedMs}",
            request.TenantId,
            querySteps,
            slowestStep,
            slowestMs,
            totalSw.ElapsedMilliseconds);

        return Result<TenantSubscriptionSummaryDto>.Success(dto);
    }

    /// <summary>
    /// Bir sonraki ödemenin başlayacağı an: ücretsiz dönemde ödeme yoksa ücretsiz dönemin sonu; etkin ücretli dönemde dönem sonu
    /// (otomatik yenileme yok, yenileme dönem bitince); süresi dolmuşsa şimdi.
    /// </summary>
    private static DateTime NextPaidPeriodStart(TenantSubscription sub, TenantSubscriptionStatus effectiveStatus, DateTime utcNow)
    {
        if (sub.IsInComplimentaryPeriod(utcNow) && !sub.HasPaidAfterComplimentary)
            return sub.ComplimentaryUntilUtc!.Value;

        return effectiveStatus == TenantSubscriptionStatus.Active && sub.PaidPeriodEndUtc is { } end && end > utcNow ? end : utcNow;
    }
}
