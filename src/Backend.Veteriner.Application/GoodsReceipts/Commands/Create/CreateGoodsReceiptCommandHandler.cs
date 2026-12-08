using System.Buffers.Binary;
using System.Security.Cryptography;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Finance;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.GoodsReceipts.Contracts.Dtos;
using Backend.Veteriner.Application.StockMovements.Commands.Create;
using Backend.Veteriner.Application.StockMovements.Contracts.Dtos;
using Backend.Veteriner.Application.Suppliers;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using Backend.Veteriner.Domain.Tenants;
using FluentValidation;
using FluentValidation.Results;
using Mediator;

namespace Backend.Veteriner.Application.GoodsReceipts.Commands.Create;

/// <summary>
/// Satır başına mevcut <see cref="CreateStockMovementCommand"/> (<c>In</c>) çağrılır (lot/SKT zorunluluğu, geçmiş SKT onayı, ürün/klinik
/// kontrolleri, parti ve stok yazımı tek yerde yaşar). Atomiklik, komutun <see cref="Common.Abstractions.ITransactionalRollbackOnFailureRequest"/>
/// işaretiyle <c>TransactionBehavior</c> tarafından sağlanır. Idempotency: her satıra <c>requestId</c> + sıradan türetilen sabit bir requestId verilir.
/// Tedarikçi seçilirse (M5) aynı işlemde tedarikçiye alış (borç) yazılır; tekrar istek ikinci borç yazmaz (alışın requestId'si).
/// Borç yazmak gider yetkisi ister (<c>Expenses.Create</c>); yalnız stok yetkisi olan kullanıcı firma adını serbest metin girer.
/// </summary>
public sealed class CreateGoodsReceiptCommandHandler
    : IRequestHandler<CreateGoodsReceiptCommand, Result<GoodsReceiptCreateResult>>
{
    private const string MovementReason = "Mal kabul";

    private readonly ISender _sender;
    private readonly TimeProvider _timeProvider;
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IReadRepository<Supplier> _suppliers;
    private readonly IRepository<SupplierBill> _bills;

    public CreateGoodsReceiptCommandHandler(
        ISender sender,
        TimeProvider timeProvider,
        ITenantContext tenantContext,
        IClientContext clientContext,
        IReadRepository<Tenant> tenants,
        ICurrentUserPermissionChecker permissions,
        IReadRepository<Supplier> suppliers,
        IRepository<SupplierBill> bills)
    {
        _sender = sender;
        _timeProvider = timeProvider;
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _tenants = tenants;
        _permissions = permissions;
        _suppliers = suppliers;
        _bills = bills;
    }

    public async ValueTask<Result<GoodsReceiptCreateResult>> Handle(CreateGoodsReceiptCommand request, CancellationToken ct)
    {
        var supplierCheck = await ResolveSupplierAsync(request, ct);
        if (!supplierCheck.IsSuccess)
            return Result<GoodsReceiptCreateResult>.Failure(supplierCheck.Error);
        var supplier = supplierCheck.Value;
        if (supplier is not null && string.IsNullOrWhiteSpace(request.SupplierName))
            request = request with { SupplierName = supplier.Supplier.Name };

        var lines = request.Lines!;
        var occurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var written = new List<StockMovementCreateResult>(lines.Count);

        for (var i = 0; i < lines.Count; i++)
        {
            var result = await SendLineAsync(request, lines[i], i, occurredAtUtc, ct);
            if (!result.IsSuccess)
            {
                return Result<GoodsReceiptCreateResult>.Failure(
                    result.Error.Code,
                    $"Satır {i + 1}: {result.Error.Message}");
            }

            written.Add(result.Value!);
        }

        // Tamamı tekrar (aynı istek) ya da tamamı yeni olmalı; karışık sonuç requestId'nin başka içerikle kullanıldığını gösterir.
        var createdCount = written.Count(w => w.Created);
        var mixed = createdCount != 0 && createdCount != written.Count;
        var changed = createdCount == 0 && written.Where((w, i) => w.Movement.Quantity != lines[i].Quantity).Any();
        if (mixed || changed)
        {
            return Result<GoodsReceiptCreateResult>.Failure(
                "GoodsReceipts.DuplicateRequestId",
                "Bu requestId başka bir mal kabul isteği için kullanılmış.");
        }

        Guid? billId = null;
        if (supplier is not null)
        {
            var bill = await WriteSupplierBillAsync(request, supplier, replay: createdCount == 0, occurredAtUtc, ct);
            if (!bill.IsSuccess)
                return Result<GoodsReceiptCreateResult>.Failure(bill.Error);
            billId = bill.Value;
        }

        return Result<GoodsReceiptCreateResult>.Success(
            new GoodsReceiptCreateResult(createdCount != 0, request.ClinicId, written.Select(w => w.Movement).ToList(), billId));
    }

    private sealed record SupplierActor(Supplier Supplier, Guid TenantId, Guid UserId);

    private async Task<Result<SupplierActor?>> ResolveSupplierAsync(CreateGoodsReceiptCommand request, CancellationToken ct)
    {
        if (request.SupplierId is not { } supplierId)
            return Result<SupplierActor?>.Success(null);

        if (!_permissions.HasPermission(PermissionCatalog.Expenses.Create))
        {
            return Result<SupplierActor?>.Failure(
                "GoodsReceipts.SupplierAccountForbidden",
                "Tedarikçiye borç yazmak için gider kaydetme yetkisi gerekir; firma adını serbest metin olarak girebilirsiniz.");
        }

        var actor = await FinanceCorrectionActor.ResolveAsync(_tenantContext, _clientContext, _tenants, ct);
        if (!actor.IsSuccess)
            return Result<SupplierActor?>.Failure(actor.Error);

        var supplier = await SupplierRules.FindAsync(_suppliers, actor.Value.TenantId, supplierId, ct);
        if (!supplier.IsSuccess)
            return Result<SupplierActor?>.Failure(supplier.Error);
        var active = supplier.Value!.EnsureActive();
        return active.IsSuccess
            ? Result<SupplierActor?>.Success(new SupplierActor(supplier.Value, actor.Value.TenantId, actor.Value.UserId))
            : Result<SupplierActor?>.Failure(active.Error);
    }

    /// <summary>
    /// Alış tutarı verilen ödenecek tutar, yoksa satırların miktar × birim maliyet toplamıdır; 0 ise borç yazılmaz. Alış günü fatura günü,
    /// yoksa teslim günü, o da yoksa bugündür. Tekrar istekte (satırlar zaten yazılmış) önceki alış döner.
    /// </summary>
    private async Task<Result<Guid?>> WriteSupplierBillAsync(
        CreateGoodsReceiptCommand request, SupplierActor actor, bool replay, DateTime nowUtc, CancellationToken ct)
    {
        if (replay)
        {
            var existing = await _bills.FirstOrDefaultAsync(new SupplierBillByRequestIdSpec(actor.TenantId, request.RequestId), ct);
            return Result<Guid?>.Success(existing?.Id);
        }

        var amount = request.PayableAmount
                     ?? decimal.Round(request.Lines!.Sum(l => l.Quantity * (l.UnitCost ?? 0m)), SupplierBill.AmountDecimals, MidpointRounding.AwayFromZero);
        if (amount == 0m)
            return Result<Guid?>.Success(null);

        var today = OperationDayBounds.ToLocalDate(nowUtc);
        var created = SupplierBill.Create(
            actor.Supplier, request.ClinicId, request.InvoiceDate ?? request.ReceivedDate ?? today, today, request.DueDate, amount,
            request.InvoiceNumber, null, SupplierBillSource.GoodsReceipt, request.RequestId, actor.UserId, nowUtc);
        if (!created.IsSuccess)
            return Result<Guid?>.Failure(created.Error);

        await _bills.AddAsync(created.Value!, ct);
        await _bills.SaveChangesAsync(ct);
        return Result<Guid?>.Success(created.Value!.Id);
    }

    private async Task<Result<StockMovementCreateResult>> SendLineAsync(
        CreateGoodsReceiptCommand request,
        GoodsReceiptLineDto line,
        int index,
        DateTime occurredAtUtc,
        CancellationToken ct)
    {
        var batch = new StockBatchDetails(
            line.LotNumber,
            line.ExpiryDate,
            request.SupplierName,
            request.InvoiceNumber,
            request.InvoiceDate,
            request.ReceivedDate,
            request.DispatchedDate,
            request.TransportMethod,
            request.ColdChainMonitor);

        try
        {
            return await _sender.Send(
                new CreateStockMovementCommand(
                    request.ClinicId,
                    line.ProductId,
                    StockMovementType.In,
                    line.Quantity,
                    line.UnitCost,
                    MovementReason,
                    ReferenceType: null,
                    ReferenceId: null,
                    OccurredAtUtc: occurredAtUtc,
                    Notes: request.Notes,
                    RequestId: LineRequestId(request.RequestId, index),
                    Batch: batch,
                    AcknowledgeExpired: line.AcknowledgeExpired),
                ct);
        }
        catch (ValidationException ex)
        {
            // Satır doğrulaması mevcut giriş validator'ındadır; hata yolu istek gövdesindeki satıra çevrilir.
            throw new ValidationException(ex.Errors.Select(e => new ValidationFailure(
                MapPropertyPath(e.PropertyName, index), e.ErrorMessage)));
        }
    }

    /// <summary>Satır alanları <c>Lines[i].X</c>; ortak başlık alanları (firma, fatura, nakil) <c>Batch.X</c> yerine doğrudan <c>X</c> olur.</summary>
    private static string MapPropertyPath(string property, int index)
    {
        if (property == "Batch.LotNumber")
            return $"Lines[{index}].LotNumber";

        if (property.StartsWith("Batch.", StringComparison.Ordinal))
            return property["Batch.".Length..];

        return property is "Quantity" or "UnitCost" or "ProductId"
            ? $"Lines[{index}].{property}"
            : property;
    }

    /// <summary>Aynı mal kabul requestId'si ve satır sırası her zaman aynı hareket requestId'sini üretir.</summary>
    private static Guid LineRequestId(Guid receiptRequestId, int index)
    {
        Span<byte> input = stackalloc byte[20];
        receiptRequestId.TryWriteBytes(input);
        BinaryPrimitives.WriteInt32LittleEndian(input[16..], index);
        return new Guid(SHA256.HashData(input)[..16]);
    }
}
