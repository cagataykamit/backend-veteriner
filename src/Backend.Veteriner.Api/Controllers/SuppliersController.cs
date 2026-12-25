using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Suppliers;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record SupplierBody(
    string? Name,
    string? TaxIdentity,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes,
    bool IsActive = true);

public sealed record CreateSupplierBillBody(
    Guid? ClinicId,
    DateOnly BillDate,
    DateOnly? DueDate,
    decimal Amount,
    string? DocumentNumber,
    string? Description,
    Guid? RequestId = null);

public sealed record VoidSupplierBillBody(string? Reason);

/// <summary>
/// Tedarikçi cari (M5; docs/SUPPLIERS_API_CONTRACT.md): tedarikçi kartı, alış (borç), ekstre. Tedarikçiye ödeme gider kaydıdır
/// (<c>POST /expenses</c>, <c>supplierId</c>). Her pakette açık; izinler gider izinleridir.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/suppliers")]
[Produces("application/json")]
[Authorize]
public sealed class SuppliersController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public SuppliersController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>Tedarikçiler (ada göre); bakiye ve vade alanları okuma kapsamındaki kliniklerden, bugünkü durum.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(SupplierListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetList(
        [FromQuery] string? search = null,
        [FromQuery] SupplierStatusFilter status = SupplierStatusFilter.Active,
        [FromQuery] bool withBalanceOnly = false,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = RegisterReportConstants.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var query = new GetSuppliersQuery(search, status, withBalanceOnly, clinicId, page, pageSize);
        return (await _mediator.Send(query, ct)).ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(SupplierDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetSupplierByIdQuery(id), ct)).ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Expenses.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(SupplierDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] SupplierBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var command = new CreateSupplierCommand(body.Name, body.TaxIdentity, body.Phone, body.Email, body.Address, body.Notes);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Tüm alanlar yeniden yazılır; <c>isActive=false</c> pasife alır (geçmiş hareketler ve ekstre kalır).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Expenses.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(SupplierDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] SupplierBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var command = new UpdateSupplierCommand(id, body.Name, body.TaxIdentity, body.Phone, body.Email, body.Address, body.Notes, body.IsActive);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Elle alış (borç): hizmet, stoğa girmeyen malzeme ya da devir borcu. Mal kabulden gelen alış mal kabulde yazılır.</summary>
    [HttpPost("{id:guid}/bills")]
    [Authorize(Policy = PermissionCatalog.Expenses.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(SupplierBillDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateBill([FromRoute] Guid id, [FromBody] CreateSupplierBillBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var command = new CreateSupplierBillCommand(
            id, body.ClinicId, body.BillDate, body.DueDate, body.Amount, body.DocumentNumber, body.Description, body.RequestId);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Gerekçeli alış iptali (5–500 karakter). Ödemesi yapılmış alış, ödeme iptal edilmeden iptal edilemez (409).</summary>
    [HttpPost("bills/{billId:guid}/void")]
    [Authorize(Policy = PermissionCatalog.Expenses.Void)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> VoidBill([FromRoute] Guid billId, [FromBody] VoidSupplierBillBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new VoidSupplierBillCommand(billId, body.Reason), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }

    /// <summary>Tedarikçi hesap ekstresi: <c>from</c> öncesi açılış, dönem satırları yürüyen bakiyeyle; <c>to</c> verilmezse bugün.</summary>
    [HttpGet("{id:guid}/statement")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(SupplierStatementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStatement(
        [FromRoute] Guid id, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        Response.Headers.CacheControl = "no-store";
        return (await _mediator.Send(new GetSupplierStatementQuery(id, from, to), ct)).ToActionResult(this);
    }

    [HttpGet("{id:guid}/statement/pdf")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> ExportStatementPdf(
        [FromRoute] Guid id, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
        => ExportStatementAsync(id, from, to, RegisterExportFormat.Pdf, ReportFileContentTypes.Pdf, ct);

    [HttpGet("{id:guid}/statement/export-xlsx")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> ExportStatementXlsx(
        [FromRoute] Guid id, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
        => ExportStatementAsync(id, from, to, RegisterExportFormat.Xlsx, ReportFileContentTypes.Xlsx, ct);

    private async Task<IActionResult> ExportStatementAsync(
        Guid id, DateOnly? from, DateOnly? to, RegisterExportFormat format, string contentType, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new ExportSupplierStatementQuery(id, from, to, format), ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var v = result.Value!;
        return File(v.Content, contentType, v.FileDownloadName);
    }
}
