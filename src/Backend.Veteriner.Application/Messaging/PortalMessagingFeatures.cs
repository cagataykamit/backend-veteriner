using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.OwnerPortal;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Messaging;

// Hasta sahibi tarafı (MESSAGING_API_CONTRACT.md §4). Her uç bağ sahipliğiyle başlar (OwnerPortalAccess); konuşma bağın kiracısı, kliniği
// ve müşterisiyle aranır. Durum ve liste düzenli yenilendiği için denetime yazılmaz; yazışma ve ek okuması yazılır.

/// <summary>Kliniğe yazılabilir mi, klinik açık mı, okunmamış sayısı.</summary>
public sealed record GetPortalMessagingQuery(Guid OwnerAccountId, Guid LinkId) : IRequest<Result<PortalMessagingDto>>;

public sealed record GetPortalConversationsQuery(Guid OwnerAccountId, Guid LinkId, int Page, int PageSize)
    : IRequest<Result<PagedResult<PortalConversationDto>>>;

public sealed record GetPortalConversationQuery(Guid OwnerAccountId, Guid LinkId, Guid ConversationId, int? Before, int Take)
    : IRequest<Result<PortalConversationDetailDto>>, IAuditableRequest
{
    public string AuditAction => "Portal.Read.Conversation";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};ConversationId={ConversationId}";
}

public sealed record GetPortalConversationFileContentQuery(Guid OwnerAccountId, Guid LinkId, Guid ConversationId, Guid FileId)
    : IRequest<Result<StoredFileContent>>, IAuditableRequest
{
    public string AuditAction => "Portal.Read.ConversationFile";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};ConversationId={ConversationId};FileId={FileId}";
}

public sealed record MarkPortalConversationReadCommand(Guid OwnerAccountId, Guid LinkId, Guid ConversationId, int Sequence)
    : IRequest<Result>, ITransactionalRequest;

/// <summary>Hasta sahibinin mesajı: var olan konuşmaya ya da hayvan (boşsa genel konu) seçerek. Metin ve ekler denetime yazılmaz.</summary>
public sealed record SendPortalMessageCommand(
    Guid OwnerAccountId,
    Guid LinkId,
    Guid? ConversationId,
    Guid? PetId,
    Guid RequestId,
    [property: JsonIgnore] string? Text,
    [property: JsonIgnore] IReadOnlyList<MessageAttachmentInput> Files)
    : IRequest<Result<PortalConversationDetailDto>>, IAuditableRequest
{
    public string AuditAction => "Messaging.Portal.Send";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};ConversationId={ConversationId}";
}

/// <summary><see cref="SendPortalMessageCommand"/>'ın kilit altındaki yazımı; ekler önceden <see cref="MessageId"/> ile yazılmıştır.</summary>
public sealed record AppendPortalMessageCommand(
    Guid OwnerAccountId, Guid LinkId, Guid? ConversationId, Guid? PetId, Guid RequestId, Guid MessageId, string? Text, int AttachmentCount)
    : IRequest<Result<AppendedMessage>>, ITransactionalRequest;

public sealed class GetPortalConversationsQueryValidator : AbstractValidator<GetPortalConversationsQuery>
{
    public GetPortalConversationsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MessagingPaging.MaxPageSize);
    }
}

public sealed class GetPortalConversationQueryValidator : AbstractValidator<GetPortalConversationQuery>
{
    public GetPortalConversationQueryValidator() => RuleFor(x => x.Take).InclusiveBetween(1, MessagingPaging.MaxPageSize);
}

public sealed class SendPortalMessageCommandValidator : AbstractValidator<SendPortalMessageCommand>
{
    public SendPortalMessageCommandValidator() => RuleFor(x => x.RequestId).NotEmpty().WithMessage("requestId zorunludur.");
}

/// <summary>Kliniğin çalışma saatinden şimdiki durum; saat girilmemişse bilinmez (<see cref="IsOpen"/> <c>null</c>) ve mesai notu yazılmaz.</summary>
public sealed record ClinicOpenState(bool? IsOpen, DateTime? OpensAtUtc);

