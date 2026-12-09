using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Products;

namespace Backend.Veteriner.Application.Products.Contracts.Dtos;

/// <summary>
/// Toplu fiyat önizlemesinin bir satırı (PRODUCT_BULK_PRICE_API_CONTRACT.md §3). <c>NewUnitPrice</c> <c>null</c> ise sonuç
/// negatife düşer ve satır uygulanamaz.
/// </summary>
public sealed record BulkPricePreviewItemDto(
    Guid ProductId,
    string Name,
    string? ProductCategoryName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ProductKind Kind,
    bool IsActive,
    string Unit,
    string Currency,
    decimal CurrentUnitPrice,
    decimal? NewUnitPrice);

/// <param name="TotalCount">Filtreye uyan ürün sayısı.</param>
/// <param name="ApplicableCount">Fiyatı uygulanabilir (negatife düşmeyen) ürün sayısı.</param>
public sealed record BulkPricePreviewDto(
    int TotalCount,
    int ApplicableCount,
    IReadOnlyList<BulkPricePreviewItemDto> Items);

/// <param name="UpdatedCount">Fiyatı değişen ürün sayısı; yeni fiyatı eskisiyle aynı olan satırlar sayılmaz.</param>
public sealed record BulkPriceApplyResultDto(int UpdatedCount);
