using Backend.Veteriner.Domain.Reminders;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Reminders;

/// <summary>Etkin hatırlatma: anahtar açık olsa da e-posta kanalı kapalıysa hatırlatma gitmez.</summary>
public sealed class TenantReminderSettingsTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Default_Should_Send_Nothing()
    {
        var settings = TenantReminderSettings.CreateDefault(Guid.NewGuid(), Now);

        settings.SendsAppointmentReminders.Should().BeFalse();
        settings.SendsVaccinationReminders.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, false, true)]
    [InlineData(true, true, false, false, false)]
    public void Sends_Should_Require_Switch_And_Email_Channel(
        bool appointment, bool vaccination, bool email, bool expectedAppointment, bool expectedVaccination)
    {
        var settings = TenantReminderSettings.CreateDefault(Guid.NewGuid(), Now);

        settings.Update(appointment, 24, vaccination, 3, email, Now).IsSuccess.Should().BeTrue();

        settings.SendsAppointmentReminders.Should().Be(expectedAppointment);
        settings.SendsVaccinationReminders.Should().Be(expectedVaccination);
    }
}
