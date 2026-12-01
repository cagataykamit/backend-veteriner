using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Appointments.Commands.Cancel;
using Backend.Veteriner.Application.Appointments.Commands.Complete;
using Backend.Veteriner.Application.Appointments.Commands.Create;
using Backend.Veteriner.Application.Appointments.Commands.NoShow;
using Backend.Veteriner.Application.Appointments.Commands.NotifyCancellation;
using Backend.Veteriner.Application.Appointments.Commands.RevertCancellation;
using Backend.Veteriner.Application.Appointments.Commands.RevertNoShow;
using Backend.Veteriner.Application.Appointments.Commands.Reschedule;
using Backend.Veteriner.Application.Appointments.Commands.Update;
using Backend.Veteriner.Application.Appointments.Contracts;
using Backend.Veteriner.Application.Appointments.Contracts.Dtos;
using Backend.Veteriner.Application.Appointments.Queries.GetById;
using Backend.Veteriner.Application.Appointments.Queries.GetCalendar;
using Backend.Veteriner.Application.Appointments.Queries.GetList;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Randevu yönetimi. Kiracı JWT <c>tenant_id</c> (veya uyum için sorgu <c>tenantId</c>); iş kurallarında <see cref="ITenantContext"/>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/appointments")]
[Produces("application/json")]
[Authorize]
public sealed class AppointmentsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public AppointmentsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Appointments.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateAppointmentCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var id = result.Value;
        return CreatedAtAction(
            nameof(GetById),
            new
            {
                version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0",
                id
            },
            id);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Appointments.Reschedule)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateAppointmentCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        // Route id kaynak-of-truth: body id opsiyonel olabilir.
        if (cmd.Id != Guid.Empty && id != cmd.Id)
            return Result.Failure("Appointments.RouteIdMismatch", "Adresteki kayıt ile gönderilen kayıt eşleşmiyor. Sayfayı yenileyip tekrar deneyin.").ToActionResult(this);

        cmd = cmd with { Id = id };

        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Appointments.Read)]
    [ProducesResponseType(typeof(AppointmentDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetAppointmentByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Sayfalı randevu listesi. <c>search</c> (veya <c>page.search</c>): randevu notlarında; müşteri ad/e-posta/telefonda; hayvan ad/tür/ırk metinlerinde (hayvan listesi ile aynı küme). <c>clientId</c>: yalnız bu müşterinin hayvanlarının randevuları (diğer süzgeçlerle AND). Sıralama: <c>sort=ScheduledAtUtc</c> (küçük/büyük harf duyarsız), <c>order=asc|desc</c>. Sort yoksa varsayılan en yeni randevu üstte (<c>scheduledAtUtc</c> azalan).</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Appointments.Read)]
    [ProducesResponseType(typeof(PagedResult<AppointmentListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetList(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] Guid? petId = null,
        [FromQuery] AppointmentStatus? status = null,
        [FromQuery] DateTime? dateFromUtc = null,
        [FromQuery] DateTime? dateToUtc = null,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetAppointmentsListQuery(
                PageRequestQuery.WithMergedSearch(paging, search),
                clinicId,
                petId,
                status,
                dateFromUtc,
                dateToUtc,
                clientId),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Takvim görünümü için hafif randevu listesi. dateFromUtc/dateToUtc zorunludur; aralık en fazla 45 gün.
    /// Filtreler (APPOINTMENT_CALENDAR_API_CONTRACT.md §6): <c>veterinarianUserId</c> ya da <c>withoutVeterinarian</c>,
    /// <c>appointmentTypes</c> (tekrarlı), <c>states</c> (tekrarlı: DueToday, Upcoming, Overdue, Completed).
    /// </summary>
    [HttpGet("calendar")]
    [Authorize(Policy = PermissionCatalog.Appointments.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<AppointmentCalendarItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetCalendar(
        [FromQuery] DateTime? dateFromUtc,
        [FromQuery] DateTime? dateToUtc,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] AppointmentStatus? status = null,
        [FromQuery] Guid? veterinarianUserId = null,
        [FromQuery] bool withoutVeterinarian = false,
        [FromQuery] AppointmentType[]? appointmentTypes = null,
        [FromQuery] CalendarItemState[]? states = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new GetAppointmentsCalendarQuery(
                dateFromUtc,
                dateToUtc,
                clinicId,
                status,
                veterinarianUserId,
                withoutVeterinarian,
                appointmentTypes,
                states),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Takvim ay görünümü: <c>calendar</c> ile aynı aralık ve filtreler, gün başına sayı (APPOINTMENT_CALENDAR_API_CONTRACT.md §7).</summary>
    [HttpGet("calendar/summary")]
    [Authorize(Policy = PermissionCatalog.Appointments.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<CalendarDaySummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetCalendarSummary(
        [FromQuery] DateTime? dateFromUtc,
        [FromQuery] DateTime? dateToUtc,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] Guid? veterinarianUserId = null,
        [FromQuery] bool withoutVeterinarian = false,
        [FromQuery] AppointmentType[]? appointmentTypes = null,
        [FromQuery] CalendarItemState[]? states = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new GetAppointmentsCalendarSummaryQuery(dateFromUtc, dateToUtc, clinicId, veterinarianUserId, withoutVeterinarian, appointmentTypes, states),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Takvim ay görünümü doluluğu: aralıktaki her gün için kaç randevu sığar (APPOINTMENT_CALENDAR_API_CONTRACT.md §8.4). Kapalı gün 0;
    /// <c>veterinarianUserId</c> verilirse tek hekimin kapasitesi.
    /// </summary>
    [HttpGet("calendar/capacity")]
    [Authorize(Policy = PermissionCatalog.Appointments.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<CalendarDayCapacityDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetCalendarCapacity(
        [FromQuery] DateTime? dateFromUtc,
        [FromQuery] DateTime? dateToUtc,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] Guid? veterinarianUserId = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new GetAppointmentsCalendarCapacityQuery(dateFromUtc, dateToUtc, clinicId, veterinarianUserId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Planlı randevuyu iptal eder; yanıt "Geri al" süresini taşır (APPOINTMENT_CANCEL_UNDO_API_CONTRACT.md).</summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = PermissionCatalog.Appointments.Cancel)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(CancelAppointmentResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(
        [FromRoute] Guid id,
        [FromBody] CancelAppointmentBody? body,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new CancelAppointmentCommand(id, body?.Reason), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// İptal edilmiş randevuyu hasta sahibine e-postayla bildirir (süreç denetimi 68). Yalnız <c>Cancelled</c>; e-posta yoksa
    /// 400 <c>Appointments.OwnerEmailMissing</c>. Panel bildirimi gönderdiyse "Geri al" sunmaz.
    /// </summary>
    [HttpPost("{id:guid}/cancellation-notice")]
    [Authorize(Policy = PermissionCatalog.Appointments.Cancel)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> NotifyCancellation([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new NotifyAppointmentCancellationCommand(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>İptali kısa süre içinde geri alır (Cancelled → Scheduled, "Geri al"); audit'lidir.</summary>
    [HttpPost("{id:guid}/cancel/revert")]
    [Authorize(Policy = PermissionCatalog.Appointments.Cancel)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RevertCancellation([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new RevertAppointmentCancellationCommand(id), ct);
        return result.ToActionResult(this);
    }

    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = PermissionCatalog.Appointments.Complete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Complete([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new CompleteAppointmentCommand(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Randevulu hasta gelmedi (saati geçmiş planlı randevu); idempotent.</summary>
    [HttpPost("{id:guid}/no-show")]
    [Authorize(Policy = PermissionCatalog.Appointments.NoShow)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> MarkNoShow(
        [FromRoute] Guid id,
        [FromBody] MarkAppointmentNoShowBody? body,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new MarkAppointmentNoShowCommand(id, body?.Reason), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Gelmedi işaretini gerekçeyle geri alır (NoShow → Scheduled); audit'lidir.</summary>
    [HttpPost("{id:guid}/no-show/revert")]
    [Authorize(Policy = PermissionCatalog.Appointments.NoShow)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RevertNoShow(
        [FromRoute] Guid id,
        [FromBody] RevertAppointmentNoShowBody? body,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new RevertAppointmentNoShowCommand(id, body?.Reason ?? string.Empty), ct);
        return result.ToActionResult(this);
    }

    [HttpPost("{id:guid}/reschedule")]
    [Authorize(Policy = PermissionCatalog.Appointments.Reschedule)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reschedule(
        [FromRoute] Guid id,
        [FromBody] RescheduleAppointmentBody? body,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        if (body is null)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Geçersiz istek",
                detail: "JSON gövdesi ve scheduledAtUtc alanı zorunludur.");
        }

        var result = await _mediator.Send(
            new RescheduleAppointmentCommand(id, body.ScheduledAtUtc, body.OverrideReason),
            ct);
        return result.ToActionResult(this);
    }
}
