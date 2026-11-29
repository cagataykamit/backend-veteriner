using System.Security.Cryptography;
using Backend.Veteriner.Application.Charges.Contracts.Dtos;
using Backend.Veteriner.Application.ChargeSuggestions.Commands.Convert;
using Backend.Veteriner.Application.ChargeSuggestions.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.ChargeSuggestions.Commands.ConvertBatch;

/// <summary>
/// POST /api/v1/charge-suggestions/convert-batch (ADR-055 K1): "Seçilenleri ücrete çevir" / "Tümünü ücrete çevir". <c>Charges.Create</c>.
/// Tek onay, tek istek, atomik: kalemler katalog değerleriyle (<see cref="ConvertChargeSuggestionCommand"/>, ücret kuralları tek yerde)
/// tek transaction'da çevrilir; biri başarısız olursa hiçbiri kalmaz. <see cref="RequestId"/> tekrar korumasıdır: her kalemin ücret
/// requestId'si ondan türetilir, aynı istek tekrar edilirse aynı ücretler döner.
/// </summary>
public sealed record ConvertChargeSuggestionsBatchCommand(IReadOnlyList<Guid> Ids, Guid RequestId)
    : IRequest<Result<ChargeSuggestionBatchConvertResultDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public const int MaxItems = 200;

    public string AuditAction => "ChargeSuggestion.ConvertBatch";
    public string? AuditTarget => $"Count={Ids.Count};RequestId={RequestId}";

    /// <summary>Kalemin ücret requestId'si: toplu istek kimliği ve kalem kimliğinden sabit türetilir (tekrar istekte aynı kalır).</summary>
    public static Guid ItemRequestId(Guid batchRequestId, Guid suggestionId)
    {
        Span<byte> source = stackalloc byte[32];
        batchRequestId.TryWriteBytes(source[..16]);
        suggestionId.TryWriteBytes(source[16..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        return new Guid(hash[..16]);
    }
}

/// <param name="Charges">Oluşan (ya da tekrar istekte dönen) ücretler, istek sırasıyla.</param>
/// <param name="TotalAmount">Ücretlerin toplamı.</param>
public sealed record ChargeSuggestionBatchConvertResultDto(IReadOnlyList<ChargeDto> Charges, decimal TotalAmount);

public sealed class ConvertChargeSuggestionsBatchCommandValidator : AbstractValidator<ConvertChargeSuggestionsBatchCommand>
{
    public ConvertChargeSuggestionsBatchCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Ids)
            .NotEmpty().WithMessage("En az bir kalem seçin.")
            .Must(ids => ids.Count <= ConvertChargeSuggestionsBatchCommand.MaxItems)
            .WithMessage($"Tek seferde en çok {ConvertChargeSuggestionsBatchCommand.MaxItems} kalem çevrilebilir.");
        RuleForEach(x => x.Ids).NotEmpty();
    }
}

public sealed class ConvertChargeSuggestionsBatchCommandHandler
    : IRequestHandler<ConvertChargeSuggestionsBatchCommand, Result<ChargeSuggestionBatchConvertResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<ChargeSuggestion> _suggestions;
    private readonly ISender _sender;

    public ConvertChargeSuggestionsBatchCommandHandler(ITenantContext tenantContext, IReadRepository<ChargeSuggestion> suggestions, ISender sender)
    {
        _tenantContext = tenantContext;
        _suggestions = suggestions;
        _sender = sender;
    }

    public async ValueTask<Result<ChargeSuggestionBatchConvertResultDto>> Handle(ConvertChargeSuggestionsBatchCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Fail("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var ids = request.Ids.Distinct().ToList();
        var items = (await _suggestions.ListAsync(new ChargeSuggestionsByIdsSpec(tenantId, ids), ct)).ToDictionary(s => s.Id);
        if (ids.Any(id => !items.ContainsKey(id)))
            return Fail("ChargeSuggestions.NotFound", "Ücret bekleyen kalemlerden biri bulunamadı; listeyi yenileyin.");

        // Fiyatsız kalem toplu çevrilemez: tutar elle girilir. Hiçbir şey yazılmadan önce söylenir.
        if (ids.Select(id => items[id]).FirstOrDefault(s => s.IsPending && s.SuggestedUnitPrice is null) is { } priceless)
            return Fail(ChargeSuggestion.PriceRequiredCode, $"\"{priceless.Description}\" kaleminin fiyatı yok; onu tek tek ücretlendirin ya da seçimden çıkarın.");

        var charges = new List<ChargeDto>(ids.Count);
        foreach (var id in ids)
        {
            var converted = await _sender.Send(
                new ConvertChargeSuggestionCommand(id, null, null, null, ConvertChargeSuggestionsBatchCommand.ItemRequestId(request.RequestId, id)),
                ct);
            if (!converted.IsSuccess)
                return Fail(converted.Error.Code, $"\"{items[id].Description}\": {converted.Error.Message} Hiçbir kalem çevrilmedi.");

            charges.Add(converted.Value!.Charge);
        }

        return Result<ChargeSuggestionBatchConvertResultDto>.Success(
            new ChargeSuggestionBatchConvertResultDto(charges, charges.Sum(c => c.Amount)));
    }

    private static Result<ChargeSuggestionBatchConvertResultDto> Fail(string code, string message)
        => Result<ChargeSuggestionBatchConvertResultDto>.Failure(code, message);
}
