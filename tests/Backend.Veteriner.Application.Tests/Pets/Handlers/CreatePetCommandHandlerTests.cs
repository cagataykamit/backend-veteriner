using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Pets.Commands.Create;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.SpeciesReference.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Pets.Handlers;

public sealed class CreatePetCommandHandlerTests
{
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IReadRepository<Tenant>> _tenantsRead = new();
    private readonly Mock<IReadRepository<TenantSubscription>> _subscriptionsRead = new();
    private readonly Mock<IReadRepository<Client>> _clientsRead = new();
    private readonly Mock<IReadRepository<Species>> _speciesRead = new();
    private readonly Mock<IReadRepository<PetColor>> _colorsRead = new();
    private readonly Mock<IReadRepository<Breed>> _breedsRead = new();
    private readonly Mock<IReadRepository<Pet>> _petsRead = new();
    private readonly Mock<IRepository<Pet>> _petsWrite = new();
    private readonly Mock<IPetIntegrationEventOutbox> _eventOutbox = new();

    private CreatePetCommandHandler CreateHandler()
    {
        _subscriptionsRead
            .Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantSubscriptionByTenantIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TenantSubscription.StartTrial(Guid.NewGuid(), SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));

        var writeEvaluator = new TenantSubscriptionEffectiveWriteEvaluator(_tenantsRead.Object, _subscriptionsRead.Object, TimeProvider.System);

        return new(
            _tenantContext.Object,
            _tenantsRead.Object,
            _clientsRead.Object,
            _speciesRead.Object,
            _colorsRead.Object,
            _breedsRead.Object,
            _petsRead.Object,
            _petsWrite.Object,
            writeEvaluator,
            _eventOutbox.Object,
            TimeProvider.System,
            TrialQuotaGuardStub.Open);
    }

    private static void AlignTenantId(Tenant tenant, Guid id)
        => typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, id);

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantContextMissing()
    {
        var handler = CreateHandler();
        var cmd = new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, null, null);

        _tenantContext.SetupGet(t => t.TenantId).Returns((Guid?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.ContextMissing");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantNotFound()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, null);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Tenant?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.NotFound");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantInactive()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, null);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        tenant.Deactivate();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.TenantInactive");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ClientNotFound()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, null);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Clients.NotFound");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_SpeciesNotFound()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var unknownSpecies = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", unknownSpecies, null, null);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Species?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.SpeciesNotFound");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_SpeciesInactive()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, null);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        var species = new Species("CAT", "Kedi");
        species.Update("CAT", "Kedi", 0, isActive: false);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(species);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.SpeciesNotFound");
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_BirthDateInFuture()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var future = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, future);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));

        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.BirthDateInFuture");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_DuplicatePet()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, "Tekir", null);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));

        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));

        _petsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByClientNameAndSpeciesIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Pet(tid, cid, "pamuk", TestSpeciesIds.Cat, null, null));

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.DuplicatePet");
        _petsWrite.Verify(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_CreatePet_When_Valid()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var birth = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-2));
        var cmd = new CreatePetCommand(
            cid,
            "Pamuk",
            TestSpeciesIds.Cat,
            "Tekir",
            birth,
            null,
            PetGender.Female,
            null,
            4.25m,
            "Sağlıklı, hafif kilo almış.");

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));

        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));

        _petsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByClientNameAndSpeciesIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pet?)null);

        Pet? captured = null;
        _petsWrite.Setup(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()))
            .Callback<Pet, CancellationToken>((p, _) => captured = p);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.TenantId.Should().Be(tid);
        captured.Name.Should().Be("Pamuk");
        captured.SpeciesId.Should().Be(TestSpeciesIds.Cat);
        captured.Breed.Should().Be("Tekir");
        captured.BirthDate.Should().Be(birth);
        captured.Gender.Should().Be(PetGender.Female);
        captured.Weight.Should().Be(4.25m);
        captured.Notes.Should().Be("Sağlıklı, hafif kilo almış.");
        captured.MicrochipNumber.Should().BeNull();
        captured.PassportOrTagNumber.Should().BeNull();
        captured.SpecialProtocolNumber.Should().BeNull();
        captured.IsNeutered.Should().BeNull();
        captured.BirthDateIsApproximate.Should().BeFalse();

        _petsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_CreatePet_WithIdentityFields_When_Provided()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(
            cid,
            "Pamuk",
            TestSpeciesIds.Cat,
            Gender: PetGender.Female,
            MicrochipNumber: " 982000123456789 ",
            PassportOrTagNumber: " TR-12345 ",
            SpecialProtocolNumber: " PROT-001 ",
            IsNeutered: true);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));
        _petsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByClientNameAndSpeciesIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pet?)null);

        Pet? captured = null;
        _petsWrite.Setup(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()))
            .Callback<Pet, CancellationToken>((p, _) => captured = p);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.MicrochipNumber.Should().Be("982000123456789");
        captured.PassportOrTagNumber.Should().Be("TR-12345");
        captured.SpecialProtocolNumber.Should().Be("PROT-001");
        captured.IsNeutered.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_Should_Convert_Approximate_Age_To_First_Of_Month_And_Mark_Approximate()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, ApproximateAgeMonths: 24);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));
        _petsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<PetByClientNameAndSpeciesIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pet?)null);
        Pet? captured = null;
        _petsWrite.Setup(r => r.AddAsync(It.IsAny<Pet>(), It.IsAny<CancellationToken>()))
            .Callback<Pet, CancellationToken>((p, _) => captured = p);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var expected = Pet.BirthDateFromApproximateAge(24, OperationDayBounds.ToLocalDate(DateTime.UtcNow));
        captured!.BirthDate.Should().Be(expected);
        captured.BirthDateIsApproximate.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_ColorNotFound()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var cmd = new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, null, null, null, null, Guid.NewGuid());

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));
        _colorsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Backend.Veteriner.Application.PetColors.Specs.PetColorByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PetColor?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Pets.ColorNotFound");
    }

    [Theory]
    [InlineData(true, "Pets.ColorIsPattern")]
    [InlineData(false, "Pets.PatternIsColor")]
    public async Task Handle_Should_ReturnFailure_When_Coat_Field_Gets_Wrong_Kind(bool patternInColorField, string expectedCode)
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        // Renk alanına desen ya da desen alanına renk satırı gönderilir.
        var cmd = patternInColorField
            ? new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, ColorId: rowId)
            : new CreatePetCommand(cid, "Pamuk", TestSpeciesIds.Cat, PatternId: rowId);
        var row = patternInColorField
            ? new PetColor("TABBY", "Tekir (Tabby)", 101, PetColorKind.Pattern)
            : new PetColor("BLACK", "Siyah", 1);

        var tenant = new Tenant("X", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Client(tid, "Ali", DateTime.UtcNow, null));
        _speciesRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<SpeciesByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Species("CAT", "Kedi"));
        _colorsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Backend.Veteriner.Application.PetColors.Specs.PetColorByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(expectedCode);
    }
}
