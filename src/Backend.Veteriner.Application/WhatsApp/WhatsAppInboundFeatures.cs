using System.Text;
using System.Text.Json;
using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.WhatsApp;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.WhatsApp;

// Hasta sahibinden gelen iletiler (ADR-057 K8). İçerik saklanmaz; gelen kutusu yok. Bugün yalnız sayılır ve "İPTAL" / "DUR" yanıtı
// WhatsApp iznini kapatır. Gelen kutusu ya da ileti saklama eklenecekse yeni bir IWhatsAppInboundMessageHandler yazılır; webhook,
// imza ve ayrıştırma kodu değişmez.

/// <summary>Webhook'tan gelen tek ileti (<c>value.messages[]</c>). <see cref="Text"/> yalnız metin ve düğme yanıtında dolu.</summary>
/// <param name="From">Gönderenin numarası, Meta biçiminde (ör. 905321234567).</param>
public sealed record WhatsAppInboundMessage(string ProviderMessageId, string From, string Type, string? Text, DateTime AtUtc);

/// <summary>Gelen iletiyi işleyen adım; webhook her ileti için kayıtlı tüm adımları sırayla çağırır (kiracı kapsamı açık).</summary>
public interface IWhatsAppInboundMessageHandler
{
    Task HandleAsync(WhatsAppConnection connection, WhatsAppInboundMessage message, DateTime utcNow, CancellationToken ct);
}

/// <summary>
/// "Almak istemiyorsanız İPTAL yazın" kuralı. İletinin tamamı "İPTAL" ya da "DUR" olmalı (büyük/küçük harf, Türkçe İ/ı ve noktalama
/// fark etmez): "Randevuyu iptal edin" gibi bir istek izni kapatmaz.
/// </summary>
public static class WhatsAppStopWords
{
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal) { "iptal", "dur" };

    public static bool IsStopRequest(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var letters = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch))
                continue; // boşluk, noktalama, emoji, birleşik nokta (İ = I + U+0307)
            letters.Append(ch is 'İ' or 'I' or 'ı' ? 'i' : char.ToLowerInvariant(ch));
        }

        return Words.Contains(letters.ToString());
    }
}

/// <summary>
/// "İPTAL" / "DUR" yanıtı: gönderen numarasıyla kayıtlı müşterilerin WhatsApp izni kapanır (kaynak "yanıt"); her değişen müşteri için
/// denetim kaydı yazılır. Bekleyen hatırlatmalar gönderim anında izin kontrolüyle atlanır.
/// </summary>
public sealed class WhatsAppStopWordConsentHandler : IWhatsAppInboundMessageHandler
{
    public const string AuditAction = "Client.WhatsAppConsent.RevokedByReply";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IRepository<Client> _clients;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IClientContext _clientContext;
    private readonly ILogger<WhatsAppStopWordConsentHandler> _logger;

    public WhatsAppStopWordConsentHandler(
        IRepository<Client> clients,
        IAuditLogWriter auditLogWriter,
        IClientContext clientContext,
        ILogger<WhatsAppStopWordConsentHandler> logger)
    {
        _clients = clients;
        _auditLogWriter = auditLogWriter;
        _clientContext = clientContext;
        _logger = logger;
    }

    public async Task HandleAsync(WhatsAppConnection connection, WhatsAppInboundMessage message, DateTime utcNow, CancellationToken ct)
    {
        if (!WhatsAppStopWords.IsStopRequest(message.Text))
            return;
        if (!TurkishMobilePhone.TryNormalize(message.From, out var phone) || phone is null)
            return;

        var clients = await _clients.ListAsync(new ClientsByNormalizedPhoneSpec(connection.TenantId, phone), ct);
        var changed = clients
            .Where(c => c.SetWhatsAppConsent(false, WhatsAppConsentSource.Reply, null, utcNow))
            .Select(c => c.Id)
            .ToList();
        if (changed.Count == 0)
            return;

        await _clients.SaveChangesAsync(ct);
        _logger.LogInformation(
            "WhatsApp yanıtıyla izin kapatıldı. Clinic={ClinicId} Count={Count}", connection.ClinicId, changed.Count);

        foreach (var clientId in changed)
            await WriteAuditAsync(connection, clientId, utcNow, ct);
    }

    private async Task WriteAuditAsync(WhatsAppConnection connection, Guid clientId, DateTime utcNow, CancellationToken ct)
    {
        // Numara ve ileti metni yazılmaz (kişisel veri); kaynak, klinik ve kelime kuralı yeterli.
        var payload = JsonSerializer.Serialize(new { source = nameof(WhatsAppConsentSource.Reply), clinicId = connection.ClinicId }, JsonOptions);
        var entry = new AuditLogEntry(
            ActorUserId: null,
            Action: AuditAction,
            TargetType: nameof(Client),
            TargetId: $"ClientId={clientId}",
            Success: true,
            FailureReason: null,
            Route: _clientContext.Path,
            HttpMethod: _clientContext.Method,
            IpAddress: null,
            UserAgent: null,
            CorrelationId: _clientContext.CorrelationId,
            RequestName: nameof(WhatsAppStopWordConsentHandler),
            RequestPayload: payload,
            OccurredAtUtc: utcNow);

        try
        {
            await _auditLogWriter.WriteAsync(entry, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "WhatsApp yanıtıyla izin kapatma denetim kaydı yazılamadı. ClientId={ClientId}", clientId);
        }
    }
}

/// <summary>Aynı cep numarasıyla kayıtlı (silinmemiş) müşteriler; numara <c>905XXXXXXXXX</c>.</summary>
public sealed class ClientsByNormalizedPhoneSpec : Specification<Client>
{
    public ClientsByNormalizedPhoneSpec(Guid tenantId, string phoneNormalized)
    {
        Query.Where(c => c.TenantId == tenantId && c.PhoneNormalized == phoneNormalized);
        Query.Where(Client.NotDeleted);
    }
}
