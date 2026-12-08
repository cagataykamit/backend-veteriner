using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.CashCounts;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Finance;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Suppliers;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Expenses;

/// <summary>Gider satırı (docs/EXPENSES_API_CONTRACT.md). Hesap alanları gider bir hesaba yazıldıysa dolu (nakitte her zaman; M3).</summary>
public sealed record ExpenseDto(
    Guid Id,
    Guid ClinicId,
    DateOnly ExpenseDate,
    Guid CategoryId,
    string? CategoryName,
    decimal Amount,
    string Currency,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PaymentMethod Method,
    string? Description,
    string? DocumentNumber,
    Guid? CashRegisterId,
    string? CashRegisterName,
    Guid? CashMovementId,
    int FileCount,
    Guid CreatedByUserId,
    string? CreatedByName,
    DateTime CreatedAtUtc,
    bool IsVoided,
    DateTime? VoidedAtUtc,
    string? VoidedByName,
    string? VoidReason,
    Guid? SupplierId = null,
    string? SupplierName = null);

/// <summary>Sayfalı gider listesi; <c>TotalAmount</c> filtreye uyan tüm (iptal edilmemiş) giderlerin toplamı, sayfadan bağımsız.</summary>
public sealed record ExpenseListDto(
    IReadOnlyList<ExpenseDto> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    decimal TotalAmount);

/// <summary>GET /api/v1/expenses. Tek klinik; gün, sonra kayıt zamanı azalan. Varsayılan iptal edilenler hariç.</summary>
public sealed record GetExpensesQuery(
    DateOnly From,
    DateOnly To,
    Guid? ClinicId,
    Guid? CategoryId,
    PaymentMethod? Method,
    bool IncludeVoided,
    int Page,
    int PageSize,
    Guid? SupplierId = null)
    : IRequest<Result<ExpenseListDto>>;

/// <summary>GET /api/v1/expenses/{id}.</summary>
public sealed record GetExpenseByIdQuery(Guid Id) : IRequest<Result<ExpenseDto>>;

/// <summary>
/// POST /api/v1/expenses. Hesap çıkışı aynı işlemde yazılır: nakitte kasa (verilmezse Ana kasa); Profesyonel ve üstünde kartta POS,
/// havalede banka hesabı (verilmezse varsayılan; M3). Ana kasa dışındaki
/// kasa kasa yönetimi paketini ister (gider kaydının kendisi her pakette açık). <c>SupplierId</c> verilirse gider tedarikçiye ödemedir
/// (M5): tutar kliniğin o tedarikçiye bugünkü borcunu aşamaz (kısmi ödeme serbest).
/// </summary>
public sealed record CreateExpenseCommand(
    Guid? ClinicId,
    DateOnly ExpenseDate,
    Guid CategoryId,
    decimal Amount,
    PaymentMethod Method,
    Guid? CashRegisterId,
    string? Description,
    string? DocumentNumber,
    Guid? SupplierId = null)
    : IRequest<Result<ExpenseDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Expense.Create";
    public string? AuditTarget => SupplierId is { } supplierId ? $"CategoryId={CategoryId};SupplierId={supplierId}" : $"CategoryId={CategoryId}";
}

/// <summary>POST /api/v1/expenses/{id}/void. Giderin hesap çıkışı da aynı gerekçeyle iptal edilir.</summary>
public sealed record VoidExpenseCommand(Guid Id, string? Reason)
    : IRequest<Result>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Expense.Void";
    public string? AuditTarget => $"ExpenseId={Id}";
}

public sealed class GetExpensesQueryValidator : AbstractValidator<GetExpensesQuery>
{
    public GetExpensesQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Method).IsInEnum().When(x => x.Method.HasValue);
    }
}

public sealed class CreateExpenseCommandValidator : AbstractValidator<CreateExpenseCommand>
{
    public CreateExpenseCommandValidator()
    {
        RuleFor(x => x.CategoryId).NotEmpty();
        RuleFor(x => x.Method).IsInEnum();
    }
}

