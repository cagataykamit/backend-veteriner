using Backend.Veteriner.Application.Appointments;
using Backend.Veteriner.Application.Appointments.Commands.Create;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Appointments.Handlers;

/// <summary>Süreç denetimi bulgu 5 ve 52: gerekçeli "yine de kaydet" (izin <c>Appointments.Override</c>).</summary>
public sealed partial class CreateAppointmentCommandHandlerTests
{
    private void SetupTenantClinicPet(Guid tid)
    {
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));
    }

    private void SetupClosedMonday(Guid tid, Guid cid)
    {
        SetupTenantClinicPet(tid);
        _clinicWorkingHoursRead.Setup(r => r.ListAsync(It.IsAny<ClinicWorkingHoursByClinicSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ClinicWorkingHour> { ClinicWorkingHour.Create(tid, cid, DayOfWeek.Monday, true, null, null, null, null, DateTime.UtcNow) });
    }

    [Fact]
    public async Task ClinicClosed_Without_Reason_Should_Be_Marked_Overridable()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        SetupClosedMonday(tid, cid);

        var result = await handler.Handle(
            new CreateAppointmentCommand(cid, Guid.NewGuid(), MondayUtc(6, 0), AppointmentType.Examination, DurationMinutes: 30), CancellationToken.None);

        result.Error.Code.Should().Be("Appointments.ClinicClosed");
        result.Error.Extensions![AppointmentScheduleOverride.OverridableExtension].Should().Be(true);
    }

    [Fact]
    public async Task ClinicClosed_With_Reason_And_Permission_Should_Save_Marked_And_Audited()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var audit = new Mock<IAuditLogWriter>();
        OverridePolicy = AppointmentOverridePolicyStub.Create(canOverride: true, audit, userId);
        var handler = CreateHandler();
        SetupClosedMonday(tid, cid);
        Appointment? saved = null;
        _appointmentsWrite.Setup(r => r.AddAsync(It.IsAny<Appointment>(), It.IsAny<CancellationToken>()))
            .Callback<Appointment, CancellationToken>((a, _) => saved = a);

        var result = await handler.Handle(
            new CreateAppointmentCommand(cid, Guid.NewGuid(), MondayUtc(6, 0), AppointmentType.Examination, DurationMinutes: 30,
                OverrideReason: "Acil zehirlenme vakası"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error.Message);
        saved!.OverriddenRules.Should().Be(AppointmentRuleOverrides.ClinicClosed);
        saved.OverrideReason.Should().Be("Acil zehirlenme vakası");
        saved.OverriddenByUserId.Should().Be(userId);
        audit.Verify(a => a.WriteAsync(It.Is<AuditLogEntry>(e => e.Action == "Appointment.ScheduleOverride"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Reason_Without_Permission_Should_Be_Forbidden()
    {
        var handler = CreateHandler();
        SetupTenantClinicPet(Guid.NewGuid());
        var result = await handler.Handle(
            new CreateAppointmentCommand(Guid.NewGuid(), Guid.NewGuid(), MondayUtc(6, 0), AppointmentType.Examination, OverrideReason: "Acil vaka geldi"),
            CancellationToken.None);

        result.Error.Code.Should().Be("Appointments.OverrideForbidden");
    }

    [Fact]
    public async Task Pet_Conflict_Should_Not_Be_Overridable()
    {
        OverridePolicy = AppointmentOverridePolicyStub.Create(canOverride: true);
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var when = SlotAlignedUtcPlusDays(2);
        SetupTenantClinicPet(tid);
        _appointmentsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<AppointmentOverlappingForPetSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Appointment(tid, cid, pid, when, 30, AppointmentType.Other, null, null));

        var result = await handler.Handle(
            new CreateAppointmentCommand(cid, pid, when, AppointmentType.Examination, OverrideReason: "Acil vaka geldi"), CancellationToken.None);

        result.Error.Code.Should().Be("Appointments.PetTimeConflict");
        result.Error.Extensions.Should().BeNull();
    }

    [Fact]
    public async Task Clinic_Conflict_With_Reason_Should_Save_But_Single_Day_Rule_Stays()
    {
        OverridePolicy = AppointmentOverridePolicyStub.Create(canOverride: true);
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var when = SlotAlignedUtcPlusDays(2);
        SetupTenantClinicPet(tid);
        _appointmentsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<AppointmentOverlappingAtClinicSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Appointment(tid, cid, Guid.NewGuid(), when, 30, AppointmentType.Other, null, null));
        Appointment? saved = null;
        _appointmentsWrite.Setup(r => r.AddAsync(It.IsAny<Appointment>(), It.IsAny<CancellationToken>()))
            .Callback<Appointment, CancellationToken>((a, _) => saved = a);

        var result = await handler.Handle(
            new CreateAppointmentCommand(cid, Guid.NewGuid(), when, AppointmentType.Examination, OverrideReason: "Çift randevu, sahip iki hayvanla geliyor"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.Error.Message);
        saved!.OverriddenRules.Should().Be(AppointmentRuleOverrides.ClinicTimeConflict);

        var nextDay = await handler.Handle(
            new CreateAppointmentCommand(cid, Guid.NewGuid(), MondayUtc(20, 30), AppointmentType.Examination, DurationMinutes: 60,
                OverrideReason: "Gece acili"),
            CancellationToken.None);
        nextDay.Error.Code.Should().Be("Appointments.OutsideWorkingHours", "tek yerel gün kuralı aşılamaz");
        nextDay.Error.Extensions.Should().BeNull();
    }
}
