using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Ardalis.Specification;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>Satır → yanıt; klinik ve portal görünümleri burada ayrılır.</summary>
internal static class MessagingMapping
{
    /// <summary>Portalda görünen kayıtlar; üstlenme, devir, kapatma ve "Tekrar ara" klinik içidir.</summary>
    public static readonly IReadOnlyCollection<ConversationEntryKind> OwnerVisibleKinds =
    [
        ConversationEntryKind.OwnerMessage,
        ConversationEntryKind.ClinicMessage,
        ConversationEntryKind.AfterHoursNotice,
        ConversationEntryKind.AppointmentCreated,
    ];

    public static ConversationListItemDto ToListItem(ConversationRow r, IReadOnlySet<Guid> veterinarianIds) => new(
        r.Id,
        r.Status,
        r.Turn,
        r.ClientId,
        r.ClientName,
        r.PetId,
        r.PetName,
        r.SpeciesName,
        r.AssignedUserId,
        r.AssignedUserId is null ? null : UserDisplayName.Resolve(r.AssignedDisplayName, r.AssignedEmail),
        r.AssignedUserId is { } assigned && veterinarianIds.Contains(assigned),
        r.AwaitingSinceUtc,
        r.LastMessageAtUtc,
        r.LastMessageText,
        r.LastMessageKind == ConversationEntryKind.OwnerMessage,
        r.LastMessageAttachmentCount,
        r.MessageCount,
        r.ClosedAtUtc);

    public static PortalConversationDto ToPortalItem(ConversationRow r) => new(
        r.Id,
        r.PetId,
        r.PetName,
        r.Status,
        r.LastMessageAtUtc,
        r.LastMessageText,
        r.LastMessageKind == ConversationEntryKind.OwnerMessage,
        r.LastMessageAuthorName,
        r.LastMessageAttachmentCount,
        r.LastClinicMessageSequence > r.OwnerLastReadSequence);

    public static ConversationEntryDto ToEntry(ConversationEntry e, ILookup<Guid, StoredFile> files) => new(
        e.Id, e.Sequence, e.Kind, e.CreatedAtUtc, e.Text, e.AuthorName, e.AuthorTitle, e.TargetName, e.RelatedId, e.EventAtUtc, ToFiles(e, files));

    public static PortalConversationEntryDto ToPortalEntry(ConversationEntry e, ILookup<Guid, StoredFile> files) => new(
        e.Id,
        e.Sequence,
        e.Kind,
        e.CreatedAtUtc,
        e.Text,
        e.Kind == ConversationEntryKind.ClinicMessage ? e.AuthorName : null,
        e.Kind == ConversationEntryKind.ClinicMessage ? e.AuthorTitle : null,
        e.EventAtUtc,
        ToFiles(e, files));

    /// <summary>Kayıtların hazır ekleri; eki olan kayıt yoksa sorgu yapılmaz.</summary>
    public static async Task<ILookup<Guid, StoredFile>> LoadFilesAsync(
        IReadRepository<StoredFile> files, Guid tenantId, IEnumerable<ConversationEntry> entries, CancellationToken ct)
    {
        var ids = entries.Where(e => e.AttachmentCount > 0).Select(e => e.Id).ToArray();
        var rows = ids.Length == 0 ? [] : await files.ListAsync(new ConversationMessageFilesSpec(tenantId, ids), ct);
        return rows.ToLookup(f => f.OwnerId);
    }

    private static IReadOnlyList<ConversationFileDto> ToFiles(ConversationEntry e, ILookup<Guid, StoredFile> files)
        => files[e.Id].Select(f => new ConversationFileDto(f.Id, f.OriginalFileName, f.ContentType, f.SizeBytes)).ToArray();
}

public sealed class ConversationMessageFilesSpec : Specification<StoredFile>
{
    public ConversationMessageFilesSpec(Guid tenantId, IReadOnlyCollection<Guid> messageIds)
    {
        Query.AsNoTracking();
        Query.Where(f => f.TenantId == tenantId
                         && f.OwnerType == StoredFileOwnerType.ConversationMessage
                         && messageIds.Contains(f.OwnerId)
                         && f.Status == StoredFileStatus.Ready);
        Query.OrderBy(f => f.CreatedAtUtc).ThenBy(f => f.Id);
    }
}
