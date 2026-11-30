using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Contracts;
using Backend.Veteriner.Application.OwnerPortal.Queries.GetPortalPetVaccinations;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Tests.Tenants;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.OwnerPortal;

/// <summary>
/// Portal aşı ucu: ADR-028 gün bazlı gecikme (İstanbul günü, <c>VaccinationDueRule</c>), vefat eden hayvanda yaklaşan/gecikmiş
/// liste yok, uygulanan kayıt geçmişte (iptal edileni spec düşürür: <c>PortalVaccinationsForPetSpecTests</c>), sahiplik dışı hayvan <c>Portal.Pets.NotFound</c>.
/// </summary>
public sealed class GetPortalPetVaccinationsQueryHandlerTests
{
    private readonly Tenant _tenant = new("Portal Kiracı", DateTime.UtcNow);
    private readonly OwnerAccount _account = OwnerAccount.Create("ayse@example.com", "Ayşe", OwnerPortalTestFixture.Now);
    private readonly Guid _clientId = Guid.NewGuid();
    private readonly OwnerAccountClientLink _link;
    private readonly Mock<IReadRepository<Pet>> _pets = new();
    private readonly Mock<IReadRepository<Vaccination>> _vaccinations = new();
    private readonly List<PortalVaccinationRow> _rows = [];
    private Pet? _pet;

    public GetPortalPetVaccinationsQueryHandlerTests()
    {
        _link = OwnerAccountClientLink.Create(_account.Id, _tenant.Id, Guid.NewGuid(), _clientId, Guid.NewGuid(), OwnerPortalTestFixture.Now);
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Pet>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _pet);
        _vaccinations.Setup(r => r.ListAsync(It.IsAny<ISpecification<Vaccination, PortalVaccinationRow>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _rows.ToList());
    }

