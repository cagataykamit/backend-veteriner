using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice;

public sealed class ApplyBulkPriceCommandHandler : IRequestHandler<ApplyBulkPriceCommand, Result<BulkPriceApplyResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IRepository<Product> _products;
    private readonly TimeProvider _timeProvider;

    public ApplyBulkPriceCommandHandler(ITenantContext tenantContext, IRepository<Product> products, TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _products = products;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<BulkPriceApplyResultDto>> Handle(ApplyBulkPriceCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<BulkPriceApplyResultDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var rule = BulkPriceRule.Create(request.Operation, request.Value, request.Rounding);
        if (!rule.IsSuccess)
            return Result<BulkPriceApplyResultDto>.Failure(rule.Error);

        var expectedById = request.Items.ToDictionary(x => x.ProductId, x => x.ExpectedUnitPrice);
        var products = await _products.ListAsync(new ProductsByIdsTrackedSpec(tenantId, expectedById.Keys.ToArray()), ct);
        if (products.Count != expectedById.Count || products.Any(p => p.UnitPrice != expectedById[p.Id]))
            return Result<BulkPriceApplyResultDto>.Failure(
                ProductErrors.BulkPriceConcurrencyConflictCode,
                "Bazı ürünlerin fiyatı önizlemeden sonra değişti. Önizlemeyi yenileyip tekrar deneyin.");

        var newPrices = products.Select(p => (Product: p, NewPrice: rule.Value!.Apply(p.UnitPrice))).ToList();
        if (newPrices.FirstOrDefault(x => x.NewPrice is null).Product is { } negative)
            return Result<BulkPriceApplyResultDto>.Failure(
                BulkPriceRule.ValidationCode,
                $"\"{negative.Name}\" ürününün yeni fiyatı sıfırın altına düşüyor; bu ürünü seçimden çıkarın.");

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var updated = 0;
        foreach (var (product, newPrice) in newPrices)
        {
            if (newPrice!.Value == product.UnitPrice)
                continue;

            product.ChangeUnitPrice(newPrice.Value, utcNow);
            updated++;
        }

        // Tek SaveChanges = tek işlem: ürünlerin hepsi ya da hiçbiri güncellenir.
        if (updated > 0)
            await _products.SaveChangesAsync(ct);

        return Result<BulkPriceApplyResultDto>.Success(new BulkPriceApplyResultDto(updated));
    }
}
