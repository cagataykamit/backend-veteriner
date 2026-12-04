using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clients.Anonymization;
using Backend.Veteriner.Application.Clients.Commands.Create;
using Backend.Veteriner.Application.Clients.Commands.QuickRegister;
using Backend.Veteriner.Application.Clients.Commands.SetKvkkConsent;
using Backend.Veteriner.Application.Clients.Commands.Update;
using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Clients.Deletion;
using Backend.Veteriner.Application.Clients.Queries.GetById;
using Backend.Veteriner.Application.Clients.Queries.GetBalance;
using Backend.Veteriner.Application.Clients.Queries.GetDataExport;
using Backend.Veteriner.Application.Clients.Queries.GetInvoicingIdentity;
using Backend.Veteriner.Application.Clients.Queries.GetList;
using Backend.Veteriner.Application.Clients.Queries.GetPaymentSummary;
using Backend.Veteriner.Application.Clients.Queries.GetRecentSummary;
using Backend.Veteriner.Application.Clients.Statements;
using Backend.Veteriner.Application.Clients.WhatsAppConsent;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.ImportedRecords;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using System.Text.Json.Serialization;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Müşteri (hayvan sahibi) yönetimi. Kiracı JWT <c>tenant_id</c>; handler’da <see cref="ITenantContext"/>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/clients")]
[Produces("application/json")]
[Authorize]
public sealed class ClientsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public ClientsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Clients.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClientCreatedDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateClientCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var dto = result.Value!;
        return CreatedAtAction(
            nameof(GetById),
            new
            {
                version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0",
                id = dto.Id
            },
            dto);
    }

    /// <summary>
    /// Randevusuz gelişte müşteri + hayvan tek işlemde (telefon zorunlu). Visit açmaz; frontend sonra
    /// <c>POST /visits</c> çağırır. <c>Clients.Create</c> ve <c>Pets.Create</c> ikisi de gerekir.
    /// </summary>
    [HttpPost("quick-register")]
    [Authorize(Policy = PermissionCatalog.Clients.Create)]
    [Authorize(Policy = PermissionCatalog.Pets.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(QuickRegisterClientResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> QuickRegister([FromBody] QuickRegisterClientCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var dto = result.Value!;
        return CreatedAtAction(
            nameof(GetById),
            new
            {
                version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0",
                id = dto.ClientId
            },
            dto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateClientCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        if (cmd.Id != Guid.Empty && id != cmd.Id)
            return Result.Failure("Clients.RouteIdMismatch", "Adresteki kayıt ile gönderilen kayıt eşleşmiyor. Sayfayı yenileyip tekrar deneyin.").ToActionResult(this);

        cmd = cmd with { Id = id };

        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// KVKK açık rıza formu sonucu (ADR-021): <c>Accepted</c> / <c>Declined</c> (tarih opsiyonel, verilmezse bugün; gelecek olamaz)
    /// veya yanlış girişin geri alınması için <c>None</c>. <c>rowVersion</c> zorunlu (GET /clients/{id}); eski sürüm 409
    /// <c>Clients.ConcurrencyConflict</c>. Hatırlatma tercihine dokunmaz. Bkz. docs/KVKK_CONSENT_API_CONTRACT.md.
    /// </summary>
    [HttpPut("{id:guid}/kvkk-consent")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClientKvkkConsentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetKvkkConsent([FromRoute] Guid id, [FromBody] SetClientKvkkConsentBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new SetClientKvkkConsentCommand(id, body.Status, body.RecordedOn, body.RowVersion), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(ClientDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new GetClientByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Düzenleme formu için fatura kimliği, TCKN/VKN tam değerle (ADR-036). Yalnız <c>Clients.Update</c>; diğer okuma uçları maskeli döner.
    /// Her okuma audit'e yazılır (<c>Client.InvoicingIdentity.Read</c>). Bkz. docs/INVOICING_IDENTITY_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/invoicing-identity")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [ProducesResponseType(typeof(ClientInvoicingIdentityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInvoicingIdentity([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClientInvoicingIdentityQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Müşteri detay ekranı için son randevular ve son muayeneler (tek yanıt). Yalnız bu müşterinin hayvanlarına ait kayıtlar;
    /// aktif klinik bağlamı varsa sonuçlar bu kliniğe indirgenir. Sıra: en yeni tarih önce; her blok en fazla 10 kayıt.
    /// </summary>
    [HttpGet("{id:guid}/recent-summary")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(ClientRecentSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRecentSummary([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClientRecentSummaryQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Müşteri ödeme özeti: toplamlar, para birimi kırılımı ve son ödemeler (aktif klinik bağlamı varsa bu kliniğe indirgenir).
    /// </summary>
    [HttpGet("{id:guid}/payment-summary")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(ClientPaymentSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPaymentSummary([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClientPaymentSummaryQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Müşteri veri kopyası (ADR-032 madde 2, KVKK bilgi talebi): müşteri bilgileri, rıza, hastalar, randevular, muayene özetleri,
    /// aşılar, tedavi/reçete özeti, ücret/ödemeler (iptaller işaretli) ve toplu bakiye. Salt okunur; erişim audit'e yazılır
    /// (<c>Client.DataExport</c>). Aktif klinik bağlamı varsa bu kliniğe indirgenir; bölüm başına üst sınır vardır.
    /// Bkz. docs/CLIENT_DATA_EXPORT_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/data-export")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(ClientDataExportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDataExport([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClientDataExportQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Müşteri bakiyesi: ücret toplamı, tahsis edilen, açık kalan; hasta/ziyaret kırılımı ve bağlanmamış eski ödemeler (aktif klinik bağlamı varsa bu kliniğe indirgenir).
    /// </summary>
    [HttpGet("{id:guid}/balance")]
    [Authorize(Policy = PermissionCatalog.Charges.Read)]
    [ProducesResponseType(typeof(ClientBalanceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBalance([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClientBalanceQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Eski program hareketleri (ADR-048 T4): içe aktarılmış salt okunur borç/tahsilat geçmişi ve bilgi amaçlı toplamlar.
    /// Bakiyeyi, kasayı ve raporları etkilemez. Bkz. docs/IMPORT_API_CONTRACT.md §12.8.
    /// </summary>
    [HttpGet("{id:guid}/imported-account-entries")]
    [Authorize(Policy = PermissionCatalog.Charges.Read)]
    [ProducesResponseType(typeof(ImportedAccountEntriesPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImportedAccountEntries(
        [FromRoute] Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ImportedRecordPaging.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        Response.Headers.CacheControl = "no-store";
        var result = await _mediator.Send(new GetClientImportedAccountEntriesQuery(id, page, pageSize), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Hesap ekstresi (M4): <c>[from, to]</c> İstanbul günlerinde ücret, tahsilat, kredi ve iade satırları, yürüyen bakiye ve
    /// açılış bakiyesi (<c>from</c> öncesi). <c>from</c> yoksa ilk hareketten, <c>to</c> yoksa bugüne kadar. Bkz. docs/CLIENT_STATEMENT_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/statement")]
    [Authorize(Policy = PermissionCatalog.Charges.Read)]
    [Authorize(Policy = PermissionCatalog.Payments.Read)]
    [ProducesResponseType(typeof(ClientStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStatement(
        [FromRoute] Guid id, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        Response.Headers.CacheControl = "no-store";
        var result = await _mediator.Send(new GetClientStatementQuery(id, from, to), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Hesap ekstresi PDF'i (A4 dikey); satırlar ve kurallar <c>GET .../statement</c> ile aynıdır.</summary>
    [HttpGet("{id:guid}/statement/pdf")]
    [Authorize(Policy = PermissionCatalog.Charges.Read)]
    [Authorize(Policy = PermissionCatalog.Payments.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportStatementPdf(
        [FromRoute] Guid id, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new ExportClientStatementPdfQuery(id, from, to), ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);
        Response.Headers.CacheControl = "no-store";
        return File(result.Value!.Content, ReportFileContentTypes.Pdf, result.Value.FileName);
    }

    /// <summary>Hesap ekstresi PDF'ini müşterinin kayıtlı e-postasına ekli gönderir (outbox).</summary>
    [HttpPost("{id:guid}/statement/send-email")]
    [Authorize(Policy = PermissionCatalog.Charges.Read)]
    [Authorize(Policy = PermissionCatalog.Payments.Read)]
    [ProducesResponseType(typeof(ClientStatementEmailResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendStatementEmail([FromRoute] Guid id, [FromBody] ClientStatementPeriodBody? body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(new SendClientStatementEmailCommand(id, body?.From, body?.To), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Sayfalı müşteri listesi. <c>search</c> (veya <c>page.search</c>) ad, e-posta ve telefon alanlarında arar (Türkçe harf/ad sırası/telefon biçimi toleranslı, bkz. docs/SEARCH_API_CONTRACT.md). <c>sort</c>/<c>order</c> işlenmez.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(PagedResult<ClientListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetList(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(new GetClientsListQuery(PageRequestQuery.WithMergedSearch(paging, search)), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Yumuşak silme (ADR-054): müşteri ve silinmemiş hastaları listelerden, aramadan ve hatırlatmalardan çıkar; geçmiş kayıtlar
    /// korunur, portal bağları kapanır. Açık hesap, aktif yatış ya da gelecek planlı randevu varsa 409 <c>Clients.DeleteBlocked</c>
    /// (<c>reasons</c>); peşin müşteri 400 <c>Clients.WalkInReadOnly</c>. Zaten silinmişse 204.
    /// Bkz. docs/CLIENT_PET_DELETION_API_CONTRACT.md.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Clients.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new DeleteClientCommand(id), ct)).ToActionResult(this);
    }

    /// <summary>
    /// Silinen müşteriyi ve onunla birlikte silinen hastaları geri yükler; aynı bilgilerle aktif müşteri varsa 409
    /// <c>Clients.RestoreConflict</c> (<c>conflictingClientId</c>). Portal bağı açılmaz. Silinmemişse 204.
    /// </summary>
    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = PermissionCatalog.Clients.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Restore([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new RestoreClientCommand(id), ct)).ToActionResult(this);
    }

    /// <summary>
    /// Silme ön kontrolü: silme penceresi açılırken engeller, borç tutarı, en yakın randevu ve açık KVKK silme talebi (süreç denetimi
    /// bulgu 53). Engeller silme komutuyla aynı kuraldan gelir. Bkz. docs/CLIENT_PET_DELETION_API_CONTRACT.md §2.
    /// </summary>
    [HttpGet("{id:guid}/deletion-check")]
    [Authorize(Policy = PermissionCatalog.Clients.Delete)]
    [ProducesResponseType(typeof(ClientDeletionCheckDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDeletionCheck([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetClientDeletionCheckQuery(id), ct)).ToActionResult(this);
    }

    /// <summary>
    /// KVKK anonimleştirme önizlemesi (ADR-055 K4, birinci adım): silinecek/saklanacak kümelerin sayıları, engeller, açık talepler ve
    /// onayda geri gönderilecek <c>rowVersion</c>. Bkz. docs/CLIENT_ANONYMIZATION_API_CONTRACT.md.
    /// </summary>
    [HttpGet("{id:guid}/anonymization-preview")]
    [Authorize(Policy = PermissionCatalog.Clients.Anonymize)]
    [ProducesResponseType(typeof(ClientAnonymizationPreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAnonymizationPreview([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetClientAnonymizationPreviewQuery(id), ct)).ToActionResult(this);
    }

    /// <summary>
    /// KVKK anonimleştirme (ADR-055, ikinci adım): geri alınamaz. <c>confirmationName</c> karttaki adla aynı olmalı; isteğe bağlı
    /// <c>dataRequestId</c> + <c>responseNote</c> talebi aynı işlemde tamamlar ve yanıtı hasta sahibine gönderir. 204.
    /// </summary>
    [HttpPost("{id:guid}/anonymize")]
    [Authorize(Policy = PermissionCatalog.Clients.Anonymize)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Anonymize([FromRoute] Guid id, [FromBody] AnonymizeClientBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(
            new AnonymizeClientCommand(id, body.ConfirmationName, body.RowVersion, body.DataRequestId, body.ResponseNote), ct))
            .ToActionResult(this);
    }

    /// <summary>
    /// WhatsApp hatırlatma izni listesi (ADR-057 K7): <c>allowed</c> (true/false, verilmezse hepsi), <c>preferredWhatsAppOnly</c>; tercih
    /// ettiği kanal WhatsApp olanlar her zaman önce gelir. <c>search</c> müşteri listesiyle aynı kural. Bkz. docs/WHATSAPP_API_CONTRACT.md §8.
    /// </summary>
    [HttpGet("whatsapp-consent")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(PagedResult<ClientWhatsAppConsentListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetWhatsAppConsentList(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        [FromQuery] bool? allowed = null,
        [FromQuery] bool preferredWhatsAppOnly = false,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetClientWhatsAppConsentListQuery(PageRequestQuery.WithMergedSearch(paging, search), allowed, preferredWhatsAppOnly), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Seçilen müşterilerde WhatsApp hatırlatma iznini açar (en çok 200). <c>declarationAccepted</c> zorunlu ("Bu müşterilerden WhatsApp ile
    /// hatırlatma izni aldığımızı beyan ederiz."); yoksa 400 <c>Clients.WhatsAppConsent.DeclarationRequired</c>. "Hatırlatma istemiyor" müşteri
    /// atlanır. Kim, ne zaman ve kaç müşteri denetim kaydına yazılır.
    /// </summary>
    [HttpPost("whatsapp-consent/bulk")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClientWhatsAppConsentBulkResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GrantWhatsAppConsentBulk([FromBody] GrantClientWhatsAppConsentBulkCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    /// <summary>"Silinenler": silinen müşteriler, en son silinen önce; <c>search</c> müşteri listesiyle aynı kural.</summary>
    [HttpGet("deleted")]
    [Authorize(Policy = PermissionCatalog.Clients.Delete)]
    [ProducesResponseType(typeof(PagedResult<DeletedClientListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetDeleted(
        [FromQuery] PageRequest page,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(new GetDeletedClientsQuery(PageRequestQuery.WithMergedSearch(paging, search)), ct);
        return result.ToActionResult(this);
    }
}

/// <summary>PUT /api/v1/clients/{id}/kvkk-consent gövdesi.</summary>
public sealed class SetClientKvkkConsentBody
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public KvkkConsentStatus Status { get; init; }

    /// <summary>Yalnız <c>Accepted</c>/<c>Declined</c> ile; opsiyonel (yyyy-MM-dd), verilmezse bugün.</summary>
    public DateOnly? RecordedOn { get; init; }

    /// <summary>GET /clients/{id} yanıtındaki Base64 sürüm; zorunlu.</summary>
    public string? RowVersion { get; init; }
}

/// <summary>POST /clients/{id}/anonymize gövdesi (ADR-055 K4/K5).</summary>
public sealed record AnonymizeClientBody(string? ConfirmationName, string? RowVersion, Guid? DataRequestId, string? ResponseNote);

/// <summary>POST /clients/{id}/statement/send-email gövdesi; boş gövde bugüne kadarki tüm hareketlerdir.</summary>
public sealed record ClientStatementPeriodBody(DateOnly? From, DateOnly? To);
