using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Messaging;

/// <summary>
/// Konuşmanın zaman çizgisi kaydı: mesaj ya da olay. Yalnız <see cref="Conversation"/> üretir; sonradan değiştirilmez (tek istisna KVKK
/// anonimleştirmesi). Ekler <c>StoredFile</c> kayıtlarıdır, sahibi mesaj kaydıdır.
/// </summary>
public sealed class ConversationEntry : ITenantOwned, IClinicScoped
{
    public const int MaxTextLength = 4000;
    public const int MaxAttachments = 5;
    public const int NameMaxLength = 200;
    public const int TitleMaxLength = 100;
    public const string AnonymizedText = "(anonimleştirildi)";

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ConversationId { get; private set; }

    /// <summary>Konuşma içindeki sıra; konuşmada tekildir.</summary>
    public int Sequence { get; private set; }

    public ConversationEntryKind Kind { get; private set; }

    /// <summary>Mesaj metni; olayda ve metinsiz (yalnız ekli) mesajda boş.</summary>
    public string? Text { get; private set; }

    public int AttachmentCount { get; private set; }

    /// <summary>İşlemi yapan klinik kullanıcısı; hasta sahibi ve sistem kayıtlarında boş.</summary>
    public Guid? AuthorUserId { get; private set; }

    public string? AuthorName { get; private set; }
    public string? AuthorTitle { get; private set; }

    /// <summary>Mesajı yazan portal hesabı.</summary>
    public Guid? OwnerAccountId { get; private set; }

    /// <summary>Devredilen kullanıcı.</summary>
    public Guid? TargetUserId { get; private set; }

    /// <summary>Devredilen kullanıcının ya da bağlanan hastanın adı.</summary>
    public string? TargetName { get; private set; }

    /// <summary>Olayın kaydı: hasta, randevu ya da görüşme notu.</summary>
    public Guid? RelatedId { get; private set; }

    /// <summary>Olayın gösterdiği zaman: açılış, randevu ya da tekrar arama günü.</summary>
    public DateTime? EventAtUtc { get; private set; }

    /// <summary>İstemcinin tekrar koruma kimliği; yalnız mesajlarda, kiracıda tekildir.</summary>
    public Guid? RequestId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public bool IsMessage => Kind is ConversationEntryKind.OwnerMessage or ConversationEntryKind.ClinicMessage;

    private ConversationEntry() { }

    /// <summary>Kırpılmış metin; dosya varsa boş olabilir.</summary>
    public static Result<string?> NormalizeText(string? text, int attachmentCount)
    {
        if (attachmentCount is < 0 or > MaxAttachments)
            return Result<string?>.Failure(Conversation.ValidationCode, $"Bir mesaja en çok {MaxAttachments} dosya eklenebilir.");

        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return attachmentCount > 0
                ? Result<string?>.Success(null)
                : Result<string?>.Failure(Conversation.ValidationCode, "Mesaj boş olamaz.");
        }

        return trimmed.Length > MaxTextLength
            ? Result<string?>.Failure(Conversation.ValidationCode, $"Mesaj en fazla {MaxTextLength} karakter olabilir.")
            : Result<string?>.Success(trimmed);
    }

    /// <summary>KVKK anonimleştirme (ADR-055): metin silinir; sıra, zaman ve yazan taraf kalır. Tekrar çağrı etkisizdir.</summary>
    public void Anonymize()
    {
        if (IsMessage && Text is not null)
            Text = AnonymizedText;
        if (Kind == ConversationEntryKind.PetLinked)
            TargetName = null;
    }

    internal static ConversationEntry OwnerMessage(
        Conversation conversation, int sequence, Guid id, Guid ownerAccountId, Guid requestId, string? text, int attachmentCount, DateTime utcNow)
    {
        var entry = Message(conversation, sequence, id, ConversationEntryKind.OwnerMessage, requestId, text, attachmentCount, utcNow);
        entry.OwnerAccountId = ownerAccountId;
        return entry;
    }

    internal static ConversationEntry ClinicMessage(
        Conversation conversation, int sequence, Guid id, ConversationAuthor author, Guid requestId, string? text, int attachmentCount, DateTime utcNow)
    {
        var entry = Message(conversation, sequence, id, ConversationEntryKind.ClinicMessage, requestId, text, attachmentCount, utcNow);
        entry.SetAuthor(author);
        return entry;
    }

    internal static ConversationEntry Event(
        Conversation conversation,
        int sequence,
        ConversationEntryKind kind,
        ConversationAuthor? actor,
        DateTime utcNow,
        Guid? targetUserId = null,
        string? targetName = null,
        Guid? relatedId = null,
        DateTime? eventAtUtc = null)
    {
        var entry = Create(conversation, sequence, Guid.NewGuid(), kind, utcNow);
        entry.SetAuthor(actor);
        entry.TargetUserId = targetUserId;
        entry.TargetName = Truncate(targetName, NameMaxLength);
        entry.RelatedId = relatedId;
        entry.EventAtUtc = eventAtUtc;
        return entry;
    }

    private static ConversationEntry Message(
        Conversation conversation, int sequence, Guid id, ConversationEntryKind kind, Guid requestId, string? text, int attachmentCount, DateTime utcNow)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Mesaj kimliği geçersiz.", nameof(id));
        if (requestId == Guid.Empty)
            throw new ArgumentException("RequestId geçersiz.", nameof(requestId));

        var entry = Create(conversation, sequence, id, kind, utcNow);
        entry.RequestId = requestId;
        entry.Text = text;
        entry.AttachmentCount = attachmentCount;
        return entry;
    }

    private static ConversationEntry Create(Conversation conversation, int sequence, Guid id, ConversationEntryKind kind, DateTime utcNow) => new()
    {
        Id = id,
        TenantId = conversation.TenantId,
        ClinicId = conversation.ClinicId,
        ConversationId = conversation.Id,
        Sequence = sequence,
        Kind = kind,
        CreatedAtUtc = utcNow,
    };

    private void SetAuthor(ConversationAuthor? author)
    {
        AuthorUserId = author?.UserId;
        AuthorName = Truncate(author?.Name, NameMaxLength);
        AuthorTitle = Truncate(author?.Title, TitleMaxLength);
    }

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