public sealed class ClinicOpenStateReader(IReadRepository<ClinicWorkingHour> workingHours)
{
    public async Task<ClinicOpenState> ReadAsync(Guid tenantId, Guid clinicId, DateTime utcNow, CancellationToken ct)
    {
        var week = await workingHours.ListAsync(new ClinicWorkingHoursByClinicSpec(tenantId, clinicId), ct);
        if (week.Count == 0)
            return new ClinicOpenState(null, null);

        var local = OperationDayBounds.ToLocal(utcNow);
        if (ClinicWorkingHour.IsOpenAt(week, local))
            return new ClinicOpenState(true, null);

        return new ClinicOpenState(
            false, ClinicWorkingHour.NextOpeningAfter(week, local) is { } opening ? OperationDayBounds.FromLocal(opening) : null);
    }
}

public sealed class GetPortalMessagingQueryHandler(
    OwnerPortalAccess access,
    MessagingAvailability availability,
    IConversationReader conversations,
    ClinicOpenStateReader openState,
    IReadRepository<Clinic> clinics,
    TimeProvider timeProvider)
    : IRequestHandler<GetPortalMessagingQuery, Result<PortalMessagingDto>>
{
    public async ValueTask<Result<PortalMessagingDto>> Handle(GetPortalMessagingQuery request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<PortalMessagingDto>.Failure(link.Error);
        var scope = link.Value!;

        var clinic = await clinics.FirstOrDefaultAsync(new ClinicByIdSpec(scope.TenantId, scope.ClinicId), ct);
        var state = await openState.ReadAsync(scope.TenantId, scope.ClinicId, timeProvider.GetUtcNow().UtcDateTime, ct);
        var counts = await conversations.CountForOwnerAsync(scope.TenantId, scope.ClinicId, scope.ClientId, ct);
        return Result<PortalMessagingDto>.Success(new PortalMessagingDto(
            await availability.CanOwnerWriteAsync(scope.TenantId, scope.ClinicId, ct),
            clinic?.Name ?? string.Empty,
            clinic?.Phone,
            state.IsOpen,
            state.OpensAtUtc,
            counts.Total > 0,
            counts.Unread));
    }
}

public sealed class GetPortalConversationsQueryHandler(OwnerPortalAccess access, IConversationReader conversations)
    : IRequestHandler<GetPortalConversationsQuery, Result<PagedResult<PortalConversationDto>>>
{
    public async ValueTask<Result<PagedResult<PortalConversationDto>>> Handle(GetPortalConversationsQuery request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<PagedResult<PortalConversationDto>>.Failure(link.Error);
        var scope = link.Value!;

        var (total, rows) = await conversations.ListByClientAsync(
            scope.TenantId, scope.ClinicId, scope.ClientId, (request.Page - 1) * request.PageSize, request.PageSize, ct);
        return Result<PagedResult<PortalConversationDto>>.Success(PagedResult<PortalConversationDto>.Create(
            rows.Select(MessagingMapping.ToPortalItem).ToArray(), total, request.Page, request.PageSize));
    }
}

public sealed class GetPortalConversationQueryHandler(
    OwnerPortalAccess access, IConversationReader conversations, IReadRepository<StoredFile> files)
    : IRequestHandler<GetPortalConversationQuery, Result<PortalConversationDetailDto>>
{
    public async ValueTask<Result<PortalConversationDetailDto>> Handle(GetPortalConversationQuery request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<PortalConversationDetailDto>.Failure(link.Error);
        var scope = link.Value!;

        var row = await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.ConversationId, ct);
        if (row is null || row.ClientId != scope.ClientId)
            return Result<PortalConversationDetailDto>.Failure(MessagingErrors.NotFound);

        var page = await ConversationTimeline.ReadAsync(
            conversations, files, scope.TenantId, row.Id, request.Before, request.Take, MessagingMapping.OwnerVisibleKinds, ct);
        return Result<PortalConversationDetailDto>.Success(new PortalConversationDetailDto(
            MessagingMapping.ToPortalItem(row),
            page.Entries.Select(e => MessagingMapping.ToPortalEntry(e, page.Files)).ToArray(),
            page.HasEarlier,
            row.LastSequence));
    }
}

public sealed class GetPortalConversationFileContentQueryHandler(
    OwnerPortalAccess access, IConversationReader conversations, ConversationFileFinder finder, StoredFileContentReader reader)
    : IRequestHandler<GetPortalConversationFileContentQuery, Result<StoredFileContent>>
{
    public async ValueTask<Result<StoredFileContent>> Handle(GetPortalConversationFileContentQuery request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<StoredFileContent>.Failure(link.Error);
        var scope = link.Value!;

        var row = await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.ConversationId, ct);
        if (row is null || row.ClientId != scope.ClientId)
            return Result<StoredFileContent>.Failure(MessagingErrors.NotFound);
        var file = await finder.FindAsync(scope.TenantId, row.Id, request.FileId, ct);
        return file is null ? Result<StoredFileContent>.Failure(MessagingErrors.NotFound) : await reader.OpenAsync(file, ct);
    }
}

