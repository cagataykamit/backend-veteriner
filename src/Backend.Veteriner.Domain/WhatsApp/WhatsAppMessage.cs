using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.WhatsApp;

public enum WhatsAppMessageKind
{
    AppointmentReminder = 0,
    VaccinationReminder = 1,

    /// <summary>Ayarlar ekranından gönderilen deneme iletisi.</summary>
    Test = 2,
}

/// <summary>
/// İletinin yaşamı. Meta kabul edince <see cref="Accepted"/>; sonrası webhook ile <see cref="Sent"/> → <see cref="Delivered"/> →
/// <see cref="Read"/> ya da <see cref="Failed"/>. Sayısal değerler stabildir.
/// </summary>
public enum WhatsAppMessageStatus
{
    /// <summary>Gönderim sırasında (ilk deneme ya da yeniden deneme bekliyor).</summary>
    Pending = 0,

    /// <summary>Meta'ya istek atıldı, yanıt yazılmadı. Takılı kalırsa yeniden gönderilmez (çift ileti riski), başarısız sayılır.</summary>
    Sending = 1,

    /// <summary>Meta isteği kabul etti, ileti kimliği (wamid) var.</summary>
    Accepted = 2,

    Sent = 3,
    Delivered = 4,
    Read = 5,
    Failed = 6,

    /// <summary>Gönderilmedi (telefon geçersiz, randevu saati geçti…); neden <see cref="WhatsAppMessage.LastErrorMessage"/>.</summary>
    Skipped = 7,
}

/// <summary>
/// Kliniğin WhatsApp numarasından giden tek ileti (ADR-057): gönderim geçmişi, tekrar engeli ve teslim durumu. Tenant + DedupeKey
/// benzersizdir; aynı hatırlatma iki kez yazılamaz. İçerik saklanmaz, yalnız şablon adı ve asgari parametreler (yeniden denemede aynı ileti).
/// </summary>
public sealed class WhatsAppMessage : ITenantOwned
{
    public const int MaxPhoneLength = 20;
    public const int MaxDedupeKeyLength = 200;
    public const int MaxProviderMessageIdLength = 200;
    public const int MaxErrorLength = 500;
    public const int MaxParametersLength = 2000;
    public const int MaxAttempts = 5;

    /// <summary>Yeniden deneme beklemeleri (deneme sayısına göre).</summary>
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public WhatsAppMessageKind Kind { get; private set; }
    public Guid? SourceEntityId { get; private set; }
    public Guid? ClientId { get; private set; }
    public string RecipientPhone { get; private set; } = default!;
    public string TemplateName { get; private set; } = default!;
    public string TemplateLanguage { get; private set; } = default!;

    /// <summary>Şablon gövde parametreleri (JSON dizi); yeniden denemede aynı ileti gider. Teşhis ve tutar taşımaz.</summary>
    public string ParametersJson { get; private set; } = "[]";

    public string DedupeKey { get; private set; } = default!;
    public WhatsAppMessageStatus Status { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }

    /// <summary>Bu andan sonra gönderilmez (ör. randevu saati).</summary>
    public DateTime? ExpiresAtUtc { get; private set; }

    public string? LastErrorCode { get; private set; }
    public string? LastErrorMessage { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SendingStartedAtUtc { get; private set; }
    public DateTime? AcceptedAtUtc { get; private set; }
    public DateTime? DeliveredAtUtc { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }
    public DateTime? FailedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private WhatsAppMessage() { }

    public static WhatsAppMessage Create(
        Guid tenantId,
        Guid clinicId,
        WhatsAppMessageKind kind,
        Guid? sourceEntityId,
        Guid? clientId,
        string recipientPhone,
        string templateName,
        string templateLanguage,
        string parametersJson,
        string dedupeKey,
        DateTime? expiresAtUtc,
        Guid? createdByUserId,
        DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (string.IsNullOrWhiteSpace(dedupeKey) || dedupeKey.Length > MaxDedupeKeyLength)
            throw new ArgumentException("DedupeKey geçersiz.", nameof(dedupeKey));
        if (parametersJson.Length > MaxParametersLength)
            throw new ArgumentException("Parametreler çok uzun.", nameof(parametersJson));

        return new WhatsAppMessage
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Kind = kind,
            SourceEntityId = sourceEntityId,
            ClientId = clientId,
            RecipientPhone = (recipientPhone ?? string.Empty).Trim(),
            TemplateName = templateName,
            TemplateLanguage = templateLanguage,
            ParametersJson = parametersJson,
            DedupeKey = dedupeKey,
            Status = WhatsAppMessageStatus.Pending,
            NextAttemptAtUtc = utcNow,
            ExpiresAtUtc = expiresAtUtc,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = utcNow,
        };
    }

    public bool IsDue(DateTime utcNow) => Status == WhatsAppMessageStatus.Pending && (NextAttemptAtUtc is null || NextAttemptAtUtc <= utcNow);

    public bool IsExpired(DateTime utcNow) => ExpiresAtUtc is { } expires && expires <= utcNow;

    /// <summary>
    /// Otomatik hatırlatma kişiye gitti ya da gitmek üzere (sırada, gönderiliyor, Meta kabul etti, teslim, okundu): aynı hatırlatma
    /// personelce elle ikinci kez gönderilmez. Başarısız ve atlanan ileti elle gönderime açıktır.
    /// </summary>
    public bool CoversReminder => Status is WhatsAppMessageStatus.Pending or WhatsAppMessageStatus.Sending or WhatsAppMessageStatus.Accepted
        or WhatsAppMessageStatus.Sent or WhatsAppMessageStatus.Delivered or WhatsAppMessageStatus.Read;

