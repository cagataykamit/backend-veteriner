using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Application.Visits.Queries.GetOpenItemFollowUps;
using Backend.Veteriner.Application.Visits.ReadModels;
using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Users;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Visits;

/// <summary>Bugün "Tekrar ara" listesi (OPEN_ITEMS_API_CONTRACT.md madde 11): özetle aynı gün ve klinik; müşteri okuma izni ister.</summary>
public sealed class GetOpenItemFollowUpsQueryHandlerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _clinicId = Guid.NewGuid();
    private readonly Guid _authorId = Guid.NewGuid();
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IClinicContext> _clinicContext = new();
    private readonly Mock<IClinicReadScopeResolver> _scopeResolver = ClinicReadScopeResolverMock.Default();
    private readonly Mock<IVisitOpenItemsReader> _openItems = new();
    private readonly Mock<ICurrentUserPermissionChecker> _permissions = new();
    private readonly Mock<IReadRepository<User>> _users = new();
    private OpenItemsSummaryRequest? _window;

    public GetOpenItemFollowUpsQueryHandlerTests()
    {
        _tenantContext.SetupGet(t => t.TenantId).Returns(_tenantId);
        _permissions.Setup(p => p.HasPermission(PermissionCatalog.Clients.Read)).Returns(true);
        _users.Setup(r => r.ListAsync(It.IsAny<ISpecification<User, ClientContactNoteUser>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ClientContactNoteUser(_authorId, "Dr. Ece Tuna", null)]);
        _openItems.Setup(r => r.ListDueFollowUpsAsync(It.IsAny<OpenItemsSummaryRequest>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback((OpenItemsSummaryRequest w, int _, int _, CancellationToken _) => _window = w)
            .ReturnsAsync(new OpenItemFollowUpsReadResult(1, [
                new OpenItemFollowUpRow(Guid.NewGuid(), Guid.NewGuid(), "Ayşe Yılmaz", "0532 000 00 00", null, null, ClientContactChannel.Phone,
                    "Aradım, açmadı", VisitHandlerTestSupport.FixedNowUtc.AddDays(-1),
                    OperationDayBounds.ToLocalDate(VisitHandlerTestSupport.FixedNowUtc), _authorId),
            ]));
    }

    private GetOpenItemFollowUpsQueryHandler CreateHandler()
        => new(_tenantContext.Object, _clinicContext.Object, _scopeResolver.Object, _openItems.Object, _permissions.Object, _users.Object,
            VisitHandlerTestSupport.FixedClock);

    [Fact]
    public async Task Handle_Should_List_Due_Notes_Of_Today_With_Author()
    {
        var result = await CreateHandler().Handle(new GetOpenItemFollowUpsQuery(_clinicId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalCount.Should().Be(1);
        result.Value.Items.Should().ContainSingle().Which.CreatedByName.Should().Be("Dr. Ece Tuna");
        _window!.Scope.ClinicId.Should().Be(_clinicId);
        _window.FollowUpDueOn.Should().Be(OperationDayBounds.ToLocalDate(VisitHandlerTestSupport.FixedNowUtc));
    }

    [Fact]
    public async Task Handle_Should_Forbid_Without_Clients_Read()
    {
        _permissions.Setup(p => p.HasPermission(PermissionCatalog.Clients.Read)).Returns(false);

        var result = await CreateHandler().Handle(new GetOpenItemFollowUpsQuery(_clinicId), CancellationToken.None);

        result.Error.Code.Should().Be("Visits.OpenItemsForbidden");
        _openItems.Verify(r => r.ListDueFollowUpsAsync(
            It.IsAny<OpenItemsSummaryRequest>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_Should_Return_AccessDenied_When_Clinic_Not_Assigned()
    {
        _scopeResolver.SetupAccessDenied();

        var result = await CreateHandler().Handle(new GetOpenItemFollowUpsQuery(_clinicId), CancellationToken.None);

        result.Error.Code.Should().Be("Clinics.AccessDenied");
    }

    [Fact]
    public async Task Handle_Should_Require_Clinic()
    {
        var result = await CreateHandler().Handle(new GetOpenItemFollowUpsQuery(null), CancellationToken.None);

        result.Error.Code.Should().Be("Visits.ClinicScopeRequired");
    }
}