public sealed class VoidExpenseCommandValidator : AbstractValidator<VoidExpenseCommand>
{
    public VoidExpenseCommandValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class ExpensesFilteredSpec : Specification<Expense>
{
    public ExpensesFilteredSpec(ExpenseListFilter f, int? skip = null, int? take = null)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == f.TenantId && e.ClinicId == f.ClinicId && e.ExpenseDate >= f.From && e.ExpenseDate <= f.To);
        if (f.CategoryId is { } categoryId)
            Query.Where(e => e.CategoryId == categoryId);
        if (f.SupplierId is { } supplierId)
            Query.Where(e => e.SupplierId == supplierId);
        if (f.Method is { } method)
            Query.Where(e => e.Method == method);
        if (!f.IncludeVoided)
            Query.Where(e => e.VoidedAtUtc == null);
        Query.OrderByDescending(e => e.ExpenseDate).ThenByDescending(e => e.CreatedAtUtc).ThenBy(e => e.Id);
        if (skip is { } s && take is { } t)
            Query.Skip(s).Take(t);
    }
}

/// <summary>Liste toplamı: filtreye uyan iptal edilmemiş giderlerin tutarları.</summary>
public sealed class ExpenseFilteredAmountsSpec : Specification<Expense, decimal>
{
    public ExpenseFilteredAmountsSpec(ExpenseListFilter f)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == f.TenantId && e.ClinicId == f.ClinicId && e.ExpenseDate >= f.From && e.ExpenseDate <= f.To
                         && e.VoidedAtUtc == null);
        if (f.CategoryId is { } categoryId)
            Query.Where(e => e.CategoryId == categoryId);
        if (f.SupplierId is { } supplierId)
            Query.Where(e => e.SupplierId == supplierId);
        if (f.Method is { } method)
            Query.Where(e => e.Method == method);
        Query.Select(e => e.Amount);
    }
}

public sealed record ExpenseListFilter(
    Guid TenantId, Guid ClinicId, DateOnly From, DateOnly To, Guid? CategoryId, PaymentMethod? Method, bool IncludeVoided,
    Guid? SupplierId = null);

public sealed class ExpenseByIdSpec : Specification<Expense>
{
    public ExpenseByIdSpec(Guid tenantId, Guid id) => Query.Where(e => e.TenantId == tenantId && e.Id == id);
}

public sealed class CashMovementsByExpenseIdsSpec : Specification<CashMovement>
{
    public CashMovementsByExpenseIdsSpec(Guid tenantId, IReadOnlyCollection<Guid> expenseIds)
        => Query.Where(m => m.TenantId == tenantId && m.ExpenseId != null && expenseIds.Contains(m.ExpenseId.Value));
}

/// <summary>Gider kuralları tek yerde: kayıt bulma (kiracı + aktif klinik bağlamı + klinik ataması) ve satır adları.</summary>
internal static class ExpenseRules
{
    public const string ModuleCode = "Expenses";

    public static Error NotFound() => new("Expenses.NotFound", "Gider bulunamadı.");

    /// <summary>Başka kiracı, başka aktif klinik ya da atanmamış kliniğin gideri bulunmaz (varlık sızdırılmaz).</summary>
    public static async Task<Result<Expense>> FindAsync(
        IReadRepositoryBase<Expense> expenses,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid tenantId,
        Guid id,
        CancellationToken ct)
    {
        var expense = await expenses.FirstOrDefaultAsync(new ExpenseByIdSpec(tenantId, id), ct);
        if (expense is null || (clinicContext.ClinicId is { } contextClinicId && expense.ClinicId != contextClinicId))
            return Result<Expense>.Failure(NotFound());

        var access = await scopeResolver.ResolveAsync(tenantId, expense.ClinicId, ct);
        return access.IsSuccess ? Result<Expense>.Success(expense) : Result<Expense>.Failure(NotFound());
    }
}

/// <summary>Gider satırı adları (tür, kasa, kullanıcı) ve dosya sayıları toplu sorguyla; N+1 yok.</summary>
internal sealed class ExpenseNames
{
    private readonly IReadOnlyDictionary<Guid, string> _categories;
    private readonly IReadOnlyDictionary<Guid, (Guid MovementId, Guid RegisterId, string RegisterName)> _cash;
    private readonly IReadOnlyDictionary<Guid, string?> _users;
    private readonly IReadOnlyDictionary<Guid, int> _fileCounts;
    private readonly IReadOnlyDictionary<Guid, string> _suppliers;

    private ExpenseNames(
        IReadOnlyDictionary<Guid, string> categories,
        IReadOnlyDictionary<Guid, (Guid, Guid, string)> cash,
        IReadOnlyDictionary<Guid, string?> users,
        IReadOnlyDictionary<Guid, int> fileCounts,
        IReadOnlyDictionary<Guid, string> suppliers)
    {
        _categories = categories;
        _cash = cash;
        _users = users;
        _fileCounts = fileCounts;
        _suppliers = suppliers;
    }

