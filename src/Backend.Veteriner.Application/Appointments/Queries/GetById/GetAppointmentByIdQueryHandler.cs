using Backend.Veteriner.Application.Appointments.Contracts.Dtos;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.SpeciesReference.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Appointments.Queries.GetById;

public sealed class GetAppointmentByIdQueryHandler
    : IRequestHandler<GetAppointmentByIdQuery, Result<AppointmentDetailDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IUserOperationClaimRepository _userOperationClaims;
    private readonly IUserClinicRepository _userClinics;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Species> _species;
    private readonly IClinicVeterinarianReader _veterinarians;

    public GetAppointmentByIdQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IUserOperationClaimRepository userOperationClaims,
        IUserClinicRepository userClinics,
        IReadRepository<Appointment> appointments,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IReadRepository<Species> species,
        IClinicVeterinarianReader veterinarians)
    {
        _veterinarians = veterinarians;
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _userOperationClaims = userOperationClaims;
        _userClinics = userClinics;
        _appointments = appointments;
        _pets = pets;
        _clients = clients;
        _clinics = clinics;
        _species = species;
    }

    public async ValueTask<Result<AppointmentDetailDto>> Handle(GetAppointmentByIdQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<AppointmentDetailDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
        {
            return Result<AppointmentDetailDto>.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı bağlamı yok.");
        }

        var a = await _appointments.FirstOrDefaultAsync(
            new AppointmentByIdSpec(tenantId, request.Id), ct);
        if (a is null)
            return Result<AppointmentDetailDto>.Failure("Appointments.NotFound", "Randevu bulunamadı.");

        if (_clinicContext.ClinicId is { } clinicId && a.ClinicId != clinicId)
            return Result<AppointmentDetailDto>.Failure("Appointments.NotFound", "Randevu bulunamadı veya kiracıya ait değil.");

        // Tenant-wide roller (Admin / Owner / PlatformAdmin) aynı tenant içindeki randevuyu
        // UserClinic ataması olmadan okuyabilir. Diğer kullanıcılar yalnız atandıkları kliniğin
        // randevu detayını okuyabilir; aksi halde kaynak varlığı gizlenir (NotFound).
        var operationClaimNames = await _userOperationClaims.GetOperationClaimNamesByUserIdAsync(userId, ct);
        if (!TenantWideClaimNames.IsTenantWide(operationClaimNames))
        {
            if (!await _userClinics.ExistsAsync(userId, a.ClinicId, ct))
            {
                return Result<AppointmentDetailDto>.Failure(
                    "Appointments.NotFound",
                    "Randevu bulunamadı.");
            }
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, a.PetId), ct);
        var clientId = pet?.ClientId ?? Guid.Empty;
        var clientName = string.Empty;
        if (pet is not null)
        {
            var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, pet.ClientId), ct);
            clientName = client?.FullName ?? string.Empty;
        }

        var speciesId = pet?.SpeciesId ?? Guid.Empty;
        var speciesName = string.Empty;
        if (speciesId != Guid.Empty)
        {
            var species = await _species.FirstOrDefaultAsync(new SpeciesByIdSpec(speciesId), ct);
            speciesName = species?.Name ?? string.Empty;
        }

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, a.ClinicId), ct);
        var veterinarianName = a.VeterinarianUserId is { } vetId
            ? (await _veterinarians.GetNamesAsync([vetId], ct)).GetValueOrDefault(vetId)
            : null;

        var dto = new AppointmentDetailDto(
            a.Id,
            a.TenantId,
            a.ClinicId,
            clinic?.Name ?? string.Empty,
            a.PetId,
            pet?.Name ?? string.Empty,
            clientName,
            clientId,
            speciesId,
            speciesName,
            a.AppointmentType,
            a.ScheduledAtUtc,
            a.DurationMinutes,
            a.ScheduledEndUtc,
            a.Status,
            a.Notes,
            a.ReasonId,
            a.VeterinarianUserId,
            a.OwnerConfirmedAtUtc,
            a.RoomResourceId,
            a.EquipmentResourceId,
            AppointmentRuleOverrideNames.From(a.OverriddenRules),
            a.OverrideReason,
            veterinarianName);
        return Result<AppointmentDetailDto>.Success(dto);
    }
}