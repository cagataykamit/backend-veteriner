using System.Linq.Expressions;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.ClientContactNotes;

/// <summary>
/// Müşteri kartına tarihli görüşme notu (P4-14; CLIENT_CONTACT_NOTES_API_CONTRACT.md): "aradım, açmadı", "yarın gelecek",
/// "borcu hatırlattım". Müşterinin tek metinlik kalıcı notundan (<c>Client.Notes</c>) ayrıdır. Yazıldığı klinikte durur; silme yumuşaktır.
/// Kim düzenleyebilir kuralı uygulama katmanındadır (yazan ya da yönetme izni).
/// </summary>
public sealed class ClientContactNote : ITenantOwned, IClinicScoped
{
    public const int MaxTextLength = 2000;
    public const string ValidationCode = "ClientContactNotes.Validation";
    public const string AnonymizedText = "(anonimleştirildi)";
    public const string NoFollowUpCode = "ClientContactNotes.NoFollowUp";
    public const string FollowUpAlreadyDoneCode = "ClientContactNotes.FollowUpAlreadyDone";

    /// <summary>Saat farkına tolerans: bundan ileri görüşme zamanı gelecek sayılır.</summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }

    /// <summary>Notun yazıldığı klinik (okuma kapsamı); müşteri kiracı genelidir, not klinik kaydıdır.</summary>
    public Guid ClinicId { get; private set; }

    public Guid ClientId { get; private set; }

    /// <summary>İsteğe bağlı ilgili hasta; müşterinin hastası olduğu uygulama katmanında denetlenir.</summary>
    public Guid? PetId { get; private set; }

    public DateTime ContactedAtUtc { get; private set; }
    public ClientContactChannel Channel { get; private set; }
    public string Text { get; private set; } = string.Empty;

    /// <summary>"Tekrar ara" günü (İstanbul günü); görüşme gününden önce olamaz.</summary>
    public DateOnly? FollowUpOn { get; private set; }

    /// <summary>"Arandı" ile kapatıldı (Bugün açık işi düşer); "tekrar ara" günü değişirse yeniden açılır.</summary>
    public DateTime? FollowUpDoneAtUtc { get; private set; }

    public Guid? FollowUpDoneByUserId { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public Guid? DeletedByUserId { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    /// <summary>
    /// Bugün açık işi (tek yer): silinmemiş, "tekrar ara" günü verilen güne kadar gelmiş ve "Arandı" ile kapatılmamış not.
    /// Pencere yoktur: bilinçli yazılmış hatırlatmadır, kapatılana kadar görünür.
    /// </summary>
    public static Expression<Func<ClientContactNote, bool>> FollowUpDueOn(DateOnly localDate)
        => n => n.DeletedAtUtc == null && n.FollowUpOn != null && n.FollowUpOn <= localDate && n.FollowUpDoneAtUtc == null;

    private ClientContactNote() { }

    /// <param name="contactDay">Görüşme zamanının İstanbul günü; "tekrar ara" günü bundan önce olamaz.</param>
    public static Result<ClientContactNote> Create(
        Guid tenantId,
        Guid clinicId,
        Guid clientId,
        Guid? petId,
        DateTime contactedAtUtc,
        DateOnly contactDay,
        ClientContactChannel channel,
        string? text,
        DateOnly? followUpOn,
        Guid createdByUserId,
        DateTime nowUtc)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            return Invalid("Kiracı ve klinik belirlenmelidir.");
        if (clientId == Guid.Empty)
            return Invalid("Müşteri geçersiz.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Yazan kullanıcı geçersiz.");

        var note = new ClientContactNote
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            ClientId = clientId,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        };
        var applied = note.Apply(petId, contactedAtUtc, contactDay, channel, text, followUpOn, nowUtc);
        return applied.IsSuccess ? Result<ClientContactNote>.Success(note) : Result<ClientContactNote>.Failure(applied.Error);
    }

