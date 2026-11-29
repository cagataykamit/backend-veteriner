using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.StockCounts;
using Backend.Veteriner.Domain.Products;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Stok sayım oturumu (ADR-056 K7, süreç denetimi 45). Okuma <c>StockMovements.Read</c>, yazma <c>StockMovements.Create</c>.
/// Sözleşme: docs/STOCK_COUNT_API_CONTRACT.md.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/stock-counts")]
[Produces("application/json")]
[Authorize]
public sealed class StockCountsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public StockCountsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    [Authorize(Policy = PermissionCatalog.StockMovements.Read)]
    [ProducesResponseType(typeof(PagedResult<StockCountSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetList(
        [FromQuery] Guid? clinicId, [FromQuery] StockCountStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetStockCountsQuery(clinicId, status, page, pageSize), ct)).ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Read)]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetStockCountQuery(id), ct)).ToActionResult(this);
    }

    /// <summary>Taslak sayım başlatır; klinikte açık sayım varsa 409.</summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Start([FromBody] StartStockCountCommand command, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Sayılan miktarları yazar (kısmi); <c>countedQuantity: null</c> satırı sayılmamışa döndürür.</summary>
    [HttpPut("{id:guid}/lines")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Record([FromRoute] Guid id, [FromBody] RecordStockCountBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new RecordStockCountCommand(id, body.Lines ?? [], body.RowVersion), ct)).ToActionResult(this);
    }

    [HttpPost("{id:guid}/found-batches")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddFoundBatch([FromRoute] Guid id, [FromBody] AddFoundBatchBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(
            new AddFoundBatchCommand(id, body.ProductId, body.LotNumber, body.ExpiryDate, body.CountedQuantity, body.RowVersion), ct)).ToActionResult(this);
    }

    [HttpDelete("{id:guid}/found-batches/{lineId:guid}")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveFoundBatch([FromRoute] Guid id, [FromRoute] Guid lineId, [FromQuery] string? rowVersion, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new RemoveFoundBatchCommand(id, lineId, rowVersion), ct)).ToActionResult(this);
    }

    /// <summary>Farkları tek işlemde düzeltme hareketi olarak yazar ve sayımı kapatır.</summary>
    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Complete([FromRoute] Guid id, [FromBody] CompleteStockCountBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new CompleteStockCountCommand(id, body.RowVersion, body.RequestId), ct)).ToActionResult(this);
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(StockCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel([FromRoute] Guid id, [FromBody] CancelStockCountBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new CancelStockCountCommand(id, body.Reason, body.RowVersion), ct)).ToActionResult(this);
    }
}

public sealed record RecordStockCountBody(IReadOnlyList<StockCountEntry>? Lines, string? RowVersion);

public sealed record AddFoundBatchBody(Guid ProductId, string? LotNumber, DateOnly? ExpiryDate, decimal CountedQuantity, string? RowVersion);

public sealed record CompleteStockCountBody(string? RowVersion, Guid RequestId);

public sealed record CancelStockCountBody(string? Reason, string? RowVersion);
