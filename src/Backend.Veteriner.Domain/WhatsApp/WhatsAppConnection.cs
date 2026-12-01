using System.Security.Cryptography;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.WhatsApp;

public enum WhatsAppConnectionStatus
{
    NotConnected = 0,
    Connected = 1,

    /// <summary>Meta belirteci reddetti (süresi doldu ya da geri alındı); klinik yeni belirteç girer.</summary>
    ReauthorizationRequired = 2,
}

/// <summary>
/// Belirtecin nereden geldiği (ADR-057 K2). Bugün klinik kendi Meta hesabında ürettiği kalıcı belirteci girer; Vetinity Tech Provider
/// olunca Embedded Signup ile alınan iş belirteci aynı bağlantıya yazılır. Gönderim kodu ikisinde ortaktır.
/// </summary>
public enum WhatsAppConnectionMethod
{
    ClinicOwnedToken = 0,
    EmbeddedSignup = 1,
}

/// <summary>
/// Kliniğin kendi WhatsApp Business (Cloud API) hesabı bağlantısı (ADR-057). Tenant + Clinic benzersiz. Belirteç ve uygulama gizli
/// anahtarı şifreli saklanır; çözmek uygulama katmanının işidir, hiçbir yanıtta ve günlükte yer almaz. Panelde belirtecin yalnız son dört
/// karakteri görünür.
/// </summary>
public sealed class WhatsAppConnection : ITenantOwned
{
    public const int MaxIdLength = 50;
    public const int MaxNameLength = 200;
    public const int MaxMessageLength = 500;
    public const int MaxTemplateNameLength = 100;
    public const int MaxLanguageLength = 10;
    public const string DefaultLanguage = "tr";

    /// <summary>Gönderimi açarken onaylanan beyan (Meta opt-in kuralı); metin değişirse <see cref="CurrentOptInDeclarationVersion"/> artar.</summary>
    public const string OptInDeclarationText =
        "Hasta sahiplerimizden, kliniğimizin adıyla WhatsApp'tan randevu ve aşı hatırlatması alma onayı alıyoruz. "
        + "Hatırlatma istemeyen müşterinin kartında \"Hatırlatma istemiyor\" işaretlenir; ona hiçbir kanaldan hatırlatma gitmez.";

    public const string CurrentOptInDeclarationVersion = "2026-12-01";
    public const string OptInDeclarationRequiredCode = "WhatsApp.Validation.OptInDeclarationRequired";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public WhatsAppConnectionMethod Method { get; private set; }
    public WhatsAppConnectionStatus Status { get; private set; }

    /// <summary>Meta'daki numara kimliği (Phone Number ID); gönderim adresi bundan kurulur.</summary>
    public string? PhoneNumberId { get; private set; }

    /// <summary>WhatsApp Business hesabı kimliği (WABA ID); şablonlar bu hesaptadır.</summary>
    public string? BusinessAccountId { get; private set; }

    public string? DisplayPhoneNumber { get; private set; }
    public string? VerifiedName { get; private set; }
    public string? QualityRating { get; private set; }

    /// <summary>Meta'nın bildirdiği 24 saatlik farklı alıcı sınırı (ör. 250); okunamadıysa <c>null</c>.</summary>
    public int? DailyRecipientLimit { get; private set; }

    public string? ProtectedAccessToken { get; private set; }
    public string? AccessTokenLast4 { get; private set; }

    /// <summary>Webhook imzasını (X-Hub-Signature-256) doğrulayan uygulama gizli anahtarı; kliniğin kendi Meta uygulamasındandır.</summary>
    public string? ProtectedAppSecret { get; private set; }

    /// <summary>Webhook adresindeki yönlendirme anahtarı; gizli değildir (kimlik doğrulama imzayla yapılır).</summary>
    public string WebhookKey { get; private set; } = default!;

    /// <summary>Meta'nın webhook doğrulamasında (hub.verify_token) beklenen değer; klinik Meta uygulamasına yapıştırır.</summary>
    public string WebhookVerifyToken { get; private set; } = default!;

    public DateTime? WebhookVerifiedAtUtc { get; private set; }
    public DateTime? LastWebhookAtUtc { get; private set; }

    /// <summary>Otomatik hatırlatma gönderimi açık mı (klinik açar; bağlantı kurulunca kapalı başlar).</summary>
    public bool SendingEnabled { get; private set; }

    /// <summary>
    /// Meta opt-in beyanı (ADR-057 K7): gönderimi açan yönetici, hasta sahiplerinden kliniğin adıyla WhatsApp'tan hatırlatma alma onayı
    /// alındığını beyan eder. Kim, ne zaman ve hangi metin sürümüyle tutulur; metin değişince yeniden istenir.
    /// </summary>
    public DateTime? OptInDeclaredAtUtc { get; private set; }
    public Guid? OptInDeclaredByUserId { get; private set; }
    public string? OptInDeclarationVersion { get; private set; }

