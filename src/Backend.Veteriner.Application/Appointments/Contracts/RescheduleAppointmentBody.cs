namespace Backend.Veteriner.Application.Appointments.Contracts;

/// <param name="OverrideReason">Gerekçeli kural aşma (süreç denetimi bulgu 5/52).</param>
public sealed record RescheduleAppointmentBody(DateTime ScheduledAtUtc, string? OverrideReason = null);
