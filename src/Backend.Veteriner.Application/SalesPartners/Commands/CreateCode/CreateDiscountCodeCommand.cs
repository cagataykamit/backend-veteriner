using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.SalesPartners.Contracts;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.SalesPartners;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.SalesPartners.Commands.CreateCode;

/// <summary>Ortağa indirim kodu ekler; indirim yüzdesi ve paket başına komisyon oranları kod başınadır (ADR-037 madde 2, 2026-12-01). Biçim/aralık kuralı domain'dedir.</summary>
public sealed record CreateDiscountCodeCommand(
    Guid SalesPartnerId,
    string Code,
    decimal DiscountPercent,
    PlanCommissionRates CommissionRates,
    DateTime? ValidFromUtc,
    DateTime? ValidUntilUtc,
    int? MaxRedemptions,
    int FreeMonths = 0,
    int PriceLockMonths = 0,
    int DiscountMonths = DiscountCode.DefaultDiscountMonths)
    : IRequest<Result<DiscountCodeDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "DiscountCode.Create";
    public string? AuditTarget => $"SalesPartnerId={SalesPartnerId}";
}

public sealed class CreateDiscountCodeCommandValidator : AbstractValidator<CreateDiscountCodeCommand>
{
    public CreateDiscountCodeCommandValidator()
    {
        RuleFor(x => x.SalesPartnerId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().MaximumLength(100);
    }
}
