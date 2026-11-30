using Backend.Veteriner.Domain.Appointments;

namespace Backend.Veteriner.Application.Appointments.Contracts.Dtos;

/// <summary>
/// Liste projeksiyonu. <see cref="AppointmentType"/> randevu işlem türü; <see cref="SpeciesName"/> hayvan türüdür.
/// <see cref="VeterinarianUserId"/>/<see cref="VeterinarianName"/>: atanmış hekim (komut DB yolunda dolar; Query DB okuma modelinde hekim yok, null).
/// </summary>
public sealed record AppointmentListItemDto(
    Guid Id,
    Guid TenantId,
    Guid ClinicId,
    string ClinicName,
    Guid PetId,
    string PetName,
    Guid SpeciesId,
    string SpeciesName,
    AppointmentType AppointmentType,
    Guid ClientId,
    string ClientName,
    DateTime ScheduledAtUtc,
    int DurationMinutes,
    DateTime ScheduledEndUtc,
    AppointmentStatus Status,
    string? Notes,
    Guid? VeterinarianUserId = null,
    string? VeterinarianName = null);
