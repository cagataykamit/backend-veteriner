using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.CashCounts;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Idempotency;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.ProductStocks.Specs;
using Backend.Veteriner.Application.StockMovements.Commands.Create;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.StockCounts;

// Stok sayım oturumu (ADR-055 K7, süreç denetimi 45); sözleşme docs/STOCK_COUNT_API_CONTRACT.md.

public sealed record StockCountLineDto(
    Guid Id,
    Guid ProductId,
    string ProductName,
    string? ProductSku,
    string Unit,
    bool RequiresLotAndExpiry,
    Guid? BatchId,
    string? LotNumber,
    DateOnly? ExpiryDate,
    bool IsUnbatched,
    bool IsFoundBatch,
    decimal ExpectedQuantity,
    decimal? CountedQuantity,
    decimal? Difference,
    Guid? AppliedMovementId,
    bool CountRequired);

public sealed record StockCountSummaryDto(
    Guid Id,
    Guid ClinicId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StockCountStatus Status,
    string? Note,
    int LineCount,
    int CountedLineCount,
    int DifferenceLineCount,
    DateTime CreatedAtUtc,
    string? CreatedByName,
    DateTime? CompletedAtUtc,
    string? CompletedByName,
    DateTime? CancelledAtUtc,
    string? CancelReason);

public sealed record StockCountDto(StockCountSummaryDto Summary, string RowVersion, IReadOnlyList<StockCountLineDto> Lines);

// ---- İstekler ----

/// <summary>POST /api/v1/stock-counts — taslak sayım. Kapsam: verilen ürünler, kategori ya da (boşsa) kliniğin tüm stoklu ürünleri.</summary>
public sealed record StartStockCountCommand(
    Guid? ClinicId,
    IReadOnlyList<Guid>? ProductIds,
    Guid? ProductCategoryId,
    bool OnlyCountRequired,
    string? Note)
    : IRequest<Result<StockCountDto>>, IAuditableRequest
{
    public string AuditAction => "StockCount.Start";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

/// <summary>PUT /api/v1/stock-counts/{id}/lines — sayılan miktarlar (kısmi kayıt).</summary>
public sealed record RecordStockCountCommand(Guid Id, IReadOnlyList<StockCountEntry> Lines, string? RowVersion)
    : IRequest<Result<StockCountDto>>;

/// <summary>POST /api/v1/stock-counts/{id}/found-batches — sistemde olmayan, sayımda bulunan parti.</summary>
public sealed record AddFoundBatchCommand(Guid Id, Guid ProductId, string? LotNumber, DateOnly? ExpiryDate, decimal CountedQuantity, string? RowVersion)
    : IRequest<Result<StockCountDto>>;

/// <summary>DELETE /api/v1/stock-counts/{id}/found-batches/{lineId}.</summary>
public sealed record RemoveFoundBatchCommand(Guid Id, Guid LineId, string? RowVersion) : IRequest<Result<StockCountDto>>;

/// <summary>POST /api/v1/stock-counts/{id}/complete — farklar tek işlemde düzeltme hareketi olarak yazılır.</summary>
public sealed record CompleteStockCountCommand(Guid Id, string? RowVersion, Guid RequestId)
    : IRequest<Result<StockCountDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "StockCount.Complete";
    public string? AuditTarget => $"StockCountId={Id}";
}

/// <summary>POST /api/v1/stock-counts/{id}/cancel — taslak sayım, gerekçeyle; stok değişmez.</summary>
public sealed record CancelStockCountCommand(Guid Id, string? Reason, string? RowVersion) : IRequest<Result<StockCountDto>>, IAuditableRequest
{
    public string AuditAction => "StockCount.Cancel";
    public string? AuditTarget => $"StockCountId={Id}";
}

public sealed record GetStockCountsQuery(Guid? ClinicId, StockCountStatus? Status, int Page = 1, int PageSize = 20)
    : IRequest<Result<PagedResult<StockCountSummaryDto>>>;