    /// <summary>İstek atılmadan önce yazılır (kaydedilir); yanıt gelmeden süreç düşerse ileti yeniden gönderilmez.</summary>
    public Result BeginSending(DateTime utcNow)
    {
        if (Status != WhatsAppMessageStatus.Pending)
            return Result.Failure("WhatsApp.InvalidState", "İleti gönderim beklemiyor.");
        Status = WhatsAppMessageStatus.Sending;
        Attempts++;
        SendingStartedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public void MarkAccepted(string providerMessageId, DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Accepted;
        ProviderMessageId = Clip(providerMessageId, MaxProviderMessageIdLength);
        AcceptedAtUtc = utcNow;
        NextAttemptAtUtc = null;
        LastErrorCode = null;
        LastErrorMessage = null;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Geçici hata: deneme hakkı varsa beklemeyle yeniden sıraya girer, yoksa başarısız olur. <paramref name="retryAfter"/> verilirse
    /// (ör. günlük sınır) en az o kadar beklenir.
    /// </summary>
    public void MarkRetry(string? errorCode, string message, DateTime utcNow, TimeSpan? retryAfter = null)
    {
        if (Attempts >= MaxAttempts)
        {
            MarkFailed(errorCode, message, utcNow);
            return;
        }

        var delay = RetryDelays[Math.Clamp(Attempts - 1, 0, RetryDelays.Length - 1)];
        if (retryAfter is { } after && after > delay)
            delay = after;
        Status = WhatsAppMessageStatus.Pending;
        NextAttemptAtUtc = utcNow + delay;
        SetError(errorCode, message);
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Gönderimi denemeden ertele (hesap günlük sınırı doldu); deneme sayısı artmaz.</summary>
    public void Defer(string message, DateTime until, DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Pending;
        NextAttemptAtUtc = until;
        SetError("DailyLimit", message);
        UpdatedAtUtc = utcNow;
    }

    public void MarkFailed(string? errorCode, string message, DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Failed;
        FailedAtUtc = utcNow;
        NextAttemptAtUtc = null;
        SetError(errorCode, message);
        UpdatedAtUtc = utcNow;
    }

    public void MarkSkipped(string reason, DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Skipped;
        NextAttemptAtUtc = null;
        SetError(null, reason);
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Webhook durumu. Meta durumları sırasız gönderebilir: durum yalnız ileri gider (gönderildi → teslim → okundu); başarısız,
    /// teslim edilmiş iletiyi geri almaz.
    /// </summary>
    public bool ApplyDeliveryStatus(WhatsAppMessageStatus status, DateTime atUtc, string? errorCode, string? errorMessage, DateTime utcNow)
    {
        if (status is not (WhatsAppMessageStatus.Sent or WhatsAppMessageStatus.Delivered or WhatsAppMessageStatus.Read or WhatsAppMessageStatus.Failed))
            return false;

        if (status == WhatsAppMessageStatus.Failed)
        {
            if (Status is WhatsAppMessageStatus.Delivered or WhatsAppMessageStatus.Read or WhatsAppMessageStatus.Failed)
                return false;
            Status = WhatsAppMessageStatus.Failed;
            FailedAtUtc = atUtc;
            SetError(errorCode, errorMessage ?? "İleti teslim edilemedi.");
            UpdatedAtUtc = utcNow;
            return true;
        }

        var changed = false;
        if (status is WhatsAppMessageStatus.Delivered or WhatsAppMessageStatus.Read && DeliveredAtUtc is null)
        {
            DeliveredAtUtc = atUtc;
            changed = true;
        }

        if (status == WhatsAppMessageStatus.Read && ReadAtUtc is null)
        {
            ReadAtUtc = atUtc;
            changed = true;
        }

        if (Rank(status) <= Rank(Status))
        {
            if (changed)
                UpdatedAtUtc = utcNow;
            return changed;
        }

        Status = status;
        if (status is WhatsAppMessageStatus.Delivered or WhatsAppMessageStatus.Read)
        {
            FailedAtUtc = null;
            LastErrorCode = null;
            LastErrorMessage = null;
        }

        UpdatedAtUtc = utcNow;
        return true;
    }

    /// <summary>Müşteri anonimleştirildi (ADR-055): alıcı numarası silinir; gönderim sayısı ve tarihi kalır.</summary>
    public void Anonymize(DateTime utcNow)
    {
        RecipientPhone = string.Empty;
        ParametersJson = "[]";
        UpdatedAtUtc = utcNow;
    }

    private static int Rank(WhatsAppMessageStatus status) => status switch
    {
        WhatsAppMessageStatus.Accepted => 1,
        WhatsAppMessageStatus.Sent => 2,
        WhatsAppMessageStatus.Delivered => 3,
        WhatsAppMessageStatus.Read => 4,
        _ => 0,
    };

    private void SetError(string? code, string? message)
    {
        LastErrorCode = Clip(code, 50);
        LastErrorMessage = Clip(message, MaxErrorLength);
    }

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        return text.Length > max ? text[..max] : text;
    }
}
