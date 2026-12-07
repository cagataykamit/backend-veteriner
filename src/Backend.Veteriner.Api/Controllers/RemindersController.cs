using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Reminders.Commands.UpdateSettings;
using Backend.Veteriner.Application.Reminders.Contracts.Dtos;
using Backend.Veteriner.Application.Reminders.Contracts.Requests;
using Backend.Veteriner.Application.Reminders.Marketing;
using Backend.Veteriner.Application.Reminders.Queries.GetLogs;
using Backend.Veteriner.Application.Reminders.Queries.GetSettings;
using Backend.Veteriner.Application.Reminders.Rules;
using Backend.Veteriner.Application.Reminders.WhatsApp;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Domain.Reminders;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record UpdateClinicReminderRulesBody(IReadOnlyList<ClinicReminderRuleUpdate>? Rules);

public sealed record UpdateClinicMarketingGateBody(bool IsEnabled, bool IysDeclarationAccepted);

public sealed record SendWhatsAppReminderBody(
    Guid ClientId,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    WhatsAppReminderTarget TargetType,
    Guid TargetId);

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reminders")]
[Produces("application/json")]
[Authorize]
public sealed class RemindersController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public RemindersController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet("settings")]
    [Authorize(Policy = PermissionCatalog.Reminders.Read)]
    [ProducesResponseType(typeof(ReminderSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetReminderSettingsQuery(), ct);
        return result.ToActionResult(this);
    }

    [HttpPut("settings")]
    [Authorize(Policy = PermissionCatalog.Reminders.Manage)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ReminderSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> PutSettings([FromBody] UpdateReminderSettingsRequest request, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new UpdateReminderSettingsCommand(
                request.AppointmentRemindersEnabled,
                request.AppointmentReminderHoursBefore,
                request.VaccinationRemindersEnabled,
                request.VaccinationReminderDaysBefore,
                request.EmailChannelEnabled),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Kliniğin otomatik hatırlatıcı kuralları (TIER-003). Paketten bağımsız okunur; ticari ileti kuralını (NoReturn) açmak paket ister.</summary>
    [HttpGet("clinics/{clinicId:guid}/rules")]
    [Authorize(Policy = PermissionCatalog.Reminders.Read)]
    [ProducesResponseType(typeof(ClinicReminderRulesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRules([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetClinicReminderRulesQuery(clinicId), ct)).ToActionResult(this);
    }

    /// <summary>Listede olmayan kural değişmez; 403 <c>Subscriptions.FeatureNotInPlan</c>: kural açmak pakette yok.</summary>
    [HttpPut("clinics/{clinicId:guid}/rules")]
    [Authorize(Policy = PermissionCatalog.Reminders.Manage)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClinicReminderRulesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PutRules([FromRoute] Guid clinicId, [FromBody] UpdateClinicReminderRulesBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new UpdateClinicReminderRulesCommand(clinicId, body.Rules), ct)).ToActionResult(this);
    }

    /// <summary>
    /// Kliniğin ticari ileti kapısı (ADR-046). Açmak İYS beyanını ister (400 <c>Reminders.MarketingGate.Validation.DeclarationRequired</c>);
    /// beyan ve kapatma denetim kaydına yazılır. Kapı kuralların GET yanıtında (<c>marketingGate</c>) okunur.
    /// </summary>
    [HttpPut("clinics/{clinicId:guid}/marketing-gate")]
    [Authorize(Policy = PermissionCatalog.Reminders.Manage)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClinicMarketingGateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PutMarketingGate([FromRoute] Guid clinicId, [FromBody] UpdateClinicMarketingGateBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new UpdateClinicMarketingGateCommand(clinicId, body.IsEnabled, body.IysDeclarationAccepted), ct)).ToActionResult(this);
    }

    [HttpGet("logs")]
    [Authorize(Policy = PermissionCatalog.Reminders.Read)]
    [ProducesResponseType(typeof(PagedResult<ReminderDispatchLogItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetLogs(
        [FromQuery] PageRequest page,
        [FromQuery] ReminderType? reminderType = null,
        [FromQuery] ReminderDispatchStatus? status = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] Guid? clinicId = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetReminderDispatchLogsQuery(paging, reminderType, status, fromUtc, toUtc, clinicId),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// WhatsApp hatırlatma listesi (docs/WHATSAPP_REMINDERS_API_CONTRACT.md): seçilen gündeki planlı randevular ve yaklaşan aşılar,
    /// satırın son gönderimiyle. Bölümler randevu/aşı okuma iznine göre gelir.
    /// </summary>
    [HttpGet("whatsapp")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(WhatsAppReminderListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetWhatsAppList(
        [FromQuery] Guid? clinicId = null,
        [FromQuery] DateOnly? appointmentDate = null,
        [FromQuery] DateOnly? vaccinationsFrom = null,
        [FromQuery] int? vaccinationDays = null,
        [FromQuery] VaccinationOverdueScope? overdueScope = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new GetWhatsAppReminderListQuery(clinicId, appointmentDate, vaccinationsFrom, vaccinationDays, overdueScope),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Hatırlatma metniyle WhatsApp bağlantısı üretir ve gönderimi (kim, ne zaman) kaydeder; mesajı personel gönderir.</summary>
    [HttpPost("whatsapp/sends")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(WhatsAppReminderSendResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendWhatsApp([FromBody] SendWhatsAppReminderBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new SendWhatsAppReminderCommand(body.ClientId, body.TargetType, body.TargetId), ct);
        return result.ToActionResult(this);
    }
}
