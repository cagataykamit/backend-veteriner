using Backend.Veteriner.Domain.Administrations;
using Ardalis.Specification;
using Backend.Veteriner.Application.Tests;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.VaccineDefinitions.Specs;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Application.Vaccinations.Commands.Update;
using Backend.Veteriner.Application.Vaccinations.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Vaccinations.Handlers;

public sealed class UpdateVaccinationCommandHandlerTests
{
    private static readonly VaccineDefinition TestDefinition = VaccineDefinition.CreateGlobal("TSTX", "Karma aşı", DateTime.UtcNow);

    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IClinicContext> _clinicContext = new();
    private readonly Mock<IClinicReadScopeResolver> _scopeResolver = ClinicReadScopeResolverMock.Default();
    private readonly Mock<IReadRepository<Tenant>> _tenants = new();
    private readonly Mock<IReadRepository<Clinic>> _clinics = new();
    private readonly Mock<IReadRepository<Pet>> _pets = new();
    private readonly Mock<IReadRepository<Examination>> _examinations = new();
    private readonly Mock<IReadRepository<VaccineDefinition>> _definitions = new();
    private readonly Mock<IReadRepository<Vaccination>> _vaccinationsRead = new();
    private readonly Mock<IRepository<Vaccination>> _vaccinationsWrite = new();

    public UpdateVaccinationCommandHandlerTests()
    {
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestDefinition);
    }

    private UpdateVaccinationCommandHandler CreateHandler(IClinicReadScopeResolver? resolver = null)
        => new(
            _tenantContext.Object,
            _clinicContext.Object,
            resolver ?? _scopeResolver.Object,
            _tenants.Object,
            _clinics.Object,
            _pets.Object,
            _examinations.Object,
            _definitions.Object,
            _vaccinationsRead.Object,
            _vaccinationsWrite.Object,
            new Mock<IReadRepository<Administration>>().Object,
            new Mock<IClientContext>().Object,
            TimeProvider.System);

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantContextMissing()
    {
        _tenantContext.SetupGet(t => t.TenantId).Returns((Guid?)null);
        var cmd = new UpdateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(3),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.ContextMissing");
        _vaccinationsRead.Verify(
            r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Vaccination>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_VaccinationNotFound()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Vaccination?)null);

        var cmd = new UpdateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(3),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.NotFound");
        _vaccinationsWrite.Verify(r => r.UpdateAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantInactive()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("A", DateTime.UtcNow);
        tenant.Deactivate();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var cmd = new UpdateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(3),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.TenantInactive");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_RequestClinic_Differs_From_ActiveClinicContext()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinicContext.SetupGet(c => c.ClinicId).Returns(Guid.NewGuid());
        var cmd = new UpdateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(3),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ClinicContextMismatch");
        _vaccinationsRead.Verify(
            r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Vaccination>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ClinicNotFound()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Clinic?)null);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Clinics.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_PetNotFound()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pet?)null);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ExaminationNotFound()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Examination?)null);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            Guid.NewGuid(),
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Examinations.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ExaminationPetClinicMismatch()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();
        var examinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Examination(
                tid,
                Guid.NewGuid(),
                Guid.NewGuid(),
                null,
                DateTime.UtcNow.AddHours(-1),
                "Şikayet",
                "Bulgu",
                null,
                null,
                DateTime.UtcNow));

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            examinationId,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ExaminationPetClinicMismatch");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_StatusDateRuleViolated()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            DateTime.UtcNow.AddHours(-2),
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledMustNotHaveAppliedAt");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedTooFarInFuture()
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            DateTime.UtcNow.AddYears(3),
            null,
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.AppliedAtMustNotBeFuture");
    }

    [Fact]
    public async Task Handle_Should_Update_When_Valid()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var vid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _clinicContext.SetupGet(c => c.ClinicId).Returns(cid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));

        var due = DateTime.UtcNow.AddDays(5);
        var oldDefinitionId = Guid.NewGuid();
        var existing = new Vaccination(
            tid,
            pid,
            cid,
            null,
            oldDefinitionId,
            "Eski",
            VaccinationStatus.Scheduled,
            null,
            due,
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vid);

        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var cmd = new UpdateVaccinationCommand(
            vid,
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            due,
            "not",
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        existing.VaccineName.Should().Be(TestDefinition.Name);
        existing.Notes.Should().Be("not");
        _vaccinationsWrite.Verify(r => r.UpdateAsync(existing, It.IsAny<CancellationToken>()), Times.Once);
        _vaccinationsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_UpdateScheduled_ClearingDue()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var vid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _clinicContext.SetupGet(c => c.ClinicId).Returns(cid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));

        var due = DateTime.UtcNow.AddDays(5);
        var existing = new Vaccination(
            tid,
            pid,
            cid,
            null,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            due,
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vid);

        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var cmd = new UpdateVaccinationCommand(
            vid,
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            null,
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledRequiresDueAt");
        _vaccinationsWrite.Verify(r => r.UpdateAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_Should_ReturnFailure_When_ExaminationFinalized(bool targetExamination)
    {
        var tid = Guid.NewGuid();
        var clinicId = Guid.NewGuid();
        var petId = Guid.NewGuid();
        var vaccinationId = Guid.NewGuid();
        var examinationId = Guid.NewGuid();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        // targetExamination: kayıt kesinleşmiş muayeneye taşınmak isteniyor; aksi: kayıt kesinleşmiş muayeneden ayrılmak isteniyor.
        var existing = new Vaccination(
            tid,
            petId,
            clinicId,
            targetExamination ? null : examinationId,
            TestDefinition.Id,
            TestDefinition.Name,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(5),
            null,
            DateTime.UtcNow);
        typeof(Vaccination).GetProperty(nameof(Vaccination.Id))!.SetValue(existing, vaccinationId);
        _vaccinationsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccinationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));

        var exam = new Examination(tid, clinicId, petId, null, DateTime.UtcNow.AddHours(-1), "Şikayet", "Bulgu", null, null, DateTime.UtcNow);
        exam.Finalize(Guid.NewGuid(), DateTime.UtcNow).IsSuccess.Should().BeTrue();
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(exam);

        var cmd = new UpdateVaccinationCommand(
            vaccinationId,
            clinicId,
            petId,
            targetExamination ? examinationId : null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            RowVersion: "AAAAAAAAB9E=");

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Examinations.Finalized");
        existing.ExaminationId.Should().Be(targetExamination ? null : examinationId);
        _vaccinationsWrite.Verify(r => r.UpdateAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()), Times.Never);
        _vaccinationsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