public sealed class MarkPortalConversationReadCommandHandler(OwnerPortalAccess access, ConversationThreads threads)
    : IRequestHandler<MarkPortalConversationReadCommand, Result>
{
    public async ValueTask<Result> Handle(MarkPortalConversationReadCommand request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result.Failure(link.Error);
        var scope = link.Value!;

        var conversation = await threads.LoadLockedAsync(scope.TenantId, scope.ClinicId, request.ConversationId, scope.ClientId, ct);
        if (conversation is null)
            return Result.Failure(MessagingErrors.NotFound);

        return conversation.MarkReadByOwner(request.Sequence) ? await threads.SaveAsync([], ct) : Result.Success();
    }
}

public sealed class SendPortalMessageCommandHandler(
    OwnerPortalAccess access,
    OwnerMessageGate gate,
    ConversationThreads threads,
    MessageAttachmentStore attachments,
    IMediator mediator)
    : IRequestHandler<SendPortalMessageCommand, Result<PortalConversationDetailDto>>
{
    public async ValueTask<Result<PortalConversationDetailDto>> Handle(SendPortalMessageCommand request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<PortalConversationDetailDto>.Failure(link.Error);
        var scope = link.Value!;

        var text = ConversationEntry.NormalizeText(request.Text, request.Files.Count);
        if (!text.IsSuccess)
            return Result<PortalConversationDetailDto>.Failure(text.Error);

        if (await threads.FindByRequestIdAsync(scope.TenantId, request.RequestId, ct) is { } previous)
        {
            return previous.OwnerAccountId == scope.OwnerAccountId
                ? await ReadAsync(previous.ConversationId)
                : Result<PortalConversationDetailDto>.Failure(MessagingErrors.RequestIdConflict);
        }

        // Yazma hakkı dosyalar diske yazılmadan önce denetlenir. Kliniğin aboneliği salt okunursa sahip yalnız "kapalı" görür; iç komut
        // genel abonelik kapısına (Subscriptions.TenantReadOnly) hiç varmaz.
        var allowed = await gate.EnsureAsync(scope, ct);
        if (!allowed.IsSuccess)
            return Result<PortalConversationDetailDto>.Failure(allowed.Error);

        var messageId = Guid.NewGuid();
        IReadOnlyList<StoredFile> files = [];
        if (request.Files.Count > 0)
        {
            var written = await attachments.WriteAllAsync(scope.TenantId, scope.ClinicId, messageId, scope.OwnerAccountId, request.Files, request, ct);
            if (!written.IsSuccess)
                return Result<PortalConversationDetailDto>.Failure(written.Error);
            files = written.Value!;
        }

        var appended = await mediator.Send(
            new AppendPortalMessageCommand(
                request.OwnerAccountId, request.LinkId, request.ConversationId, request.PetId, request.RequestId, messageId, text.Value,
                request.Files.Count),
            ct);
        if (!appended.IsSuccess || appended.Value!.MessageId != messageId)
            await attachments.DiscardAsync(files, scope.OwnerAccountId);

        return appended.IsSuccess
            ? await ReadAsync(appended.Value!.ConversationId)
            : Result<PortalConversationDetailDto>.Failure(appended.Error);

        ValueTask<Result<PortalConversationDetailDto>> ReadAsync(Guid conversationId) => mediator.Send(
            new GetPortalConversationQuery(request.OwnerAccountId, request.LinkId, conversationId, null, MessagingPaging.DefaultEntries), ct);
    }
}

/// <summary>Hasta sahibinin yazma hakkı: mesajlaşma ve abonelik açık, müşteri başına gönderim sınırı aşılmamış.</summary>
public sealed class OwnerMessageGate(MessagingAvailability availability, IConversationReader conversations, TimeProvider timeProvider)
{
    public const int MaxMessagesPerWindow = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public async Task<Result> EnsureAsync(OwnerPortalLinkScope scope, CancellationToken ct)
    {
        if (!await availability.CanOwnerWriteAsync(scope.TenantId, scope.ClinicId, ct))
            return Result.Failure(MessagingErrors.Disabled);

        var since = timeProvider.GetUtcNow().UtcDateTime - Window;
        var recent = await conversations.CountOwnerMessagesSinceAsync(scope.TenantId, scope.ClinicId, scope.ClientId, since, ct);
        return recent < MaxMessagesPerWindow ? Result.Success() : Result.Failure(MessagingErrors.TooManyMessages);
    }
}

