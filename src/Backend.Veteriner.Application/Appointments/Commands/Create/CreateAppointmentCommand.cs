using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;

namespace Backend.Veteriner.Application.Appointments.Commands.Create;

/// <param name="OverrideReason">Gerekçeyle çakışan, çift, mesai dışı ya da kapalı günde randevu (izin <c>Appointments.Override</c>;
/// süreç denetimi bulgu 5/52). Boşsa aşılabilir kural hatası <c>overridable: true</c> ekiyle döner.</param>
public sealed record CreateAppointmentCommand(
    Guid? ClinicId,
    Guid PetId,
    DateTime ScheduledAtUtc,
    AppointmentType AppointmentType,
    AppointmentStatus? Status = null,
    string? Notes = null,
    int? DurationMinutes = null,
    Guid? ReasonId = null,
    Guid? VeterinarianUserId = null,
    Guid? RoomResourceId = null,
    Guid? EquipmentResourceId = null,
    string? OverrideReason = null)
    : IRequest<Result<Guid>>, IActivationSignalRequest, ITransactionalRequest
{
    [JsonIgnore]
    public AppointmentResourceIds Resources => new(RoomResourceId, EquipmentResourceId);

    public ActivationSignalKind ActivationSignal => ActivationSignalKind.AppointmentCreated;
}