using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Messaging;

namespace Backend.Veteriner.Application.Messaging;

// Klinik–hasta sahibi mesajlaşması yanıtları (MESSAGING_API_CONTRACT.md). Portal yanıtları ayrı tiptir: klinik içi alanlar sızmasın.

/// <summary>Menü sayısı, Bugün çipi ve sayfa başlığının tek kaynağı; mesajlaşma kapalıysa sayılar 0.</summary>
public sealed record MessagingSummaryDto(
    bool IsEnabled,
    int AwaitingClinicCount,
    int AwaitingOwnerCount,
    int MineCount,
    int VeterinarianCount,
    int WithoutPetCount,
    int ClosedTodayCount,
    DateTime? OldestAwaitingSinceUtc)
{
    public static readonly MessagingSummaryDto Disabled = new(false, 0, 0, 0, 0, 0, 0, null);
}

public enum ConversationFilter
{
    All = 0,

    /// <summary>İsteği yapan kullanıcının üstlendikleri.</summary>
    Mine = 1,

    /// <summary>Kliniğin bir hekimine devredilenler.</summary>
    Veterinarian = 2,

    /// <summary>Hastası seçilmemiş (genel konu).</summary>
    WithoutPet = 3,
}

public sealed record ConversationListItemDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationStatus Status,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationTurn Turn,
    Guid ClientId,
    string ClientName,
    Guid? PetId,
    string? PetName,
    string? SpeciesName,
    Guid? AssignedUserId,
    string? AssignedName,
    bool AssignedIsVeterinarian,
    DateTime? AwaitingSinceUtc,
    DateTime LastMessageAtUtc,
    string? LastMessageText,
    bool LastMessageFromOwner,
    int LastMessageAttachmentCount,
    int MessageCount,
    DateTime? ClosedAtUtc);

public sealed record ConversationFileDto(Guid Id, string FileName, string ContentType, long SizeBytes);

public sealed record ConversationEntryDto(
    Guid Id,
    int Sequence,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationEntryKind Kind,
    DateTime CreatedAtUtc,
    string? Text,
    string? AuthorName,
    string? AuthorTitle,
    string? TargetName,
    Guid? RelatedId,
    DateTime? EventAtUtc,
    IReadOnlyList<ConversationFileDto> Files);

/// <summary>Kliniğin bu konuşmaya neden yazamadığı.</summary>
public enum ConversationWriteBlock
{
    Disabled = 0,
    ClientNotOnPortal = 1,
    Closed = 2,
}

/// <param name="OwnerLastReadSequence">Hasta sahibinin okuduğu son kayıt; portal bunu almaz.</param>
/// <param name="OwnerLastSeenAtUtc">Hasta sahibinin portala son girişi; açık bağı yoksa boş.</param>
public sealed record ConversationDetailDto(
    ConversationListItemDto Conversation,
    string? ClientPhone,
    string? PetBreed,
    DateOnly? PetBirthDate,
    int OwnerLastReadSequence,
    int LastSequence,
    bool CanWrite,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationWriteBlock? WriteBlockedReason,
    DateTime? OwnerLastSeenAtUtc,
    IReadOnlyList<ConversationEntryDto> Entries,
    bool HasEarlier);

public sealed record ConversationEntriesDto(IReadOnlyList<ConversationEntryDto> Entries, bool HasEarlier);

/// <summary>Görüşme defterindeki "Portal" satırı.</summary>
public sealed record ClientConversationDto(
    ConversationListItemDto Conversation,
    IReadOnlyList<string> ReplierNames,
    IReadOnlyList<ConversationEntryDto> RecentMessages);

public sealed record MessagingAssigneeDto(Guid UserId, string Name, string? Title, bool IsVeterinarian);

/// <param name="HasConversations">Mesajlaşma sonradan kapatılsa da eski yazışma okunur; portal girişi buna göre görünür.</param>
public sealed record PortalMessagingDto(
    bool CanWrite,
    string ClinicName,
    string? ClinicPhone,
    bool? IsClinicOpen,
    DateTime? OpensAtUtc,
    bool HasConversations,
    int UnreadConversationCount);

public sealed record PortalConversationDto(
    Guid Id,
    Guid? PetId,
    string? PetName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationStatus Status,
    DateTime LastMessageAtUtc,
    string? LastMessageText,
    bool LastMessageFromOwner,
    string? LastMessageAuthorName,
    int LastMessageAttachmentCount,
    bool HasUnread);

public sealed record PortalConversationEntryDto(
    Guid Id,
    int Sequence,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ConversationEntryKind Kind,
    DateTime CreatedAtUtc,
    string? Text,
    string? AuthorName,
    string? AuthorTitle,
    DateTime? EventAtUtc,
    IReadOnlyList<ConversationFileDto> Files);

public sealed record PortalConversationDetailDto(
    PortalConversationDto Conversation,
    IReadOnlyList<PortalConversationEntryDto> Entries,
    bool HasEarlier,
    int LastSequence);

public static class MessagingPaging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;
    public const int DefaultEntries = 50;
    public const int MinSearchLength = 2;
}
