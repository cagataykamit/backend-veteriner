using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice;

/// <summary>
/// Toplu fiyat önizlemesi (PRODUCT_BULK_PRICE_API_CONTRACT.md §3): hiçbir şey yazılmaz. Filtre verilmezse kiracının tüm ürünleri;
/// <c>Search</c> ürün listesindeki gibi ad, SKU ve barkodda geçer.
/// </summary>
/// <param name="ProductCategoryIds">Boş ya da <c>null</c> = kategori filtresi yok; kategorisiz ürünler yalnız bu durumda gelir.</param>
public sealed record PreviewBulkPriceQuery(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] BulkPriceOperation Operation,
    decimal Value,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PriceRounding Rounding,
    IReadOnlyList<Guid>? ProductCategoryIds = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ProductKind? Kind = null,
    bool? IsActive = null,
    string? Search = null)
    : IRequest<Result<BulkPricePreviewDto>>
{
    /// <summary>Tek seferde önizlenip uygulanabilecek en çok ürün; aşılırsa filtre daraltılır.</summary>
    public const int MaxProducts = 5000;

    public const int MaxCategoryIds = 100;
}