    public static async Task<ExpenseNames> LoadAsync(ExpenseReaders readers, Guid tenantId, IReadOnlyCollection<Expense> expenses, CancellationToken ct)
    {
        if (expenses.Count == 0)
            return new ExpenseNames(new Dictionary<Guid, string>(), new Dictionary<Guid, (Guid, Guid, string)>(), new Dictionary<Guid, string?>(), new Dictionary<Guid, int>(), new Dictionary<Guid, string>());

        var expenseIds = expenses.Select(e => e.Id).ToArray();
        var categoryIds = expenses.Select(e => e.CategoryId).Distinct().ToArray();
        var userIds = expenses.Select(e => e.CreatedByUserId)
            .Concat(expenses.Where(e => e.VoidedByUserId.HasValue).Select(e => e.VoidedByUserId!.Value))
            .Distinct().ToArray();

        var categories = (await readers.Categories.ListAsync(new CashMovementCategoriesByIdsSpec(tenantId, categoryIds), ct))
            .ToDictionary(c => c.Id, c => c.Name);

        var movements = await readers.Movements.ListAsync(new CashMovementsByExpenseIdsSpec(tenantId, expenseIds), ct);
        var registerIds = movements.Select(m => m.CashRegisterId).Distinct().ToArray();
        var registers = registerIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await readers.Registers.ListAsync(new CashRegistersByIdsSpec(tenantId, registerIds), ct)).ToDictionary(r => r.Id, r => r.Name);
        var cash = movements.ToDictionary(
            m => m.ExpenseId!.Value,
            m => (m.Id, m.CashRegisterId, registers.GetValueOrDefault(m.CashRegisterId, CashRegister.MainName)));

        var users = (await readers.Users.ListAsync(new CashCountUsersSpec(userIds), ct))
            .ToDictionary(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email));

        var fileCounts = (await readers.Files.ListAsync(new StoredFileReadyOwnerIdsSpec(tenantId, StoredFileOwnerType.Expense, expenseIds), ct))
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        var supplierIds = expenses.Where(e => e.SupplierId.HasValue).Select(e => e.SupplierId!.Value).Distinct().ToArray();
        var suppliers = supplierIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await readers.Suppliers.ListAsync(new SuppliersByIdsSpec(tenantId, supplierIds), ct)).ToDictionary(s => s.Id, s => s.Name);

        return new ExpenseNames(categories, cash, users, fileCounts, suppliers);
    }

    private string? User(Guid? id) => id is { } v ? _users.GetValueOrDefault(v) : null;

    public ExpenseDto ToDto(Expense e)
    {
        var cash = _cash.TryGetValue(e.Id, out var c) ? c : ((Guid MovementId, Guid RegisterId, string RegisterName)?)null;
        return new ExpenseDto(
            e.Id, e.ClinicId, e.ExpenseDate, e.CategoryId, _categories.GetValueOrDefault(e.CategoryId), e.Amount, e.Currency, e.Method,
            e.Description, e.DocumentNumber, cash?.RegisterId, cash?.RegisterName, cash?.MovementId, _fileCounts.GetValueOrDefault(e.Id),
            e.CreatedByUserId, User(e.CreatedByUserId), e.CreatedAtUtc,
            e.IsVoided, e.VoidedAtUtc, User(e.VoidedByUserId), e.VoidReason,
            e.SupplierId, e.SupplierId is { } supplierId ? _suppliers.GetValueOrDefault(supplierId) : null);
    }
}

/// <summary>Gider satırı adlarının okuyucuları (DI ile tek parça).</summary>
public sealed class ExpenseReaders(
    IReadRepository<CashMovementCategory> categories,
    IReadRepository<CashMovement> movements,
    IReadRepository<CashRegister> registers,
    IReadRepository<User> users,
    IReadRepository<StoredFile> files,
    IReadRepository<Supplier> suppliers)
{
    public IReadRepository<CashMovementCategory> Categories { get; } = categories;
    public IReadRepository<CashMovement> Movements { get; } = movements;
    public IReadRepository<CashRegister> Registers { get; } = registers;
    public IReadRepository<User> Users { get; } = users;
    public IReadRepository<StoredFile> Files { get; } = files;
    public IReadRepository<Supplier> Suppliers { get; } = suppliers;
}

