using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files.Access;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>Verilen konuşmanın hazır eki; dosya başka konuşmanın ya da kaydınsa <c>null</c>. Konuşmaya erişim çağıranda denetlenir.</summary>
public sealed class ConversationFileFinder(IReadRepository<StoredFile> files, IReadRepository<ConversationEntry> entries)
{
    public async Task<StoredFile?> FindAsync(Guid tenantId, Guid conversationId, Guid fileId, CancellationToken ct)
    {
        var file = await files.FirstOrDefaultAsync(new StoredFileByIdSpec(tenantId, fileId), ct);
        if (file is not { OwnerType: StoredFileOwnerType.ConversationMessage, Status: StoredFileStatus.Ready })
            return null;

        var message = await entries.FirstOrDefaultAsync(new ConversationMessageByIdSpec(tenantId, file.OwnerId), ct);
        return message?.ConversationId == conversationId ? file : null;
    }
}

/// <summary>
/// Mesaj ekinin ortak dosya uçlarındaki sahibi (imzalı önizleme): okuma, mesajın kliniği ve klinik atamasıyla. Ek yalnız mesajla
/// birlikte yazılır (<see cref="MessageAttachmentStore"/>); genel yükleme ucundan mesaja dosya eklenemez.
/// </summary>
internal sealed class ConversationMessageFileOwnerAccess(
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<ConversationEntry> entries) : IStoredFileOwnerAccess
{
    public StoredFileOwnerType OwnerType => StoredFileOwnerType.ConversationMessage;

    public async Task<Result<Guid>> ResolveForReadAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
    {
        var message = await entries.FirstOrDefaultAsync(new ConversationMessageByIdSpec(tenantId, ownerId), ct);
        if (message is null || (clinicContext.ClinicId is { } contextClinicId && message.ClinicId != contextClinicId))
            return Result<Guid>.Failure(MessagingErrors.NotFound);

        var scope = await scopeResolver.ResolveAsync(tenantId, message.ClinicId, ct);
        return scope.IsSuccess ? Result<Guid>.Success(message.ClinicId) : Result<Guid>.Failure(MessagingErrors.NotFound);
    }

    public Task<Result<Guid>> ResolveForAttachAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
        => Task.FromResult(Result<Guid>.Failure(Conversation.ValidationCode, "Mesaja sonradan dosya eklenemez."));
}