    public string AppointmentTemplateName { get; private set; } = default!;
    public string VaccinationTemplateName { get; private set; } = default!;
    public string TemplateLanguage { get; private set; } = DefaultLanguage;

    /// <summary>Hesap genelinde gönderimi durduran son sorun (yetki, ödeme, hesap kilidi); <c>null</c> = sorun yok.</summary>
    public string? SendingBlockedReason { get; private set; }
    public DateTime? SendingBlockedAtUtc { get; private set; }

    public Guid? ConnectedByUserId { get; private set; }
    public DateTime? ConnectedAtUtc { get; private set; }
    public DateTime? LastVerifiedAtUtc { get; private set; }
    public bool? LastVerificationOk { get; private set; }
    public string? LastVerificationMessage { get; private set; }
    public DateTime? DisconnectedAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = default!;

    public bool IsUsable => Status == WhatsAppConnectionStatus.Connected && ProtectedAccessToken is not null && PhoneNumberId is not null;

    public bool HasCurrentOptInDeclaration => OptInDeclarationVersion == CurrentOptInDeclarationVersion && OptInDeclaredAtUtc is not null;

    /// <summary>Otomatik hatırlatma şimdi gönderilebilir mi: bağlı, klinik açmış ve beyanı geçerli, hesap düzeyinde engel yok.</summary>
    public bool CanSendReminders => IsUsable && SendingEnabled && HasCurrentOptInDeclaration && SendingBlockedReason is null;

    private WhatsAppConnection() { }

