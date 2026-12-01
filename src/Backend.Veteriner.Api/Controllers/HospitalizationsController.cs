using Backend.Veteriner.Application.RecordHistory.Contracts.Dtos;
using Backend.Veteriner.Application.RecordHistory.Queries.GetRecordHistory;
using Backend.Veteriner.Domain.RecordHistory;
using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Hospitalizations.Commands.Cancel;
using Backend.Veteriner.Application.Hospitalizations.Commands.Create;
using Backend.Veteriner.Application.Hospitalizations.Commands.Discharge;
using Backend.Veteriner.Application.Hospitalizations.Commands.Update;
using Backend.Veteriner.Application.Hospitalizations.Contracts.Dtos;
using Backend.Veteriner.Application.Hospitalizations.Medication;
using Backend.Veteriner.Application.Hospitalizations.Queries.GetById;
using Backend.Veteriner.Application.Hospitalizations.Queries.GetList;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>In-clinic hospitalization / observation stays for pets (optional link to examination).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/hospitalizations")]
[Produces("application/json")]
[Authorize]
public sealed class HospitalizationsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public HospitalizationsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateHospitalizationCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var id = result.Value;
        return CreatedAtAction(
            nameof(GetById),
            new { version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0", id },
            id);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(HospitalizationWriteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateHospitalizationBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        if (body.Id is { } bid && bid != Guid.Empty && bid != id)
            return Result.Failure("Hospitalizations.RouteIdMismatch", "Adresteki kayıt ile gönderilen kayıt eşleşmiyor. Sayfayı yenileyip tekrar deneyin.").ToActionResult(this);

        var cmd = new UpdateHospitalizationCommand(
            id,
            body.ClinicId,
            body.PetId,
            body.ExaminationId,
            body.AdmittedAtUtc,
            body.PlannedDischargeAtUtc,
            body.Reason,
            body.Notes,
            body.VisitId,
            body.Location,
            body.RowVersion,
            body.RoomId,
            body.ClearRoom);

        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    [HttpPost("{id:guid}/discharge")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Discharge)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(HospitalizationWriteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Discharge([FromRoute] Guid id, [FromBody] DischargeHospitalizationBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var cmd = new DischargeHospitalizationCommand(id, body.DischargedAtUtc, body.DischargeNote ?? body.Notes, body.RowVersion);
        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    /// <summary>Yanlış açılan yatışı gerekçeyle iptal eder (silmez; ADR-043 AK-5); iptal edilen yatış değiştirilemez ve etkin sayılmaz.</summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(HospitalizationWriteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel([FromRoute] Guid id, [FromBody] CancelHospitalizationBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new CancelHospitalizationCommand(id, body.Reason, body.RowVersion), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Yatışın değişiklik geçmişi (RECORD-002), yeniden eskiye; bkz. docs/RECORD_HISTORY_API_CONTRACT.md.</summary>
    [HttpGet("{id:guid}/history")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<RecordChangeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetHistory([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetRecordHistoryQuery(RecordHistoryTypes.Hospitalization, id), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Read)]
    [ProducesResponseType(typeof(HospitalizationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetHospitalizationByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Paged list. <c>search</c> (or <c>page.search</c>): reason, notes, and pet/client name match.
    /// <c>activeOnly=true</c> limits to open stays; <c>false</c> to discharged only; omit for all.
    /// Cancelled stays (ADR-043 AK-5) are hidden unless <c>includeCancelled=true</c> (only with <c>activeOnly</c> omitted).
    /// Sorting: <c>sort=admittedAtUtc</c>, <c>order=asc|desc</c>; other sort values return 400. Without sort: newest first.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Read)]
    [ProducesResponseType(typeof(PagedResult<HospitalizationListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetList(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] Guid? petId = null,
        [FromQuery] bool? activeOnly = null,
        [FromQuery] DateTime? dateFromUtc = null,
        [FromQuery] DateTime? dateToUtc = null,
        [FromQuery] bool includeCancelled = false,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetHospitalizationsListQuery(
                PageRequestQuery.WithMergedSearch(paging, search),
                clinicId,
                petId,
                activeOnly,
                dateFromUtc,
                dateToUtc,
                includeCancelled),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Günlük uygulama çizelgesi (süreç denetimi bulgu 38): talimatlar ve günün planlı/uygulanan/atlanan dozları. Bkz. HOSPITALIZATION_MODEL_API_CONTRACT.md §12.</summary>
    [HttpGet("{id:guid}/medication-chart")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Read)]
    [ProducesResponseType(typeof(MedicationChartDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMedicationChart([FromRoute] Guid id, [FromQuery] DateOnly? date, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new GetHospitalizationMedicationChartQuery(id, date), ct)).ToActionResult(this);
    }

    /// <summary>Yatışa ilaç/tedavi talimatı ekler (ilk doz, aralık, isteğe bağlı bitiş).</summary>
    [HttpPost("{id:guid}/medication-orders")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [ProducesResponseType(typeof(MedicationOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateMedicationOrder([FromRoute] Guid id, [FromBody] CreateMedicationOrderBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(
            new CreateMedicationOrderCommand(id, body.ProductId, body.Name, body.DoseQuantity, body.DoseText, body.Route, body.IntervalHours,
                body.FirstDoseAtUtc, body.EndsAtUtc, body.Notes),
            ct)).ToActionResult(this);
    }

    /// <summary>Talimatı gerekçeyle durdurur; sonraki planlı dozlar çizelgeden kalkar.</summary>
    [HttpPost("{id:guid}/medication-orders/{orderId:guid}/stop")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> StopMedicationOrder([FromRoute] Guid id, [FromRoute] Guid orderId, [FromBody] ReasonBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new StopMedicationOrderCommand(id, orderId, body.Reason), ct)).ToActionResult(this);
    }

    /// <summary>Planlı doz uygulandı ya da gerekçeyle atlandı; stoklu üründe uygulama kaydı ve stok düşümü aynı işlemde.</summary>
    [HttpPost("{id:guid}/medication-orders/{orderId:guid}/doses")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [ProducesResponseType(typeof(MedicationSlotDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordMedicationDose([FromRoute] Guid id, [FromRoute] Guid orderId, [FromBody] RecordMedicationDoseBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(
            new RecordMedicationDoseCommand(id, orderId, body.ScheduledAtUtc, body.Action, body.AdministeredAtUtc, body.BatchId, body.SkipReason, body.Note),
            ct)).ToActionResult(this);
    }

    /// <summary>Yanlış doz kaydını gerekçeyle geri alır; bağlı uygulama iptal edilir ve stok geri verilir.</summary>
    [HttpPost("{id:guid}/medication-doses/{doseId:guid}/void")]
    [Authorize(Policy = PermissionCatalog.Hospitalizations.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> VoidMedicationDose([FromRoute] Guid id, [FromRoute] Guid doseId, [FromBody] ReasonBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new VoidMedicationDoseCommand(id, doseId, body.Reason), ct)).ToActionResult(this);
    }

    public sealed record CreateMedicationOrderBody(
        Guid? ProductId,
        string? Name,
        decimal? DoseQuantity,
        string? DoseText,
        [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] Backend.Veteriner.Domain.Administrations.AdministrationRoute? Route,
        int IntervalHours,
        DateTime FirstDoseAtUtc,
        DateTime? EndsAtUtc,
        string? Notes);

    public sealed record RecordMedicationDoseBody(
        DateTime ScheduledAtUtc,
        [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] MedicationDoseAction Action,
        DateTime? AdministeredAtUtc,
        Guid? BatchId,
        string? SkipReason,
        string? Note);

    public sealed record ReasonBody(string? Reason);
}
