using System.Globalization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Domain.WhatsApp;

namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>
/// Tek iletiyi kliniğin numarasından gönderir (ADR-057 K5) — otomatik hatırlatma ve deneme iletisi aynı yoldan geçer. Sıra:
/// süresi geçmişse atla → günlük farklı kişi sınırı → "gönderiliyor" yazılır ve kaydedilir → Meta'ya istek → sonuç hata sınıfına
/// göre (<see cref="WhatsAppErrorCatalog"/>) iletiye ve gerekirse bağlantıya yazılır. "Gönderiliyor"da takılan ileti yeniden gönderilmez
/// (çift ileti riski). Çağıran bağlantıyı ve iletiyi izler, sonucu kaydeder.
/// </summary>
public sealed class WhatsAppMessageSender
{
    /// <summary>Meta'nın yeni hesaplara verdiği başlangıç sınırı; okunamazsa bu varsayılır.</summary>
    public const int DefaultDailyRecipientLimit = 250;

    private readonly IWhatsAppCloudApi _api;
    private readonly WhatsAppCredentials _credentials;
    private readonly IReadRepository<WhatsAppMessage> _messages;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider _timeProvider;

    public WhatsAppMessageSender(
        IWhatsAppCloudApi api,
        WhatsAppCredentials credentials,
        IReadRepository<WhatsAppMessage> messages,
        IUnitOfWork uow,
        TimeProvider timeProvider)
    {
        _api = api;
        _credentials = credentials;
        _messages = messages;
        _uow = uow;
        _timeProvider = timeProvider;
    }

    public async Task SendAsync(WhatsAppConnection connection, WhatsAppMessage message, CancellationToken ct)
    {
        var now = Now();
        if (message.IsExpired(now))
        {
            message.MarkSkipped("Gönderim zamanı geçtiği için gönderilmedi.", now);
            return;
        }

        if (string.IsNullOrEmpty(message.RecipientPhone))
        {
            message.MarkSkipped("Alıcı numarası yok.", now);
            return;
        }

        if (!connection.IsUsable)
        {
            message.MarkSkipped("WhatsApp bağlantısı yok.", now);
            return;
        }

        var token = _credentials.AccessToken(connection);
        if (token is null)
        {
            connection.RequireReauthorization(WhatsAppErrorCatalog.AuthorizationMessage, now);
            message.Defer(WhatsAppErrorCatalog.AuthorizationMessage, now.AddHours(1), now);
            return;
        }

        var deferUntil = await DailyLimitReachedUntilAsync(connection, message, now, ct);
        if (deferUntil is { } until)
        {
            var limit = connection.DailyRecipientLimit ?? DefaultDailyRecipientLimit;
            message.Defer(
                $"Meta'nın 24 saatlik sınırı doldu ({limit} farklı kişi). İleti {WhatsAppTime.ToLocalText(until)} sonrasında gönderilecek.",
                until,
                now);
            return;
        }

        var begun = message.BeginSending(now);
        if (!begun.IsSuccess)
            return;
        await _uow.SaveChangesAsync(ct);

        var result = await _api.SendTemplateAsync(
            token,
            connection.PhoneNumberId!,
            new WhatsAppTemplateMessage(
                message.RecipientPhone,
                message.TemplateName,
                message.TemplateLanguage,
                WhatsAppTemplateCatalog.Deserialize(message.ParametersJson)),
            ct);

        now = Now();
        if (result.IsSuccess)
        {
            message.MarkAccepted(result.Value!, now);
            return;
        }

        Apply(connection, message, result.Error!, now);
    }

    /// <summary>Hata sınıfına göre ileti ve bağlantı (tek yer).</summary>
    public static void Apply(WhatsAppConnection connection, WhatsAppMessage message, WhatsAppApiError error, DateTime now)
    {
        switch (error.Kind)
        {
            case WhatsAppErrorKind.Transient:
            case WhatsAppErrorKind.RateLimited:
                message.MarkRetry(error.Code, error.Message, now, error.RetryAfter);
                break;
            case WhatsAppErrorKind.Authorization:
                connection.RequireReauthorization(error.Message, now);
                message.MarkRetry(error.Code, error.Message, now, TimeSpan.FromHours(1));
                break;
            case WhatsAppErrorKind.AccountBlocked:
                connection.BlockSending(error.Message, now);
                message.MarkRetry(error.Code, error.Message, now, TimeSpan.FromHours(1));
                break;
            default:
                message.MarkFailed(error.Code, error.Message, now);
                break;
        }
    }

    /// <summary>
    /// Alıcı son 24 saatte zaten ulaşılan kişilerden değilse ve farklı kişi sayısı sınıra ulaştıysa, en eski kabulün 24 saat sonrası.
    /// Meta sınırı işletme portföyü başınadır; aynı portföyde başka gönderen yoksa kliniğin sayımı aynıdır.
    /// </summary>
    private async Task<DateTime?> DailyLimitReachedUntilAsync(WhatsAppConnection connection, WhatsAppMessage message, DateTime now, CancellationToken ct)
    {
        var limit = connection.DailyRecipientLimit ?? DefaultDailyRecipientLimit;
        var since = now.AddHours(-24);
        var recipients = (await _messages.ListAsync(new WhatsAppRecipientsSinceSpec(connection.TenantId, connection.ClinicId, since), ct))
            .ToHashSet(StringComparer.Ordinal);
        if (recipients.Count < limit || recipients.Contains(message.RecipientPhone))
            return null;

        var oldest = await _messages.FirstOrDefaultAsync(new WhatsAppOldestAcceptedSinceSpec(connection.TenantId, connection.ClinicId, since), ct);
        return (oldest ?? now).AddHours(24);
    }

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;
}

/// <summary>Kullanıcıya gösterilen ve şablona yazılan saatler İstanbul saatiyle (<see cref="OperationDayBounds"/>).</summary>
public static class WhatsAppTime
{
    public static string ToLocalText(DateTime utc)
        => OperationDayBounds.ToLocal(utc).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    public static string ToLocalDateText(DateTime utc)
        => OperationDayBounds.ToLocal(utc).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
}
