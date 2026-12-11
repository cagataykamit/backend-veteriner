using Backend.Veteriner.Application.StockMovements.Contracts.Dtos;

namespace Backend.Veteriner.Application.Products.Contracts.Dtos;

/// <summary>Yazma sonucu: <see cref="Created"/> false ise aynı requestId ile önceden açılan ürün ve açılış hareketi döner.</summary>
public sealed record ProductWithStockCreateResult(bool Created, ProductDto Product, StockMovementDto Movement);
