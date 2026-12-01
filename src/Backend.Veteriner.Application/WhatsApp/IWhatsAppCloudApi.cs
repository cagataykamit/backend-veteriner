namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>Meta hatasının sınıfı: gönderim ve bağlantı bu sınıfa göre davranır (<see cref="WhatsAppErrorCatalog"/>).</summary>
public enum WhatsAppErrorKind
{
    /// <summary>Geçici (Meta hizmeti, zaman aşımı, ağ); yeniden denenir.</summary>
    Transient = 0,

    /// <summary>Hız ya da gönderim sınırı; bekleyip yeniden denenir.</summary>
    RateLimited = 1,

    /// <summary>Belirteç geçersiz, süresi dolmuş ya da yetkisi yok: bağlantı yeniden kurulmalı, gönderim durur.</summary>
    Authorization = 2,

    /// <summary>Hesap düzeyinde kalıcı sorun (ödeme yöntemi, hesap kilidi, numara kayıtlı değil): gönderim durur.</summary>
    AccountBlocked = 3,

    /// <summary>Alıcıya ulaşılamıyor (WhatsApp kullanmıyor, izinli listede değil); yalnız bu ileti başarısız.</summary>
    RecipientUnreachable = 4,

    /// <summary>Şablon yok, onaylı değil, dili ya da parametresi uymuyor; yalnız bu ileti başarısız, klinik şablonu düzeltir.</summary>
    Template = 5,

    /// <summary>Diğer geçersiz istek.</summary>
    InvalidRequest = 6,
}

/// <param name="Code">Meta hata kodu (ör. "131026"); HTTP katmanında oluşan hatada boş.</param>
/// <param name="Message">Kullanıcıya gösterilecek Türkçe metin.</param>
public sealed record WhatsAppApiError(WhatsAppErrorKind Kind, string? Code, string Message, TimeSpan? RetryAfter = null);

public sealed class WhatsAppApiResult<T>
{
    private WhatsAppApiResult(T? value, WhatsAppApiError? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }
    public WhatsAppApiError? Error { get; }
    public bool IsSuccess => Error is null;

    public static WhatsAppApiResult<T> Success(T value) => new(value, null);

    public static WhatsAppApiResult<T> Failure(WhatsAppApiError error) => new(default, error);
}

/// <param name="DailyRecipientLimit">24 saatte pencere dışında ulaşılabilecek farklı kişi sayısı; sınırsız ya da okunamadıysa <c>null</c>.</param>
public sealed record WhatsAppPhoneNumberInfo(
    string Id, string? DisplayPhoneNumber, string? VerifiedName, string? QualityRating, int? DailyRecipientLimit);

/// <param name="Status">Meta durumu: APPROVED, PENDING, REJECTED, PAUSED, DISABLED…</param>
public sealed record WhatsAppTemplateInfo(string Name, string Language, string Status, string? Category, string? RejectedReason);

/// <summary>Gönderilecek şablon iletisi: gövde parametreleri sırayla ({{1}}, {{2}}…).</summary>
public sealed record WhatsAppTemplateMessage(string RecipientPhone, string TemplateName, string Language, IReadOnlyList<string> BodyParameters);

/// <summary>Meta'ya onaya gönderilecek utility şablonu.</summary>
public sealed record WhatsAppTemplateDefinition(string Name, string Language, string BodyText, IReadOnlyList<string> ExampleParameters);

/// <summary>
/// Meta WhatsApp Cloud API (Graph API). Belirteç her çağrıda bağlantıdan gelir, saklanmaz ve günlüğe yazılmaz; istek gövdesi
/// (telefon) günlüğe yazılmaz. Hatalar <see cref="WhatsAppErrorCatalog"/> ile sınıflanır.
/// </summary>
public interface IWhatsAppCloudApi
{
    /// <summary>Numara bilgisi; numaranın verilen WhatsApp hesabına ait olduğu da denetlenir.</summary>
    Task<WhatsAppApiResult<WhatsAppPhoneNumberInfo>> GetPhoneNumberAsync(
        string accessToken, string businessAccountId, string phoneNumberId, CancellationToken ct);

    /// <summary>Şablon iletisi gönderir; başarıda Meta ileti kimliği (wamid) döner.</summary>
    Task<WhatsAppApiResult<string>> SendTemplateAsync(string accessToken, string phoneNumberId, WhatsAppTemplateMessage message, CancellationToken ct);

    Task<WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>> ListTemplatesAsync(string accessToken, string businessAccountId, CancellationToken ct);

    Task<WhatsAppApiResult<WhatsAppTemplateInfo>> CreateTemplateAsync(
        string accessToken, string businessAccountId, WhatsAppTemplateDefinition template, CancellationToken ct);
}