public sealed record GetStockCountQuery(Guid Id) : IRequest<Result<StockCountDto>>;

public sealed class StartStockCountCommandValidator : AbstractValidator<StartStockCountCommand>
{
    public StartStockCountCommandValidator()
    {
        RuleFor(x => x.ProductIds).Must(ids => ids is null || ids.Count <= StockCount.MaxLines)
            .WithMessage($"En çok {StockCount.MaxLines} ürün seçilebilir.");
        RuleFor(x => x.Note).MaximumLength(StockCount.MaxNoteLength);
    }
}

public sealed class RecordStockCountCommandValidator : AbstractValidator<RecordStockCountCommand>
{
    public RecordStockCountCommandValidator()
    {
        RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= StockCount.MaxLines);
    }
}

public sealed class CompleteStockCountCommandValidator : AbstractValidator<CompleteStockCountCommand>
{
    public CompleteStockCountCommandValidator() => RuleFor(x => x.RequestId).NotEqual(Guid.Empty);
}

// ---- Sorgu kalıpları ----

public sealed class StockCountForUpdateSpec : Specification<StockCount>
{
    public StockCountForUpdateSpec(Guid tenantId, Guid id) => Query.Where(c => c.TenantId == tenantId && c.Id == id);
}

public sealed class StockCountsFilteredSpec : Specification<StockCount>
{
    public StockCountsFilteredSpec(Guid tenantId, Guid clinicId, StockCountStatus? status, int? skip = null, int? take = null)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId);
        if (status is { } s)
            Query.Where(c => c.Status == s);
        Query.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id);
        if (skip is { } sk && take is { } t)
            Query.Skip(sk).Take(t);
    }
}

/// <summary>Sayım kapsamındaki stok satırları: aktif, stoklu ürünler.</summary>
public sealed class StockCountScopeSpec : Specification<ProductStock>
{
    public StockCountScopeSpec(Guid tenantId, Guid clinicId, IReadOnlyCollection<Guid>? productIds, Guid? categoryId, bool onlyCountRequired)
    {
        Query.Where(s => s.TenantId == tenantId && s.ClinicId == clinicId
                         && s.Product!.IsActive && s.Product.Kind != ProductKind.Service);
        if (productIds is { Count: > 0 })
            Query.Where(s => productIds.Contains(s.ProductId));
        if (categoryId is { } cid)
            Query.Where(s => s.Product!.ProductCategoryId == cid);
        if (onlyCountRequired)
            Query.Where(s => s.CountRequiredSinceUtc != null);
        Query.Include(s => s.Product!);
    }
}

public sealed class StockCountProductsSpec : Specification<Product>
{
    public StockCountProductsSpec(Guid tenantId, IReadOnlyCollection<Guid> productIds)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && productIds.Contains(p.Id));
    }
}

public sealed class StockCountBatchesSpec : Specification<StockBatch>
{
    public StockCountBatchesSpec(Guid tenantId, Guid clinicId, IReadOnlyCollection<Guid> productIds)
    {
        Query.AsNoTracking();
        Query.Where(b => b.TenantId == tenantId && b.ClinicId == clinicId && productIds.Contains(b.ProductId) && b.RemainingQuantity > 0);
        Query.OrderBy(b => b.ExpiryDate == null).ThenBy(b => b.ExpiryDate).ThenBy(b => b.CreatedAtUtc);
    }
}

public sealed class StockCountStocksSpec : Specification<ProductStock>
{
    public StockCountStocksSpec(Guid tenantId, Guid clinicId, IReadOnlyCollection<Guid> productIds)
        => Query.Where(s => s.TenantId == tenantId && s.ClinicId == clinicId && productIds.Contains(s.ProductId));
}

// ---- Ortak kurallar ----

