using Backend.Veteriner.Domain.Reminders;

namespace Backend.Veteriner.Application.Reminders.Contracts.Dtos;

/// <param name="SendsAppointmentReminders">Etkin değer: anahtar ve e-posta kanalı açık (<see cref="TenantReminderSettings.SendsAppointmentReminders"/>).</param>
/// <param name="SendsVaccinationReminders">Etkin değer: anahtar ve e-posta kanalı açık (<see cref="TenantReminderSettings.SendsVaccinationReminders"/>).</param>
public sealed record ReminderSettingsDto(
    bool AppointmentRemindersEnabled,
    int AppointmentReminderHoursBefore,
    bool VaccinationRemindersEnabled,
    int VaccinationReminderDaysBefore,
    bool EmailChannelEnabled,
    DateTime? UpdatedAtUtc,
    bool SendsAppointmentReminders,
    bool SendsVaccinationReminders)
{
    public static ReminderSettingsDto From(TenantReminderSettings settings) => new(
        settings.AppointmentRemindersEnabled,
        settings.AppointmentReminderHoursBefore,
        settings.VaccinationRemindersEnabled,
        settings.VaccinationReminderDaysBefore,
        settings.EmailChannelEnabled,
        settings.UpdatedAtUtc,
        settings.SendsAppointmentReminders,
        settings.SendsVaccinationReminders);
}
