using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.ProductStocks.Contracts.Dtos;
using Backend.Veteriner.Application.ProductStocks.Specs;
using Backend.Veteriner.Application.StockBatches;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.ProductStocks.Queries.GetList;

public sealed class GetProductStocksListQueryHandler
    : IRequestHandler<GetProductStocksListQuery, Result<PagedResult<ProductStockDto>>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<ProductStock> _productStocks;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly ExpiredStockReader _expiredStock;

    public GetProductStocksListQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<ProductStock> productStocks,
        IReadRepository<Clinic> clinics,
        ExpiredStockReader expiredStock)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _productStocks = productStocks;
        _clinics = clinics;
        _expiredStock = expiredStock;
    }

    public async ValueTask<Result<PagedResult<ProductStockDto>>> Handle(
        GetProductStocksListQuery request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PagedResult<ProductStockDto>>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var page = Math.Max(1, request.PageRequest.Page);
        var pageSize = Math.Clamp(request.PageRequest.PageSize, 1, 200);

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<PagedResult<ProductStockDto>>.Failure(ClinicContextRule.Mismatch("ProductStocks"));
        }

        var requestedClinicId = request.ClinicId ?? _clinicContext.ClinicId;

        if (requestedClinicId is null)
        {
            return Result<PagedResult<ProductStockDto>>.Failure(
                "ProductStocks.ClinicScopeRequired",
                "Klinik kapsamı gerekli: aktif klinik bağlamı yok ve clinicId belirtilmedi. Ürün stokları klinik kapsamı olmadan listelenemez.");
        }

        var scopeResult = await _clinicScopeResolver.ResolveAsync(tenantId, requestedClinicId, ct);
        if (!scopeResult.IsSuccess)
            return Result<PagedResult<ProductStockDto>>.Failure(scopeResult.Error);

        var effectiveClinicId = scopeResult.Value!.SingleClinicId;
        var accessibleClinicIds = scopeResult.Value!.AccessibleClinicIds;

        var normalized = ListQueryTextSearch.Normalize(request.PageRequest.Search);
        var searchPattern = normalized is null ? null : ListQueryTextSearch.BuildContainsLikePattern(normalized);

        var today = _expiredStock.Today;
        var total = await _productStocks.CountAsync(
            new ProductStocksFilteredCountSpec(
                tenantId,
                effectiveClinicId,
                accessibleClinicIds,
                request.ProductCategoryId,
                request.ProductId,
                request.IsBelowMinimum,
                request.IsActiveProduct,
                searchPattern,
                today,
                request.CountRequired),
            ct);

        var rows = await _productStocks.ListAsync(
            new ProductStocksFilteredPagedSpec(
                tenantId,
                effectiveClinicId,
                accessibleClinicIds,
                request.ProductCategoryId,
                request.ProductId,
                request.IsBelowMinimum,
                request.IsActiveProduct,
                searchPattern,
                today,
                page,
                pageSize,
                request.CountRequired),
            ct);

        var clinicIds = rows.Select(r => r.ClinicId).Distinct().ToArray();
        var expiredByStock = await _expiredStock.GetAsync(
            tenantId, clinicIds, rows.Select(r => r.ProductId).Distinct().ToArray(), ct);
        var clinics = clinicIds.Length == 0
            ? []
            : await _clinics.ListAsync(new ClinicsByTenantAndIdsSpec(tenantId, clinicIds), ct);
        var clinicNameById = clinics.ToDictionary(c => c.Id, c => c.Name);

        var items = rows.Select(s =>
        {
            var product = s.Product!;
            var categoryName = product.Category?.Name;
            clinicNameById.TryGetValue(s.ClinicId, out var clinicName);
            clinicName ??= string.Empty;
            var expired = expiredByStock.GetValueOrDefault((s.ClinicId, s.ProductId));
            var available = ExpiredStockReader.Available(s.QuantityOnHand, expired);

            return new ProductStockDto(
                s.Id,
                s.ProductId,
                product.Name,
                product.Sku,
                product.ProductCategoryId,
                categoryName,
                s.ClinicId,
                clinicName,
                s.QuantityOnHand,
                s.MinimumStockLevel,
                available < s.MinimumStockLevel,
                s.UpdatedAtUtc,
                available,
                expired,
                s.CountRequired,
                s.CountRequiredSinceUtc);
        }).ToList();

        return Result<PagedResult<ProductStockDto>>.Success(
            PagedResult<ProductStockDto>.Create(items, total, page, pageSize));
    }
}
