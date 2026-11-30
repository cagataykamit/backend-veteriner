using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Appointments.Commands.Reschedule;

/// <param name="OverrideReason">Gerekçeli kural aşma (bulgu 5/52); yeni saat için yeniden gerekir.</param>
public sealed record RescheduleAppointmentCommand(
    Guid AppointmentId,
    DateTime ScheduledAtUtc,
    string? OverrideReason = null)
    : IRequest<Result>, ITransactionalRequest;
