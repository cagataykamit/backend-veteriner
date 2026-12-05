using Backend.Veteriner.Application.Ai.Drafts;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Printing;
using Backend.Veteriner.Application.Examinations;
using Backend.Veteriner.Application.Examinations.Contracts.Dtos;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Visits.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Visits;
using Mediator;

namespace Backend.Veteriner.Application.Examinations.Queries.GetById;

public sealed class GetExaminationByIdQueryHandler
    : IRequestHandler<GetExaminationByIdQuery, Result<ExaminationDetailDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IUserOperationClaimRepository _userOperationClaims;
    private readonly IUserClinicRepository _userClinics;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Visit> _visits;
    private readonly IClinicVeterinarianReader _userNames;
    private readonly IAiProvenanceReader _aiProvenance;

    public GetExaminationByIdQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IUserOperationClaimRepository userOperationClaims,
        IUserClinicRepository userClinics,
        IReadRepository<Examination> examinations,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IReadRepository<Visit> visits,
        IClinicVeterinarianReader userNames,
        IAiProvenanceReader aiProvenance)
    {
        _clinics = clinics;
        _visits = visits;
        _aiProvenance = aiProvenance;
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _userOperationClaims = userOperationClaims;
        _userClinics = userClinics;
        _examinations = examinations;
        _pets = pets;
        _clients = clients;
        _userNames = userNames;
    }

    public async ValueTask<Result<ExaminationDetailDto>> Handle(GetExaminationByIdQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ExaminationDetailDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
        {
            return Result<ExaminationDetailDto>.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı bağlamı yok.");
        }

        var e = await _examinations.FirstOrDefaultAsync(
            new ExaminationByIdSpec(tenantId, request.Id), ct);
        if (e is null)
            return Result<ExaminationDetailDto>.Failure("Examinations.NotFound", "Muayene kaydı bulunamadı.");
        if (_clinicContext.ClinicId is { } clinicId && e.ClinicId != clinicId)
            return Result<ExaminationDetailDto>.Failure("Examinations.NotFound", "Muayene kaydı bulunamadı.");

        var operationClaimNames = await _userOperationClaims.GetOperationClaimNamesByUserIdAsync(userId, ct);
        if (!TenantWideClaimNames.IsTenantWide(operationClaimNames))
        {
            if (!await _userClinics.ExistsAsync(userId, e.ClinicId, ct))
            {
                return Result<ExaminationDetailDto>.Failure(
                    "Examinations.NotFound",
                    "Muayene kaydı bulunamadı.");
            }
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, e.PetId), ct);
        var petName = pet?.Name ?? string.Empty;
        var clientId = pet?.ClientId ?? Guid.Empty;
        var clientName = string.Empty;
        if (pet is not null)
        {
            var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, pet.ClientId), ct);
            clientName = client?.FullName ?? string.Empty;
        }

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, e.ClinicId), ct);

        string? finalizedByName = null;
        if (e.FinalizedByUserId is { } finalizedBy)
        {
            var names = await _userNames.GetNamesAsync([finalizedBy], ct);
            names.TryGetValue(finalizedBy, out finalizedByName);
        }

        // İmza: kesinleştiren hekim; kesinleşmemiş muayenede gelişin sorumlu hekimi.
        var signatoryUserId = e.FinalizedByUserId;
        if (signatoryUserId is null && e.VisitId is { } visitId)
            signatoryUserId = (await _visits.FirstOrDefaultAsync(new VisitByIdSpec(tenantId, visitId, asNoTracking: true), ct))?.ResponsibleVeterinarianUserId;

        var dto = new ExaminationDetailDto(
            e.Id,
            e.TenantId,
            e.ClinicId,
            e.PetId,
            petName,
            clientId,
            clientName,
            e.AppointmentId,
            e.ExaminedAtUtc,
            e.VisitReason,
            e.Anamnesis,
            e.Findings,
            e.WeightKg,
            e.TemperatureC,
            e.HeartRateBpm,
            e.RespiratoryRatePerMin,
            e.VitalsMeasuredAtUtc,
            e.Assessment,
            e.Plan,
            e.Notes,
            ExaminationRowVersion.Encode(e.RowVersion),
            e.CreatedAtUtc,
            e.UpdatedAtUtc,
            e.VisitId,
            e.Status,
            e.FinalizedAtUtc,
            e.FinalizedByUserId,
            finalizedByName,
            await _aiProvenance.ForRecordAsync(tenantId, e.Id, ct),
            clinic?.Name ?? string.Empty,
            PrintedDocumentNumber.For(PrintedDocumentNumber.ExaminationPrefix, e.CreatedAtUtc, e.Id),
            await _userNames.GetSignatoryAsync(signatoryUserId, ct));
        return Result<ExaminationDetailDto>.Success(dto);
    }
}
