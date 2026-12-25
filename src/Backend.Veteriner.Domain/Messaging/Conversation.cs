using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Messaging;

/// <summary>
/// Klinik–hasta sahibi konuşması (MSG-001…006, ADR-060; MESSAGING_API_CONTRACT.md). Bir müşteriye ve en çok bir hastaya bağlıdır; aynı
/// klinik + müşteri + hasta için en çok bir açık konuşma olur (benzersiz indeks). Zaman çizgisi <see cref="ConversationEntry"/>
/// kayıtlarıdır: sıra numarasını bu kök verir, kayıtlar değiştirilmez.
/// </summary>
public sealed class Conversation : AggregateRoot, ITenantOwned, IClinicScoped
{
    public const string ValidationCode = "Messaging.Validation";
    public const string ClosedCode = "Messaging.ConversationClosed";
    public const string NewMessageArrivedCode = "Messaging.NewMessageArrived";
    public const string PetAlreadyLinkedCode = "Messaging.PetAlreadyLinked";

    /// <summary>Kapalı konuşma bu süre içinde yazılırsa yeniden açılır; sonrasında yeni konuşma başlar.</summary>
    public static readonly TimeSpan ReopenWindow = TimeSpan.FromDays(7);

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ClientId { get; private set; }

    /// <summary>Boşsa genel konu.</summary>
    public Guid? PetId { get; private set; }

    public ConversationStatus Status { get; private set; }
    public ConversationTurn Turn { get; private set; }

    /// <summary>Yanıtlanmamış ilk hasta sahibi mesajının zamanı; sıra hasta sahibindeyse boş.</summary>
    public DateTime? AwaitingSinceUtc { get; private set; }

    /// <summary>Üstlenen kullanıcı; boşsa ortak sırada.</summary>
    public Guid? AssignedUserId { get; private set; }

    /// <summary>Zaman çizgisindeki son kayıt (mesaj ya da olay).</summary>
    public int LastSequence { get; private set; }

    /// <summary>Son mesajın sıra numarası (liste önizlemesi).</summary>
    public int LastMessageSequence { get; private set; }

    public int LastOwnerMessageSequence { get; private set; }
    public int LastClinicMessageSequence { get; private set; }

    /// <summary>Hasta sahibinin okuduğu son kayıt.</summary>
    public int OwnerLastReadSequence { get; private set; }

    public int MessageCount { get; private set; }
    public DateTime LastMessageAtUtc { get; private set; }

