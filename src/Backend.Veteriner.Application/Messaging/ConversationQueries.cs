using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Files.Queries.CreateAccessUrl;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Messaging;

public sealed record GetMessagingSummaryQuery : IRequest<Result<MessagingSummaryDto>>;

public sealed record GetConversationsQuery(ConversationStatus Status, ConversationFilter Filter, string? Search, int Page, int PageSize)
    : IRequest<Result<PagedResult<ConversationListItemDto>>>;

public sealed record GetConversationQuery(Guid Id) : IRequest<Result<ConversationDetailDto>>;

public sealed record GetConversationEntriesQuery(Guid Id, int? Before, int Take) : IRequest<Result<ConversationEntriesDto>>;

public sealed record GetClientConversationsQuery(Guid ClientId, int Page, int PageSize) : IRequest<Result<PagedResult<ClientConversationDto>>>;

public sealed record GetMessagingAssigneesQuery : IRequest<Result<IReadOnlyList<MessagingAssigneeDto>>>;

public sealed record GetConversationFileContentQuery(Guid ConversationId, Guid FileId) : IRequest<Result<StoredFileContent>>;

public sealed record CreateConversationFileAccessUrlQuery(Guid ConversationId, Guid FileId) : IRequest<Result<StoredFileAccessUrlDto>>;

public sealed class GetConversationsQueryValidator : AbstractValidator<GetConversationsQuery>
{
    public GetConversationsQueryValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Filter).IsInEnum();
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MessagingPaging.MaxPageSize);
    }
}

public sealed class GetConversationEntriesQueryValidator : AbstractValidator<GetConversationEntriesQuery>
{
    public GetConversationEntriesQueryValidator() => RuleFor(x => x.Take).InclusiveBetween(1, MessagingPaging.MaxPageSize);
}

public sealed class GetClientConversationsQueryValidator : AbstractValidator<GetClientConversationsQuery>
{
    public GetClientConversationsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MessagingPaging.MaxPageSize);
    }
}

/// <summary>Klinik seçili değilse ya da mesajlaşma kapalıysa hata değil "kapalı" döner: menü ve Bugün her oturumda sorar.</summary>
public sealed class GetMessagingSummaryQueryHandler(
    MessagingStaffAccess access,
    IClinicContext clinicContext,
    MessagingAvailability availability,
    IConversationReader conversations,
    TimeProvider timeProvider)
    : IRequestHandler<GetMessagingSummaryQuery, Result<MessagingSummaryDto>>
{
    public async ValueTask<Result<MessagingSummaryDto>> Handle(GetMessagingSummaryQuery request, CancellationToken ct)
    {
        if (clinicContext.ClinicId is null)
            return Result<MessagingSummaryDto>.Success(MessagingSummaryDto.Disabled);

        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<MessagingSummaryDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;
        if (!await availability.IsOpenAsync(scope.TenantId, scope.ClinicId, ct))
            return Result<MessagingSummaryDto>.Success(MessagingSummaryDto.Disabled);

        var (dayStartUtc, _) = OperationDayBounds.ForUtcNow(timeProvider.GetUtcNow().UtcDateTime);
        var row = await conversations.SummarizeAsync(scope.TenantId, scope.ClinicId, scope.UserId, dayStartUtc, ct);
        return Result<MessagingSummaryDto>.Success(new MessagingSummaryDto(
            true, row.AwaitingClinic, row.AwaitingOwner, row.Mine, row.Veterinarian, row.WithoutPet, row.ClosedSince, row.OldestAwaitingSinceUtc));
    }
}

public sealed class GetConversationsQueryHandler(
    MessagingStaffAccess access, IConversationReader conversations, IClinicVeterinarianReader veterinarians)
    : IRequestHandler<GetConversationsQuery, Result<PagedResult<ConversationListItemDto>>>
{
    public async ValueTask<Result<PagedResult<ConversationListItemDto>>> Handle(GetConversationsQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<PagedResult<ConversationListItemDto>>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var search = ListQueryTextSearch.Normalize(request.Search);
        var pattern = search is { Length: >= MessagingPaging.MinSearchLength } ? ListQueryTextSearch.BuildContainsLikePattern(search) : null;
        var (total, rows) = await conversations.ListAsync(
            new ConversationListCriteria(
                scope.TenantId, scope.ClinicId, request.Status, request.Filter, scope.UserId, pattern,
                (request.Page - 1) * request.PageSize, request.PageSize),
            ct);
        var vets = await VeterinarianIdsAsync(veterinarians, scope, rows, ct);
        return Result<PagedResult<ConversationListItemDto>>.Success(PagedResult<ConversationListItemDto>.Create(
            rows.Select(r => MessagingMapping.ToListItem(r, vets)).ToArray(), total, request.Page, request.PageSize));
    }

    /// <summary>"Hekimde" etiketi için kliniğin hekimleri; üstlenen yoksa sorgu yapılmaz.</summary>
    internal static async Task<IReadOnlySet<Guid>> VeterinarianIdsAsync(
        IClinicVeterinarianReader veterinarians, MessagingStaffScope scope, IReadOnlyList<ConversationRow> rows, CancellationToken ct)
        => rows.Any(r => r.AssignedUserId is not null)
            ? (await veterinarians.ListAsync(scope.TenantId, scope.ClinicId, ct)).Select(v => v.UserId).ToHashSet()
            : new HashSet<Guid>();
}

