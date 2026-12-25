using System.Text.Json.Serialization;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>
/// Klinikten mesaj: yanıt (<see cref="ConversationId"/>) ya da müşteri kartından yeni mesaj (<see cref="ClientId"/>, isteğe bağlı
/// <see cref="PetId"/>). Metin ve ekler denetim kaydına yazılmaz.
/// </summary>
public sealed record SendClinicMessageCommand(
    Guid? ConversationId,
    Guid? ClientId,
    Guid? PetId,
    Guid RequestId,
    [property: JsonIgnore] string? Text,
    [property: JsonIgnore] IReadOnlyList<MessageAttachmentInput> Files)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest
{
    public string AuditAction => "Messaging.Clinic.Send";

    public string? AuditTarget => ConversationId is { } id ? $"ConversationId={id}" : $"ClientId={ClientId};PetId={PetId}";
}

/// <summary>Mesajın yazıldığı kayıt; <see cref="MessageId"/> istekteki değilse istek daha önce işlenmiştir.</summary>
public sealed record AppendedMessage(Guid ConversationId, Guid MessageId);

/// <summary><see cref="SendClinicMessageCommand"/>'ın kilit altındaki yazımı; ekler önceden <see cref="MessageId"/> ile yazılmıştır.</summary>
public sealed record AppendClinicMessageCommand(
    Guid? ConversationId, Guid? ClientId, Guid? PetId, Guid RequestId, Guid MessageId, string? Text, int AttachmentCount)
    : IRequest<Result<AppendedMessage>>, ITransactionalRequest;

public sealed class SendClinicMessageCommandValidator : AbstractValidator<SendClinicMessageCommand>
{
    public SendClinicMessageCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().WithMessage("requestId zorunludur.");
        RuleFor(x => x).Must(x => x.ConversationId is not null || x.ClientId is not null).WithMessage("Konuşma ya da müşteri belirtilmelidir.");
    }
}

public sealed class SendClinicMessageCommandHandler(
    MessagingStaffAccess access,
    MessagingAvailability availability,
    ConversationThreads threads,
    MessageAttachmentStore attachments,
    IMediator mediator)
    : IRequestHandler<SendClinicMessageCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(SendClinicMessageCommand request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<ConversationDetailDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var text = ConversationEntry.NormalizeText(request.Text, request.Files.Count);
        if (!text.IsSuccess)
            return Result<ConversationDetailDto>.Failure(text.Error);

        var messageId = Guid.NewGuid();
        IReadOnlyList<Backend.Veteriner.Domain.Files.StoredFile> files = [];
        // Tekrar gelen isteğin ekleri yeniden yazılmaz; asıl karar kilit altındadır.
        if (request.Files.Count > 0 && await threads.FindByRequestIdAsync(scope.TenantId, request.RequestId, ct) is null)
        {
            if (!await availability.IsOpenAsync(scope.TenantId, scope.ClinicId, ct))
                return Result<ConversationDetailDto>.Failure(MessagingErrors.Disabled);

            var written = await attachments.WriteAllAsync(scope.TenantId, scope.ClinicId, messageId, scope.UserId, request.Files, request, ct);
            if (!written.IsSuccess)
                return Result<ConversationDetailDto>.Failure(written.Error);
            files = written.Value!;
        }

        var appended = await mediator.Send(
            new AppendClinicMessageCommand(
                request.ConversationId, request.ClientId, request.PetId, request.RequestId, messageId, text.Value, request.Files.Count), ct);
        if (!appended.IsSuccess || appended.Value!.MessageId != messageId)
            await attachments.DiscardAsync(files, scope.UserId);

        return appended.IsSuccess
            ? await mediator.Send(new GetConversationQuery(appended.Value!.ConversationId), ct)
            : Result<ConversationDetailDto>.Failure(appended.Error);
    }
}

public sealed class AppendClinicMessageCommandHandler(
    MessagingStaffAccess access,
    MessagingAvailability availability,
    ConversationThreads threads,
    ConversationNotifier notifier,
    IMessagingStaffReader staff,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    TimeProvider timeProvider)
    : IRequestHandler<AppendClinicMessageCommand, Result<AppendedMessage>>
{
    public async ValueTask<Result<AppendedMessage>> Handle(AppendClinicMessageCommand request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<AppendedMessage>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        Conversation? existing = null;
        Guid clientId;
        if (request.ConversationId is { } conversationId)
        {
            existing = await threads.LoadLockedAsync(scope.TenantId, scope.ClinicId, conversationId, null, ct);
            if (existing is null)
                return Result<AppendedMessage>.Failure(MessagingErrors.NotFound);
            clientId = existing.ClientId;
        }
        else
        {
            clientId = request.ClientId!.Value;
            await threads.LockAsync(scope.ClinicId, clientId, ct);
        }

        // Tekrar koruması kilitten sonra: aynı istek iki kez gelirse ikincisi birincinin kaydını görür.
        if (await threads.FindByRequestIdAsync(scope.TenantId, request.RequestId, ct) is { } previous)
        {
            return previous.AuthorUserId == scope.UserId && (existing is null || existing.Id == previous.ConversationId)
                ? Result<AppendedMessage>.Success(new AppendedMessage(previous.ConversationId, previous.Id))
                : Result<AppendedMessage>.Failure(MessagingErrors.RequestIdConflict);
        }

        if (!await availability.IsOpenAsync(scope.TenantId, scope.ClinicId, ct))
            return Result<AppendedMessage>.Failure(MessagingErrors.Disabled);

        var writable = await ClientContactNoteRules.EnsureClientWritableAsync(clients, scope.TenantId, clientId, ct);
        if (!writable.IsSuccess)
            return Result<AppendedMessage>.Failure(writable.Error);
        if (await availability.FindOwnerAccountAsync(scope.TenantId, scope.ClinicId, clientId, ct) is not { } account)
            return Result<AppendedMessage>.Failure(MessagingErrors.ClientNotOnPortal);

        var petId = existing is null ? request.PetId : existing.PetId;
        var pet = petId is { } id ? await pets.FirstOrDefaultAsync(new PetByIdSpec(scope.TenantId, id), ct) : null;
        if (existing is null && petId is not null && (pet is null || pet.ClientId != clientId || pet.IsDeleted))
            return Result<AppendedMessage>.Failure(Conversation.ValidationCode, "Seçilen hasta bu müşteriye ait değil.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var conversation = existing ?? await threads.ResolveForMessageAsync(scope.TenantId, scope.ClinicId, clientId, petId, utcNow, ct);
        var ownerHadUnread = conversation.HasUnreadForOwner;
        var author = (await staff.ListAsync([scope.UserId], ct)).Single().ToAuthor();
        var added = conversation.AddClinicMessage(
            request.MessageId, author, request.RequestId, request.Text, request.AttachmentCount, reopenIfClosed: existing is null, utcNow);
        if (!added.IsSuccess)
            return Result<AppendedMessage>.Failure(added.Error);

        await notifier.SettleAsync(conversation, ct);
        if (!ownerHadUnread)
            await notifier.ClinicWroteAsync(conversation, account, pet?.Name, ct);

        var saved = await threads.SaveAsync(added.Value!, ct);
        return saved.IsSuccess
            ? Result<AppendedMessage>.Success(new AppendedMessage(conversation.Id, request.MessageId))
            : Result<AppendedMessage>.Failure(saved.Error);
    }
}
