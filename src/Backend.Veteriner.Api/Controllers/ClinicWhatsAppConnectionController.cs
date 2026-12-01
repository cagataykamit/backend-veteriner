using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.WhatsApp;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Kliniğin kendi WhatsApp Business (Cloud API) hesabı bağlantısı (ADR-057, WHATSAPP_API_CONTRACT.md §2–§4). Belirteç ve uygulama
/// gizli anahtarı şifreli saklanır, hiçbir yanıtta dönmez. Okuma <c>Clinics.Read</c>, yazma <c>Clinics.Update</c>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/clinics/{clinicId:guid}/whatsapp-connection")]
[Produces("application/json")]
[Authorize]
public sealed class ClinicWhatsAppConnectionController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public ClinicWhatsAppConnectionController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Clinics.Read)]
    [ProducesResponseType(typeof(WhatsAppConnectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new GetWhatsAppConnectionQuery(clinicId), ct)).ToActionResult(this);
    }

    /// <summary>Kimlik bilgileriyle bağlanır; numara Meta'dan okunarak doğrulanır, belirteç şifreli saklanır.</summary>
    [HttpPost("credentials")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(WhatsAppConnectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Connect([FromRoute] Guid clinicId, [FromBody] WhatsAppCredentialsBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var command = new ConnectWhatsAppCommand(clinicId, body.PhoneNumberId, body.BusinessAccountId, body.AccessToken, body.AppSecret);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    [HttpPost("verify")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [ProducesResponseType(typeof(WhatsAppConnectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Verify([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new VerifyWhatsAppConnectionCommand(clinicId), ct)).ToActionResult(this);
    }

    /// <summary>Bağlantıyı koparır; gizli bilgiler silinir, gönderim kapanır, geçmiş kalır.</summary>
    [HttpDelete]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Disconnect([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new DisconnectWhatsAppCommand(clinicId), ct)).ToActionResult(this);
    }

    [HttpPut("settings")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(WhatsAppConnectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateSettings([FromRoute] Guid clinicId, [FromBody] WhatsAppSettingsBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var command = new UpdateWhatsAppSettingsCommand(
            clinicId, body.SendingEnabled, body.OptInDeclarationAccepted, body.AppointmentTemplateName, body.VaccinationTemplateName, body.TemplateLanguage);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Vetinity şablonlarının Meta'daki onay durumu.</summary>
    [HttpGet("templates")]
    [Authorize(Policy = PermissionCatalog.Clinics.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<WhatsAppTemplateStatusDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetTemplates([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new GetWhatsAppTemplatesQuery(clinicId), ct)).ToActionResult(this);
    }

    /// <summary>Meta'da olmayan şablonları onaya gönderir.</summary>
    [HttpPost("templates/submit")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [ProducesResponseType(typeof(IReadOnlyList<WhatsAppTemplateStatusDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SubmitTemplates([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new SubmitWhatsAppTemplatesCommand(clinicId), ct)).ToActionResult(this);
    }

    [HttpPost("test-message")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(WhatsAppMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SendTestMessage([FromRoute] Guid clinicId, [FromBody] WhatsAppTestMessageBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var command = new SendWhatsAppTestMessageCommand(clinicId, body.RecipientPhone, body.Template ?? WhatsAppTestTemplate.HelloWorld);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Gönderim geçmişi (en yeni önce); <c>status</c> ile filtre.</summary>
    [HttpGet("messages")]
    [Authorize(Policy = PermissionCatalog.Clinics.Read)]
    [ProducesResponseType(typeof(WhatsAppMessagesPageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMessages(
        [FromRoute] Guid clinicId,
        [FromQuery] WhatsAppMessageStatus? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new GetWhatsAppMessagesQuery(clinicId, status, page, pageSize), ct)).ToActionResult(this);
    }
}

public sealed class WhatsAppCredentialsBody
{
    public string? PhoneNumberId { get; init; }
    public string? BusinessAccountId { get; init; }
    public string? AccessToken { get; init; }
    public string? AppSecret { get; init; }
}

public sealed class WhatsAppSettingsBody
{
    public bool SendingEnabled { get; init; }

    /// <summary>Gönderimi açarken Meta opt-in beyanı (ADR-057 K7).</summary>
    public bool OptInDeclarationAccepted { get; init; }
    public string? AppointmentTemplateName { get; init; }
    public string? VaccinationTemplateName { get; init; }
    public string? TemplateLanguage { get; init; }
}

public sealed class WhatsAppTestMessageBody
{
    public string? RecipientPhone { get; init; }

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public WhatsAppTestTemplate? Template { get; init; }
}
