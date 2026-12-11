using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Products.Commands.Create;
using Backend.Veteriner.Application.Products.Contracts.Dtos;
using Backend.Veteriner.Application.Products.Queries.GetById;
using Backend.Veteriner.Application.StockMovements.Commands.Create;
using Backend.Veteriner.Application.StockMovements.Specs;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Products.Commands.CreateWithStock;

/// <summary>
/// Mevcut <see cref="CreateProductCommand"/> ve <see cref="CreateStockMovementCommand"/> (<c>Initial</c>) sırayla çağrılır: ürün alanları,
/// barkod tekilliği, klinik kapsamı ve stok kuralları tek yerde yaşar. Atomiklik <see cref="ITransactionalRollbackOnFailureRequest"/>
/// işaretiyle <c>TransactionBehavior</c> tarafından sağlanır. Stok girişi ayrıca stok hareketi yetkisi ister (uç yalnız ürün oluşturma ister).
/// </summary>
public sealed class CreateProductWithStockCommandHandler
    : IRequestHandler<CreateProductWithStockCommand, Result<ProductWithStockCreateResult>>
{
    private const string MovementReason = "Açılış stoğu (satıştan yeni ürün)";

    private readonly ISender _sender;
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IReadRepository<StockMovement> _movements;

    public CreateProductWithStockCommandHandler(
        ISender sender,
        ITenantContext tenantContext,
        ICurrentUserPermissionChecker permissions,
        IReadRepository<StockMovement> movements)
    {
        _sender = sender;
        _tenantContext = tenantContext;
        _permissions = permissions;
        _movements = movements;
    }

    public async ValueTask<Result<ProductWithStockCreateResult>> Handle(CreateProductWithStockCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ProductWithStockCreateResult>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (!_permissions.HasPermission(PermissionCatalog.StockMovements.Create))
        {
            return Result<ProductWithStockCreateResult>.Failure(
                "Products.StockEntryForbidden",
                "Yeni ürünü stoğuyla eklemek için stok girişi yetkisi gerekir.");
        }

        // Tekrar istek: açılış hareketi zaten yazılmışsa ürün de yazılmıştır (tek transaction); ikinci ürün açılmaz.
        var existing = await _movements.FirstOrDefaultAsync(new StockMovementByRequestIdSpec(tenantId, request.RequestId), ct);
        var productId = existing?.ProductId;

        ProductDto? product = null;
        if (productId is null)
        {
            var created = await _sender.Send(
                new CreateProductCommand(
                    ProductCategoryId: null,
                    request.Name,
                    Sku: null,
                    request.Barcode,
                    Description: null,
                    request.Unit,
                    request.UnitPrice,
                    request.Currency,
                    request.Kind ?? ProductKind.Other),
                ct);
            if (!created.IsSuccess)
                return Result<ProductWithStockCreateResult>.Failure(created.Error);

            product = created.Value!;
            productId = product.Id;
        }

        var movement = await _sender.Send(
            new CreateStockMovementCommand(
                request.ClinicId,
                productId.Value,
                StockMovementType.Initial,
                request.Quantity,
                UnitCost: null,
                MovementReason,
                ReferenceType: null,
                ReferenceId: null,
                OccurredAtUtc: null,
                Notes: null,
                RequestId: request.RequestId),
            ct);
        if (!movement.IsSuccess)
            return Result<ProductWithStockCreateResult>.Failure(movement.Error);

        if (product is null)
        {
            var current = await _sender.Send(new GetProductByIdQuery(productId.Value), ct);
            if (!current.IsSuccess)
                return Result<ProductWithStockCreateResult>.Failure(current.Error);
            product = current.Value!;
        }

        return Result<ProductWithStockCreateResult>.Success(
            new ProductWithStockCreateResult(movement.Value!.Created, product, movement.Value.Movement));
    }
}
