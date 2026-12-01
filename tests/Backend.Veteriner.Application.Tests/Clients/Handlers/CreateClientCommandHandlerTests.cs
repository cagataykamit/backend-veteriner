using Backend.Veteriner.Application.Clients.Commands.Create;
using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Clients.Handlers;

public sealed class CreateClientCommandHandlerTests
{
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IReadRepository<Tenant>> _tenantsRead = new();
    private readonly Mock<IReadRepository<Client>> _clientsRead = new();
    private readonly Mock<IRepository<Client>> _clientsWrite = new();
    private readonly Mock<IClientIntegrationEventOutbox> _eventOutbox = new();

    private CreateClientCommandHandler CreateHandler(ITrialQuotaGuard? quota = null)
        => new(_tenantContext.Object, _tenantsRead.Object, _clientsRead.Object, _clientsWrite.Object, _eventOutbox.Object, TimeProvider.System, quota ?? TrialQuotaGuardStub.Open, Mock.Of<IClientContext>());

    private static void AlignTenantId(Tenant tenant, Guid id)
        => typeof(Tenant).GetProperty(nameof(Tenant.Id))!.SetValue(tenant, id);

    [Fact]
    public async Task Handle_Should_ReturnTrialQuota_When_Trial_Client_Quota_Full()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var result = await CreateHandler(TrialQuotaGuardStub.Full)
            .Handle(new CreateClientCommand("Ali Veli", Phone: "05321111111"), CancellationToken.None);

        result.Error.Code.Should().Be(TrialLimits.ClientQuotaExceededCode);
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_Pass_Import_Origin_To_Quota_Guard()
    {
        // Kullanıcı kararı 2026-11-30: içe aktarmanın açtığı müşteri deneme kotasına bakmaz; kararı TrialQuotaGuard verir.
        var tid = Guid.NewGuid();
        var tenant = new Tenant("A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        var quota = new Mock<ITrialQuotaGuard>();
        quota.Setup(q => q.EnsureCanAddClientAsync(tid, It.IsAny<CancellationToken>(), true)).ReturnsAsync(Domain.Shared.Result.Success());
        quota.Setup(q => q.EnsureCanAddClientAsync(tid, It.IsAny<CancellationToken>(), false))
            .ReturnsAsync(Domain.Shared.Result.Failure(TrialLimits.ClientQuotaExceeded()));

        var manual = await CreateHandler(quota.Object).Handle(new CreateClientCommand("Ali Veli", Phone: "05321111111"), CancellationToken.None);
        await CreateHandler(quota.Object).Handle(new CreateClientCommand("Ayşe Veli", Phone: "05321111112") { FromImport = true }, CancellationToken.None);

        manual.Error.Code.Should().Be(TrialLimits.ClientQuotaExceededCode);
        quota.Verify(q => q.EnsureCanAddClientAsync(tid, It.IsAny<CancellationToken>(), true), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantContextMissing()
    {
        var handler = CreateHandler();
        var cmd = new CreateClientCommand("Ali Veli", null);

        _tenantContext.SetupGet(t => t.TenantId).Returns((Guid?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.ContextMissing");
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantNotFound()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ali Veli", null);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Tenant?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.NotFound");
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_TenantInactive()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ali Veli", Phone: "05321111111");

        var tenant = new Tenant("A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        tenant.Deactivate();

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Tenants.TenantInactive");
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_CreateClient_When_SameEmailAndPhoneButDifferentFullName()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ayşe Yılmaz", Email: "Ayse@Example.com", Phone: "0532 123 45 67");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_DuplicateFullNameAndEmail_EvenWhenPhoneDiffers()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ahmet Yılmaz", Email: "a@x.com", Phone: "05329999999");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var existing = new Client(tid, "Ahmet Yılmaz", DateTime.UtcNow, phone: null, email: "a@x.com");
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Clients.DuplicateClient");
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_ReturnFailure_When_DuplicateFullNameAndPhone_EvenWhenEmailDiffers()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ahmet Yılmaz", Email: "baska@x.com", Phone: "05321111111");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        var existing = new Client(tid, "Ahmet Yılmaz", DateTime.UtcNow, "05321111111", email: "a@x.com");
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Clients.DuplicateClient");
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_CreateClient_When_SameEmailButDifferentNameAndDifferentPhone()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Başka İsim", Email: "pay@example.com", Phone: "05321112233");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_CreateClient_When_SamePhoneButDifferentFullNameAndDifferentEmail()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Yeni Kişi", Email: "baska@example.com", Phone: "05321234567");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_CreateClient_When_SameEmailSamePhoneButDifferentFullName()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Ayşe Yılmaz", Email: "aile@x.com", Phone: "05325554433");

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndEmailSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);
        _clientsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ClientByTenantNormalizedFullNameAndPhoneSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Client?)null);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _clientsWrite.Verify(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_CreateClient_When_Valid()
    {
        var handler = CreateHandler();
        var tid = Guid.NewGuid();
        var cmd = new CreateClientCommand("Mehmet Demir", null);

        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);

        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);

        Client? captured = null;
        _clientsWrite.Setup(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()))
            .Callback<Client, CancellationToken>((c, _) => captured = c);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var created = result.Value!;
        created.Id.Should().NotBeEmpty();
        created.FullName.Should().Be("Mehmet Demir");
        captured.Should().NotBeNull();
        captured!.TenantId.Should().Be(tid);
        captured.FullName.Should().Be("Mehmet Demir");
        captured.Phone.Should().BeNull();
        captured.PreferredContactChannel.Should().Be(ContactChannel.None);
        captured.RemindersOptedOut.Should().BeFalse();

        _clientsWrite.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_Should_Store_ContactPreferences_When_Given()
    {
        var tid = Guid.NewGuid();
        var tenant = new Tenant("Klinik A.Ş.", DateTime.UtcNow);
        AlignTenantId(tenant, tid);
        _tenantContext.SetupGet(t => t.TenantId).Returns(tid);
        _tenantsRead.Setup(r => r.FirstOrDefaultAsync(It.IsAny<TenantByIdSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
        Client? captured = null;
        _clientsWrite.Setup(r => r.AddAsync(It.IsAny<Client>(), It.IsAny<CancellationToken>()))
            .Callback<Client, CancellationToken>((c, _) => captured = c);

        var result = await CreateHandler().Handle(
            new CreateClientCommand("Mehmet Demir", PreferredContactChannel: ContactChannel.WhatsApp, RemindersOptedOut: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        captured!.PreferredContactChannel.Should().Be(ContactChannel.WhatsApp);
        captured.RemindersOptedOut.Should().BeTrue();
    }
}