public sealed class AppendPortalMessageCommandHandler(
    OwnerPortalAccess access,
    OwnerMessageGate gate,
    MessagingAvailability availability,
    ConversationThreads threads,
    ConversationNotifier notifier,
    ClinicOpenStateReader openState,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    TimeProvider timeProvider)
    : IRequestHandler<AppendPortalMessageCommand, Result<AppendedMessage>>
{
    public async ValueTask<Result<AppendedMessage>> Handle(AppendPortalMessageCommand request, CancellationToken ct)
    {
        var link = await access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!link.IsSuccess)
            return Result<AppendedMessage>.Failure(link.Error);
        var scope = link.Value!;

        Conversation? existing = null;
        if (request.ConversationId is { } conversationId)
        {
            existing = await threads.LoadLockedAsync(scope.TenantId, scope.ClinicId, conversationId, scope.ClientId, ct);
            if (existing is null)
                return Result<AppendedMessage>.Failure(MessagingErrors.NotFound);
        }
        else
        {
            await threads.LockAsync(scope.ClinicId, scope.ClientId, ct);
        }

        if (await threads.FindByRequestIdAsync(scope.TenantId, request.RequestId, ct) is { } previous)
        {
            return previous.OwnerAccountId == scope.OwnerAccountId
                ? Result<AppendedMessage>.Success(new AppendedMessage(previous.ConversationId, previous.Id))
                : Result<AppendedMessage>.Failure(MessagingErrors.RequestIdConflict);
        }

        var allowed = await gate.EnsureAsync(scope, ct);
        if (!allowed.IsSuccess)
            return Result<AppendedMessage>.Failure(allowed.Error);

        var petId = existing is null ? request.PetId : existing.PetId;
        var pet = petId is { } id ? await pets.FirstOrDefaultAsync(new PetByIdSpec(scope.TenantId, id), ct) : null;
        if (existing is null && petId is not null && (pet is null || pet.ClientId != scope.ClientId || pet.IsDeleted))
            return Result<AppendedMessage>.Failure(Conversation.ValidationCode, "Seçilen hayvan bulunamadı.");

        // Eski konuşmadan yazılsa da konu kuralı aynıdır: aynı hasta için açık konuşma varsa ona, 7 günü geçmişse yeni konuşmaya.
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var conversation = existing is { IsOpen: true }
            ? existing
            : await threads.ResolveForMessageAsync(scope.TenantId, scope.ClinicId, scope.ClientId, petId, utcNow, ct);
        var wasWaitingClinic = conversation.IsOpen && conversation.AwaitingSinceUtc is not null;

        var added = conversation.AddOwnerMessage(
            request.MessageId, scope.OwnerAccountId, request.RequestId, request.Text, request.AttachmentCount, utcNow);
        if (!added.IsSuccess)
            return Result<AppendedMessage>.Failure(added.Error);
        var entries = added.Value!.ToList();

        if (ClinicMessagingSettings.ShowsAfterHoursNotice(await availability.SettingsAsync(scope.TenantId, scope.ClinicId, ct))
            && await openState.ReadAsync(scope.TenantId, scope.ClinicId, utcNow, ct) is { IsOpen: false, OpensAtUtc: { } opensAtUtc }
            && conversation.AddAfterHoursNotice(opensAtUtc, utcNow) is { } notice)
        {
            entries.Add(notice);
        }

        // Art arda gelen mesajlarda zil bir kez çalar: sıra zaten klinikteyse yeni bildirim yazılmaz.
        if (!wasWaitingClinic)
        {
            var client = await clients.FirstOrDefaultAsync(new ClientByIdSpec(scope.TenantId, scope.ClientId), ct);
            await notifier.OwnerWroteAsync(conversation, client?.FullName ?? string.Empty, pet?.Name, ct);
        }

        var saved = await threads.SaveAsync(entries, ct);
        return saved.IsSuccess
            ? Result<AppendedMessage>.Success(new AppendedMessage(conversation.Id, request.MessageId))
            : Result<AppendedMessage>.Failure(saved.Error);
    }
}
