using Backend.Veteriner.Application.WhatsApp;

namespace Backend.IntegrationTests.WhatsApp;

/// <summary>Meta Cloud API yerine: geçerli belirteç <see cref="ValidToken"/>, numara <see cref="PhoneNumberId"/> / hesap <see cref="BusinessAccountId"/>.</summary>
internal sealed class FakeWhatsAppCloudApi : IWhatsAppCloudApi
{
    public const string ValidToken = "EAAG-gercek-olmayan-belirtec-1234";
    public const string PhoneNumberId = "100200300400";
    public const string BusinessAccountId = "500600700800";

    private int _counter;

    public List<WhatsAppTemplateMessage> Sent { get; } = [];
    public List<WhatsAppTemplateInfo> Templates { get; } = [];
    public List<WhatsAppTemplateDefinition> Created { get; } = [];

    /// <summary>Bir sonraki gönderimde dönecek hata (bir kez).</summary>
    public WhatsAppApiError? NextSendError { get; set; }

    public int? DailyLimit { get; set; } = 250;

    public Task<WhatsAppApiResult<WhatsAppPhoneNumberInfo>> GetPhoneNumberAsync(
        string accessToken, string businessAccountId, string phoneNumberId, CancellationToken ct)
    {
        if (accessToken != ValidToken)
            return Task.FromResult(WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Failure(WhatsAppErrorCatalog.Map(401, 190, "Invalid OAuth access token")));
        if (businessAccountId != BusinessAccountId || phoneNumberId != PhoneNumberId)
        {
            return Task.FromResult(WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Failure(
                new WhatsAppApiError(WhatsAppErrorKind.InvalidRequest, null, "Numara kimliği (Phone Number ID) bu WhatsApp hesabında bulunamadı.")));
        }

        return Task.FromResult(WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Success(
            new WhatsAppPhoneNumberInfo(phoneNumberId, "+90 212 000 00 00", "Deneme Klinik", "GREEN", DailyLimit)));
    }

    public Task<WhatsAppApiResult<string>> SendTemplateAsync(string accessToken, string phoneNumberId, WhatsAppTemplateMessage message, CancellationToken ct)
    {
        if (NextSendError is { } error)
        {
            NextSendError = null;
            return Task.FromResult(WhatsAppApiResult<string>.Failure(error));
        }

        lock (Sent)
            Sent.Add(message);
        return Task.FromResult(WhatsAppApiResult<string>.Success($"wamid.{Interlocked.Increment(ref _counter)}.{Guid.NewGuid():N}"));
    }

    public Task<WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>> ListTemplatesAsync(string accessToken, string businessAccountId, CancellationToken ct)
        => Task.FromResult(WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>.Success(Templates.ToList()));

    public Task<WhatsAppApiResult<WhatsAppTemplateInfo>> CreateTemplateAsync(
        string accessToken, string businessAccountId, WhatsAppTemplateDefinition template, CancellationToken ct)
    {
        Created.Add(template);
        var info = new WhatsAppTemplateInfo(template.Name, template.Language, "PENDING", "UTILITY", null);
        Templates.Add(info);
        return Task.FromResult(WhatsAppApiResult<WhatsAppTemplateInfo>.Success(info));
    }
}