public sealed class GetConversationQueryHandler(
    MessagingStaffAccess access,
    MessagingAvailability availability,
    IConversationReader conversations,
    IClinicVeterinarianReader veterinarians,
    IReadRepository<StoredFile> files)
    : IRequestHandler<GetConversationQuery, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(GetConversationQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<ConversationDetailDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var row = await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.Id, ct);
        if (row is null)
            return Result<ConversationDetailDto>.Failure(MessagingErrors.NotFound);

        var page = await ConversationTimeline.ReadAsync(
            conversations, files, scope.TenantId, row.Id, null, MessagingPaging.DefaultEntries, null, ct);
        var account = await availability.FindOwnerAccountAsync(scope.TenantId, scope.ClinicId, row.ClientId, ct);
        ConversationWriteBlock? block = !await availability.IsOpenAsync(scope.TenantId, scope.ClinicId, ct) ? ConversationWriteBlock.Disabled
            : account is null ? ConversationWriteBlock.ClientNotOnPortal
            : row.Status == ConversationStatus.Closed ? ConversationWriteBlock.Closed
            : null;
        var vets = await GetConversationsQueryHandler.VeterinarianIdsAsync(veterinarians, scope, [row], ct);

        return Result<ConversationDetailDto>.Success(new ConversationDetailDto(
            MessagingMapping.ToListItem(row, vets),
            row.ClientPhone,
            row.PetBreed,
            row.PetBirthDate,
            row.OwnerLastReadSequence,
            row.LastSequence,
            block is null,
            block,
            account?.LastLoginAtUtc,
            page.Entries.Select(e => MessagingMapping.ToEntry(e, page.Files)).ToArray(),
            page.HasEarlier));
    }
}

public sealed class GetConversationEntriesQueryHandler(
    MessagingStaffAccess access, IConversationReader conversations, IReadRepository<StoredFile> files)
    : IRequestHandler<GetConversationEntriesQuery, Result<ConversationEntriesDto>>
{
    public async ValueTask<Result<ConversationEntriesDto>> Handle(GetConversationEntriesQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<ConversationEntriesDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        if (await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.Id, ct) is null)
            return Result<ConversationEntriesDto>.Failure(MessagingErrors.NotFound);

        var page = await ConversationTimeline.ReadAsync(
            conversations, files, scope.TenantId, request.Id, request.Before, request.Take, null, ct);
        return Result<ConversationEntriesDto>.Success(new ConversationEntriesDto(
            page.Entries.Select(e => MessagingMapping.ToEntry(e, page.Files)).ToArray(), page.HasEarlier));
    }
}

/// <summary>Zaman çizgisinin bir sayfası: bir fazla kayıt okunur, fazlası "öncesi var" demektir.</summary>
internal static class ConversationTimeline
{
    public sealed record Page(IReadOnlyList<ConversationEntry> Entries, ILookup<Guid, StoredFile> Files, bool HasEarlier);

    public static async Task<Page> ReadAsync(
        IConversationReader conversations,
        IReadRepository<StoredFile> files,
        Guid tenantId,
        Guid conversationId,
        int? before,
        int take,
        IReadOnlyCollection<ConversationEntryKind>? kinds,
        CancellationToken ct)
    {
        var rows = await conversations.ListEntriesAsync(tenantId, conversationId, before, take + 1, kinds, ct);
        var hasEarlier = rows.Count > take;
        var entries = hasEarlier ? rows.Skip(rows.Count - take).ToArray() : rows;
        return new Page(entries, await MessagingMapping.LoadFilesAsync(files, tenantId, entries, ct), hasEarlier);
    }
}

