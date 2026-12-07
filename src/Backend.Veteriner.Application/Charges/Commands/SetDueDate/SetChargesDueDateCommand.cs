using Backend.Veteriner.Application.Charges.Contracts.Dtos;
using Backend.Veteriner.Application.Charges.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Finance;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Charges.Commands.SetDueDate;

/// <summary>
/// PUT /api/v1/charges/due-date (M7): aynı müşterinin ücretlerine vade verir, değiştirir ya da kaldırır (<see cref="DueDate"/> null).
/// Vade kuralı tek yerde <see cref="Charge.SetDueDate"/>; biri reddedilirse hiçbiri kaydedilmez.
/// </summary>
public sealed record SetChargesDueDateCommand(IReadOnlyList<Guid> ChargeIds, DateOnly? DueDate)
    : IRequest<Result<ChargesDueDateResultDto>>, IAuditableRequest
{
    public const int MaxCharges = 100;

    public string AuditAction => "Charge.SetDueDate";
    public string? AuditTarget => $"Charges={ChargeIds.Count};DueDate={DueDate?.ToString("yyyy-MM-dd") ?? "-"}";
}

public sealed record ChargesDueDateResultDto(IReadOnlyList<ChargeDto> Charges);

public sealed class SetChargesDueDateCommandValidator : AbstractValidator<SetChargesDueDateCommand>
{
    public SetChargesDueDateCommandValidator()
    {
        RuleFor(x => x.ChargeIds)
            .NotEmpty().WithMessage("En az bir ücret seçin.")
            .Must(ids => ids.Count <= SetChargesDueDateCommand.MaxCharges)
            .WithMessage($"Tek seferde en çok {SetChargesDueDateCommand.MaxCharges} ücrete vade verilebilir.")
            .Must(ids => ids.Distinct().Count() == ids.Count).WithMessage("Aynı ücret iki kez gönderilemez.")
            .Must(ids => ids.All(id => id != Guid.Empty)).WithMessage("Ücret kimliği geçersiz.");
    }
}

public sealed class SetChargesDueDateCommandHandler : IRequestHandler<SetChargesDueDateCommand, Result<ChargesDueDateResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Pet> _pets;
    private readonly IRepository<Charge> _charges;
    private readonly TimeProvider _timeProvider;

    public SetChargesDueDateCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Tenant> tenants,
        IReadRepository<Client> clients,
        IReadRepository<Pet> pets,
        IRepository<Charge> charges,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _clinicScopeResolver = clinicScopeResolver;
        _tenants = tenants;
        _clients = clients;
        _pets = pets;
        _charges = charges;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ChargesDueDateResultDto>> Handle(SetChargesDueDateCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(_tenantContext, _clientContext, _tenants, ct);
        if (!actor.IsSuccess)
            return Result<ChargesDueDateResultDto>.Failure(actor.Error);

        var (tenantId, _) = actor.Value;

        var charges = await _charges.ListAsync(new ChargesByIdsForUpdateSpec(tenantId, request.ChargeIds), ct);
        if (charges.Count != request.ChargeIds.Count
            || (_clinicContext.ClinicId is { } contextClinicId && charges.Any(c => c.ClinicId != contextClinicId)))
        {
            return Result<ChargesDueDateResultDto>.Failure("Charges.NotFound", "Ücret bulunamadı.");
        }

        foreach (var clinicId in charges.Select(c => c.ClinicId).Distinct())
        {
            var clinicAccess = await _clinicScopeResolver.ResolveAsync(tenantId, clinicId, ct);
            if (!clinicAccess.IsSuccess)
                return Result<ChargesDueDateResultDto>.Failure(clinicAccess.Error);
        }

        var clientId = charges[0].ClientId;
        if (charges.Any(c => c.ClientId != clientId))
        {
            return Result<ChargesDueDateResultDto>.Failure(
                "Charges.DueDateClientMismatch", "Vade tek seferde yalnız bir müşterinin ücretlerine verilebilir.");
        }

        var today = OperationDayBounds.ToLocalDate(_timeProvider.GetUtcNow().UtcDateTime);
        var ordered = request.ChargeIds.Select(id => charges.First(c => c.Id == id)).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var set = ordered[i].SetDueDate(request.DueDate, today);
            if (!set.IsSuccess)
            {
                var prefix = ordered.Count > 1 ? $"{i + 1}. ücret ({ordered[i].Description}): " : string.Empty;
                return Result<ChargesDueDateResultDto>.Failure(set.Error.Code, prefix + set.Error.Message);
            }
        }

        try
        {
            await _charges.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<ChargesDueDateResultDto>.Failure(
                "Charges.ConcurrencyConflict",
                "Ücret eşzamanlı olarak güncellendi; yeniden okunup işlem tekrarlanmalı.");
        }

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, clientId), ct);
        var petIds = ordered.Where(c => c.PetId.HasValue).Select(c => c.PetId!.Value).Distinct().ToArray();
        var petNames = petIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await _pets.ListAsync(new PetsByTenantIdsSpec(tenantId, petIds), ct)).ToDictionary(p => p.Id, p => p.Name);

        return Result<ChargesDueDateResultDto>.Success(new ChargesDueDateResultDto(
            ordered
                .Select(c => c.ToDto(client?.FullName ?? string.Empty, c.PetId is { } petId ? petNames.GetValueOrDefault(petId) : null))
                .ToList()));
    }
}
