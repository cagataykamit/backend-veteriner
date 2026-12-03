using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Invites;
using Backend.Veteriner.Application.Tests.Tenants;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Tenants;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Moq;

namespace Backend.Veteriner.Application.Tests.OwnerPortal;

/// <summary>
/// Toplu portal daveti (PORTAL_API_CONTRACT §4.5, kullanıcı kararı 2026-12-03): yalnız hiç davet almamış müşteriye gider; daha önce
/// davet edilmiş (bekleyen, süresi dolmuş, iptal) ya da bağlanmış, KVKK Ret ve e-postasız müşteri atlanır; tekrar çalıştırılabilir; bir
/// istekte en çok 200 davet.
/// </summary>
public sealed class BulkPortalInviteHandlerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly OwnerPortalTestFixture _f = new();
    private readonly Tenant _tenant = new("Kiracı", DateTime.UtcNow);
    private readonly Clinic _clinic;
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IClientContext> _clientContext = new();
    private readonly Mock<IClinicContext> _clinicContext = new();
    private readonly Mock<IReadRepository<Tenant>> _tenants = new();
    private readonly Mock<IReadRepository<Client>> _clients = new();
    private readonly Mock<IReadRepository<Clinic>> _clinics = new();
    private readonly Mock<IReadRepository<OwnerAccountClientLink>> _links = new();
    private readonly Mock<IRepository<OwnerPortalInvite>> _invites = new();
    private readonly Mock<IReadRepository<OwnerPortalInvite>> _inviteHistory = new();
    private readonly Mock<IReadRepository<ClinicPortalSettings>> _portalSettings = new();
    private readonly Mock<IClinicAssignmentAccessGuard> _assignmentGuard = new();
    private readonly Mock<IUserClinicRepository> _userClinics = new();
    private readonly List<Client> _candidates = [];
    private readonly List<Guid> _linkedClientIds = [];
    private readonly List<OwnerPortalInvite> _storedInvites = [];
    private readonly List<OwnerPortalInvite> _added = [];

    public BulkPortalInviteHandlerTests()
    {
        _clinic = new Clinic(_tenant.Id, "Merkez Klinik", "İzmir");

        _tenantContext.SetupGet(t => t.TenantId).Returns(_tenant.Id);
        _clientContext.SetupGet(c => c.UserId).Returns(UserId);
        _clinicContext.SetupGet(c => c.ClinicId).Returns(_clinic.Id);
        _tenants.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Tenant>>(), It.IsAny<CancellationToken>())).ReturnsAsync(_tenant);
        _clinics.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Clinic>>(), It.IsAny<CancellationToken>())).ReturnsAsync(_clinic);
        _clients.Setup(r => r.ListAsync(It.IsAny<ISpecification<Client>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _candidates.ToList());
        _links.Setup(r => r.ListAsync(It.IsAny<ISpecification<OwnerAccountClientLink, Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _linkedClientIds.ToList());
        _inviteHistory.Setup(r => r.ListAsync(It.IsAny<ISpecification<OwnerPortalInvite, Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _storedInvites.Select(i => i.ClientId).ToList());
        _invites.Setup(r => r.AddAsync(It.IsAny<OwnerPortalInvite>(), It.IsAny<CancellationToken>()))
            .Callback<OwnerPortalInvite, CancellationToken>((i, _) => _added.Add(i))
            .ReturnsAsync((OwnerPortalInvite i, CancellationToken _) => i);
        _invites.Setup(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => { _storedInvites.AddRange(_added.Except(_storedInvites)); })
            .ReturnsAsync(1);
        _assignmentGuard.Setup(g => g.MustApplyAssignedClinicScopeAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(false);
    }

    private (OwnerPortalStaffAccess Staff, OwnerPortalInviteIssuer Issuer, OwnerPortalBulkInvitePlanner Planner) Services()
    {
        var staff = new OwnerPortalStaffAccess(
            _tenantContext.Object, _clientContext.Object, _tenants.Object, _clients.Object, _assignmentGuard.Object, _userClinics.Object);
        var issuer = new OwnerPortalInviteIssuer(
            _clinicContext.Object,
            _clinics.Object,
            _links.Object,
            _invites.Object,
            _f.Secrets.Object,
            _f.Hash.Object,
            _f.Email.Object,
            Options.Create(new OwnerPortalOptions { PortalBaseUrl = "https://portal.example.com/" }),
            Options.Create(new AppOptions()),
            staff,
            new ClinicPortalGate(_portalSettings.Object),
            PlanFeatureTestFactory.ForPlan(SubscriptionPlanCode.Basic));
        return (staff, issuer, new OwnerPortalBulkInvitePlanner(_clients.Object, _links.Object, _inviteHistory.Object));
    }

    private SendBulkPortalInvitesCommandHandler SendHandler()
    {
        var (staff, issuer, planner) = Services();
        return new(staff, issuer, planner, _invites.Object, _f.Clock);
    }

    private GetBulkPortalInvitePreviewQueryHandler PreviewHandler()
    {
        var (staff, issuer, planner) = Services();
        return new(staff, issuer, planner);
    }

    private Client AddClient(string name, string? email)
    {
        var client = new Client(_tenant.Id, name, OwnerPortalTestFixture.Now.AddDays(-30), email: email);
        _candidates.Add(client);
        return client;
    }

    private OwnerPortalInvite AddPendingInvite(Client client, DateTime expiresAtUtc)
    {
        var invite = OwnerPortalInvite.CreatePending(
            _tenant.Id, _clinic.Id, client.Id, client.Email!, $"h:{client.Id}", UserId, expiresAtUtc, OwnerPortalTestFixture.Now.AddDays(-8));
        _storedInvites.Add(invite);
        return invite;
    }

    /// <summary>
    /// Örnek kiracı: 1 hiç davet almamış; e-postasız; KVKK Ret; daha önce davet edilmiş 4 müşteri (süresi dolmuş, iptal edilmiş, bekleyen
    /// davet ve portal bağı — bağ kapalı olsa da geçmiştir).
    /// </summary>
    private (Client Fresh, OwnerPortalInvite ExpiredInvite, OwnerPortalInvite UsableInvite) SeedMixedTenant()
    {
        var fresh = AddClient("Ayşe Yılmaz", "ayse@example.com");

        var expired = AddClient("Can Demir", "can@example.com");
        var expiredInvite = AddPendingInvite(expired, OwnerPortalTestFixture.Now.AddMinutes(-1));

        var revoked = AddClient("İptal Müşteri", "iptal@example.com");
        AddPendingInvite(revoked, OwnerPortalTestFixture.Now.AddDays(3)).Revoke(UserId, OwnerPortalTestFixture.Now.AddDays(-1));

        AddClient("E-postasız Müşteri", null);

        var declined = AddClient("Ret Müşteri", "ret@example.com");
        declined.RecordKvkkConsent(KvkkConsentStatus.Declined, null, new DateOnly(2026, 10, 1), UserId, null, null, OwnerPortalTestFixture.Now);

        var linked = AddClient("Bağlı Müşteri", "bagli@example.com");
        _linkedClientIds.Add(linked.Id);

        var waiting = AddClient("Bekleyen Müşteri", "bekleyen@example.com");
        var usableInvite = AddPendingInvite(waiting, OwnerPortalTestFixture.Now.AddDays(3));

        return (fresh, expiredInvite, usableInvite);
    }

    [Fact]
    public async Task Preview_Should_Count_Eligible_And_Skipped_By_Reason()
    {
        SeedMixedTenant();

        var result = await PreviewHandler().Handle(new GetBulkPortalInvitePreviewQuery(_clinic.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.EligibleCount.Should().Be(1);
        result.Value.Skipped.Should().Be(new BulkPortalInviteSkippedDto(EmailMissing: 1, KvkkDeclined: 1, PreviouslyInvited: 4));
        result.Value.MaxPerRequest.Should().Be(OwnerPortalBulkInvitePlanner.MaxPerRequest);
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_Should_Invite_Only_Never_Invited_Clients_And_Leave_Previous_Invites_Untouched()
    {
        var (fresh, expiredInvite, usableInvite) = SeedMixedTenant();

        var result = await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.SentCount.Should().Be(1);
        result.Value.RemainingCount.Should().Be(0);
        _added.Should().ContainSingle(i => i.ClientId == fresh.Id && i.ClinicId == _clinic.Id && i.CreatedByUserId == UserId);
        expiredInvite.Status.Should().Be(OwnerPortalInviteStatus.Pending);
        usableInvite.Status.Should().Be(OwnerPortalInviteStatus.Pending);
        _f.Email.Verify(e => e.SendAsync("ayse@example.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), false), Times.Once);
        _f.Email.Verify(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Once);
    }

    [Fact]
    public async Task Send_Twice_Should_Not_Invite_Same_Client_Again()
    {
        SeedMixedTenant();
        await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);
        _added.Clear();
        _f.Email.Invocations.Clear();

        var second = await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);

        second.Value!.SentCount.Should().Be(0);
        second.Value.Skipped.PreviouslyInvited.Should().Be(5);
        _added.Should().BeEmpty();
        _f.Email.Verify(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Send_Should_Cap_Each_Request_And_Report_Remaining()
    {
        for (var i = 0; i < OwnerPortalBulkInvitePlanner.MaxPerRequest + 5; i++)
            AddClient($"Müşteri {i}", $"musteri{i}@example.com");

        var first = await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);
        var second = await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);

        first.Value!.SentCount.Should().Be(OwnerPortalBulkInvitePlanner.MaxPerRequest);
        first.Value.RemainingCount.Should().Be(5);
        second.Value!.SentCount.Should().Be(5);
        second.Value.RemainingCount.Should().Be(0);
        _added.Select(i => i.ClientId).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Send_Should_Fail_When_Clinic_Portal_Is_Disabled()
    {
        SeedMixedTenant();
        var settings = ClinicPortalSettings.Create(_tenant.Id, _clinic.Id, OwnerPortalTestFixture.Now);
        settings.SetEnabled(false, UserId, OwnerPortalTestFixture.Now);
        _portalSettings.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<ClinicPortalSettings>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);

        var result = await SendHandler().Handle(new SendBulkPortalInvitesCommand(_clinic.Id), CancellationToken.None);

        result.Error.Code.Should().Be(ClinicPortalGate.DisabledCode);
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_Should_Reject_Route_Clinic_That_Differs_From_Context()
    {
        SeedMixedTenant();

        var result = await SendHandler().Handle(new SendBulkPortalInvitesCommand(Guid.NewGuid()), CancellationToken.None);

        result.Error.Code.Should().Be("OwnerPortal.ClinicContextMismatch");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Availability_Should_Report_Disabled_Clinic_Portal_As_Not_Invitable()
    {
        var settings = ClinicPortalSettings.Create(_tenant.Id, _clinic.Id, OwnerPortalTestFixture.Now);
        settings.SetEnabled(false, UserId, OwnerPortalTestFixture.Now);
        _portalSettings.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<ClinicPortalSettings>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var (staff, issuer, _) = Services();

        var disabled = await new GetClinicPortalInviteAvailabilityQueryHandler(staff, issuer)
            .Handle(new GetClinicPortalInviteAvailabilityQuery(_clinic.Id), CancellationToken.None);

        disabled.Value.Should().Be(new ClinicPortalInviteAvailabilityDto(_clinic.Id, false, ClinicPortalGate.DisabledCode));
    }

    [Fact]
    public async Task Availability_Should_Allow_When_Clinic_Portal_Is_Open()
    {
        var (staff, issuer, _) = Services();

        var result = await new GetClinicPortalInviteAvailabilityQueryHandler(staff, issuer)
            .Handle(new GetClinicPortalInviteAvailabilityQuery(_clinic.Id), CancellationToken.None);

        result.Value.Should().Be(new ClinicPortalInviteAvailabilityDto(_clinic.Id, true, null));
    }
}
