using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.ProductCategories.Specs;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice;

public sealed class PreviewBulkPriceQueryHandler : IRequestHandler<PreviewBulkPriceQuery, Result<BulkPricePreviewDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Product> _products;
    private readonly IReadRepository<ProductCategory> _categories;

    public PreviewBulkPriceQueryHandler(
        ITenantContext tenantContext,
        IReadRepository<Product> products,
        IReadRepository<ProductCategory> categories)
    {
        _tenantContext = tenantContext;
        _products = products;
        _categories = categories;
    }

    public async ValueTask<Result<BulkPricePreviewDto>> Handle(PreviewBulkPriceQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<BulkPricePreviewDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var rule = BulkPriceRule.Create(request.Operation, request.Value, request.Rounding);
        if (!rule.IsSuccess)
            return Result<BulkPricePreviewDto>.Failure(rule.Error);

        var normalized = ListQueryTextSearch.Normalize(request.Search);
        var searchPattern = normalized is null ? null : ListQueryTextSearch.BuildContainsLikePattern(normalized);
        var categoryIds = request.ProductCategoryIds?.Distinct().ToArray() ?? [];
        ProductKind[] kinds = request.Kind is { } kind ? [kind] : [];

        var rows = await _products.ListAsync(
            new ProductsForBulkPriceSpec(tenantId, categoryIds, kinds, request.IsActive, searchPattern, PreviewBulkPriceQuery.MaxProducts + 1),
            ct);
        if (rows.Count > PreviewBulkPriceQuery.MaxProducts)
            return Result<BulkPricePreviewDto>.Failure(
                ProductErrors.BulkPriceTooManyProductsCode,
                $"Tek seferde en çok {PreviewBulkPriceQuery.MaxProducts} ürünün fiyatı güncellenebilir. Filtreyi daraltın.");

        var rowCategoryIds = rows.Where(x => x.ProductCategoryId.HasValue).Select(x => x.ProductCategoryId!.Value).Distinct().ToArray();
        var categoryNameById = rowCategoryIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await _categories.ListAsync(new ProductCategoriesByIdsSpec(tenantId, rowCategoryIds), ct)).ToDictionary(x => x.Id, x => x.Name);

        var items = rows.Select(x => new BulkPricePreviewItemDto(
                x.Id,
                x.Name,
                x.ProductCategoryId is { } categoryId ? categoryNameById.GetValueOrDefault(categoryId) : null,
                x.Kind,
                x.IsActive,
                x.Unit,
                x.Currency,
                x.UnitPrice,
                rule.Value!.Apply(x.UnitPrice)))
            .ToList();

        return Result<BulkPricePreviewDto>.Success(
            new BulkPricePreviewDto(items.Count, items.Count(x => x.NewUnitPrice is not null), items));
    }
}
