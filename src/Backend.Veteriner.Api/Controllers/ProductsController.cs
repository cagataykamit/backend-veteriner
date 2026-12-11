using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Products.Commands.Activate;
using Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice;
using Backend.Veteriner.Application.Products.Commands.Create;
using Backend.Veteriner.Application.Products.Commands.CreateWithStock;
using Backend.Veteriner.Application.Products.Commands.Deactivate;
using Backend.Veteriner.Application.Products.Commands.LinkLicensedProduct;
using Backend.Veteriner.Application.Products.Commands.Update;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Application.ProductStocks.Contracts.Dtos;
using Backend.Veteriner.Application.ProductStocks.Queries.GetByProductId;
using Backend.Veteriner.Application.StockBatches.Contracts.Dtos;
using Backend.Veteriner.Application.StockBatches.Queries.GetProductBalance;
using Backend.Veteriner.Application.StockMovements.Contracts.Dtos;
using Backend.Veteriner.Application.StockMovements.Queries.GetByProductId;
using Backend.Veteriner.Application.Products.Queries.GetById;
using Backend.Veteriner.Application.Products.Queries.GetList;
using Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/products")]
[Produces("application/json")]
[Authorize]
public sealed class ProductsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public ProductsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Ürün listesi; <c>barcode</c> tam eşleşmedir (TIER-006, docs/MOBILE_BARCODE_API_CONTRACT.md), her pakette açık. <c>kind</c> türe göre süzer
    /// (ör. <c>Service</c>: hizmet seçicileri, ADR-056).
    /// </summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Products.Read)]
    [ProducesResponseType(typeof(PagedResult<ProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetList(
        [FromQuery] PageRequest page,
        [FromQuery] Guid? productCategoryId,
        [FromQuery] bool? isActive,
        [FromQuery] string? barcode,
        [FromQuery] ProductKind? kind,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(new GetProductsListQuery(paging, productCategoryId, isActive, barcode, kind), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Products.Read)]
    [ProducesResponseType(typeof(ProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetProductByIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}/stocks")]
    [Authorize(Policy = PermissionCatalog.Products.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<ProductStockDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStocksByProductId([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetProductStocksByProductIdQuery(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Ürün bazlı parti bakiyesi (FEFO sıralı partiler + partisiz bakiye). Klinik kapsamı zorunlu: <c>clinicId</c> veya aktif klinik bağlamı.</summary>
    [HttpGet("{id:guid}/stock-batches")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Read)]
    [ProducesResponseType(typeof(ProductBatchBalanceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStockBatchesByProductId(
        [FromRoute] Guid id,
        [FromQuery] Guid? clinicId,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetProductBatchBalanceQuery(id, clinicId), ct);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}/stock-movements")]
    [Authorize(Policy = PermissionCatalog.StockMovements.Read)]
    [ProducesResponseType(typeof(PagedResult<StockMovementDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStockMovementsByProductId(
        [FromRoute] Guid id,
        [FromQuery] PageRequest page,
        [FromQuery] Guid? clinicId,
        [FromQuery] StockMovementType? movementType,
        [FromQuery] DateTime? dateFromUtc,
        [FromQuery] DateTime? dateToUtc,
        CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var paging = PageRequestQuery.BindFromQuery(Request.Query, page);
        var result = await _mediator.Send(
            new GetStockMovementsByProductIdQuery(id, paging, clinicId, movementType, dateFromUtc, dateToUtc),
            ct);

        return result.ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Products.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ProductDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateProductCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        return CreatedAtAction(
            nameof(GetById),
            new
            {
                version = HttpContext.RequestedApiVersion?.ToString() ?? "1.0",
                id = result.Value!.Id
            },
            result.Value);
    }

    /// <summary>
    /// Satış ekranından yeni ürün (docs/PRODUCT_WITH_STOCK_API_CONTRACT.md): ürün kartı ve eldeki adet (açılış stoğu) tek işlemde, hepsi ya da
    /// hiçbiri. Yeni kayıt 201; aynı <c>requestId</c> ile tekrar istek 200 ve <c>created: false</c>. Stok girişi ayrıca <c>StockMovements.Create</c> ister.
    /// </summary>
    [HttpPost("with-stock")]
    [Authorize(Policy = PermissionCatalog.Products.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ProductWithStockCreateResult), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProductWithStockCreateResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateWithStock([FromBody] CreateProductWithStockCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var created = result.Value!;
        return created.Created ? StatusCode(StatusCodes.Status201Created, created) : Ok(created);
    }

    /// <summary>Toplu fiyat önizlemesi; hiçbir şey yazılmaz (docs/PRODUCT_BULK_PRICE_API_CONTRACT.md §3).</summary>
    [HttpPost("bulk-price/preview")]
    [Authorize(Policy = PermissionCatalog.Products.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(BulkPricePreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PreviewBulkPrice([FromBody] PreviewBulkPriceQuery query, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(query, ct);
        return result.ToActionResult(this);
    }

    /// <summary>Önizlemede seçili kalan ürünlerin satış fiyatını tek işlemde günceller (docs/PRODUCT_BULK_PRICE_API_CONTRACT.md §4).</summary>
    [HttpPost("bulk-price/apply")]
    [Authorize(Policy = PermissionCatalog.Products.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(BulkPriceApplyResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApplyBulkPrice([FromBody] ApplyBulkPriceCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(cmd, ct);
        return result.ToActionResult(this);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Products.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateProductCommand cmd, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        if (cmd.Id != Guid.Empty && cmd.Id != id)
            return Result.Failure("Products.RouteIdMismatch", "Adresteki kayıt ile gönderilen kayıt eşleşmiyor. Sayfayı yenileyip tekrar deneyin.").ToActionResult(this);

        var result = await _mediator.Send(cmd with { Id = id }, ct);
        return result.ToActionResult(this);
    }

    [HttpPost("{id:guid}/activate")]
    [Authorize(Policy = PermissionCatalog.Products.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new ActivateProductCommand(id), ct);
        return result.ToActionResult(this);
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = PermissionCatalog.Products.Deactivate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new DeactivateProductCommand(id), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Ürün kartının ilaç rehberi bağını kurar ya da (<c>licensedProductId: null</c>) kaldırır
    /// (REF-001 Dilim 2; docs/LICENSED_DRUG_GUIDE_API_CONTRACT.md §4).
    /// </summary>
    [HttpPut("{id:guid}/licensed-product")]
    [Authorize(Policy = PermissionCatalog.Products.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> LinkLicensedProduct([FromRoute] Guid id, [FromBody] LinkLicensedProductBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new LinkLicensedProductCommand(id, body.LicensedProductId), ct);
        return result.ToActionResult(this);
    }
}

/// <summary>PUT /api/v1/products/{id}/licensed-product gövdesi; null bağı kaldırır.</summary>
public sealed class LinkLicensedProductBody
{
    public Guid? LicensedProductId { get; init; }
}
