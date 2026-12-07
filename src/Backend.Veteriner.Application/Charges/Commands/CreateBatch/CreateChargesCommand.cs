using Backend.Veteriner.Application.Charges.Commands.Create;
using Backend.Veteriner.Application.Charges.Contracts.Dtos;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Idempotency;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Charges.Commands.CreateBatch;

/// <summary>Çok kalemli ücret formunun bir satırı; alanlar tekli ücretle aynı anlamdadır.</summary>
public sealed record CreateChargeLineDto(string? Description, decimal Quantity, decimal UnitPrice, ChargeTaxDto? Tax = null);

/// <summary>
/// POST /api/v1/charges/batch (ADR-056 K2, süreç denetimi 30): aynı müşteri, hasta, geliş ve muayene için birden çok ücret satırı tek istekte.
/// Her satır <see cref="CreateChargeCommand"/> ile yazılır (ücret kuralları tek yerde); satırlar tek transaction'dadır, biri geçersizse
/// hiçbiri kalmaz. <see cref="RequestId"/> zorunludur: satırın ücret requestId'si ondan ve satır sırasından türetilir, tekrar aynı ücretleri döndürür.
/// <see cref="DueDate"/> (M7) tüm satırlara yazılır.
/// </summary>
public sealed record CreateChargesCommand(
    Guid? ClinicId,
    Guid ClientId,
    Guid? PetId,
    Guid? VisitId,
    Guid? ExaminationId,
    IReadOnlyList<CreateChargeLineDto> Lines,
    Guid RequestId,
    DateOnly? DueDate = null)
    : IRequest<Result<ChargeBatchCreateResultDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public const int MaxLines = 50;

    public string AuditAction => "Charge.CreateBatch";
    public string? AuditTarget => $"ClientId={ClientId};Lines={Lines.Count}";
}

/// <param name="Created">En az bir satır bu istekte yazıldıysa true; tamamı tekrar istekte dönen kayıtsa false.</param>
public sealed record ChargeBatchCreateResultDto(bool Created, IReadOnlyList<ChargeDto> Charges, decimal TotalAmount);

public sealed class CreateChargesCommandValidator : AbstractValidator<CreateChargesCommand>
{
    public CreateChargesCommandValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Lines)
            .NotEmpty().WithMessage("En az bir ücret satırı girin.")
            .Must(lines => lines.Count <= CreateChargesCommand.MaxLines)
            .WithMessage($"Tek seferde en çok {CreateChargesCommand.MaxLines} satır girilebilir.");
    }
}

public sealed class CreateChargesCommandHandler : IRequestHandler<CreateChargesCommand, Result<ChargeBatchCreateResultDto>>
{
    private readonly ISender _sender;

    public CreateChargesCommandHandler(ISender sender) => _sender = sender;

    public async ValueTask<Result<ChargeBatchCreateResultDto>> Handle(CreateChargesCommand request, CancellationToken ct)
    {
        var charges = new List<ChargeDto>(request.Lines.Count);
        var created = false;

        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var result = await _sender.Send(
                new CreateChargeCommand(
                    request.ClinicId,
                    request.ClientId,
                    request.PetId,
                    request.VisitId,
                    request.ExaminationId,
                    line.Description,
                    line.Quantity,
                    line.UnitPrice,
                    DerivedRequestId.For(request.RequestId, i),
                    line.Tax,
                    request.DueDate),
                ct);
            if (!result.IsSuccess)
            {
                return Result<ChargeBatchCreateResultDto>.Failure(
                    result.Error.Code, $"{i + 1}. satır: {result.Error.Message} Hiçbir satır kaydedilmedi.");
            }

            created |= result.Value!.Created;
            charges.Add(result.Value.Charge);
        }

        return Result<ChargeBatchCreateResultDto>.Success(new ChargeBatchCreateResultDto(created, charges, charges.Sum(c => c.Amount)));
    }
}
