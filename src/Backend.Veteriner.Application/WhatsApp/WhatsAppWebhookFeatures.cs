using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.WhatsApp;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>Webhook sonucu: uç bunu HTTP durumuna çevirir (Meta 200 dışını yeniden dener).</summary>
public enum WhatsAppWebhookOutcome
{
    Accepted = 0,
    NotFound = 1,
    Forbidden = 2,
}

/// <summary>Meta abonelik doğrulaması (GET, hub.mode=subscribe): doğru belirteçte <c>Challenge</c> düz metin döner.</summary>
public sealed record VerifyWhatsAppWebhookQuery(string WebhookKey, string? Mode, string? VerifyToken, string? Challenge)
    : IRequest<(WhatsAppWebhookOutcome Outcome, string? Challenge)>;

/// <summary>Meta bildirimi (POST): gövde imzası (X-Hub-Signature-256) bağlantının uygulama gizli anahtarıyla doğrulanır.</summary>
public sealed record ProcessWhatsAppWebhookCommand(string WebhookKey, string? SignatureHeader, byte[] Body) : IRequest<WhatsAppWebhookOutcome>;

public sealed class VerifyWhatsAppWebhookQueryHandler : IRequestHandler<VerifyWhatsAppWebhookQuery, (WhatsAppWebhookOutcome Outcome, string? Challenge)>
{
    private readonly ITenantScope _tenantScope;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider _timeProvider;

    public VerifyWhatsAppWebhookQueryHandler(
        ITenantScope tenantScope, IRepository<WhatsAppConnection> connections, IUnitOfWork uow, TimeProvider timeProvider)
    {
        _tenantScope = tenantScope;
        _connections = connections;
        _uow = uow;
        _timeProvider = timeProvider;
    }

    public async ValueTask<(WhatsAppWebhookOutcome Outcome, string? Challenge)> Handle(VerifyWhatsAppWebhookQuery request, CancellationToken ct)
    {
        // Kimliksiz uç: bağlantı adresteki anahtarla kiracılar arası bulunur (ADR-040 izinli kullanım).
        using var system = _tenantScope.AsSystem();
        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByWebhookKeySpec(request.WebhookKey), ct);
        if (connection is null)
            return (WhatsAppWebhookOutcome.NotFound, null);

        if (!string.Equals(request.Mode, "subscribe", StringComparison.Ordinal)
            || request.VerifyToken is null
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.VerifyToken), Encoding.UTF8.GetBytes(connection.WebhookVerifyToken))
            || string.IsNullOrEmpty(request.Challenge))
        {
            return (WhatsAppWebhookOutcome.Forbidden, null);
        }

        connection.MarkWebhookVerified(_timeProvider.GetUtcNow().UtcDateTime);
        await _uow.SaveChangesAsync(ct);
        return (WhatsAppWebhookOutcome.Accepted, request.Challenge);
    }
}

/// <summary>
/// Teslim durumları (sent, delivered, read, failed) iletiye yazılır; ileti Meta kimliğiyle (wamid) bulunur. Hesap düzeyindeki
/// teslim hatası (ödeme, kilit) otomatik gönderimi durdurur. Gelen iletiler ve şablon bildirimleri işlenmez (ADR-057 K8), yalnız
/// webhook'un çalıştığı kaydedilir. İmza geçmezse hiçbir şey yazılmaz.
/// </summary>
public sealed class ProcessWhatsAppWebhookCommandHandler : IRequestHandler<ProcessWhatsAppWebhookCommand, WhatsAppWebhookOutcome>
{
    private readonly ITenantScope _tenantScope;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IRepository<WhatsAppMessage> _messages;
    private readonly WhatsAppCredentials _credentials;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProcessWhatsAppWebhookCommandHandler> _logger;