public sealed class GetClientConversationsQueryHandler(
    MessagingStaffAccess access,
    IReadRepository<Client> clients,
    IConversationReader conversations,
    IClinicVeterinarianReader veterinarians,
    IReadRepository<StoredFile> files)
    : IRequestHandler<GetClientConversationsQuery, Result<PagedResult<ClientConversationDto>>>
{
    private const int RecentMessageCount = 2;

    public async ValueTask<Result<PagedResult<ClientConversationDto>>> Handle(GetClientConversationsQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<PagedResult<ClientConversationDto>>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        if (!await clients.AnyAsync(new ClientByIdSpec(scope.TenantId, request.ClientId), ct))
            return Result<PagedResult<ClientConversationDto>>.Failure("Clients.NotFound", "Müşteri bulunamadı.");

        var (total, rows) = await conversations.ListByClientAsync(
            scope.TenantId, scope.ClinicId, request.ClientId, (request.Page - 1) * request.PageSize, request.PageSize, ct);
        var ids = rows.Select(r => r.Id).ToArray();
        var repliers = await conversations.ListReplierNamesAsync(scope.TenantId, ids, ct);
        var recent = await conversations.ListRecentMessagesAsync(scope.TenantId, ids, RecentMessageCount, ct);
        var lookup = await MessagingMapping.LoadFilesAsync(files, scope.TenantId, recent.Values.SelectMany(m => m), ct);
        var vets = await GetConversationsQueryHandler.VeterinarianIdsAsync(veterinarians, scope, rows, ct);

        return Result<PagedResult<ClientConversationDto>>.Success(PagedResult<ClientConversationDto>.Create(
            rows.Select(r => new ClientConversationDto(
                MessagingMapping.ToListItem(r, vets),
                repliers.GetValueOrDefault(r.Id, []),
                recent.GetValueOrDefault(r.Id, []).Select(e => MessagingMapping.ToEntry(e, lookup)).ToArray())).ToArray(),
            total, request.Page, request.PageSize));
    }
}

public sealed class GetMessagingAssigneesQueryHandler(MessagingStaffAccess access, MessagingAssigneeReader assignees)
    : IRequestHandler<GetMessagingAssigneesQuery, Result<IReadOnlyList<MessagingAssigneeDto>>>
{
    public async ValueTask<Result<IReadOnlyList<MessagingAssigneeDto>>> Handle(GetMessagingAssigneesQuery request, CancellationToken ct)
    {
        var scope = await access.ResolveAsync(ct);
        if (!scope.IsSuccess)
            return Result<IReadOnlyList<MessagingAssigneeDto>>.Failure(scope.Error);

        return Result<IReadOnlyList<MessagingAssigneeDto>>.Success(
            (await assignees.ListAsync(scope.Value!.TenantId, scope.Value.ClinicId, ct))
            .Select(s => new MessagingAssigneeDto(s.UserId, s.Name, s.Title, s.IsVeterinarian))
            .ToArray());
    }
}

public sealed class GetConversationFileContentQueryHandler(
    MessagingStaffAccess access, IConversationReader conversations, ConversationFileFinder finder, StoredFileContentReader reader)
    : IRequestHandler<GetConversationFileContentQuery, Result<StoredFileContent>>
{
    public async ValueTask<Result<StoredFileContent>> Handle(GetConversationFileContentQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<StoredFileContent>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        if (await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.ConversationId, ct) is null)
            return Result<StoredFileContent>.Failure(MessagingErrors.NotFound);
        var file = await finder.FindAsync(scope.TenantId, request.ConversationId, request.FileId, ct);
        return file is null ? Result<StoredFileContent>.Failure(MessagingErrors.NotFound) : await reader.OpenAsync(file, ct);
    }
}

/// <summary>Önizleme (<c>&lt;img&gt;</c>, PDF) için kısa ömürlü imzalı URL; imzalama genel dosya kuralındadır.</summary>
public sealed class CreateConversationFileAccessUrlQueryHandler(
    MessagingStaffAccess access, IConversationReader conversations, ConversationFileFinder finder, IMediator mediator)
    : IRequestHandler<CreateConversationFileAccessUrlQuery, Result<StoredFileAccessUrlDto>>
{
    public async ValueTask<Result<StoredFileAccessUrlDto>> Handle(CreateConversationFileAccessUrlQuery request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<StoredFileAccessUrlDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        if (await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.ConversationId, ct) is null)
            return Result<StoredFileAccessUrlDto>.Failure(MessagingErrors.NotFound);
        var file = await finder.FindAsync(scope.TenantId, request.ConversationId, request.FileId, ct);
        return file is null
            ? Result<StoredFileAccessUrlDto>.Failure(MessagingErrors.NotFound)
            : await mediator.Send(new CreateStoredFileAccessUrlQuery(StoredFileOwnerType.ConversationMessage, file.OwnerId, file.Id), ct);
    }
}
