using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Vaccinations;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Vaccinations;

/// <summary>Çıktı imzası için aşıyı yapan ve reçeteyi yazan kullanıcı; eski kayıtlarda boş kalır.</summary>
public sealed class VaccinationAdministeredByTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private static Vaccination New(VaccinationStatus status)
        => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Kuduz", status,
            status == VaccinationStatus.Applied ? Now.AddHours(-1) : null,
            status == VaccinationStatus.Scheduled ? Now.AddDays(10) : null,
            null, Now);

    [Fact]
    public void Applied_vaccination_records_who_administered()
    {
        var v = New(VaccinationStatus.Applied);
        var vet = Guid.NewGuid();

        v.RecordAdministeredBy(vet);

        v.AdministeredByUserId.Should().Be(vet);
    }

    [Fact]
    public void Scheduled_vaccination_has_no_administrator()
    {
        var v = New(VaccinationStatus.Scheduled);

        v.RecordAdministeredBy(Guid.NewGuid());

        v.AdministeredByUserId.Should().BeNull();
    }

    [Fact]
    public void Scheduled_then_applied_records_the_user_who_applied()
    {
        var v = New(VaccinationStatus.Scheduled);
        v.RecordAdministeredBy(Guid.NewGuid());
        var vet = Guid.NewGuid();

        v.UpdateDetails(v.PetId, v.ClinicId, null, v.VaccineDefinitionId!.Value, v.VaccineName, VaccinationStatus.Applied,
            Now.AddHours(-1), null, null, Now).IsSuccess.Should().BeTrue();
        v.RecordAdministeredBy(vet);

        v.AdministeredByUserId.Should().Be(vet);
    }

    [Fact]
    public void Later_edit_by_someone_else_does_not_change_administrator()
    {
        var v = New(VaccinationStatus.Applied);
        var vet = Guid.NewGuid();
        v.RecordAdministeredBy(vet);

        v.RecordAdministeredBy(Guid.NewGuid());

        v.AdministeredByUserId.Should().Be(vet);
    }

    [Fact]
    public void Prescription_keeps_prescriber_and_is_empty_when_not_given()
    {
        var vet = Guid.NewGuid();

        var withPrescriber = new Prescription(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, Now, "Reçete", "İçerik", null, null, Now, vet);
        var legacy = new Prescription(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, Now, "Reçete", "İçerik", null, null, Now);

        withPrescriber.PrescribedByUserId.Should().Be(vet);
        legacy.PrescribedByUserId.Should().BeNull();
    }
}