    public ProcessWhatsAppWebhookCommandHandler(
        ITenantScope tenantScope,
        IRepository<WhatsAppConnection> connections,
        IRepository<WhatsAppMessage> messages,
        WhatsAppCredentials credentials,
        IUnitOfWork uow,
        TimeProvider timeProvider,
        ILogger<ProcessWhatsAppWebhookCommandHandler> logger)
    {
        _tenantScope = tenantScope;
        _connections = connections;
        _messages = messages;
        _credentials = credentials;
        _uow = uow;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async ValueTask<WhatsAppWebhookOutcome> Handle(ProcessWhatsAppWebhookCommand request, CancellationToken ct)
    {
        WhatsAppConnection? connection;
        using (_tenantScope.AsSystem())
        {
            connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByWebhookKeySpec(request.WebhookKey), ct);
        }

        if (connection is null)
            return WhatsAppWebhookOutcome.NotFound;

        using var tenant = _tenantScope.UseTenant(connection.TenantId);
        var secret = _credentials.WebhookSecret(connection);
        if (secret is null || !WhatsAppWebhookSignature.IsValid(secret, request.Body, request.SignatureHeader))
        {
            _logger.LogWarning("WhatsApp webhook imzası doğrulanamadı. Clinic={ClinicId}", connection.ClinicId);
            return WhatsAppWebhookOutcome.Forbidden;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        connection.MarkWebhookReceived(now);
        foreach (var status in WhatsAppWebhookPayload.Statuses(request.Body, connection.PhoneNumberId, now))
        {
            var message = await _messages.FirstOrDefaultAsync(new WhatsAppMessageByProviderIdSpec(connection.TenantId, status.ProviderMessageId), ct);
            if (message is null)
                continue;

            WhatsAppApiError? error = status.ErrorCode is null && status.Status != WhatsAppMessageStatus.Failed
                ? null
                : WhatsAppErrorCatalog.Map(null, status.ErrorCode, status.ErrorTitle);
            message.ApplyDeliveryStatus(status.Status, status.AtUtc, error?.Code, error?.Message, now);
            if (status.Status == WhatsAppMessageStatus.Failed && error?.Kind == WhatsAppErrorKind.AccountBlocked)
                connection.BlockSending(error.Message, now);
        }

        await _uow.SaveChangesAsync(ct);
        return WhatsAppWebhookOutcome.Accepted;
    }
}

/// <summary>Meta imzası: <c>sha256=</c> + HMAC-SHA256(uygulama gizli anahtarı, ham gövde) onaltılık.</summary>
public static class WhatsAppWebhookSignature
{
    public static bool IsValid(string appSecret, byte[] body, string? header)
    {
        const string prefix = "sha256=";
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        byte[] given;
        try
        {
            given = Convert.FromHexString(header[prefix.Length..].Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    public static string Compute(string appSecret, byte[] body)
        => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body)).ToLowerInvariant();
}

public sealed record WhatsAppWebhookStatus(string ProviderMessageId, WhatsAppMessageStatus Status, DateTime AtUtc, int? ErrorCode, string? ErrorTitle);

/// <summary>Meta webhook gövdesinden ileti durumları (<c>entry[].changes[].value.statuses[]</c>); bozuk gövde boş liste.</summary>
public static class WhatsAppWebhookPayload
{
    public static IReadOnlyList<WhatsAppWebhookStatus> Statuses(byte[] body, string? phoneNumberId, DateTime utcNow)
    {
        var result = new List<WhatsAppWebhookStatus>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var change in changes.EnumerateArray())
                {
                    if (!change.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
                        continue;
                    // Başka numaranın bildirimi bu bağlantıya yazılmaz.
                    if (phoneNumberId is not null
                        && value.TryGetProperty("metadata", out var metadata)
                        && metadata.TryGetProperty("phone_number_id", out var pid)
                        && !string.Equals(pid.GetString(), phoneNumberId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!value.TryGetProperty("statuses", out var statuses) || statuses.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var status in statuses.EnumerateArray())
                    {
                        var parsed = Parse(status, utcNow);
                        if (parsed is not null)
                            result.Add(parsed);
                    }
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return result;
    }

    private static WhatsAppWebhookStatus? Parse(JsonElement status, DateTime utcNow)
    {
        var id = status.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var text = status.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(id) || text is null)
            return null;

        WhatsAppMessageStatus? mapped = text switch
        {
            "sent" => WhatsAppMessageStatus.Sent,
            "delivered" => WhatsAppMessageStatus.Delivered,
            "read" => WhatsAppMessageStatus.Read,
            "failed" => WhatsAppMessageStatus.Failed,
            _ => null,
        };
        if (mapped is null)
            return null;

        var at = utcNow;
        if (status.TryGetProperty("timestamp", out var ts)
            && long.TryParse(ts.ValueKind == JsonValueKind.String ? ts.GetString() : ts.GetRawText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            at = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        }

        int? code = null;
        string? title = null;
        if (status.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var first = errors[0];
            if (first.TryGetProperty("code", out var c) && c.TryGetInt32(out var value))
                code = value;
            title = first.TryGetProperty("title", out var t) ? t.GetString() : null;
        }

        return new WhatsAppWebhookStatus(id, mapped.Value, at, code, title);
    }
}
