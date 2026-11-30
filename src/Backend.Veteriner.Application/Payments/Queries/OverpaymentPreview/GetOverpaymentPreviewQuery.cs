using Backend.Veteriner.Application.Charges.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Payments.Access;
using Backend.Veteriner.Application.Payments.Contracts.Dtos;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Payments.Queries.OverpaymentPreview;

/// <summary>Fazladan sayılan açık ücret: ekranda "önce bu borçlara sayılır" satırı.</summary>
public sealed record OverpaymentPreviewLineDto(Guid ChargeId, string Description, DateTime ChargedAtUtc, decimal OutstandingAmount, decimal Amount);

/// <summary>Kaydetmeden önce dağılım: <see cref="Added"/> fazladan sayılan ücretler (en eski önce), <see cref="CreditAmount"/> krediye kalan.</summary>
public sealed record OverpaymentPreviewDto(IReadOnlyList<OverpaymentPreviewLineDto> Added, decimal CreditAmount);

/// <summary>
/// POST /api/v1/payments/overpayment-preview (süreç denetimi 31): ödeme oluşturmayla aynı kural (<see cref="OverpaymentDistribution"/>);
/// hiçbir şey yazmaz. Gövde ödeme isteğinin tahsis ve kredi kısmıdır.
/// </summary>
public sealed record GetOverpaymentPreviewQuery(
    Guid ClinicId,
    Guid ClientId,
    IReadOnlyList<PaymentAllocationLineDto>? Allocations,
    decimal CreditAmount) : IRequest<Result<OverpaymentPreviewDto>>;

public sealed class GetOverpaymentPreviewQueryHandler : IRequestHandler<GetOverpaymentPreviewQuery, Result<OverpaymentPreviewDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Charge> _charges;

    public GetOverpaymentPreviewQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Charge> charges)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _charges = charges;
    }

    public async ValueTask<Result<OverpaymentPreviewDto>> Handle(GetOverpaymentPreviewQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<OverpaymentPreviewDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result<OverpaymentPreviewDto>.Failure(ClinicContextRule.Mismatch("Payments"));

        var clinicId = _clinicContext.ClinicId ?? request.ClinicId;
        var access = await PaymentClinicWriteScope.EnsureWriteAccessAsync(_clinicScopeResolver, tenantId, clinicId, ct);
        if (!access.IsSuccess)
            return Result<OverpaymentPreviewDto>.Failure(access.Error);

        if (request.CreditAmount < 0m)
            return Result<OverpaymentPreviewDto>.Failure("Payments.Validation", "Kredi tutarı negatif olamaz.");

        var requested = request.Allocations ?? [];
        if (request.CreditAmount == 0m || requested.Count == 0)
            return Result<OverpaymentPreviewDto>.Success(new OverpaymentPreviewDto([], request.CreditAmount));

        var charges = await _charges.ListAsync(new ChargesForClientBalanceSpec(tenantId, request.ClientId, clinicId, accessibleClinicIds: null), ct);
        var plan = OverpaymentDistribution.Apply(requested, request.CreditAmount, charges);
        var byId = charges.ToDictionary(c => c.Id);
        var added = plan.Added
            .Select(l =>
            {
                var c = byId[l.ChargeId];
                return new OverpaymentPreviewLineDto(c.Id, c.Description, c.CreatedAtUtc, c.OutstandingAmount, l.Amount);
            })
            .ToList();
        return Result<OverpaymentPreviewDto>.Success(new OverpaymentPreviewDto(added, plan.CreditAmount));
    }
}
