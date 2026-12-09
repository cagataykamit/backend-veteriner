using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice;

/// <summary>
/// Önizlemede işaretli kalan ürünlere aynı kuralı tek işlemde uygular (PRODUCT_BULK_PRICE_API_CONTRACT.md §4). Yeni fiyat sunucuda
/// güncel fiyattan yeniden hesaplanır; <see cref="ApplyBulkPriceItem.ExpectedUnitPrice"/> önizlemedeki eski fiyattır ve tutmazsa
/// hiçbir ürün değişmez. Denetim kaydı kuralı, ürün kimliklerini ve eski fiyatları taşır (yeni fiyat kuraldan türetilebilir).
/// </summary>
public sealed record ApplyBulkPriceCommand(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] BulkPriceOperation Operation,
    decimal Value,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PriceRounding Rounding,
    IReadOnlyList<ApplyBulkPriceItem> Items)
    : IRequest<Result<BulkPriceApplyResultDto>>, IAuditableRequest
{
    public string AuditAction => "Product.BulkPriceUpdate";
    public string? AuditTarget => $"ProductCount={Items?.Count ?? 0}";
}

public sealed record ApplyBulkPriceItem(Guid ProductId, decimal ExpectedUnitPrice);
