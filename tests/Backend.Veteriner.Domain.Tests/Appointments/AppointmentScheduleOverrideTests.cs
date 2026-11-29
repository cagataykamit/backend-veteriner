using Backend.Veteriner.Domain.Appointments;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Appointments;

/// <summary>Süreç denetimi bulgu 5/52: gerekçeli planlama kuralı aşmanın randevudaki izi.</summary>
public sealed class AppointmentScheduleOverrideTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);

    private static Appointment Create()
        => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now.AddDays(1), 30, AppointmentType.Examination, null, null);

    [Fact]
    public void Apply_Should_Record_Rules_Reason_User_And_Time()
    {
        var appointment = Create();
        var userId = Guid.NewGuid();

        appointment.ApplyScheduleOverride(AppointmentRuleOverrides.ClinicClosed | AppointmentRuleOverrides.OutsideWorkingHours, "  Acil vaka  ", userId, Now)
            .IsSuccess.Should().BeTrue();

        appointment.OverriddenRules.Should().Be(AppointmentRuleOverrides.ClinicClosed | AppointmentRuleOverrides.OutsideWorkingHours);
        appointment.OverrideReason.Should().Be("Acil vaka");
        appointment.OverriddenByUserId.Should().Be(userId);
        appointment.OverriddenAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Apply_None_Should_Clear_Trace_And_Same_Values_Should_Keep_First_Author()
    {
        var appointment = Create();
        var first = Guid.NewGuid();
        appointment.ApplyScheduleOverride(AppointmentRuleOverrides.VeterinarianTimeConflict, "Çift randevu", first, Now);

        appointment.ApplyScheduleOverride(AppointmentRuleOverrides.VeterinarianTimeConflict, "Çift randevu", Guid.NewGuid(), Now.AddHours(1));
        appointment.OverriddenByUserId.Should().Be(first);

        appointment.ApplyScheduleOverride(AppointmentRuleOverrides.None, null, Guid.NewGuid(), Now.AddHours(2)).IsSuccess.Should().BeTrue();
        appointment.OverriddenRules.Should().Be(AppointmentRuleOverrides.None);
        appointment.OverrideReason.Should().BeNull();
        appointment.OverriddenByUserId.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("kısa")]
    public void Apply_Should_Require_Reason(string? reason)
        => Create().ApplyScheduleOverride(AppointmentRuleOverrides.ClinicClosed, reason, Guid.NewGuid(), Now)
            .Error.Code.Should().Be("Appointments.Validation");
}