    public static WhatsAppConnection Create(Guid tenantId, Guid clinicId, string appointmentTemplateName, string vaccinationTemplateName, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));

        return new WhatsAppConnection
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Method = WhatsAppConnectionMethod.ClinicOwnedToken,
            Status = WhatsAppConnectionStatus.NotConnected,
            WebhookKey = RandomToken(16),
            WebhookVerifyToken = RandomToken(24),
            AppointmentTemplateName = appointmentTemplateName,
            VaccinationTemplateName = vaccinationTemplateName,
            CreatedAtUtc = utcNow,
        };
    }

    /// <summary>
    /// Kimlik bilgileri girildi ve Meta numarayı doğruladı. Gönderim kapalı başlar (klinik şablonlar onaylanınca açar); numara
    /// değiştiyse webhook doğrulaması sıfırlanır.
    /// </summary>
    public void Connect(
        WhatsAppConnectionMethod method,
        string phoneNumberId,
        string businessAccountId,
        string protectedAccessToken,
        string accessTokenLast4,
        string? protectedAppSecret,
        Guid userId,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(phoneNumberId))
            throw new ArgumentException("Numara kimliği boş olamaz.", nameof(phoneNumberId));
        if (string.IsNullOrWhiteSpace(businessAccountId))
            throw new ArgumentException("Hesap kimliği boş olamaz.", nameof(businessAccountId));
        if (string.IsNullOrWhiteSpace(protectedAccessToken))
            throw new ArgumentException("Belirteç boş olamaz.", nameof(protectedAccessToken));

        var numberChanged = !string.Equals(PhoneNumberId, phoneNumberId.Trim(), StringComparison.Ordinal);
        Method = method;
        PhoneNumberId = Clip(phoneNumberId, MaxIdLength);
        BusinessAccountId = Clip(businessAccountId, MaxIdLength);
        ProtectedAccessToken = protectedAccessToken;
        AccessTokenLast4 = Clip(accessTokenLast4, 4);
        if (protectedAppSecret is not null)
            ProtectedAppSecret = protectedAppSecret;
        Status = WhatsAppConnectionStatus.Connected;
        ConnectedByUserId = userId;
        ConnectedAtUtc = utcNow;
        DisconnectedAtUtc = null;
        SendingBlockedReason = null;
        SendingBlockedAtUtc = null;
        if (numberChanged)
        {
            SendingEnabled = false;
            WebhookVerifiedAtUtc = null;
            LastWebhookAtUtc = null;
        }

        UpdatedAtUtc = utcNow;
    }

    /// <summary>Meta'dan okunan numara bilgisi; sınama başarılıysa hesap düzeyindeki yetki engeli kalkar.</summary>
    public void RecordVerification(
        bool ok, string? message, string? displayPhoneNumber, string? verifiedName, string? qualityRating, int? dailyRecipientLimit, DateTime utcNow)
    {
        LastVerifiedAtUtc = utcNow;
        LastVerificationOk = ok;
        LastVerificationMessage = Clip(message, MaxMessageLength);
        if (ok)
        {
            DisplayPhoneNumber = Clip(displayPhoneNumber, MaxIdLength) ?? DisplayPhoneNumber;
            VerifiedName = Clip(verifiedName, MaxNameLength) ?? VerifiedName;
            QualityRating = Clip(qualityRating, MaxIdLength) ?? QualityRating;
            DailyRecipientLimit = dailyRecipientLimit ?? DailyRecipientLimit;
            SendingBlockedReason = null;
            SendingBlockedAtUtc = null;
        }

        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Gönderim anahtarı ve şablon adları. Gönderimi açmak geçerli sürümde opt-in beyanı ister: beyan yoksa ya da eski sürümdeyse
    /// <paramref name="optInDeclarationAccepted"/> true olmalı; onaylanan beyan kim / ne zaman / sürümle yazılır.
    /// </summary>
    public Result UpdateSettings(
        bool sendingEnabled,
        bool optInDeclarationAccepted,
        string appointmentTemplateName,
        string vaccinationTemplateName,
        string templateLanguage,
        Guid userId,
        DateTime utcNow)
    {
        var appointment = TemplateName(appointmentTemplateName);
        var vaccination = TemplateName(vaccinationTemplateName);
        if (appointment is null || vaccination is null)
        {
            return Result.Failure(
                "WhatsApp.Validation",
                "Şablon adı küçük harf, rakam ve alt çizgiden oluşmalı (en çok 100 karakter).");
        }

        var language = templateLanguage?.Trim();
        if (string.IsNullOrEmpty(language) || language.Length > MaxLanguageLength || !language.All(c => char.IsAsciiLetter(c) || c == '_'))
            return Result.Failure("WhatsApp.Validation", "Şablon dili geçersiz (ör. tr).");
        if (sendingEnabled && !IsUsable)
            return Result.Failure("WhatsApp.NotConnected", "Gönderimi açmak için önce WhatsApp hesabını bağlayın.");
        if (sendingEnabled && !HasCurrentOptInDeclaration && !optInDeclarationAccepted)
            return Result.Failure(OptInDeclarationRequiredCode, "Gönderimi açmak için hasta sahiplerinden onay alındığını beyan etmelisiniz.");

        if (optInDeclarationAccepted)
        {
            OptInDeclaredAtUtc = utcNow;
            OptInDeclaredByUserId = userId;
            OptInDeclarationVersion = CurrentOptInDeclarationVersion;
        }

        SendingEnabled = sendingEnabled;
        AppointmentTemplateName = appointment;
        VaccinationTemplateName = vaccination;
        TemplateLanguage = language;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Meta webhook doğrulaması (hub.challenge) başarılı oldu.</summary>
    public void MarkWebhookVerified(DateTime utcNow)
    {
        WebhookVerifiedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public void MarkWebhookReceived(DateTime utcNow)
    {
        LastWebhookAtUtc = utcNow;
        WebhookVerifiedAtUtc ??= utcNow;
    }

    /// <summary>Hesap genelinde kalıcı sorun (ödeme yöntemi, hesap kilidi): otomatik gönderim durur, panel nedeni gösterir.</summary>
    public void BlockSending(string reason, DateTime utcNow)
    {
        SendingBlockedReason = Clip(reason, MaxMessageLength);
        SendingBlockedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Meta belirteci reddetti: belirteç silinir, gönderim durur, klinik yeni belirteç girer.</summary>
    public void RequireReauthorization(string message, DateTime utcNow)
    {
        Status = WhatsAppConnectionStatus.ReauthorizationRequired;
        ProtectedAccessToken = null;
        AccessTokenLast4 = null;
        BlockSending(message, utcNow);
        RecordVerification(false, message, null, null, null, null, utcNow);
    }

    /// <summary>Bağlantıyı koparır: gizli bilgiler silinir, gönderim kapanır; ileti geçmişi kalır.</summary>
    public void Disconnect(DateTime utcNow)
    {
        Status = WhatsAppConnectionStatus.NotConnected;
        ProtectedAccessToken = null;
        AccessTokenLast4 = null;
        ProtectedAppSecret = null;
        SendingEnabled = false;
        SendingBlockedReason = null;
        SendingBlockedAtUtc = null;
        DisconnectedAtUtc = utcNow;
        LastVerifiedAtUtc = null;
        LastVerificationOk = null;
        LastVerificationMessage = null;
        WebhookVerifiedAtUtc = null;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Meta şablon adı kuralı: küçük harf, rakam, alt çizgi.</summary>
    public static string? TemplateName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxTemplateNameLength)
            return null;
        return name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_') ? name : null;
    }

    private static string RandomToken(int bytes)
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        return text.Length > max ? text[..max] : text;
    }
}
