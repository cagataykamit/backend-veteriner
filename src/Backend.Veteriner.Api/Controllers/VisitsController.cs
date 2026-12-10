using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Visits.Commands.Correct;
using Backend.Veteriner.Application.Visits.Commands.Create;
using Backend.Veteriner.Application.Visits.Commands.Restore;
using Backend.Veteriner.Application.Visits.Commands.SetPreparation;
using Backend.Veteriner.Application.Visits.Commands.SetUrgency;
using Backend.Veteriner.Application.Visits.Commands.Transition;
using Backend.Veteriner.Application.Visits.Contracts.Dtos;
using Backend.Veteriner.Application.Visits.Queries.GetById;
using Backend.Veteriner.Application.Visits.Queries.GetCheckoutSummary;
using Backend.Veteriner.Application.Visits.Queries.GetOpenItemFollowUps;
using Backend.Veteriner.Application.Visits.Queries.GetOpenItemVisits;
using Backend.Veteriner.Application.Visits.Queries.GetToday;
using Backend.Veteriner.Domain.Visits;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Geliş (Visit) kayıtları ve Bugün görünümü. Kiracı yalnızca <see cref="ITenantContext"/> ile çözülür.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/visits")]
[Produces("application/json")]
[Authorize]
public sealed class VisitsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public VisitsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Geliş kaydı. Yeni kayıt 201; tekrar istek (aynı randevu/hayvan için mevcut geliş) 200 ve <c>created: false</c>.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Visits.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(VisitCreateResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(VisitCreateResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Create([FromBody] CreateVisitBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new CreateVisitCommand(
                body.ClinicId,
                body.PetId,
                body.AppointmentId,
                body.ResponsibleVeterinarianUserId,
                body.IsUrgent,
                body.ArrivalReason,
                body.PreparedExaminationTemplateId),
            ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var created = result.Value!;
        if (!created.Created)
            return Ok(created);

        return CreatedAtAction(
            nameof(GetById),
            new { version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0", id = created.Visit.Id },
            created);
    }

    /// <summary>Bekliyor → Devam ediyor. Zaten devam ediyorsa 200 ve mevcut kayıt.</summary>
    [HttpPost("{id:guid}/start")]
    [Authorize(Policy = PermissionCatalog.Visits.Update)]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Start([FromRoute] Guid id, CancellationToken ct)
        => Transition(id, VisitCareStatus.InProgress, ct);

    /// <summary>
    /// Devam ediyor → Tamamlandı. Zaten tamamlandıysa 200 ve mevcut kayıt. Gövde isteğe bağlı: <c>{ "withoutCharge": true }</c> ziyareti
    /// bilinçli ücretsiz kapatır (Açık işler "Ücret yok"a girmez; tamamlanmış ziyarette de işaretlenebilir).
    /// </summary>
    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = PermissionCatalog.Visits.Update)]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Complete(
        [FromRoute] Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CompleteVisitBody? body,
        CancellationToken ct)
        => Transition(id, VisitCareStatus.Completed, ct, body?.WithoutCharge ?? false);

    /// <summary>Yanlış geliş veya yanlış durum düzeltmesi; gerekçe zorunlu, audit'e yazılır.</summary>
    [HttpPost("{id:guid}/corrections")]
    [Authorize(Policy = PermissionCatalog.Visits.Correct)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Correct([FromRoute] Guid id, [FromBody] CorrectVisitBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new CorrectVisitCommand(id, body.Reason ?? string.Empty, body.TargetCareStatus, body.MarkAsMistaken),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Yanlış geliş işaretini gerekçeyle geri alır; aynı hayvan/randevu için başka geliş varsa 409, audit'e yazılır.</summary>
    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = PermissionCatalog.Visits.Correct)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Restore([FromRoute] Guid id, [FromBody] RestoreVisitBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new RestoreVisitCommand(id, body.Reason ?? string.Empty), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Acil işaretini koyar/kaldırır (basit bayrak, triage skoru yok); aynı değer 200 ve mevcut kayıt.</summary>
    [HttpPut("{id:guid}/urgency")]
    [Authorize(Policy = PermissionCatalog.Visits.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetUrgency([FromRoute] Guid id, [FromBody] SetVisitUrgencyBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new SetVisitUrgencyCommand(id, body.IsUrgent), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Geliş hazırlığı (CHECKIN-001/002/003): geliş nedeni ve hazırlanan şablon/paket. Tam yazım; tamamlanmış gelişte 409. Şablon
    /// uygulanmaz, hekim muayenede onaylar.
    /// </summary>
    [HttpPut("{id:guid}/preparation")]
    [Authorize(Policy = PermissionCatalog.Visits.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetPreparation([FromRoute] Guid id, [FromBody] SetVisitPreparationBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new SetVisitPreparationCommand(id, body.ArrivalReason, body.PreparedExaminationTemplateId), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Visits.Read)]
    [ProducesResponseType(typeof(VisitDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetVisitByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// "Hesabı kapat" paneli okuması (CHECKOUT-001): bekleyen kalemler, gelişin ücretleri, müşterinin diğer açık ücretleri ve kredisi.
    /// <c>charges</c> yalnız <c>Charges.Read</c> varsa dolar. Sözleşme: <c>docs/VISIT_CHECKOUT_API_CONTRACT.md</c>.
    /// </summary>
    [HttpGet("{id:guid}/checkout-summary")]
    [Authorize(Policy = PermissionCatalog.Visits.Read)]
    [ProducesResponseType(typeof(VisitCheckoutSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCheckoutSummary([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetVisitCheckoutSummaryQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Günlük aksiyon yüzeyi: geliş sırası, planlı randevular ve aktif yatışlar (geçmişe dönük rapor değildir). <c>voided=true</c>: yalnızca o günün yanlış işaretlenen gelişleri. <c>responsibleVeterinarianUserId</c>: "Benim hastalarım" süzgeci.</summary>
    [HttpGet("today")]
    [Authorize(Policy = PermissionCatalog.Visits.Read)]
    [ProducesResponseType(typeof(TodayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetToday(
        [FromQuery] Guid? clinicId,
        [FromQuery] DateOnly? localDate,
        [FromQuery] bool voided,
        [FromQuery] Guid? responsibleVeterinarianUserId,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetVisitsTodayQuery(clinicId, localDate, voided, responsibleVeterinarianUserId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Bugün "Açık işler" özetindeki ziyaret sayısının arkasındaki ziyaretler: <c>Uncharged</c> (ücret yok, <c>Charges.Read</c> gerekir) veya
    /// <c>Incomplete</c> (önceki günden açık geliş). Özetle aynı kural, pencere ve klinik kapsamı; <c>totalCount</c> özetteki sayıdır.
    /// <c>Uncharged</c> için <c>fromDate</c>/<c>toDate</c> (İstanbul günü, dahil) son 30 gün penceresinin yerine geçer; liste sayfalıdır
    /// (<c>page</c>, <c>pageSize</c> en çok 200).
    /// </summary>
    /// <summary>
    /// Bugün "Tekrar ara" çipinin listesi: klinikte günü gelmiş, "Arandı" ile kapatılmamış görüşme notları; "tekrar ara" günü artan.
    /// Özetteki <c>dueFollowUpCount</c> ile aynı kural. <c>Clients.Read</c> yoksa 403.
    /// </summary>
    [HttpGet("open-items/follow-ups")]
    [Authorize(Policy = PermissionCatalog.Visits.Read)]
    [ProducesResponseType(typeof(OpenItemFollowUpsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetOpenItemFollowUps(
        [FromQuery] Guid? clinicId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = GetOpenItemVisitsQueryHandler.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetOpenItemFollowUpsQuery(clinicId, page, pageSize), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("open-items/{kind}")]
    [Authorize(Policy = PermissionCatalog.Visits.Read)]
    [ProducesResponseType(typeof(OpenItemVisitsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetOpenItemVisits(
        OpenItemVisitKind kind,
        [FromQuery] Guid? clinicId,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = GetOpenItemVisitsQueryHandler.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetOpenItemVisitsQuery(clinicId, kind, fromDate, toDate, page, pageSize), ct);
        return result.ToActionResult(this);
    }

    private async Task<IActionResult> Transition(Guid id, VisitCareStatus target, CancellationToken ct, bool withoutCharge = false)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new TransitionVisitCommand(id, target, withoutCharge), ct);
        return result.ToActionResult(this);
    }
}

/// <summary>POST /visits/{id}/complete gövdesi (isteğe bağlı).</summary>
public sealed class CompleteVisitBody
{
    /// <summary>Muayene ve ücret kaydı yokken bilinçli ücretsiz kapatma.</summary>
    public bool WithoutCharge { get; init; }
}