    /// <summary>Son mesai notunda söylenen açılış; aynı açılış için ikinci not yazılmaz.</summary>
    public DateTime? LastNoticeOpensAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }

    /// <summary>SQL Server rowversion.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    public bool IsOpen => Status == ConversationStatus.Open;

    /// <summary>Hasta sahibinin görmediği klinik mesajı var.</summary>
    public bool HasUnreadForOwner => LastClinicMessageSequence > OwnerLastReadSequence;

    private Conversation() { }

    public static Conversation Start(Guid tenantId, Guid clinicId, Guid clientId, Guid? petId, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (clientId == Guid.Empty)
            throw new ArgumentException("ClientId geçersiz.", nameof(clientId));
        if (petId == Guid.Empty)
            throw new ArgumentException("PetId geçersiz.", nameof(petId));

        return new Conversation
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            ClientId = clientId,
            PetId = petId,
            Status = ConversationStatus.Open,
            Turn = ConversationTurn.Owner,
            CreatedAtUtc = utcNow,
            LastMessageAtUtc = utcNow,
        };
    }

    /// <summary>Kapalı konuşma yeni mesajla yeniden açılabilir mi.</summary>
    public bool CanContinueAt(DateTime utcNow) => IsOpen || (ClosedAtUtc is { } closed && utcNow - closed <= ReopenWindow);

    /// <summary>
    /// Hasta sahibi mesajı: kapalıysa yeniden açar ve konuşmayı ortak sıraya döndürür, sırayı kliniğe geçirir. Bekleme, yanıtlanmamış
    /// ilk mesajdan başlar.
    /// </summary>
    public Result<IReadOnlyList<ConversationEntry>> AddOwnerMessage(
        Guid messageId, Guid ownerAccountId, Guid requestId, string? text, int attachmentCount, DateTime utcNow)
    {
        var body = ConversationEntry.NormalizeText(text, attachmentCount);
        if (!body.IsSuccess)
            return Result<IReadOnlyList<ConversationEntry>>.Failure(body.Error);

        var entries = new List<ConversationEntry>(2);
        if (!IsOpen)
        {
            AssignedUserId = null;
            AwaitingSinceUtc = null;
            entries.Add(Reopen(null, utcNow));
        }

        var message = ConversationEntry.OwnerMessage(this, NextSequence(), messageId, ownerAccountId, requestId, body.Value, attachmentCount, utcNow);
        entries.Add(message);
        LastOwnerMessageSequence = message.Sequence;
        // Yazan taraf kendinden önceki klinik mesajlarını görmüştür.
        OwnerLastReadSequence = message.Sequence;
        if (Turn == ConversationTurn.Owner || AwaitingSinceUtc is null)
            AwaitingSinceUtc = utcNow;
        Turn = ConversationTurn.Clinic;
        TouchMessage(message, utcNow);
        return Result<IReadOnlyList<ConversationEntry>>.Success(entries);
    }

    /// <summary>
    /// Klinik mesajı: yanıtlayan üstlenir, sıra hasta sahibine geçer. Kapalı konuşmaya yalnız <paramref name="reopenIfClosed"/>
    /// (kartdan yeni mesaj) ile yazılır; yanıt, kapatmayla çakışırsa reddedilir.
    /// </summary>
    public Result<IReadOnlyList<ConversationEntry>> AddClinicMessage(
        Guid messageId, ConversationAuthor author, Guid requestId, string? text, int attachmentCount, bool reopenIfClosed, DateTime utcNow)
    {
        if (!IsOpen && !reopenIfClosed)
            return Result<IReadOnlyList<ConversationEntry>>.Failure(ClosedCode, "Konuşma kapatıldı. Yanıtlamak için önce geri alın.");

        var body = ConversationEntry.NormalizeText(text, attachmentCount);
        if (!body.IsSuccess)
            return Result<IReadOnlyList<ConversationEntry>>.Failure(body.Error);

        var entries = new List<ConversationEntry>(3);
        if (!IsOpen)
            entries.Add(Reopen(author, utcNow));
        if (AssignedUserId != author.UserId)
        {
            AssignedUserId = author.UserId;
            entries.Add(ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Assigned, author, utcNow));
        }

        var message = ConversationEntry.ClinicMessage(this, NextSequence(), messageId, author, requestId, body.Value, attachmentCount, utcNow);
        entries.Add(message);
        LastClinicMessageSequence = message.Sequence;
        Turn = ConversationTurn.Owner;
        AwaitingSinceUtc = null;
        TouchMessage(message, utcNow);
        return Result<IReadOnlyList<ConversationEntry>>.Success(entries);
    }

    /// <summary>Mesai notu; aynı açılış saati için daha önce yazıldıysa <c>null</c>.</summary>
    public ConversationEntry? AddAfterHoursNotice(DateTime opensAtUtc, DateTime utcNow)
    {
        if (LastNoticeOpensAtUtc == opensAtUtc)
            return null;

        LastNoticeOpensAtUtc = opensAtUtc;
        return ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.AfterHoursNotice, null, utcNow, eventAtUtc: opensAtUtc);
    }

    /// <summary>Üstlenme ya da devir ("Hekime sor"). Zaten ondaysa <c>null</c> döner.</summary>
    public Result<ConversationEntry?> AssignTo(ConversationAuthor actor, Guid userId, string userName, DateTime utcNow)
    {
        if (!IsOpen)
            return Result<ConversationEntry?>.Failure(ClosedCode, "Konuşma kapatıldı. Devretmek için önce geri alın.");
        if (AssignedUserId == userId)
            return Result<ConversationEntry?>.Success(null);

        AssignedUserId = userId;
        return Result<ConversationEntry?>.Success(userId == actor.UserId
            ? ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Assigned, actor, utcNow)
            : ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Assigned, actor, utcNow, targetUserId: userId, targetName: userName));
    }

    /// <summary>
    /// Kapatır; sıra ve bekleme bilgisi geri alma için durur. <paramref name="seenSequence"/> kapatanın gördüğü son kayıttır: sonrasında
    /// hasta sahibi yazdıysa reddedilir. Zaten kapalıysa <c>null</c>.
    /// </summary>
    public Result<ConversationEntry?> Close(ConversationAuthor actor, int seenSequence, DateTime utcNow)
    {
        if (!IsOpen)
            return Result<ConversationEntry?>.Success(null);
        if (LastOwnerMessageSequence > seenSequence)
        {
            return Result<ConversationEntry?>.Failure(
                NewMessageArrivedCode, "Hasta sahibi bu sırada yeni mesaj yazdı; mesajı görüp yeniden kapatın.");
        }

        Status = ConversationStatus.Closed;
        ClosedAtUtc = utcNow;
        ClosedByUserId = actor.UserId;
        return Result<ConversationEntry?>.Success(ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Closed, actor, utcNow));
    }

    /// <summary>Kapatmayı geri alır; açıksa <c>null</c>.</summary>
    public ConversationEntry? UndoClose(ConversationAuthor actor, DateTime utcNow) => IsOpen ? null : Reopen(actor, utcNow);

    public Result<ConversationEntry> LinkPet(ConversationAuthor actor, Guid petId, string petName, DateTime utcNow)
    {
        if (petId == Guid.Empty)
            return Result<ConversationEntry>.Failure(ValidationCode, "Hasta geçersiz.");
        if (PetId is not null)
            return Result<ConversationEntry>.Failure(PetAlreadyLinkedCode, "Konuşma zaten bir hastaya bağlı.");

        PetId = petId;
        return Result<ConversationEntry>.Success(ConversationEntry.Event(
            this, NextSequence(), ConversationEntryKind.PetLinked, actor, utcNow, targetName: petName, relatedId: petId));
    }

    public ConversationEntry RecordAppointment(ConversationAuthor actor, Guid appointmentId, DateTime scheduledAtUtc, DateTime utcNow)
        => ConversationEntry.Event(
            this, NextSequence(), ConversationEntryKind.AppointmentCreated, actor, utcNow, relatedId: appointmentId, eventAtUtc: scheduledAtUtc);

    public ConversationEntry RecordFollowUp(ConversationAuthor actor, Guid noteId, DateTime followUpAtUtc, DateTime utcNow)
        => ConversationEntry.Event(
            this, NextSequence(), ConversationEntryKind.FollowUpCreated, actor, utcNow, relatedId: noteId, eventAtUtc: followUpAtUtc);

    /// <summary>Hasta sahibi okudu; geri gitmez, var olmayan kayda ilerlemez. Değişiklik olduysa <c>true</c>.</summary>
    public bool MarkReadByOwner(int sequence)
    {
        var target = Math.Min(sequence, LastSequence);
        if (target <= OwnerLastReadSequence)
            return false;

        OwnerLastReadSequence = target;
        return true;
    }

    /// <summary>Müşteri silindi (ADR-054) ya da anonimleştirildi (ADR-055): açık konuşma sırada kalmaz. Açık değilse <c>null</c>.</summary>
    public ConversationEntry? CloseWithClient(Guid userId, DateTime utcNow)
    {
        if (!IsOpen)
            return null;

        Status = ConversationStatus.Closed;
        ClosedAtUtc = utcNow;
        ClosedByUserId = userId;
        return ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Closed, null, utcNow);
    }

    private ConversationEntry Reopen(ConversationAuthor? actor, DateTime utcNow)
    {
        Status = ConversationStatus.Open;
        ClosedAtUtc = null;
        ClosedByUserId = null;
        return ConversationEntry.Event(this, NextSequence(), ConversationEntryKind.Reopened, actor, utcNow);
    }

    private int NextSequence() => ++LastSequence;

    private void TouchMessage(ConversationEntry message, DateTime utcNow)
    {
        LastMessageSequence = message.Sequence;
        LastMessageAtUtc = utcNow;
        MessageCount++;
    }
}