    private GetPortalPetVaccinationsQueryHandler Handler(DateTime utcNow)
    {
        var accounts = new Mock<IReadRepository<OwnerAccount>>();
        accounts.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<OwnerAccount>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_account);
        var links = new Mock<IReadRepository<OwnerAccountClientLink>>();
        links.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<OwnerAccountClientLink>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_link);
        var tenants = new Mock<IReadRepository<Tenant>>();
        tenants.Setup(r => r.ListAsync(It.IsAny<ISpecification<Tenant>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([_tenant]);

        var access = new OwnerPortalAccess(
            accounts.Object, links.Object, tenants.Object,
            new Mock<IReadRepository<Clinic>>().Object, Mock.Of<ITenantScope>(), new Mock<IReadRepository<Client>>().Object,
            new ClinicPortalGate(new Mock<IReadRepository<ClinicPortalSettings>>().Object),
            PlanFeatureTestFactory.ForPlan(SubscriptionPlanCode.Pro));
        return new GetPortalPetVaccinationsQueryHandler(
            access, _pets.Object, _vaccinations.Object, new OwnerPortalTestFixture.FixedClock(utcNow));
    }

    private Pet GivenPet(bool deceased = false)
    {
        _pet = new Pet(_tenant.Id, _clientId, "Pamuk", Guid.NewGuid());
        if (deceased)
            _pet.SetStatus(PetStatus.Deceased, null, new DateOnly(2026, 10, 1)).IsSuccess.Should().BeTrue();
        return _pet;
    }

    private Guid Scheduled(string name, DateTime? dueAtUtc)
    {
        var id = Guid.NewGuid();
        _rows.Add(new PortalVaccinationRow(id, name, VaccinationStatus.Scheduled, null, dueAtUtc, OwnerPortalTestFixture.Now));
        return id;
    }

    private ValueTask<Result<PortalPetVaccinationsDto>> SendAsync(DateTime utcNow)
        => Handler(utcNow).Handle(new GetPortalPetVaccinationsQuery(_account.Id, _link.Id, _pet?.Id ?? Guid.NewGuid()), CancellationToken.None);

    [Fact]
    public async Task Overdue_Should_Use_Istanbul_Day_Start_Not_Clock_Time()
    {
        GivenPet();
        // 16.10.2026 12:00 İstanbul (UTC+3) → gün başı 15.10.2026 21:00 UTC.
        var now = new DateTime(2026, 10, 16, 9, 0, 0, DateTimeKind.Utc);
        var yesterdayLastSecond = Scheduled("Dün", new DateTime(2026, 10, 15, 20, 59, 59, DateTimeKind.Utc));
        var todayStart = Scheduled("Bugün başı", new DateTime(2026, 10, 15, 21, 0, 0, DateTimeKind.Utc));
        var todayPassedHour = Scheduled("Bugün saati geçmiş", new DateTime(2026, 10, 16, 8, 0, 0, DateTimeKind.Utc));
        var undated = Scheduled("Vadesiz", null);

        var result = await SendAsync(now);

        result.IsSuccess.Should().BeTrue();
        var upcoming = result.Value!.Upcoming;
        upcoming.Select(v => v.VaccinationId).Should().Equal(yesterdayLastSecond, todayStart, todayPassedHour, undated);
        upcoming.Single(v => v.VaccinationId == yesterdayLastSecond).IsOverdue.Should().BeTrue();
        upcoming.Single(v => v.VaccinationId == todayStart).IsOverdue.Should().BeFalse();
        upcoming.Single(v => v.VaccinationId == todayPassedHour).IsOverdue.Should().BeFalse("bugün vadesi olan aşı saati geçse de gecikmiş değildir");
        upcoming.Single(v => v.VaccinationId == undated).IsOverdue.Should().BeFalse();
    }

    [Fact]
    public async Task After_Midnight_In_Istanbul_Previous_Utc_Date_Due_Should_Be_Overdue()
    {
        GivenPet();
        // 16.10.2026 01:30 İstanbul = 15.10.2026 22:30 UTC; 15.10 23:00 İstanbul vadesi artık dünkü gündür.
        var now = new DateTime(2026, 10, 15, 22, 30, 0, DateTimeKind.Utc);
        var id = Scheduled("Karma", new DateTime(2026, 10, 15, 20, 0, 0, DateTimeKind.Utc));

        var result = await SendAsync(now);

        result.Value!.Upcoming.Single(v => v.VaccinationId == id).IsOverdue.Should().BeTrue();
    }

    [Fact]
    public async Task Scheduled_Due_Older_Than_One_Calendar_Month_Should_Also_Be_Listed_As_Overdue()
    {
        GivenPet();
        // Bugün İstanbul 16.10.2026 → gecikmiş penceresi başı İstanbul 16.09.2026 00:00 = 15.09.2026 21:00 UTC (uyarı penceresi; ADR-028 eki: portal veridir, eski vade de görünür).
        var now = new DateTime(2026, 10, 16, 9, 0, 0, DateTimeKind.Utc);
        var firstWindowDay = Scheduled("Pencere başı", new DateTime(2026, 9, 15, 21, 0, 0, DateTimeKind.Utc));
        var minuteOlder = Scheduled("Bir dakika eski", new DateTime(2026, 9, 15, 20, 59, 0, DateTimeKind.Utc));
        var yearOlder = Scheduled("Bir yıl eski", new DateTime(2025, 10, 16, 9, 0, 0, DateTimeKind.Utc));
        var undated = Scheduled("Vadesiz", null);

        var result = await SendAsync(now);

        result.Value!.Upcoming.Select(v => (v.VaccinationId, v.IsOverdue)).Should().BeEquivalentTo(
            [(yearOlder, true), (minuteOlder, true), (firstWindowDay, true), (undated, false)]);
    }

    [Fact]
    public async Task Deceased_Pet_Should_Have_History_But_No_Upcoming_Or_Overdue()
    {
        GivenPet(deceased: true);
        Scheduled("Gecikmiş", new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc));
        var applied = Guid.NewGuid();
        _rows.Add(new PortalVaccinationRow(applied, "Kuduz", VaccinationStatus.Applied, new DateTime(2026, 8, 1, 8, 0, 0, DateTimeKind.Utc), null, OwnerPortalTestFixture.Now));

        var result = await SendAsync(OwnerPortalTestFixture.Now);

        result.Value!.Upcoming.Should().BeEmpty("vefat eden hastanın aşısı ne gecikmiş ne yaklaşan sayılır (ADR-028)");
        result.Value.History.Select(h => h.VaccinationId).Should().Equal(applied);
    }

    [Fact]
    public async Task History_Should_Contain_Applied_Newest_First()
    {
        GivenPet();
        var olderApplied = Guid.NewGuid();
        var newerApplied = Guid.NewGuid();
        _rows.Add(new PortalVaccinationRow(olderApplied, "Kuduz", VaccinationStatus.Applied, new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), null, OwnerPortalTestFixture.Now));
        _rows.Add(new PortalVaccinationRow(newerApplied, "Karma", VaccinationStatus.Applied, new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc), null, OwnerPortalTestFixture.Now));

        var result = await SendAsync(OwnerPortalTestFixture.Now);

        result.Value!.History.Select(h => h.VaccinationId).Should().Equal(newerApplied, olderApplied);
        result.Value.Upcoming.Should().BeEmpty();
    }

    [Fact]
    public async Task Applied_NextDue_Should_Be_Upcoming_Until_Same_Vaccine_Is_Applied_Again()
    {
        GivenPet();
        // Tam test 2026-11-22: FVRCP "Uygulandı" + sonraki 22.12.2026 portalda "Planlanmış aşı yok" diyordu.
        var now = new DateTime(2026, 11, 22, 9, 0, 0, DateTimeKind.Utc);
        var fvrcp = Guid.NewGuid();
        var kuduz = Guid.NewGuid();
        var open = Guid.NewGuid();
        var fulfilled = Guid.NewGuid();
        var again = Guid.NewGuid();
        _rows.Add(new PortalVaccinationRow(open, "FVRCP", VaccinationStatus.Applied, now.AddDays(-1), new DateTime(2026, 12, 22, 7, 30, 0, DateTimeKind.Utc), now, fvrcp));
        _rows.Add(new PortalVaccinationRow(fulfilled, "Kuduz", VaccinationStatus.Applied, now.AddYears(-1), now.AddDays(-5), now, kuduz));
        _rows.Add(new PortalVaccinationRow(again, "Kuduz", VaccinationStatus.Applied, now.AddDays(-2), null, now, kuduz));

        var result = await SendAsync(now);

        var upcoming = result.Value!.Upcoming.Should().ContainSingle().Subject;
        upcoming.VaccinationId.Should().Be(open);
        upcoming.IsOverdue.Should().BeFalse();
        result.Value.History.Should().HaveCount(3);
    }

    [Fact]
    public async Task Planned_Same_Vaccine_Should_Close_NextDue_So_Vaccine_Is_Listed_Once()
    {
        GivenPet();
        // 2026-11-23 kararı: uygulanmış aşının sonraki tarihi + aynı aşının planlı kaydı çift sayılmaz; planlı kayıt kalır.
        var now = new DateTime(2026, 11, 22, 9, 0, 0, DateTimeKind.Utc);
        var kuduz = Guid.NewGuid();
        var nextDue = Guid.NewGuid();
        var planned = Guid.NewGuid();
        _rows.Add(new PortalVaccinationRow(nextDue, "Kuduz", VaccinationStatus.Applied, now.AddYears(-1), now.AddDays(10), now, kuduz));
        _rows.Add(new PortalVaccinationRow(planned, "Kuduz", VaccinationStatus.Scheduled, null, now.AddDays(20), now, kuduz));

        var result = await SendAsync(now);

        result.Value!.Upcoming.Should().ContainSingle().Which.VaccinationId.Should().Be(planned);
    }

    [Fact]
    public async Task Pet_Not_Of_Link_Client_Should_Be_Not_Found()
    {
        _pet = null;

        var result = await SendAsync(OwnerPortalTestFixture.Now);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Portal.Pets.NotFound");
        _vaccinations.Verify(
            r => r.ListAsync(It.IsAny<ISpecification<Vaccination, PortalVaccinationRow>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
