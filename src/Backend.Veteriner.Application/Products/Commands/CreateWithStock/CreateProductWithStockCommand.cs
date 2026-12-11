using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Commands.CreateWithStock;

/// <summary>
/// POST /api/v1/products/with-stock. Satış ekranından ayrılmadan yeni ürün: ürün kartı ve eldeki adedin açılış stoğu (<c>Initial</c>)
/// tek transaction'da yazılır; biri başarısız olursa hiçbiri kalmaz. Yalnız doğrudan satılabilen stoklu türler (<see cref="ProductKind.Other"/>,
/// <see cref="ProductKind.Medicine"/>; kontrollü sınıf yok). Ayrıntılar (kategori, KDV, alış fiyatı…) sonra ürün kartından tamamlanır.
/// <see cref="RequestId"/> açılış hareketinin requestId'sidir: aynı istek ikinci ürün açmaz, ilk ürünü döner.
/// </summary>
public sealed record CreateProductWithStockCommand(
    Guid ClinicId,
    Guid RequestId,
    string Name,
    string? Barcode,
    string Unit,
    decimal UnitPrice,
    string Currency,
    decimal Quantity,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ProductKind? Kind = null)
    : IRequest<Result<ProductWithStockCreateResult>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Product.CreateWithStock";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}
