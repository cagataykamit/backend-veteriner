using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Application.Visits.Contracts.Dtos;
using Backend.Veteriner.Application.Visits.Queries.GetOpenItemVisits;
using Backend.Veteriner.Application.Visits.ReadModels;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Users;
using Mediator;

namespace Backend.Veteriner.Application.Visits.Queries.GetOpenItemFollowUps;

/// <summary>Bugün "Tekrar ara" çipinin arkasındaki notlar (docs/OPEN_ITEMS_API_CONTRACT.md madde 11).</summary>
/// <param name="ClinicId">Klinik bağlamı yoksa zorunlu.</param>
public sealed record GetOpenItemFollowUpsQuery(
    Guid? ClinicId,
    int Page = 1,
    int PageSize = GetOpenItemVisitsQueryHandler.DefaultPageSize) : IRequest<Result<OpenItemFollowUpsDto>>;

/// <summary>
/// Klinik kapsamı ve gün Bugün özetiyle aynıdır (<see cref="OpenItemsSummaryRequest.ForToday"/>); kural <see cref="IVisitOpenItemsReader"/>'dadır.
/// Müşteri okuma izni yoksa özette sayı null döner, liste de açılmaz.
/// </summary>
public sealed class GetOpenItemFollowUpsQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver clinicScopeResolver,
    IVisitOpenItemsReader openItems,
    ICurrentUserPermissionChecker permissions,
    IReadRepository<User> users,
    TimeProvider timeProvider)
    : IRequestHandler<GetOpenItemFollowUpsQuery, Result<OpenItemFollowUpsDto>>
{
    public async ValueTask<Result<OpenItemFollowUpsDto>> Handle(GetOpenItemFollowUpsQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
        {
            return Result<OpenItemFollowUpsDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, clinicContext.ClinicId))
            return Result<OpenItemFollowUpsDto>.Failure(ClinicContextRule.Mismatch("Visits"));

        if ((clinicContext.ClinicId ?? request.ClinicId) is not { } clinicId)
            return Result<OpenItemFollowUpsDto>.Failure("Visits.ClinicScopeRequired", "Açık iş listesi için klinik belirlenemedi.");

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, GetOpenItemVisitsQueryHandler.MaxPageSize);

        var clinicScope = await clinicScopeResolver.ResolveAsync(tenantId, clinicId, ct);
        if (!clinicScope.IsSuccess)
            return Result<OpenItemFollowUpsDto>.Failure(clinicScope.Error);

        var scope = OpenItemsScope.For(tenantId, clinicId, permissions);
        if (!scope.Sees(OpenItemSources.Clients))
        {
            return Result<OpenItemFollowUpsDto>.Failure(
                "Visits.OpenItemsForbidden",
                "Tekrar aranacaklar listesi için müşteri okuma izni gerekir.");
        }

        var window = OpenItemsSummaryRequest.ForToday(scope, timeProvider.GetUtcNow().UtcDateTime);
        var data = await openItems.ListDueFollowUpsAsync(window, (page - 1) * pageSize, pageSize, ct);

        var authorIds = data.Rows.Select(r => r.CreatedByUserId).Distinct().ToArray();
        var names = authorIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await users.ListAsync(new ClientContactNoteUsersSpec(authorIds), ct))
                .ToDictionary(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email));

        var items = data.Rows
            .Select(r => new OpenItemFollowUpDto(
                r.NoteId,
                r.ClientId,
                r.ClientName,
                r.ClientPhone,
                r.PetId,
                r.PetName,
                r.Channel,
                r.Text,
                r.ContactedAtUtc,
                r.FollowUpOn,
                names.GetValueOrDefault(r.CreatedByUserId)))
            .ToList();

        return Result<OpenItemFollowUpsDto>.Success(new OpenItemFollowUpsDto(data.TotalCount, items, page, pageSize));
    }
}
