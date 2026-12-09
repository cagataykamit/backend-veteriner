using Ardalis.Specification;
using Backend.Veteriner.Domain.Products;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Products.Specs;

/// <summary>Toplu fiyat önizlemesi: filtre yoksa kiracının tüm ürünleri; ada göre sıralı, en çok <paramref name="take"/> satır.</summary>
public sealed class ProductsForBulkPriceSpec : Specification<Product>
{
    public ProductsForBulkPriceSpec(
        Guid tenantId,
        IReadOnlyCollection<Guid> productCategoryIds,
        IReadOnlyCollection<ProductKind> kinds,
        bool? isActive,
        string? searchPattern,
        int take)
    {
        Query.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (productCategoryIds.Count > 0)
            Query.Where(x => x.ProductCategoryId.HasValue && productCategoryIds.Contains(x.ProductCategoryId.Value));

        if (kinds.Count > 0)
            Query.Where(x => kinds.Contains(x.Kind));

        if (isActive.HasValue)
            Query.Where(x => x.IsActive == isActive.Value);

        if (!string.IsNullOrWhiteSpace(searchPattern))
            Query.Where(x =>
                EF.Functions.Like(x.Name, searchPattern)
                || (x.Sku != null && EF.Functions.Like(x.Sku, searchPattern))
                || (x.Barcode != null && EF.Functions.Like(x.Barcode, searchPattern)));

        Query.OrderBy(x => x.Name).ThenBy(x => x.Id).Take(take);
    }
}
