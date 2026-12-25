using Backend.Veteriner.Domain.Messaging;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>Konuşma ve gösterim için gereken adlar tek sorguda; kapsam (kiracı, klinik, müşteri) çağıranın ölçütündedir.</summary>
public sealed record ConversationRow(
    Guid Id,
    ConversationStatus Status,
    ConversationTurn Turn,
    Guid ClientId,
    string ClientName,
    string? ClientPhone,
    Guid? PetId,
    string? PetName,
    string? SpeciesName,
    string? PetBreed,
    DateOnly? PetBirthDate,
    Guid? AssignedUserId,
    string? AssignedDisplayName,
    string? AssignedEmail,
    DateTime? AwaitingSinceUtc,
    DateTime LastMessageAtUtc,
    ConversationEntryKind? LastMessageKind,
    string? LastMessageText,
    string? LastMessageAuthorName,
    int LastMessageAttachmentCount,
    int MessageCount,
    DateTime? ClosedAtUtc,
    int LastSequence,
    int LastClinicMessageSequence,
    int OwnerLastReadSequence);

/// <param name="SearchPattern">Müşteri adı, hasta adı ve mesaj metninde aranan LIKE deseni.</param>
public sealed record ConversationListCriteria(
    Guid TenantId,
    Guid ClinicId,
    ConversationStatus Status,
    ConversationFilter Filter,
    Guid UserId,
    string? SearchPattern,
    int Skip,
    int Take);

public sealed record ConversationSummaryRow(
    int AwaitingClinic, int AwaitingOwner, int Mine, int Veterinarian, int WithoutPet, int ClosedSince, DateTime? OldestAwaitingSinceUtc);

/// <summary>Konuşma okumaları (liste, sayılar, zaman çizgisi); toplamlar ve sayfalama veritabanında yapılır.</summary>
public sealed record OwnerConversationCounts(int Total, int Unread);

public interface IConversationReader
{
    Task<ConversationSummaryRow> SummarizeAsync(Guid tenantId, Guid clinicId, Guid userId, DateTime closedFromUtc, CancellationToken ct);

    Task<(int Total, IReadOnlyList<ConversationRow> Rows)> ListAsync(ConversationListCriteria criteria, CancellationToken ct);

    /// <summary>Müşterinin bu klinikteki konuşmaları, son mesaj yeniden eskiye.</summary>
    Task<(int Total, IReadOnlyList<ConversationRow> Rows)> ListByClientAsync(
        Guid tenantId, Guid clinicId, Guid clientId, int skip, int take, CancellationToken ct);

    Task<ConversationRow?> FindAsync(Guid tenantId, Guid clinicId, Guid conversationId, CancellationToken ct);

    /// <summary><paramref name="before"/> sıra numarasından önceki en çok <paramref name="take"/> kayıt, eskiden yeniye.</summary>
    /// <param name="kinds">Boş değilse yalnız bu türler (portal klinik içi olayları görmez).</param>
    Task<IReadOnlyList<ConversationEntry>> ListEntriesAsync(
        Guid tenantId, Guid conversationId, int? before, int take, IReadOnlyCollection<ConversationEntryKind>? kinds, CancellationToken ct);

    /// <summary>Konuşma başına son <paramref name="take"/> mesaj, eskiden yeniye.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConversationEntry>>> ListRecentMessagesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, int take, CancellationToken ct);

    /// <summary>Konuşma başına yanıt yazanların adları (yazıldığı andaki ad), ilk yanıt sırasıyla.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ListReplierNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken ct);

    /// <summary>Müşterinin bu klinikteki bütün konuşmaları ve hasta sahibinin okumadığı klinik mesajı olanlar.</summary>
    Task<OwnerConversationCounts> CountForOwnerAsync(Guid tenantId, Guid clinicId, Guid clientId, CancellationToken ct);

    /// <summary>Müşterinin bu klinikte verilen andan sonra yazdığı mesaj sayısı (gönderim sınırı).</summary>
    Task<int> CountOwnerMessagesSinceAsync(Guid tenantId, Guid clinicId, Guid clientId, DateTime sinceUtc, CancellationToken ct);
}

/// <param name="RoleNames">Operasyon claim adları (<c>Veteriner</c>, <c>Sekreter</c>…).</param>
public sealed record MessagingStaffMember(Guid UserId, string Name, IReadOnlyCollection<string> RoleNames)
{
    public string? Title => MessagingStaffTitles.Resolve(RoleNames);

    public bool IsVeterinarian => MessagingStaffTitles.IsVeterinarian(RoleNames);

    public ConversationAuthor ToAuthor() => new(UserId, Name, Title);
}

public interface IMessagingStaffReader
{
    Task<IReadOnlyList<MessagingStaffMember>> ListAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}
