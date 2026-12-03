using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Reminders;

public sealed class TenantReminderSettings : AggregateRoot, ITenantOwned
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public bool AppointmentRemindersEnabled { get; private set; }
    public int AppointmentReminderHoursBefore { get; private set; }
    public bool VaccinationRemindersEnabled { get; private set; }
    public int VaccinationReminderDaysBefore { get; private set; }
    public bool EmailChannelEnabled { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>
    /// Randevu hatırlatması gerçekten gider mi: anahtar ve e-posta kanalı açık. Gönderici (<c>ReminderProcessorService</c>) aynı koşulu
    /// veritabanı sorgusunda uygular.
    /// </summary>
    public bool SendsAppointmentReminders => AppointmentRemindersEnabled && EmailChannelEnabled;

    /// <summary>Aşı hatırlatması gerçekten gider mi: anahtar ve e-posta kanalı açık.</summary>
    public bool SendsVaccinationReminders => VaccinationRemindersEnabled && EmailChannelEnabled;

    private TenantReminderSettings() { }

    public static TenantReminderSettings CreateDefault(Guid tenantId, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));

        return new TenantReminderSettings
        {
            TenantId = tenantId,
            AppointmentRemindersEnabled = false,
            AppointmentReminderHoursBefore = 24,
            VaccinationRemindersEnabled = false,
            VaccinationReminderDaysBefore = 3,
            EmailChannelEnabled = true,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = null
        };
    }

    public Result Update(
        bool appointmentRemindersEnabled,
        int appointmentReminderHoursBefore,
        bool vaccinationRemindersEnabled,
        int vaccinationReminderDaysBefore,
        bool emailChannelEnabled,
        DateTime utcNow)
    {
        if (appointmentReminderHoursBefore < 1 || appointmentReminderHoursBefore > 168)
            return Result.Failure("Reminders.Settings.Validation.AppointmentReminderHoursBefore", "appointmentReminderHoursBefore 1-168 aralığında olmalıdır.");
        if (vaccinationReminderDaysBefore < 1 || vaccinationReminderDaysBefore > 30)
            return Result.Failure("Reminders.Settings.Validation.VaccinationReminderDaysBefore", "vaccinationReminderDaysBefore 1-30 aralığında olmalıdır.");

        AppointmentRemindersEnabled = appointmentRemindersEnabled;
        AppointmentReminderHoursBefore = appointmentReminderHoursBefore;
        VaccinationRemindersEnabled = vaccinationRemindersEnabled;
        VaccinationReminderDaysBefore = vaccinationReminderDaysBefore;
        EmailChannelEnabled = emailChannelEnabled;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }
}
