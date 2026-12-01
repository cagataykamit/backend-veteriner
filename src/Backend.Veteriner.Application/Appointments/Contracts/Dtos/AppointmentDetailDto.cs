using Backend.Veteriner.Domain.Appointments;

namespace Backend.Veteriner.Application.Appointments.Contracts.Dtos;

/// <summary>
/// <see cref="Status"/> yaşam döngüsü; <see cref="AppointmentType"/> randevu türü; <see cref="SpeciesName"/> hayvan türü etiketidir.
/// <see cref="OwnerConfirmedAtUtc"/>: sahip hatırlatma bağlantısıyla geleceğini onayladı (TIER-019); durumu değiştirmez.
/// <see cref="RoomResourceId"/> ve <see cref="EquipmentResourceId"/>: randevunun odası ve cihazı (ADR-053); adları kaynak listesinden.
/// <see cref="OverriddenRules"/> ve <see cref="OverrideReason"/>: gerekçeyle aşılan planlama kuralları (süreç denetimi bulgu 5/52).
/// <see cref="VeterinarianName"/>: atanmış hekimin adı (yoksa null; süreç denetimi 7).
/// </summary>
public sealed record AppointmentDetailDto(
    Guid Id,
    Guid TenantId,
    Guid ClinicId,
    string ClinicName,
    Guid PetId,
    string PetName,
    string ClientName,
    Guid ClientId,
    Guid SpeciesId,
    string SpeciesName,
    AppointmentType AppointmentType,
    DateTime ScheduledAtUtc,
    int DurationMinutes,
    DateTime ScheduledEndUtc,
    AppointmentStatus Status,
    string? Notes,
    Guid? ReasonId = null,
    Guid? VeterinarianUserId = null,
    DateTime? OwnerConfirmedAtUtc = null,
    Guid? RoomResourceId = null,
    Guid? EquipmentResourceId = null,
    IReadOnlyList<string>? OverriddenRules = null,
    string? OverrideReason = null,
    string? VeterinarianName = null);