    /// <summary>Notun tüm alanlarını yeniden yazar; geçersizse hiçbir alan değişmez.</summary>
    public Result Update(
        Guid? petId,
        DateTime contactedAtUtc,
        DateOnly contactDay,
        ClientContactChannel channel,
        string? text,
        DateOnly? followUpOn,
        Guid updatedByUserId,
        DateTime nowUtc)
    {
        if (IsDeleted)
            return Result.Failure("ClientContactNotes.NotFound", "Görüşme notu bulunamadı.");
        if (updatedByUserId == Guid.Empty)
            return Result.Failure(ValidationCode, "Düzenleyen kullanıcı geçersiz.");

        var applied = Apply(petId, contactedAtUtc, contactDay, channel, text, followUpOn, nowUtc);
        if (!applied.IsSuccess)
            return applied;

        UpdatedByUserId = updatedByUserId;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return Result.Success();
    }

    /// <summary>"Tekrar ara"yı kapatır ("Arandı"). Günü gelmeden de kapatılabilir; ikinci kapatma çakışmadır.</summary>
    public Result MarkFollowUpDone(Guid userId, DateTime nowUtc)
    {
        if (IsDeleted)
            return Result.Failure("ClientContactNotes.NotFound", "Görüşme notu bulunamadı.");
        if (FollowUpOn is null)
            return Result.Failure(NoFollowUpCode, "Bu notta tekrar arama günü yok.");
        if (FollowUpDoneAtUtc is not null)
            return Result.Failure(FollowUpAlreadyDoneCode, "Bu not zaten arandı olarak işaretlenmiş.");
        if (userId == Guid.Empty)
            return Result.Failure(ValidationCode, "Kullanıcı geçersiz.");

        FollowUpDoneAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        FollowUpDoneByUserId = userId;
        return Result.Success();
    }

    /// <summary>Yumuşak silme; tekrar çağrı etkisizdir.</summary>
    public void Delete(Guid deletedByUserId, DateTime nowUtc)
    {
        if (IsDeleted)
            return;

        DeletedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        DeletedByUserId = deletedByUserId;
    }

    /// <summary>KVKK anonimleştirme (ADR-055): metin kişisel veri içerir; silinir, not kapanır. Tekrar çağrı etkisizdir.</summary>
    public void Anonymize(Guid userId, DateTime nowUtc)
    {
        Text = AnonymizedText;
        FollowUpOn = null;
        FollowUpDoneAtUtc = null;
        FollowUpDoneByUserId = null;
        Delete(userId, nowUtc);
    }

    private static Result<ClientContactNote> Invalid(string message) => Result<ClientContactNote>.Failure(ValidationCode, message);

    private Result Apply(
        Guid? petId,
        DateTime contactedAtUtc,
        DateOnly contactDay,
        ClientContactChannel channel,
        string? text,
        DateOnly? followUpOn,
        DateTime nowUtc)
    {
        if (!Enum.IsDefined(channel))
            return Result.Failure(ValidationCode, "Görüşme kanalı geçersiz.");

        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return Result.Failure(ValidationCode, "Not metni boş olamaz.");
        if (trimmed.Length > MaxTextLength)
            return Result.Failure(ValidationCode, $"Not metni en fazla {MaxTextLength} karakter olabilir.");

        var contacted = DateTime.SpecifyKind(contactedAtUtc, DateTimeKind.Utc);
        if (contacted > DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc) + FutureTolerance)
            return Result.Failure(ValidationCode, "Görüşme zamanı gelecekte olamaz.");
        if (followUpOn is { } followUp && followUp < contactDay)
            return Result.Failure(ValidationCode, "Tekrar arama günü görüşme gününden önce olamaz.");
        if (petId == Guid.Empty)
            return Result.Failure(ValidationCode, "Hasta geçersiz.");

        PetId = petId;
        ContactedAtUtc = contacted;
        Channel = channel;
        Text = trimmed;
        if (followUpOn != FollowUpOn)
        {
            // Yeni gün yeni hatırlatmadır: "Arandı" işareti düşer.
            FollowUpDoneAtUtc = null;
            FollowUpDoneByUserId = null;
        }

        FollowUpOn = followUpOn;
        return Result.Success();
    }
}