public sealed class GetExpensesQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Expense> expenses,
    ExpenseReaders readers)
    : IRequestHandler<GetExpensesQuery, Result<ExpenseListDto>>
{
    public async ValueTask<Result<ExpenseListDto>> Handle(GetExpensesQuery request, CancellationToken ct)
    {
        var scope = await CashRegisterRules.ResolveClinicAsync(
            tenantContext, clinicContext, scopeResolver, request.From, request.To, request.ClinicId, ExpenseRules.ModuleCode, ct);
        if (!scope.IsSuccess)
            return Result<ExpenseListDto>.Failure(scope.Error);
        var tenantId = scope.Value!.TenantId;

        var filter = new ExpenseListFilter(
            tenantId, scope.Value.ClinicId!.Value, request.From, request.To, request.CategoryId, request.Method, request.IncludeVoided,
            request.SupplierId);
        var pageSize = Math.Clamp(request.PageSize, 1, RegisterReportConstants.MaxPageSize);
        var total = await expenses.CountAsync(new ExpensesFilteredSpec(filter), ct);
        var rows = await expenses.ListAsync(new ExpensesFilteredSpec(filter, (request.Page - 1) * pageSize, pageSize), ct);
        var totalAmount = (await expenses.ListAsync(new ExpenseFilteredAmountsSpec(filter), ct)).Sum();

        var names = await ExpenseNames.LoadAsync(readers, tenantId, rows, ct);
        var totalPages = (int)Math.Ceiling(total / (double)pageSize);
        return Result<ExpenseListDto>.Success(
            new ExpenseListDto(rows.Select(names.ToDto).ToList(), request.Page, pageSize, total, totalPages, totalAmount));
    }
}

public sealed class GetExpenseByIdQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Expense> expenses,
    ExpenseReaders readers)
    : IRequestHandler<GetExpenseByIdQuery, Result<ExpenseDto>>
{
    public async ValueTask<Result<ExpenseDto>> Handle(GetExpenseByIdQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result<ExpenseDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var expense = await ExpenseRules.FindAsync(expenses, clinicContext, scopeResolver, tenantId, request.Id, ct);
        if (!expense.IsSuccess)
            return Result<ExpenseDto>.Failure(expense.Error);

        var names = await ExpenseNames.LoadAsync(readers, tenantId, [expense.Value!], ct);
        return Result<ExpenseDto>.Success(names.ToDto(expense.Value!));
    }
}

