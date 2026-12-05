using Backend.Veteriner.Application.Examinations;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Printing;
using Backend.Veteriner.Application.Hbs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Prescriptions.Contracts.Dtos;
using Backend.Veteriner.Application.Prescriptions.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Prescriptions.Queries.GetById;

public sealed class GetPrescriptionByIdQueryHandler
    : IRequestHandler<GetPrescriptionByIdQuery, Result<PrescriptionDetailDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IUserOperationClaimRepository _userOperationClaims;
    private readonly IUserClinicRepository _userClinics;
    private readonly IReadRepository<Prescription> _prescriptions;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IClinicVeterinarianReader _names;

    public GetPrescriptionByIdQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IUserOperationClaimRepository userOperationClaims,
        IUserClinicRepository userClinics,
        IReadRepository<Prescription> prescriptions,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IClinicVeterinarianReader names)
    {
        _names = names;
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _userOperationClaims = userOperationClaims;
        _userClinics = userClinics;
        _prescriptions = prescriptions;
        _pets = pets;
        _clients = clients;
    }

    public async ValueTask<Result<PrescriptionDetailDto>> Handle(GetPrescriptionByIdQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PrescriptionDetailDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
        {
            return Result<PrescriptionDetailDto>.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı bağlamı yok.");
        }

        var p = await _prescriptions.FirstOrDefaultAsync(
            new PrescriptionByIdSpec(tenantId, request.Id), ct);
        if (p is null)
            return Result<PrescriptionDetailDto>.Failure("Prescriptions.NotFound", "Reçete kaydı bulunamadı.");
        if (_clinicContext.ClinicId is { } clinicId && p.ClinicId != clinicId)
            return Result<PrescriptionDetailDto>.Failure("Prescriptions.NotFound", "Reçete kaydı bulunamadı.");

        var operationClaimNames = await _userOperationClaims.GetOperationClaimNamesByUserIdAsync(userId, ct);
        if (!TenantWideClaimNames.IsTenantWide(operationClaimNames))
        {
            if (!await _userClinics.ExistsAsync(userId, p.ClinicId, ct))
            {
                return Result<PrescriptionDetailDto>.Failure(
                    "Prescriptions.NotFound",
                    "Reçete kaydı bulunamadı.");
            }
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, p.PetId), ct);
        var petName = pet?.Name ?? string.Empty;
        var clientId = pet?.ClientId ?? Guid.Empty;

        var client = clientId != Guid.Empty
            ? await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, clientId), ct)
            : null;
        var clientName = client?.FullName ?? string.Empty;

        string? cancelledByName = null;
        if (p.CancelledByUserId is { } cancelledBy)
        {
            var names = await _names.GetNamesAsync([cancelledBy], ct);
            cancelledByName = names.TryGetValue(cancelledBy, out var name) ? name : null;
        }

        var dto = new PrescriptionDetailDto(
            p.Id,
            p.TenantId,
            p.ClinicId,
            p.PetId,
            petName,
            clientId,
            clientName,
            p.ExaminationId,
            p.TreatmentId,
            p.PrescribedAtUtc,
            p.Title,
            p.Content,
            p.Notes,
            p.FollowUpDateUtc,
            p.CreatedAtUtc,
            p.UpdatedAtUtc,
            p.Items
                .OrderBy(i => i.SortOrder)
                .Select(i => new PrescriptionItemDto(i.Id, i.SortOrder, i.Name, i.ProductId, i.Instructions, i.Quantity, i.Dose, i.Unit, i.LotNumber))
                .ToList(),
            await HbsEntryDtoFactory.ForPrescriptionAsync(p, _names, ct),
            PrescriptionStatusText.Of(p),
            p.CancelledAtUtc,
            cancelledByName,
            p.CancelReason,
            p.AddedAfterFinalization,
            p.LateEntryReason,
            ExaminationRowVersion.Encode(p.RowVersion),
            PrintedDocumentNumber.For(PrintedDocumentNumber.PrescriptionPrefix, p.CreatedAtUtc, p.Id),
            await _names.GetSignatoryAsync(p.PrescribedByUserId, ct));

        return Result<PrescriptionDetailDto>.Success(dto);
    }
}
