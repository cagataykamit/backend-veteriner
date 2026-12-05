using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.ImportedRecords;
using Backend.Veteriner.Application.Pets.Commands.Create;
using Backend.Veteriner.Application.Pets.Commands.SetStatus;
using Backend.Veteriner.Application.Pets.Commands.Update;
using Backend.Veteriner.Application.Pets.Contracts.Dtos;
using Backend.Veteriner.Application.Pets.Deletion;
using Backend.Veteriner.Application.Pets.Queries.GetById;
using Backend.Veteriner.Application.Pets.Queries.GetHistorySummary;
using Backend.Veteriner.Application.Pets.Queries.GetList;
using Backend.Veteriner.Application.Pets.Queries.GetOpenItems;
using Backend.Veteriner.Application.Pets.Queries.GetSummary;
using Backend.Veteriner.Application.Pets.Queries.GetTimeline;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Vaccinations.Queries.GetCard;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Hayvan kayitlari. Kiraci JWT <c>tenant_id</c>; handler'da <see cref="ITenantContext"/>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/pets")]
[Produces("application/json")]
[Authorize]
public sealed class PetsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public PetsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Pets.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreatePetCommand cmd, CancellationToken ct)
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
    [Authorize(Policy = PermissionCatalog.Pets.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdatePetCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        if (cmd.Id != Guid.Empty && id != cmd.Id)
            return Result.Failure("Pets.RouteIdMismatch", "Adresteki kayıt ile gönderilen kayıt eşleşmiyor. Sayfayı yenileyip tekrar deneyin.").ToActionResult(this);

        cmd = cmd with { Id = id };

        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Hayvan durumu (ADR-020 S5): <c>Deceased</c> (vefat tarihi opsiyonel) veya yanlış girişin geri alınması için <c>Active</c>.
    /// <c>rowVersion</c> zorunlu (GET /pets/{id}); eski sürüm 409 <c>Pets.ConcurrencyConflict</c>. Bkz. docs/PET_STATUS_CLIENT_CONTACT_API_CONTRACT.md.
    /// </summary>
    [HttpPut("{id:guid}/status")]
    [Authorize(Policy = PermissionCatalog.Pets.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(PetStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetStatus([FromRoute] Guid id, [FromBody] SetPetStatusBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new SetPetStatusCommand(id, body.Status, body.DeceasedOn, body.RowVersion), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PetDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetPetByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Hasta özet kartı: uyarılar, aktif yatış, son/yaklaşan aşı, son kilo (muayene vitalinden), son geliş ve son muayene.
    /// Her bölüm <c>state</c> taşır: Ok / Empty (kayıt yok) / Forbidden (izin yok) / Unavailable (okunamadı; kısmi yanıt).
    /// Bkz. docs/PET_TIMELINE_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/summary")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PetSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSummary([FromRoute] Guid id, [FromQuery] Guid? clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetPetSummaryQuery(id, clinicId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Hasta sahibine verilen aşı kartının verisi: uygulanan aşılar (parti no, yol, bölge), vadeli aşılar ve imzalayan hekim
    /// (en son aşıyı yapan). Kapsam hasta özetiyle aynı.
    /// </summary>
    [HttpGet("{id:guid}/vaccination-card")]
    [Authorize(Policy = PermissionCatalog.Vaccinations.Read)]
    [ProducesResponseType(typeof(PetVaccinationCardDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetVaccinationCard([FromRoute] Guid id, [FromQuery] Guid? clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        return (await _mediator.Send(new GetPetVaccinationCardQuery(id, clinicId), ct)).ToActionResult(this);
    }

    /// <summary>
    /// Hasta kartı "Yapılacaklar": gecikmiş/yaklaşan (30 gün) aşı, sonucu/yorumu bekleyen lab, ücret bekleyen kalem
    /// (sayı + toplam), sonraki planlı randevu ve açık borç payı. Bölüm durumları özetle aynıdır (Ok / Empty / Forbidden / Unavailable).
    /// Vefat eden hayvanda aşı bölümü boş döner. Bkz. docs/PET_OPEN_ITEMS_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/open-items")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PetOpenItemsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetOpenItems([FromRoute] Guid id, [FromQuery] Guid? clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetPetOpenItemsQuery(id, clinicId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Birleşik zaman çizelgesi (geliş, muayene, tedavi, reçete, lab, uygulanan aşı, yatış). Opak imleçli; toplam sayı yok.
    /// Türler kendi okuma iznine bağlıdır; yetkisiz türler <c>omittedTypes</c> ile bildirilir. <c>limit</c> en çok 50.
    /// Bkz. docs/PET_TIMELINE_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/timeline")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PetTimelineDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTimeline(
        [FromRoute] Guid id,
        [FromQuery] string[]? types,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] Guid? clinicId,
        [FromQuery] bool includeVoided,
        [FromQuery] int? limit,
        [FromQuery] string? cursor,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(
            new GetPetTimelineQuery(id, types, fromUtc, toUtc, clinicId, includeVoided, limit, cursor),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Eski program kayıtları (ADR-048 T1): içe aktarılmış salt okunur klinik geçmiş, yeniden eskiye; yalnız erişilebilir
    /// kliniklerin kayıtları. Kişisel sağlık verisi taşıdığından önbelleğe alınmaz. Bkz. docs/IMPORT_API_CONTRACT.md §12.8.
    /// </summary>
    [HttpGet("{id:guid}/imported-clinical-records")]
    [Authorize(Policy = PermissionCatalog.Examinations.Read)]
    [ProducesResponseType(typeof(PagedResult<ImportedClinicalRecordDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImportedClinicalRecords(
        [FromRoute] Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ImportedRecordPaging.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        Response.Headers.CacheControl = "no-store";
        var result = await _mediator.Send(new GetPetImportedClinicalRecordsQuery(id, page, pageSize), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Pet detail için klinik geçmişi özeti: randevu, muayene, tedavi, reçete, lab, yatış ve ödeme blokları tek yanıtta; her blok en yeni tarih önce, üst sınırlı.
    /// Aktif klinik bağlamı varsa kayıtlar bu kliniğe indirgenir; yoksa tenant içindeki tüm klinikler.
    /// Her blok kendi okuma iznine bağlıdır; izni olmayan blok boş döner ve <c>omittedBlocks</c> içinde listelenir.
    /// </summary>
    [HttpGet("{id:guid}/history-summary")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PetHistorySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetHistorySummary([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetPetHistorySummaryQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Sayfalı hayvan listesi. <c>search</c> (veya <c>page.search</c>) ad, tür adı, serbest ırk metni / katalog ırk adı, mikroçip ve müşteri bilgisinde arar (Türkçe harf/ad sırası/telefon biçimi toleranslı, bkz. docs/SEARCH_API_CONTRACT.md).
    /// Opsiyonel <c>clientId</c>, <c>speciesId</c>, <c>status</c> (<c>Active</c> | <c>Deceased</c>; verilmezse tümü) ile AND. <c>sort</c>/<c>order</c> işlenmez.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(PagedResult<PetListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetList(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? speciesId = null,
        [FromQuery] PetStatus? status = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetPetsListQuery(PageRequestQuery.WithMergedSearch(paging, search), clientId, speciesId, status),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Yumuşak silme (ADR-054): hasta listelerden, aramadan ve hatırlatmalardan çıkar; geçmiş kayıtlar korunur. Aktif yatış ya da
    /// gelecek planlı randevu varsa 409 <c>Pets.DeleteBlocked</c> (<c>reasons</c>). Zaten silinmişse 204.
    /// Bkz. docs/CLIENT_PET_DELETION_API_CONTRACT.md.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Pets.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new DeletePetCommand(id), ct)).ToActionResult(this);
    }

    /// <summary>Silinen hastayı geri yükler; müşterisi silinmişse 409 <c>Pets.ClientDeleted</c>. Silinmemişse 204.</summary>
    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = PermissionCatalog.Pets.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Restore([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new RestorePetCommand(id), ct)).ToActionResult(this);
    }

    /// <summary>"Silinenler": silinen hastalar, en son silinen önce; <c>search</c> hasta kartı alanlarında arar.</summary>
    [HttpGet("deleted")]
    [Authorize(Policy = PermissionCatalog.Pets.Delete)]
    [ProducesResponseType(typeof(PagedResult<DeletedPetListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetDeleted(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(new GetDeletedPetsQuery(PageRequestQuery.WithMergedSearch(paging, search)), ct);
        return result.ToActionResult(this);
    }
}

/// <summary>PUT /api/v1/pets/{id}/status gövdesi.</summary>
public sealed class SetPetStatusBody
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PetStatus Status { get; init; }

    /// <summary>Yalnız <c>Deceased</c> ile; opsiyonel (yyyy-MM-dd).</summary>
    public DateOnly? DeceasedOn { get; init; }

    /// <summary>GET /pets/{id} yanıtındaki Base64 sürüm; zorunlu.</summary>
    public string? RowVersion { get; init; }
}
