using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Upload;

public enum UploadResultKind
{
    Sent = 1,

    /// <summary>Ağ, zaman aşımı ya da sunucu hatası: aynı kayıt sonra yeniden denenir.</summary>
    Transient = 2,

    /// <summary>Sunucu içeriği kabul etmiyor (bozuk, çok büyük): kayıt "hatali" klasörüne gider.</summary>
    Permanent = 3,

    /// <summary>Anahtar yok/geçersiz ya da paket/abonelik kapalı: yükleme bekler, kuyruk korunur.</summary>
    Blocked = 4,
}

public sealed record UploadResult(UploadResultKind Kind, string? Message = null);

public sealed record HeartbeatResult(UploadResultKind Kind, bool UploadsAllowed, string? Message);

/// <summary>
/// Sunucuya giden tek yol (ADR-059 K1, K3): yalnız giden HTTPS, her istekte <c>X-Bridge-Key</c>. Anahtar her istekte depodan okunur;
/// yeniden eşleştirme hizmet yeniden başlatılmadan geçerli olur. Yanıt sınıflaması kuyruğun davranışını belirler.
/// </summary>
public sealed class BridgeApiClient
{
    public const string HeaderName = "X-Bridge-Key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly BridgeKeyStore _keys;

    public BridgeApiClient(HttpClient http, BridgeKeyStore keys)
    {
        _http = http;
        _keys = keys;
    }

    public async Task<UploadResult> UploadAsync(QueueItem item, Func<Stream> openPayload, CancellationToken ct)
    {
        using var request = item.Kind == QueueItemKind.DicomInstance
            ? DicomRequest(item, openPayload())
            : await LabRequestAsync(item, openPayload, ct);
        var (kind, message, _) = await SendAsync(request, ct);
        return new UploadResult(kind, message);
    }

    public async Task<HeartbeatResult> HeartbeatAsync(object status, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/bridge/heartbeat")
        {
            Content = JsonContent.Create(status, options: Json),
        };
        var (kind, message, body) = await SendAsync(request, ct);
        if (kind != UploadResultKind.Sent || body is null)
            return new HeartbeatResult(kind, false, message);

        var allowed = body.Value.TryGetProperty("uploadsAllowed", out var a) && a.ValueKind == JsonValueKind.True;
        var reason = body.Value.TryGetProperty("uploadsBlockedReason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        return new HeartbeatResult(kind, allowed, reason);
    }

    private static async Task<HttpRequestMessage> LabRequestAsync(QueueItem item, Func<Stream> openPayload, CancellationToken ct)
    {
        byte[] raw;
        await using (var stream = openPayload())
        using (var buffer = new MemoryStream())
        {
            await stream.CopyToAsync(buffer, ct);
            raw = buffer.ToArray();
        }

        var body = new
        {
            deviceName = item.DeviceName,
            protocol = item.Protocol,
            receivedAtUtc = item.ReceivedAtUtc,
            rawBase64 = Convert.ToBase64String(raw),
            rawContentType = item.ContentType,
            parsed = item.Parsed,
        };
        return new HttpRequestMessage(HttpMethod.Post, "api/v1/bridge/lab-messages") { Content = JsonContent.Create(body, options: Json) };
    }

    private static HttpRequestMessage DicomRequest(QueueItem item, Stream payload)
    {
        var form = new MultipartFormDataContent();
        var file = new StreamContent(payload);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/dicom");
        form.Add(file, "file", "goruntu.dcm");
        form.Add(new StringContent(item.DeviceName), "deviceName");
        form.Add(new StringContent(item.ReceivedAtUtc.ToString("O")), "receivedAtUtc");
        return new HttpRequestMessage(HttpMethod.Post, "api/v1/bridge/dicom-instances") { Content = form };
    }

    private async Task<(UploadResultKind Kind, string? Message, JsonElement? Body)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var key = _keys.TryLoad();
        if (key is null)
            return (UploadResultKind.Blocked, "Köprü eşleştirilmedi: kurulumda panelden alınan anahtarı girin.", null);
        request.Headers.Add(HeaderName, key);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (UploadResultKind.Transient, $"Sunucuya ulaşılamadı: {ex.Message}", null);
        }

        using (response)
        {
            var body = await ReadJsonAsync(response, ct);
            if (response.IsSuccessStatusCode)
                return (UploadResultKind.Sent, null, body);

            var detail = Detail(body) ?? $"HTTP {(int)response.StatusCode}";
            var kind = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => UploadResultKind.Blocked,
                HttpStatusCode.Forbidden => UploadResultKind.Blocked,
                // Yükleme uçlarında 409 yalnız köprü iptali yarışında döner: içerik sağlam, kuyrukta bekler.
                HttpStatusCode.Conflict => UploadResultKind.Blocked,
                HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType
                    or HttpStatusCode.UnprocessableEntity => UploadResultKind.Permanent,
                _ => UploadResultKind.Transient,
            };
            return (kind, detail, body);
        }
    }

    private static async Task<JsonElement?> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Detail(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b)
            return null;
        var detail = b.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        var code = b.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        return code is null ? detail : $"{detail} ({code})";
    }
}