public static class StockCountErrors
{
    public const string NotFoundCode = "StockCounts.NotFound";
    public const string DraftExistsCode = "StockCounts.DraftExists";
    public const string ConcurrencyCode = "StockCounts.ConcurrencyConflict";
    public const string LineStaleCode = "StockCounts.LineStale";
    public const string OpenDraftIndexName = "UX_StockCounts_OpenDraftPerClinic";

    public static readonly Error NotFound = new(NotFoundCode, "Sayım bulunamadı.");
    public static readonly Error DraftExists = new(DraftExistsCode, "Bu klinikte açık bir sayım var; önce onu tamamlayın ya da iptal edin.");
    public static readonly Error Concurrency = new(ConcurrencyCode, "Sayım başka bir kullanıcı tarafından değiştirildi; sayfayı yenileyin.");

    internal static bool IsOpenDraftViolation(DbUpdateException ex)
    {
        for (var e = ex.InnerException; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains(OpenDraftIndexName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

/// <summary>Kiracı, kullanıcı ve klinik kapsamı; satır görünümünün kurulması (tek yer).</summary>
public sealed class StockCountAccess
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scopeResolver;
    private readonly IRepository<StockCount> _counts;
    private readonly IReadRepository<Product> _products;
    private readonly IReadRepository<ProductStock> _stocks;
    private readonly IReadRepository<User> _users;

    public StockCountAccess(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scopeResolver,
        IRepository<StockCount> counts,
        IReadRepository<Product> products,
        IReadRepository<ProductStock> stocks,
        IReadRepository<User> users)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _scopeResolver = scopeResolver;
        _counts = counts;
        _products = products;
        _stocks = stocks;
        _users = users;
    }

    public IRepository<StockCount> Counts => _counts;

    public Result<(Guid TenantId, Guid UserId)> Actor()
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<(Guid, Guid)>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (_clientContext.UserId is not { } userId)
            return Result<(Guid, Guid)>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");
        return Result<(Guid, Guid)>.Success((tenantId, userId));
    }

    public async Task<Result<Guid>> ResolveClinicAsync(Guid tenantId, Guid? requestClinicId, CancellationToken ct)
    {
        if (ClinicContextRule.Conflicts(requestClinicId, _clinicContext.ClinicId))
            return Result<Guid>.Failure(ClinicContextRule.Mismatch("StockCounts"));
        if ((requestClinicId ?? _clinicContext.ClinicId) is not { } clinicId)
            return Result<Guid>.Failure(StockCount.ValidationCode, "Önce çalıştığınız kliniği seçin.");

        var scope = await _scopeResolver.ResolveAsync(tenantId, clinicId, ct);
        return scope.IsSuccess ? Result<Guid>.Success(clinicId) : Result<Guid>.Failure(scope.Error);
    }

    /// <summary>Sayımı getirir ve kullanıcının o kliniğe erişimini doğrular; <paramref name="rowVersion"/> verilirse beklenen sürüm olur.</summary>
    public async Task<Result<StockCount>> LoadAsync(Guid tenantId, Guid id, string? rowVersion, CancellationToken ct)
    {
        var count = await _counts.FirstOrDefaultAsync(new StockCountForUpdateSpec(tenantId, id), ct);
        if (count is null)
            return Result<StockCount>.Failure(StockCountErrors.NotFound);

        var clinic = await ResolveClinicAsync(tenantId, count.ClinicId, ct);
        if (!clinic.IsSuccess)
            return Result<StockCount>.Failure(StockCountErrors.NotFound);

        if (!string.IsNullOrWhiteSpace(rowVersion))
        {
            try
            {
                count.SetExpectedRowVersion(Convert.FromBase64String(rowVersion));
            }
            catch (FormatException)
            {
                return Result<StockCount>.Failure(StockCount.ValidationCode, "RowVersion geçersiz.");
            }
        }

        return Result<StockCount>.Success(count);
    }

    /// <summary>Kaydeder; eşzamanlı değişiklik 409 olur.</summary>
    public async Task<Result> SaveAsync(CancellationToken ct)
    {
        try
        {
            await _counts.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(StockCountErrors.Concurrency);
        }
    }

    public async Task<IReadOnlyList<StockCountSummaryDto>> ToSummariesAsync(IReadOnlyList<StockCount> counts, CancellationToken ct)
    {
        var names = await UserNamesAsync(counts.SelectMany(c => new[] { c.CreatedByUserId, c.CompletedByUserId ?? Guid.Empty }), ct);
        return counts.Select(c => Summary(c, names)).ToList();
    }

    public async Task<StockCountDto> ToDtoAsync(StockCount count, CancellationToken ct)
    {
        var productIds = count.Lines.Select(l => l.ProductId).Distinct().ToArray();
        var products = (await _products.ListAsync(new StockCountProductsSpec(count.TenantId, productIds), ct)).ToDictionary(p => p.Id);
        var countRequired = (await _stocks.ListAsync(new StockCountStocksSpec(count.TenantId, count.ClinicId, productIds), ct))
            .Where(s => s.CountRequired).Select(s => s.ProductId).ToHashSet();
        var names = await UserNamesAsync([count.CreatedByUserId, count.CompletedByUserId ?? Guid.Empty], ct);

        var lines = count.Lines
            .OrderBy(l => products.TryGetValue(l.ProductId, out var p) ? p.Name : string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(l => l.IsUnbatched ? 1 : 0)
            .ThenBy(l => l.ExpiryDate ?? DateOnly.MaxValue)
            .Select(l =>
            {
                var p = products.GetValueOrDefault(l.ProductId);
                return new StockCountLineDto(
                    l.Id, l.ProductId, p?.Name ?? "—", p?.Sku, p?.Unit ?? string.Empty, p?.RequiresLotAndExpiry ?? false,
                    l.BatchId, l.LotNumber, l.ExpiryDate, l.IsUnbatched, l.IsFoundBatch, l.ExpectedQuantity, l.CountedQuantity, l.Difference,
                    l.AppliedMovementId, countRequired.Contains(l.ProductId));
            })
            .ToList();

        return new StockCountDto(Summary(count, names), Convert.ToBase64String(count.RowVersion ?? []), lines);
    }

    private static StockCountSummaryDto Summary(StockCount c, IReadOnlyDictionary<Guid, string> names) => new(
        c.Id, c.ClinicId, c.Status, c.Note, c.Lines.Count, c.Lines.Count(l => l.IsCounted), c.Lines.Count(l => l.Difference is { } d && d != 0),
        c.CreatedAtUtc, names.GetValueOrDefault(c.CreatedByUserId), c.CompletedAtUtc,
        c.CompletedByUserId is { } by ? names.GetValueOrDefault(by) : null, c.CancelledAtUtc, c.CancelReason);

    private async Task<IReadOnlyDictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i != Guid.Empty).Distinct().ToArray();
        return distinct.Length == 0
            ? new Dictionary<Guid, string>()
            : (await _users.ListAsync(new CashCountUsersSpec(distinct), ct)).ToDictionary(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email));
    }
}

