using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.StockMovements.Contracts.Dtos;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.StockMovements.Commands.Create;

/// <summary>
/// Parti alanları opsiyoneldir: <see cref="Batch"/> yalnız <c>In</c>/<c>Initial</c> girişte yeni parti açar;
/// <see cref="BatchId"/> yalnız <c>Out</c>/<c>Adjustment</c> için düşülecek/sayılacak partidir (yoksa FEFO).
/// <see cref="AcknowledgeExpired"/> yalnız girişte (<c>In</c>/<c>Initial</c>) anlamlıdır: SKT'si geçmiş partiyi açık onayla kabul eder (engellenmez, onaysız reddedilir).
/// <see cref="NotExpiredOn"/> yalnız uygulama kaydı tarafından kod içinden verilir (süresi geçmiş partiyi engeller); gövdeden bağlanmaz.
/// <see cref="AllowShortage"/> yalnız kullanıcının onayladığı uygulama kaydı tarafından kod içinden verilir (ADR-056 K6): parti seçilmemiş,
/// lot/SKT zorunlu olmayan üründe kullanılabilir bakiye yetmezse miktarın tamamı partisiz bakiyeden düşülür, stok eksiye inebilir ve ürün
/// "sayım gerekli" olur. Elle stok çıkışı bu yolu kullanamaz.
/// </summary>
public sealed record CreateStockMovementCommand(
    Guid ClinicId,
    Guid ProductId,
    StockMovementType MovementType,
    decimal Quantity,
    decimal? UnitCost,
    string? Reason,
    string? ReferenceType,
    Guid? ReferenceId,
    DateTime? OccurredAtUtc,
    string? Notes,
    Guid? RequestId = null,
    StockBatchDetails? Batch = null,
    Guid? BatchId = null,
    [property: JsonIgnore] DateOnly? NotExpiredOn = null,
    bool? AcknowledgeExpired = null,
    [property: JsonIgnore] bool AllowShortage = false)
    : IRequest<Result<StockMovementCreateResult>>, ITransactionalRollbackOnFailureRequest;
