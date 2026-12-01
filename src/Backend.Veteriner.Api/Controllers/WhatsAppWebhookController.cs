using Asp.Versioning;
using Backend.Veteriner.Application.WhatsApp;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Meta WhatsApp webhook'u (WHATSAPP_API_CONTRACT.md §5): sürümsüz, kimliksiz; adres bağlantıya özel anahtar taşır. GET abonelik
/// doğrulaması (hub.challenge), POST teslim durumları; gövde imzası (X-Hub-Signature-256) bağlantının uygulama gizli anahtarıyla
/// doğrulanır. Meta 200 dışını yeniden dener.
/// </summary>
[ApiController]
[ApiVersionNeutral]
[Route("api/whatsapp/webhooks")]
[AllowAnonymous]
[EnableRateLimiting("whatsapp-webhook")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class WhatsAppWebhookController : ControllerBase
{
    /// <summary>Meta bildirimleri küçüktür; bu sınırın üstü işlenmez.</summary>
    private const int MaxBodyBytes = 1024 * 1024;

    private readonly IMediator _mediator;

    public WhatsAppWebhookController(IMediator mediator) => _mediator = mediator;

    [HttpGet("{key}")]
    public async Task<IActionResult> Verify(
        [FromRoute] string key,
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge,
        CancellationToken ct)
    {
        var (outcome, echoed) = await _mediator.Send(new VerifyWhatsAppWebhookQuery(key, mode, verifyToken, challenge), ct);
        return outcome switch
        {
            WhatsAppWebhookOutcome.Accepted => Content(echoed!, "text/plain"),
            WhatsAppWebhookOutcome.NotFound => NotFound(),
            _ => StatusCode(StatusCodes.Status403Forbidden),
        };
    }

    [HttpPost("{key}")]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive([FromRoute] string key, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var signature = Request.Headers["X-Hub-Signature-256"].ToString();

        var outcome = await _mediator.Send(new ProcessWhatsAppWebhookCommand(key, signature, buffer.ToArray()), ct);
        return outcome switch
        {
            WhatsAppWebhookOutcome.Accepted => Ok(),
            WhatsAppWebhookOutcome.NotFound => NotFound(),
            _ => Unauthorized(),
        };
    }
}