// ---- İşleyiciler ----

public sealed class StartStockCountCommandHandler : IRequestHandler<StartStockCountCommand, Result<StockCountDto>>
{
    private readonly StockCountAccess _access;
    private readonly IReadRepository<ProductStock> _stocks;
    private readonly IReadRepository<Product> _products;
    private readonly IReadRepository<StockBatch> _batches;
    private readonly TimeProvider _timeProvider;

    public StartStockCountCommandHandler(
        StockCountAccess access,
        IReadRepository<ProductStock> stocks,
        IReadRepository<Product> products,
        IReadRepository<StockBatch> batches,
        TimeProvider timeProvider)
    {
        _access = access;
        _stocks = stocks;
        _products = products;
        _batches = batches;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<StockCountDto>> Handle(StartStockCountCommand request, CancellationToken ct)
    {
        var actor = _access.Actor();
        if (!actor.IsSuccess)
            return Result<StockCountDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var clinic = await _access.ResolveClinicAsync(tenantId, request.ClinicId, ct);
        if (!clinic.IsSuccess)
            return Result<StockCountDto>.Failure(clinic.Error);
        var clinicId = clinic.Value;

        if (await _access.Counts.AnyAsync(new StockCountsFilteredSpec(tenantId, clinicId, StockCountStatus.Draft), ct))
            return Result<StockCountDto>.Failure(StockCountErrors.DraftExists);

        var requestedIds = request.ProductIds?.Where(i => i != Guid.Empty).Distinct().ToArray();
        var stocks = await _stocks.ListAsync(
            new StockCountScopeSpec(tenantId, clinicId, requestedIds, request.ProductCategoryId, request.OnlyCountRequired), ct);

        // Açıkça seçilen ama klinikte stok satırı olmayan ürün beklenen 0 ile sayılır.
        var products = stocks.Select(s => s.Product!).ToList();
        if (requestedIds is { Length: > 0 } && !request.OnlyCountRequired)
        {
            var missing = requestedIds.Except(products.Select(p => p.Id)).ToArray();
            if (missing.Length > 0)
            {
                var extra = await _products.ListAsync(new StockCountProductsSpec(tenantId, missing), ct);
                if (extra.Count != missing.Length || extra.Any(p => !p.IsActive || !p.IsStockTracked))
                    return Result<StockCountDto>.Failure("Products.NotFound", "Seçilen ürünlerden biri bulunamadı, pasif ya da hizmet.");
                products.AddRange(extra);
            }
        }

        var productIds = products.Select(p => p.Id).ToArray();
        var batches = productIds.Length == 0
            ? []
            : await _batches.ListAsync(new StockCountBatchesSpec(tenantId, clinicId, productIds), ct);
        var onHand = stocks.ToDictionary(s => s.ProductId, s => s.QuantityOnHand);

        var expectations = new List<StockCountExpectation>();
        foreach (var product in products)
        {
            var productBatches = batches.Where(b => b.ProductId == product.Id).ToList();
            expectations.AddRange(productBatches.Select(b =>
                new StockCountExpectation(product.Id, b.Id, b.LotNumber, b.ExpiryDate, b.RemainingQuantity)));

            // Partisiz bakiye: lot zorunlu olmayan üründe her zaman (etiketsiz bulunanlar için), lot zorunlu üründe yalnız bakiye varsa.
            var unbatched = onHand.GetValueOrDefault(product.Id) - productBatches.Sum(b => b.RemainingQuantity);
            if (!product.RequiresLotAndExpiry || unbatched != 0 || productBatches.Count == 0)
                expectations.Add(new StockCountExpectation(product.Id, null, null, null, unbatched));
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var started = StockCount.Start(tenantId, clinicId, request.Note, expectations, userId, utcNow);
        if (!started.IsSuccess)
            return Result<StockCountDto>.Failure(started.Error);

        await _access.Counts.AddAsync(started.Value!, ct);
        try
        {
            await _access.Counts.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (StockCountErrors.IsOpenDraftViolation(ex))
        {
            return Result<StockCountDto>.Failure(StockCountErrors.DraftExists);
        }

        return Result<StockCountDto>.Success(await _access.ToDtoAsync(started.Value!, ct));
    }
}

public sealed class StockCountDraftHandlers :
    IRequestHandler<RecordStockCountCommand, Result<StockCountDto>>,
    IRequestHandler<AddFoundBatchCommand, Result<StockCountDto>>,
    IRequestHandler<RemoveFoundBatchCommand, Result<StockCountDto>>,
    IRequestHandler<CancelStockCountCommand, Result<StockCountDto>>
{
    private readonly StockCountAccess _access;
    private readonly IReadRepository<Product> _products;
    private readonly TimeProvider _timeProvider;

    public StockCountDraftHandlers(StockCountAccess access, IReadRepository<Product> products, TimeProvider timeProvider)
    {
        _access = access;
        _products = products;
        _timeProvider = timeProvider;
    }

    public ValueTask<Result<StockCountDto>> Handle(RecordStockCountCommand request, CancellationToken ct)
        => MutateAsync(request.Id, request.RowVersion, (c, userId, now) => c.Record(request.Lines, userId, now), ct);

    public async ValueTask<Result<StockCountDto>> Handle(AddFoundBatchCommand request, CancellationToken ct)
    {
        // Aşı ve kontrollü üründe bulunan partinin SKT'si de zorunludur; tamamlamada değil girerken söylenir.
        if (request.ExpiryDate is null && _access.Actor() is { IsSuccess: true } actor)
        {
            var product = (await _products.ListAsync(new StockCountProductsSpec(actor.Value.TenantId, [request.ProductId]), ct)).FirstOrDefault();
            if (product is { RequiresLotAndExpiry: true })
                return Result<StockCountDto>.Failure(StockBatch.LotAndExpiryRequiredCode, "Aşı ve kontrollü ürünlerde seri/lot no ve son kullanma tarihi zorunludur.");
        }

        return await MutateAsync(
            request.Id,
            request.RowVersion,
            (c, userId, now) =>
            {
                var added = c.AddFoundBatch(request.ProductId, request.LotNumber, request.ExpiryDate, request.CountedQuantity, userId, now);
                return added.IsSuccess ? Result.Success() : Result.Failure(added.Error);
            },
            ct);
    }

    public ValueTask<Result<StockCountDto>> Handle(RemoveFoundBatchCommand request, CancellationToken ct)
        => MutateAsync(request.Id, request.RowVersion, (c, _, now) => c.RemoveFoundBatch(request.LineId, now), ct);

    public ValueTask<Result<StockCountDto>> Handle(CancelStockCountCommand request, CancellationToken ct)
        => MutateAsync(request.Id, request.RowVersion, (c, userId, now) => c.Cancel(request.Reason, userId, now), ct);

    private async ValueTask<Result<StockCountDto>> MutateAsync(
        Guid id, string? rowVersion, Func<StockCount, Guid, DateTime, Result> mutate, CancellationToken ct)
    {
        var actor = _access.Actor();
        if (!actor.IsSuccess)
            return Result<StockCountDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var loaded = await _access.LoadAsync(tenantId, id, rowVersion, ct);
        if (!loaded.IsSuccess)
            return Result<StockCountDto>.Failure(loaded.Error);
        var count = loaded.Value!;

        var changed = mutate(count, userId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!changed.IsSuccess)
            return Result<StockCountDto>.Failure(changed.Error);

        var saved = await _access.SaveAsync(ct);
        return saved.IsSuccess
            ? Result<StockCountDto>.Success(await _access.ToDtoAsync(count, ct))
            : Result<StockCountDto>.Failure(saved.Error);
    }
}

/// <summary>
/// Tamamlama (ADR-055 K7): sayılan her satırın farkı o anki bakiyeye eklenerek düzeltme hareketi yazılır (partiler, bulunan partiler,
/// en son partisiz bakiye); tümü tek işlemde. Tüm satırları sayılan ürünün "sayım gerekli" işareti kalkar.
/// </summary>
public sealed class CompleteStockCountCommandHandler : IRequestHandler<CompleteStockCountCommand, Result<StockCountDto>>
{
    public const string StockReferenceType = "StockCountLine";

    private readonly StockCountAccess _access;
    private readonly IRepository<ProductStock> _stocks;
    private readonly IRepository<StockBatch> _batches;
    private readonly IReadRepository<Product> _products;
    private readonly ISender _sender;
    private readonly TimeProvider _timeProvider;

    public CompleteStockCountCommandHandler(
        StockCountAccess access,
        IRepository<ProductStock> stocks,
        IRepository<StockBatch> batches,
        IReadRepository<Product> products,
        ISender sender,
        TimeProvider timeProvider)
    {
        _access = access;
        _stocks = stocks;
        _batches = batches;
        _products = products;
        _sender = sender;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<StockCountDto>> Handle(CompleteStockCountCommand request, CancellationToken ct)
    {
        var actor = _access.Actor();
        if (!actor.IsSuccess)
            return Result<StockCountDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var loaded = await _access.LoadAsync(tenantId, request.Id, request.RowVersion, ct);
        if (!loaded.IsSuccess)
            return Result<StockCountDto>.Failure(loaded.Error);
        var count = loaded.Value!;

        var can = count.EnsureCanComplete();
        if (!can.IsSuccess)
            return Result<StockCountDto>.Failure(can.Error);

        var productIds = count.Lines.Select(l => l.ProductId).Distinct().ToArray();
        var products = (await _products.ListAsync(new StockCountProductsSpec(tenantId, productIds), ct)).ToDictionary(p => p.Id);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        // Sıra: partiler, bulunan partiler, en son partisiz bakiye (hedefi diğer satırlar uygulandıktan sonraki toplamdan hesaplanır).
        var ordered = count.Lines.Where(l => l.IsCounted)
            .OrderBy(l => l.IsUnbatched ? 2 : l.IsFoundBatch ? 1 : 0)
            .ToList();

        foreach (var line in ordered)
        {
            var productName = products.GetValueOrDefault(line.ProductId)?.Name ?? "Ürün";
            var applied = await ApplyLineAsync(tenantId, count, line, productName, request.RequestId, ct);
            if (!applied.IsSuccess)
                return Result<StockCountDto>.Failure(applied.Error);
            if (applied.Value is { } movementId)
                line.MarkApplied(movementId);
        }

        var countedProducts = count.FullyCountedProductIds();
        if (countedProducts.Count > 0)
        {
            foreach (var stock in await _stocks.ListAsync(new StockCountStocksSpec(tenantId, count.ClinicId, countedProducts.ToArray()), ct))
            {
                if (stock.CountRequired)
                    stock.MarkCounted(utcNow);
            }
        }

        var completed = count.Complete(userId, utcNow);
        if (!completed.IsSuccess)
            return Result<StockCountDto>.Failure(completed.Error);

        var saved = await _access.SaveAsync(ct);
        return saved.IsSuccess
            ? Result<StockCountDto>.Success(await _access.ToDtoAsync(count, ct))
            : Result<StockCountDto>.Failure(saved.Error);
    }

    /// <summary>Bir satırın farkını yazar; fark yoksa hareket yok (<c>null</c>).</summary>
    private async Task<Result<Guid?>> ApplyLineAsync(
        Guid tenantId, StockCount count, StockCountLine line, string productName, Guid requestId, CancellationToken ct)
    {
        var delta = line.Difference!.Value;
        var childRequestId = DerivedRequestId.For(requestId, line.Id);

        if (line.IsFoundBatch)
        {
            return await SendAsync(new CreateStockMovementCommand(
                count.ClinicId, line.ProductId, StockMovementType.In, line.CountedQuantity!.Value,
                UnitCost: null, Reason: "Sayım: bulunan parti", ReferenceType: StockReferenceType, ReferenceId: line.Id,
                OccurredAtUtc: null, Notes: null, RequestId: childRequestId,
                Batch: new StockBatchDetails(LotNumber: line.LotNumber, ExpiryDate: line.ExpiryDate),
                AcknowledgeExpired: true), ct);
        }

        if (delta == 0)
            return Result<Guid?>.Success(null);

        var stock = await _stocks.FirstOrDefaultAsync(new ProductStockForUpdateSpec(tenantId, count.ClinicId, line.ProductId), ct);
        var onHand = stock?.QuantityOnHand ?? 0;

        if (line.BatchId is { } batchId)
        {
            var batch = await _batches.FirstOrDefaultAsync(new StockBatches.Specs.StockBatchForUpdateSpec(tenantId, batchId), ct);
            var target = (batch?.RemainingQuantity ?? 0) + delta;
            if (batch is null || target < 0)
                return Stale(productName);

            return await SendAsync(Adjustment(count, line, target, batchId, childRequestId), ct);
        }

        // Partisiz bakiye: o anki partisiz bakiye + fark eksiye inemez; hedef ürün toplamıdır.
        var batchTotal = (await _batches.ListAsync(
            new StockBatches.Specs.StockBatchesWithBalanceForUpdateSpec(tenantId, count.ClinicId, line.ProductId), ct)).Sum(b => b.RemainingQuantity);
        if (onHand - batchTotal + delta < 0 || onHand + delta < 0)
            return Stale(productName);

        return await SendAsync(Adjustment(count, line, onHand + delta, null, childRequestId), ct);
    }

    private static CreateStockMovementCommand Adjustment(StockCount count, StockCountLine line, decimal target, Guid? batchId, Guid requestId)
        => new(count.ClinicId, line.ProductId, StockMovementType.Adjustment, target,
            UnitCost: null, Reason: "Sayım farkı", ReferenceType: StockReferenceType, ReferenceId: line.Id,
            OccurredAtUtc: null, Notes: null, RequestId: requestId, BatchId: batchId);

    private async Task<Result<Guid?>> SendAsync(CreateStockMovementCommand command, CancellationToken ct)
    {
        var result = await _sender.Send(command, ct);
        return result.IsSuccess
            ? Result<Guid?>.Success(result.Value!.Movement.Id)
            : Result<Guid?>.Failure(result.Error);
    }

    private static Result<Guid?> Stale(string productName)
        => Result<Guid?>.Failure(
            StockCountErrors.LineStaleCode,
            $"{productName}: sayım sırasında stok değişti ve fark uygulanamıyor; bu ürünü yeniden sayın.");
}

public sealed class StockCountQueryHandlers :
    IRequestHandler<GetStockCountsQuery, Result<PagedResult<StockCountSummaryDto>>>,
    IRequestHandler<GetStockCountQuery, Result<StockCountDto>>
{
    private readonly StockCountAccess _access;

    public StockCountQueryHandlers(StockCountAccess access) => _access = access;

    public async ValueTask<Result<PagedResult<StockCountSummaryDto>>> Handle(GetStockCountsQuery request, CancellationToken ct)
    {
        var actor = _access.Actor();
        if (!actor.IsSuccess)
            return Result<PagedResult<StockCountSummaryDto>>.Failure(actor.Error);
        var tenantId = actor.Value.TenantId;

        var clinic = await _access.ResolveClinicAsync(tenantId, request.ClinicId, ct);
        if (!clinic.IsSuccess)
            return Result<PagedResult<StockCountSummaryDto>>.Failure(clinic.Error);

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var total = await _access.Counts.CountAsync(new StockCountsFilteredSpec(tenantId, clinic.Value, request.Status), ct);
        var rows = await _access.Counts.ListAsync(
            new StockCountsFilteredSpec(tenantId, clinic.Value, request.Status, (page - 1) * pageSize, pageSize), ct);

        var items = await _access.ToSummariesAsync(rows, ct);
        return Result<PagedResult<StockCountSummaryDto>>.Success(PagedResult<StockCountSummaryDto>.Create(items, total, page, pageSize));
    }

    public async ValueTask<Result<StockCountDto>> Handle(GetStockCountQuery request, CancellationToken ct)
    {
        var actor = _access.Actor();
        if (!actor.IsSuccess)
            return Result<StockCountDto>.Failure(actor.Error);

        var loaded = await _access.LoadAsync(actor.Value.TenantId, request.Id, null, ct);
        return loaded.IsSuccess
            ? Result<StockCountDto>.Success(await _access.ToDtoAsync(loaded.Value!, ct))
            : Result<StockCountDto>.Failure(loaded.Error);
    }
}
