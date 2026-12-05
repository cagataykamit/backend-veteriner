using Backend.Veteriner.Domain.Administrations;
using Mediator;
using Backend.Veteriner.Application.Tests;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Vaccinations.Commands.Create;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.VaccineDefinitions.Specs;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Vaccinations.Handlers;

public sealed class CreateVaccinationCommandHandlerTests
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
    private readonly Mock<IRepository<Vaccination>> _vaccinationsWrite = new();

    public CreateVaccinationCommandHandlerTests()
    {
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestDefinition);
    }

    private CreateVaccinationCommandHandler CreateHandler(IClinicReadScopeResolver? resolver = null)
        => new(
            _tenantContext.Object,
            _clinicContext.Object,
            resolver ?? _scopeResolver.Object,
            _tenants.Object,
            _clinics.Object,
            _pets.Object,
            _examinations.Object,
            _definitions.Object,
            new Mock<IReadRepository<Vaccination>>().Object,
            _vaccinationsWrite.Object,
            new Mock<IReadRepository<Administration>>().Object,
            new Mock<ISender>().Object,
            new Mock<IClientContext>().Object,
            TimeProvider.System);

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantContextMissing()
    {
        _tenantContext.SetupGet(t => t.TenantId).Returns((Guid?)null);
        var cmd = new CreateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.ContextMissing");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ProductGiven_And_Status_NotApplied()
    {
        _tenantContext.SetupGet(t => t.TenantId).Returns(Guid.NewGuid());
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        var cmd = new CreateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null,
            ProductId: Guid.NewGuid());

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ProductRequiresAppliedStatus");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ClinicNotFound()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Clinic?)null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Clinics.NotFound");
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

        var cmd = new CreateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.TenantInactive");
        _clinics.Verify(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_RequestClinic_Differs_From_ActiveClinicContext()
    {
        var tid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _clinicContext.SetupGet(c => c.ClinicId).Returns(Guid.NewGuid());
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));

        var cmd = new CreateVaccinationCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ClinicContextMismatch");
        _clinics.Verify(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_PetNotFound()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            Guid.NewGuid(),
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pet?)null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ExaminationNotInTenant()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var eid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            eid,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Examination?)null);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Examinations.NotFound");
        _vaccinationsWrite.Verify(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ExaminationPetClinicMismatch()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var eid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            eid,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);
        var wrongExam = new Examination(
            tid,
            Guid.NewGuid(),
            pid,
            null,
            DateTime.UtcNow.AddHours(-1),
            "Şikayet",
            "Bulgu",
            null,
            null,
            DateTime.UtcNow);
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(wrongExam);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ExaminationPetClinicMismatch");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ExaminationPetDoesNotMatch()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var eid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            eid,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);
        var wrongExam = new Examination(
            tid,
            cid,
            Guid.NewGuid(),
            null,
            DateTime.UtcNow.AddHours(-1),
            "Şikayet",
            "Bulgu",
            null,
            null,
            DateTime.UtcNow);
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(wrongExam);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ExaminationPetClinicMismatch");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ScheduledWithoutDue()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledRequiresDueAt");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ScheduledWithDueInPast()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(-1),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledDueAtMustNotBePast");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ScheduledWithAppliedAt()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            DateTime.UtcNow.AddHours(-1),
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledMustNotHaveAppliedAt");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedWithoutAppliedAt()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            null,
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.AppliedRequiresAppliedAt");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_CancelledWithAppliedAt()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Cancelled,
            DateTime.UtcNow.AddHours(-1),
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.CancelledMustNotHaveAppliedAt");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedTooFarInPast()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            DateTime.UtcNow.AddDays(-30),
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.AppliedTooFarInPast");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedTooFarInFuture()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            DateTime.UtcNow.AddYears(3),
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.AppliedAtMustNotBeFuture");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedAtInNearFuture()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            DateTime.UtcNow.AddHours(2),
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.AppliedAtMustNotBeFuture");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_DueTooFarInPast()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddYears(-11),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.ScheduledDueAtMustNotBePast");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_DueTooFarInFuture()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddYears(6),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.DueTooFarInFuture");
    }

    [Fact]
    public async Task Handle_Should_CreateScheduled_When_Valid()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var due = DateTime.UtcNow.AddDays(14);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            due,
            "  not  ");

        SetupTenantClinicPet(tid, cid, pid);

        Vaccination? captured = null;
        _vaccinationsWrite.Setup(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()))
            .Callback<Vaccination, CancellationToken>((v, _) => captured = v);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Status.Should().Be(VaccinationStatus.Scheduled);
        captured.VaccineName.Should().Be("Karma aşı");
        captured.Notes.Should().Be("not");
        captured.AppliedAtUtc.Should().BeNull();
        captured.DueAtUtc.Should().NotBeNull();
        _vaccinationsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_AppliedWithDueNotAfterAppliedAt()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var applied = DateTime.UtcNow.AddDays(-5);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            applied,
            applied,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Vaccinations.DueAtMustBeAfterAppliedAt");
    }

    [Fact]
    public async Task Handle_Should_CreateApplied_WithNextDueAfterApplied_When_Valid()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var applied = DateTime.UtcNow.AddDays(-3);
        var nextDue = applied.AddDays(30);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            applied,
            nextDue,
            null);

        SetupTenantClinicPet(tid, cid, pid);

        Vaccination? captured = null;
        _vaccinationsWrite.Setup(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()))
            .Callback<Vaccination, CancellationToken>((v, _) => captured = v);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured!.AppliedAtUtc.Should().NotBeNull();
        captured.DueAtUtc.Should().Be(nextDue);
    }

    [Fact]
    public async Task Handle_Should_CreateApplied_WithExamination_When_Valid()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var eid = Guid.NewGuid();
        var applied = DateTime.UtcNow.AddHours(-3);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            eid,
            TestDefinition.Id,
            VaccinationStatus.Applied,
            applied,
            null,
            null);

        SetupTenantClinicPet(tid, cid, pid);
        var exam = new Examination(
            tid,
            cid,
            pid,
            null,
            DateTime.UtcNow.AddHours(-4),
            "Şikayet",
            "Bulgu",
            null,
            null,
            DateTime.UtcNow);
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(exam);

        Vaccination? captured = null;
        _vaccinationsWrite.Setup(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()))
            .Callback<Vaccination, CancellationToken>((v, _) => captured = v);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured!.ExaminationId.Should().Be(eid, "komutta verilen muayene kimliği saklanır");
        captured.Status.Should().Be(VaccinationStatus.Applied);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_VaccineDefinitionNotFound()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((VaccineDefinition?)null);

        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("VaccineDefinitions.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_VaccineDefinitionInactive()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var inactive = VaccineDefinition.CreateGlobal("INACT", "Pasif", DateTime.UtcNow);
        inactive.Deactivate(DateTime.UtcNow);
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(inactive);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            inactive.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("VaccineDefinitions.Inactive");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_VaccineDefinitionWrongTenant()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var otherTenantDef = VaccineDefinition.CreateTenant(Guid.NewGuid(), "OT", "Başka kiracı", DateTime.UtcNow);
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(otherTenantDef);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            otherTenantDef.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("VaccineDefinitions.NotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_VaccineDefinitionSpeciesMismatch()
    {
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var dogOnly = VaccineDefinition.CreateTenant(tid, "DOGONLY", "Köpek aşısı", DateTime.UtcNow, speciesId: TestSpeciesIds.Dog);
        _definitions.Setup(r => r.FirstOrDefaultAsync(It.IsAny<VaccineDefinitionByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(dogOnly);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            null,
            dogOnly.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);

        var result = await CreateHandler().Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("VaccineDefinitions.InvalidSpecies");
    }

    private void SetupTenantClinicPet(Guid tid, Guid cid, Guid pid)
    {
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Tenant("A", DateTime.UtcNow));
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClinicByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Clinic(tid, "K", "İstanbul"));
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, Guid.NewGuid(), "P", TestSpeciesIds.Cat, null, null));
    }

    [Fact]
    public async Task Handle_Should_RequireReason_And_MarkLateEntry_When_ExaminationFinalized()
    {
        // ADR-043 AK-6 (ADR-013 Ek 2): kesinleşmiş muayeneye aşı (ürünsüz de) gerekçeyle "sonradan eklendi" olarak yazılır.
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var pid = Guid.NewGuid();
        var eid = Guid.NewGuid();
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        var cmd = new CreateVaccinationCommand(
            cid,
            pid,
            eid,
            TestDefinition.Id,
            VaccinationStatus.Scheduled,
            null,
            DateTime.UtcNow.AddDays(7),
            null);

        SetupTenantClinicPet(tid, cid, pid);
        var exam = new Examination(tid, cid, pid, null, DateTime.UtcNow.AddHours(-1), "Şikayet", "Bulgu", null, null, DateTime.UtcNow);
        exam.Finalize(Guid.NewGuid(), DateTime.UtcNow).IsSuccess.Should().BeTrue();
        _examinations.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ExaminationByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(exam);

        var withoutReason = await CreateHandler().Handle(cmd, CancellationToken.None);

        withoutReason.IsSuccess.Should().BeFalse();
        withoutReason.Error.Code.Should().Be(Vaccination.LateEntryReasonRequiredCode);
        _vaccinationsWrite.Verify(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()), Times.Never);

        Vaccination? added = null;
        _vaccinationsWrite.Setup(r => r.AddAsync(It.IsAny<Vaccination>(), It.IsAny<CancellationToken>()))
            .Callback<Vaccination, CancellationToken>((v, _) => added = v)
            .ReturnsAsync((Vaccination v, CancellationToken _) => v);

        var withReason = await CreateHandler().Handle(cmd with { LateEntryReason = "Sahip sonradan getirdi" }, CancellationToken.None);

        withReason.IsSuccess.Should().BeTrue();
        added!.AddedAfterFinalization.Should().BeTrue();
        added.LateEntryReason.Should().Be("Sahip sonradan getirdi");
    }
}