public sealed class CreateExpenseCommandHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClientContext clientContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Tenant> tenants,
    TenantPlanFeatureEvaluator planFeatures,
    IRepository<Expense> expenses,
    IRepository<CashMovement> movements,
    IRepository<CashRegister> registers,
    ITransactionLock locks,
    ExpenseReaders readers,
    SupplierReaders supplierReaders,
    TimeProvider timeProvider)
    : IRequestHandler<CreateExpenseCommand, Result<ExpenseDto>>
{
    public async ValueTask<Result<ExpenseDto>> Handle(CreateExpenseCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result<ExpenseDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var scope = await CashRegisterRules.ResolveClinicAsync(
            tenantContext, clinicContext, scopeResolver, request.ExpenseDate, request.ExpenseDate, request.ClinicId, ExpenseRules.ModuleCode, ct);
        if (!scope.IsSuccess)
            return Result<ExpenseDto>.Failure(scope.Error);
        var clinicId = scope.Value!.ClinicId!.Value;

        var category = await readers.Categories.FirstOrDefaultAsync(new CashMovementCategoryByIdSpec(tenantId, request.CategoryId), ct);
        if (category is null)
            return Result<ExpenseDto>.Failure("CashMovementCategories.NotFound", "Gider türü bulunamadı.");
        if (!category.IsActive)
            return Result<ExpenseDto>.Failure(Expense.ValidationCode, "Pasif gider türü seçilemez.");

        Supplier? supplier = null;
        if (request.SupplierId is { } supplierId)
        {
            var found = await SupplierRules.FindAsync(readers.Suppliers, tenantId, supplierId, ct);
            if (!found.IsSuccess)
                return Result<ExpenseDto>.Failure(found.Error);
            supplier = found.Value;
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var created = Expense.Create(
            tenantId, clinicId, request.ExpenseDate, OperationDayBounds.ToLocalDate(nowUtc), request.CategoryId, request.Amount, request.Method,
            request.Description, request.DocumentNumber, userId, nowUtc, supplier);
        if (!created.IsSuccess)
            return Result<ExpenseDto>.Failure(created.Error);
        var expense = created.Value!;

        if (supplier is not null)
        {
            // Ödeme kliniğin tedarikçiye bugünkü borcunu aşamaz; aynı tedarikçinin eşzamanlı ödemeleri sıraya girer.
            await SupplierRules.LockAsync(locks, tenantId, supplier.Id, ct);
            var owed = await SupplierRules.ClinicBalanceAsync(supplierReaders.Bills, expenses, tenantId, supplier.Id, clinicId, ct);
            if (expense.Amount > owed)
            {
                return Result<ExpenseDto>.Failure(
                    "Suppliers.PaymentExceedsOutstanding",
                    owed > 0m
                        ? $"Ödeme tedarikçiye olan borçtan ({owed.ToString("N2", RegisterDisplay.Turkish)} TL) fazla olamaz."
                        : "Bu tedarikçiye kayıtlı borç yok; önce alışı (mal kabul ya da alış faturası) girin.");
            }
        }

        var register = await ResolveRegisterAsync(tenantId, clinicId, expense.Method, request.CashRegisterId, nowUtc, ct);
        if (!register.IsSuccess)
            return Result<ExpenseDto>.Failure(register.Error);

        if (register.Value is { } account)
        {
            var outflow = CashMovement.CreateForExpense(account, expense, OperationDayBounds.ToLocalDate(nowUtc), nowUtc);
            if (!outflow.IsSuccess)
                return Result<ExpenseDto>.Failure(outflow.Error);
            await movements.AddAsync(outflow.Value!, ct);
        }

        // Gider ve hesap çıkışı tek SaveChanges'te: biri yazılamazsa hiçbiri kalmaz.
        await expenses.AddAsync(expense, ct);
        await expenses.SaveChangesAsync(ct);

        var names = await ExpenseNames.LoadAsync(readers, tenantId, [expense], ct);
        return Result<ExpenseDto>.Success(names.ToDto(expense));
    }

    /// <summary>
    /// Tahsilattaki hesap kuralı (<see cref="CashRegisterRules.ResolveForPaymentAsync"/>): nakitte kasa verilmezse Ana kasa; kart ve
    /// havalede hesap verilmezse varsayılan, o da yoksa (ya da Temel pakette) hesapsız (<c>null</c>, çıkış yazılmaz).
    /// </summary>
    private async Task<Result<CashRegister?>> ResolveRegisterAsync(
        Guid tenantId, Guid clinicId, PaymentMethod method, Guid? cashRegisterId, DateTime nowUtc, CancellationToken ct)
    {
        var resolved = await CashRegisterRules.ResolveForPaymentAsync(registers, planFeatures, tenantId, clinicId, method, cashRegisterId, ct);
        if (!resolved.IsSuccess)
            return Result<CashRegister?>.Failure(resolved.Error);

        if (resolved.Value is { } id)
        {
            var register = await registers.FirstOrDefaultAsync(new CashRegisterByIdSpec(tenantId, id), ct);
            return register is null
                ? Result<CashRegister?>.Failure(CashRegisterRules.NotFoundCode, "Kasa bulunamadı.")
                : Result<CashRegister?>.Success(register);
        }

        return method == PaymentMethod.Cash
            ? Result<CashRegister?>.Success(await CashRegisterRules.EnsureMainAsync(registers, locks, tenantId, clinicId, nowUtc, ct))
            : Result<CashRegister?>.Success(null);
    }
}

public sealed class VoidExpenseCommandHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClientContext clientContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Tenant> tenants,
    IRepository<Expense> expenses,
    IRepository<CashMovement> movements,
    TimeProvider timeProvider)
    : IRequestHandler<VoidExpenseCommand, Result>
{
    public async ValueTask<Result> Handle(VoidExpenseCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var found = await ExpenseRules.FindAsync(expenses, clinicContext, scopeResolver, tenantId, request.Id, ct);
        if (!found.IsSuccess)
            return Result.Failure(found.Error);
        var expense = found.Value!;

        var voided = expense.Void(userId, request.Reason, timeProvider.GetUtcNow().UtcDateTime);
        if (!voided.IsSuccess)
            return voided;

        // Giderin hesap çıkışı giderle birlikte iptal edilir; gider iptal edilip hesap açık kalamaz.
        foreach (var outflow in await movements.ListAsync(new CashMovementsByExpenseIdsSpec(tenantId, [expense.Id]), ct))
        {
            if (outflow.IsVoided)
                continue;
            var outflowVoided = outflow.VoidWithExpense(expense);
            if (!outflowVoided.IsSuccess)
                return outflowVoided;
        }

        try
        {
            await expenses.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure("Expenses.ConcurrencyConflict", "Gider eşzamanlı olarak değişti; yeniden okunup işlem tekrarlanmalı.");
        }

        return Result.Success();
    }
}
