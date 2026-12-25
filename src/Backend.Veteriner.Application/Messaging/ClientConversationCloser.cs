using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Notifications;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>
/// Müşteri silinince (ADR-054) ve anonimleştirilince (ADR-055) yazışmalara ne olur: tek yer. Değişiklikler izlenen varlıklara yapılır,
/// kalıcı yazma çağıranın kaydıyla aynı <c>SaveChanges</c>'tedir.
/// </summary>
public sealed class ClientConversationCloser(
    IRepository<Conversation> conversations,
    IRepository<ConversationEntry> entries,
    IRepository<UserNotification> notifications,
    StoredFileAccessCloser fileCloser)
{
    /// <summary>Açık konuşmalar kapanır; yazışma durur (müşteri geri yüklenebilir).</summary>
    public async Task CloseOpenAsync(Guid tenantId, Guid clientId, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        foreach (var conversation in await conversations.ListAsync(new ConversationsOfClientSpec(tenantId, clientId, onlyOpen: true), ct))
        {
            if (conversation.CloseWithClient(userId, utcNow) is { } entry)
                await entries.AddAsync(entry, ct);
        }
    }

    /// <summary>Açıklar kapanır, bütün mesaj metinleri silinir, eklere erişim kapanır, müşteri adını taşıyan bildirimler silinir.</summary>
    public async Task AnonymizeAsync(Guid tenantId, Guid clientId, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        await CloseOpenAsync(tenantId, clientId, userId, utcNow, ct);

        var ids = (await conversations.ListAsync(new ConversationsOfClientSpec(tenantId, clientId, onlyOpen: false), ct))
            .Select(c => c.Id)
            .ToArray();
        if (ids.Length == 0)
            return;

        foreach (var entry in await entries.ListAsync(new EntriesOfConversationsSpec(tenantId, ids), ct))
        {
            entry.Anonymize();
            if (entry.AttachmentCount > 0)
                await fileCloser.MarkOwnerFilesDeletedAsync(tenantId, StoredFileOwnerType.ConversationMessage, entry.Id, userId, utcNow, ct);
        }

        await notifications.DeleteRangeAsync(await notifications.ListAsync(new NotificationsOfConversationsSpec(tenantId, ids), ct), ct);
    }
}

public sealed class NotificationsOfConversationsSpec : Specification<UserNotification>
{
    public NotificationsOfConversationsSpec(Guid tenantId, IReadOnlyCollection<Guid> conversationIds)
        => Query.Where(n => n.TenantId == tenantId
                            && n.TargetType == ConversationNotifier.Target
                            && n.TargetId != null
                            && conversationIds.Contains(n.TargetId.Value));
}
