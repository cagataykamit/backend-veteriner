using Ardalis.Specification;
using Backend.Veteriner.Domain.Products;

namespace Backend.Veteriner.Application.Products.Specs;

public sealed class ProductsByIdsTrackedSpec : Specification<Product>
{
    public ProductsByIdsTrackedSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        Query.Where(x => x.TenantId == tenantId && ids.Contains(x.Id));
    }
}
