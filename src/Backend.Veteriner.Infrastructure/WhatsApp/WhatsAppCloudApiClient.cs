using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.Veteriner.Application.WhatsApp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Infrastructure.WhatsApp;

/// <summary>
/// Meta WhatsApp Cloud API istemcisi (Graph API, <c>WhatsApp:GraphApiVersion</c>). Kimlik <c>Authorization: Bearer {belirteç}</c>;
/// belirteç her çağrıda verilir, saklanmaz. Günlüğe yalnız yöntem, yol şablonu ve durum kodu yazılır (telefon ve belirteç yazılmaz).
/// </summary>
public sealed class WhatsAppCloudApiClient : IWhatsAppCloudApi
{
    public const string HttpClientName = "whatsapp-cloud";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly WhatsAppOptions _options;
    private readonly ILogger<WhatsAppCloudApiClient> _logger;

    public WhatsAppCloudApiClient(IHttpClientFactory httpClientFactory, IOptions<WhatsAppOptions> options, ILogger<WhatsAppCloudApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<WhatsAppApiResult<WhatsAppPhoneNumberInfo>> GetPhoneNumberAsync(
        string accessToken, string businessAccountId, string phoneNumberId, CancellationToken ct)
    {
        // Hesabın numaralarından okumak numaranın o hesaba ait olduğunu da doğrular.
        var response = await SendAsync(
            accessToken,
            HttpMethod.Get,
            $"{businessAccountId}/phone_numbers?fields=id,display_phone_number,verified_name,quality_rating,messaging_limit_tier",
            null,
            "{waba}/phone_numbers",
            ct);
        if (response.Error is { } error)
            return WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Failure(error);

        var number = (response.Body?["data"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(n => string.Equals(Text(n, "id"), phoneNumberId, StringComparison.Ordinal));
        if (number is null)
        {
            return WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Failure(new WhatsAppApiError(
                WhatsAppErrorKind.InvalidRequest,
                null,
                "Numara kimliği (Phone Number ID) bu WhatsApp hesabında bulunamadı. İki kimliği WhatsApp Manager > API Setup'tan yeniden kopyalayın."));
        }

        return WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Success(new WhatsAppPhoneNumberInfo(
            phoneNumberId,
            Text(number, "display_phone_number"),
            Text(number, "verified_name"),
            Text(number, "quality_rating"),
            ParseTier(Text(number, "messaging_limit_tier"))));
    }

    public async Task<WhatsAppApiResult<string>> SendTemplateAsync(
        string accessToken, string phoneNumberId, WhatsAppTemplateMessage message, CancellationToken ct)
    {
        var template = new JsonObject
        {
            ["name"] = message.TemplateName,
            ["language"] = new JsonObject { ["code"] = message.Language },
        };
        if (message.BodyParameters.Count > 0)
        {
            template["components"] = new JsonArray(new JsonObject
            {
                ["type"] = "body",
                ["parameters"] = new JsonArray(message.BodyParameters
                    .Select(p => (JsonNode)new JsonObject { ["type"] = "text", ["text"] = p })
                    .ToArray()),
            });
        }

        var body = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["recipient_type"] = "individual",
            ["to"] = message.RecipientPhone,
            ["type"] = "template",
            ["template"] = template,
        };

        var response = await SendAsync(accessToken, HttpMethod.Post, $"{phoneNumberId}/messages", body, "{phone}/messages", ct);
        if (response.Error is { } error)
            return WhatsAppApiResult<string>.Failure(error);

        var id = (response.Body?["messages"] as JsonArray)?.OfType<JsonObject>().Select(m => Text(m, "id")).FirstOrDefault();
        return string.IsNullOrWhiteSpace(id)
            ? WhatsAppApiResult<string>.Failure(new WhatsAppApiError(WhatsAppErrorKind.Transient, null, "Meta ileti kimliği döndürmedi."))
            : WhatsAppApiResult<string>.Success(id);
    }

    public async Task<WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>> ListTemplatesAsync(
        string accessToken, string businessAccountId, CancellationToken ct)
    {
        var templates = new List<WhatsAppTemplateInfo>();
        var path = $"{businessAccountId}/message_templates?fields=name,language,status,category,rejected_reason&limit=100";
        for (var page = 0; page < 10 && path is not null; page++)
        {
            var response = await SendAsync(accessToken, HttpMethod.Get, path, null, "{waba}/message_templates", ct);
            if (response.Error is { } error)
                return WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>.Failure(error);

            templates.AddRange((response.Body?["data"] as JsonArray)?.OfType<JsonObject>().Select(ToTemplate).OfType<WhatsAppTemplateInfo>() ?? []);
            var after = response.Body?["paging"]?["cursors"]?["after"]?.GetValue<string>();
            path = response.Body?["paging"]?["next"] is null || string.IsNullOrEmpty(after)
                ? null
                : $"{businessAccountId}/message_templates?fields=name,language,status,category,rejected_reason&limit=100&after={Uri.EscapeDataString(after)}";
        }

        return WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>.Success(templates);
    }

    public async Task<WhatsAppApiResult<WhatsAppTemplateInfo>> CreateTemplateAsync(
        string accessToken, string businessAccountId, WhatsAppTemplateDefinition template, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["name"] = template.Name,
            ["language"] = template.Language,
            ["category"] = "UTILITY",
            ["components"] = new JsonArray(new JsonObject
            {
                ["type"] = "BODY",
                ["text"] = template.BodyText,
                ["example"] = new JsonObject
                {
                    ["body_text"] = new JsonArray(new JsonArray(template.ExampleParameters.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray())),
                },
            }),
        };

        var response = await SendAsync(accessToken, HttpMethod.Post, $"{businessAccountId}/message_templates", body, "{waba}/message_templates", ct);
        if (response.Error is { } error)
            return WhatsAppApiResult<WhatsAppTemplateInfo>.Failure(error);

        return WhatsAppApiResult<WhatsAppTemplateInfo>.Success(new WhatsAppTemplateInfo(
            template.Name,
            template.Language,
            Text(response.Body as JsonObject, "status") ?? "PENDING",
            Text(response.Body as JsonObject, "category") ?? "UTILITY",
            null));
    }

    private async Task<(JsonNode? Body, WhatsAppApiError? Error)> SendAsync(
        string accessToken, HttpMethod method, string relativePath, JsonNode? body, string pathTemplate, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(HttpClientName);
        var url = $"{_options.GraphBaseUrl.TrimEnd('/')}/{_options.GraphApiVersion.Trim('/')}/{relativePath}";
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning("WhatsApp Cloud API isteği tamamlanamadı: {Method} {Path} ({Error})", method, pathTemplate, ex.GetType().Name);
            return (null, WhatsAppErrorCatalog.Network());
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonNode? json = null;
            try
            {
                json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
            }
            catch (JsonException)
            {
            }

            var status = (int)response.StatusCode;
            _logger.LogInformation("WhatsApp Cloud API {Method} {Path} -> {Status}", method, pathTemplate, status);
            if (response.IsSuccessStatusCode)
                return (json, null);

            var error = json?["error"];
            int? code = error?["code"] is JsonValue c && c.TryGetValue<int>(out var parsed) ? parsed : null;
            var message = error?["error_user_msg"]?.GetValue<string>() ?? error?["message"]?.GetValue<string>();
            var mapped = WhatsAppErrorCatalog.Map(status, code, message);
            if (mapped.Kind is WhatsAppErrorKind.RateLimited && response.Headers.RetryAfter?.Delta is { } after && after > (mapped.RetryAfter ?? TimeSpan.Zero))
                mapped = mapped with { RetryAfter = after };
            return (null, mapped);
        }
    }

    private static WhatsAppTemplateInfo? ToTemplate(JsonObject node)
    {
        var name = Text(node, "name");
        var language = Text(node, "language");
        if (name is null || language is null)
            return null;
        return new WhatsAppTemplateInfo(name, language, Text(node, "status") ?? "UNKNOWN", Text(node, "category"), Text(node, "rejected_reason"));
    }

    /// <summary>TIER_250, TIER_1K, TIER_10K, TIER_100K; sınırsız ya da bilinmeyen <c>null</c>.</summary>
    public static int? ParseTier(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier) || !tier.StartsWith("TIER_", StringComparison.OrdinalIgnoreCase))
            return null;
        var value = tier[5..].ToUpperInvariant();
        var multiplier = value.EndsWith('K') ? 1000 : 1;
        if (multiplier > 1)
            value = value[..^1];
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number * multiplier : null;
    }

    private static string? Text(JsonObject? node, string property)
        => node?[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
