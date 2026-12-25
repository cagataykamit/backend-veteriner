using Ardalis.Specification;
using Backend.Veteriner.Application.CashCounts;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Finance;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.CashCounts;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Suppliers;

/// <summary>Tedarikçi listesindeki durum süzgeci.</summary>
public enum SupplierStatusFilter
{
    Active = 0,
    Inactive = 1,
    All = 2,
}

/// <summary>GET /api/v1/suppliers. Ada göre sıralı; varsayılan yalnız aktifler. <c>WithBalanceOnly</c> borcu olanlar.</summary>
public sealed record GetSuppliersQuery(
    string? Search,
    SupplierStatusFilter Status,
    bool WithBalanceOnly,
    Guid? ClinicId,
    int Page,
    int PageSize)
    : IRequest<Result<SupplierListDto>>;

/// <summary>GET /api/v1/suppliers/{id}.</summary>
public sealed record GetSupplierByIdQuery(Guid Id) : IRequest<Result<SupplierDto>>;

/// <summary>POST /api/v1/suppliers.</summary>
public sealed record CreateSupplierCommand(
    string? Name,
    string? TaxIdentity,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes)
    : IRequest<Result<SupplierDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Supplier.Create";
    public string? AuditTarget => null;
}

/// <summary>PUT /api/v1/suppliers/{id}. Tüm alanlar yeniden yazılır; <c>IsActive=false</c> pasife alır.</summary>
public sealed record UpdateSupplierCommand(
    Guid Id,
    string? Name,
    string? TaxIdentity,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes,
    bool IsActive)
    : IRequest<Result<SupplierDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Supplier.Update";
    public string? AuditTarget => $"SupplierId={Id}";
}

/// <summary>POST /api/v1/suppliers/{id}/bills. Elle alış (borç) girişi: hizmet, stoğa girmeyen malzeme ya da devir borcu.</summary>
public sealed record CreateSupplierBillCommand(
    Guid SupplierId,
    Guid? ClinicId,
    DateOnly BillDate,
    DateOnly? DueDate,
    decimal Amount,
    string? DocumentNumber,
    string? Description,
    Guid? RequestId = null)
    : IRequest<Result<SupplierBillDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "SupplierBill.Create";
    public string? AuditTarget => $"SupplierId={SupplierId}";
}

/// <summary>POST /api/v1/suppliers/bills/{id}/void. Gerekçeli iptal; ödenmiş alış, ödeme iptal edilmeden iptal edilemez.</summary>
public sealed record VoidSupplierBillCommand(Guid Id, string? Reason)
    : IRequest<Result>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "SupplierBill.Void";
    public string? AuditTarget => $"SupplierBillId={Id}";
}

public sealed class GetSuppliersQueryValidator : AbstractValidator<GetSuppliersQuery>
{
    public GetSuppliersQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Status).IsInEnum();
    }
}

public sealed class CreateSupplierCommandValidator : AbstractValidator<CreateSupplierCommand>
{
    public CreateSupplierCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty();
        RuleFor(x => x.Email).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
    }
}

public sealed class UpdateSupplierCommandValidator : AbstractValidator<UpdateSupplierCommand>
{
    public UpdateSupplierCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty();
        RuleFor(x => x.Email).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
    }
}

public sealed class CreateSupplierBillCommandValidator : AbstractValidator<CreateSupplierBillCommand>
{
    public CreateSupplierBillCommandValidator()
    {
        RuleFor(x => x.SupplierId).NotEmpty();
        RuleFor(x => x.RequestId).NotEqual(Guid.Empty);
    }
}

public sealed class VoidSupplierBillCommandValidator : AbstractValidator<VoidSupplierBillCommand>
{
    public VoidSupplierBillCommandValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class SupplierByIdSpec : Specification<Supplier>
{
    public SupplierByIdSpec(Guid tenantId, Guid id) => Query.Where(s => s.TenantId == tenantId && s.Id == id);
}

public sealed class SupplierByNameKeySpec : Specification<Supplier>
{
    public SupplierByNameKeySpec(Guid tenantId, string nameKey)
    {
        Query.AsNoTracking();
        Query.Where(s => s.TenantId == tenantId && s.NameKey == nameKey);
    }
}

public sealed class SuppliersByTenantSpec : Specification<Supplier>
{
    public SuppliersByTenantSpec(Guid tenantId, SupplierStatusFilter status)
    {
        Query.AsNoTracking();
        Query.Where(s => s.TenantId == tenantId);
        if (status == SupplierStatusFilter.Active)
            Query.Where(s => s.IsActive);
        else if (status == SupplierStatusFilter.Inactive)
            Query.Where(s => !s.IsActive);
    }
}

public sealed class SuppliersByIdsSpec : Specification<Supplier>
{
    public SuppliersByIdsSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        Query.AsNoTracking();
        Query.Where(s => s.TenantId == tenantId && ids.Contains(s.Id));
    }
}

/// <summary>İptal edilmemiş alışlar; tedarikçi verilmezse kiracının tümü (okuma kapsamındaki klinikler).</summary>
public sealed class SupplierBillsForLedgerSpec : Specification<SupplierBill>
{
    public SupplierBillsForLedgerSpec(Guid tenantId, Guid? supplierId, Guid? clinicId, IReadOnlyCollection<Guid>? accessibleClinicIds)
    {
        Query.AsNoTracking();
        Query.Where(b => b.TenantId == tenantId && b.VoidedAtUtc == null);
        if (supplierId is { } id)
            Query.Where(b => b.SupplierId == id);
        Query.ApplyClinicScope(clinicId, accessibleClinicIds);
    }
}

/// <summary>İptal edilmemiş tedarikçi ödemeleri (tedarikçi seçilmiş giderler).</summary>
public sealed class SupplierPaymentsForLedgerSpec : Specification<Expense>
{
    public SupplierPaymentsForLedgerSpec(Guid tenantId, Guid? supplierId, Guid? clinicId, IReadOnlyCollection<Guid>? accessibleClinicIds)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == tenantId && e.SupplierId != null && e.VoidedAtUtc == null);
        if (supplierId is { } id)
            Query.Where(e => e.SupplierId == id);
        Query.ApplyClinicScope(clinicId, accessibleClinicIds);
    }
}

public sealed class SupplierBillByIdSpec : Specification<SupplierBill>
{
    public SupplierBillByIdSpec(Guid tenantId, Guid id) => Query.Where(b => b.TenantId == tenantId && b.Id == id);
}

public sealed class SupplierBillByRequestIdSpec : Specification<SupplierBill>
{
    public SupplierBillByRequestIdSpec(Guid tenantId, Guid requestId)
    {
        Query.AsNoTracking();
        Query.Where(b => b.TenantId == tenantId && b.RequestId == requestId);
    }
}

/// <summary>Tedarikçi kuralları tek yerde: kayıt bulma, okuma kapsamı, eşzamanlılık kilidi ve kapsamlı hareket okuma.</summary>
internal static class SupplierRules
{
    public const string ModuleCode = "Suppliers";

    public static Error NotFound() => new("Suppliers.NotFound", "Tedarikçi bulunamadı.");

    public static Error DuplicateName() => new("Suppliers.DuplicateName", "Bu adla kayıtlı bir tedarikçi var.");

    public static async Task<Result<Supplier>> FindAsync(IReadRepositoryBase<Supplier> suppliers, Guid tenantId, Guid id, CancellationToken ct)
    {
        var supplier = await suppliers.FirstOrDefaultAsync(new SupplierByIdSpec(tenantId, id), ct);
        return supplier is null ? Result<Supplier>.Failure(NotFound()) : Result<Supplier>.Success(supplier);
    }

    /// <summary>Okuma kapsamı: istek kliniği ya da aktif klinik bağlamı; yoksa erişilebilir klinikler (ekstre ve borç raporuyla aynı).</summary>
    public static async Task<Result<(Guid TenantId, ClinicReadScope Scope)>> ResolveReadScopeAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid? requestClinicId,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result<(Guid, ClinicReadScope)>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (ClinicContextRule.Conflicts(requestClinicId, clinicContext.ClinicId))
            return Result<(Guid, ClinicReadScope)>.Failure(ClinicContextRule.Mismatch(ModuleCode));

        var scope = await scopeResolver.ResolveAsync(tenantId, requestClinicId ?? clinicContext.ClinicId, ct);
        return scope.IsSuccess
            ? Result<(Guid, ClinicReadScope)>.Success((tenantId, scope.Value!))
            : Result<(Guid, ClinicReadScope)>.Failure(scope.Error);
    }

    /// <summary>
    /// Borç sınırı (ödeme borçtan fazla olamaz, ödenmiş alış iptal edilemez) denetle-sonra-yaz kuralıdır: aynı tedarikçinin ödeme ve
    /// alış iptali sıraya girer.
    /// </summary>
    public static Task LockAsync(ITransactionLock locks, Guid tenantId, Guid supplierId, CancellationToken ct)
        => locks.AcquireAsync($"suppliers:{tenantId:N}:{supplierId:N}", ct);

    public static async Task<IReadOnlyList<SupplierLedgerEntry>> LoadEntriesAsync(
        IReadRepositoryBase<SupplierBill> bills,
        IReadRepositoryBase<Expense> expenses,
        Guid tenantId,
        Guid? supplierId,
        Guid? clinicId,
        IReadOnlyCollection<Guid>? accessibleClinicIds,
        CancellationToken ct)
    {
        var purchases = await bills.ListAsync(new SupplierBillsForLedgerSpec(tenantId, supplierId, clinicId, accessibleClinicIds), ct);
        var payments = await expenses.ListAsync(new SupplierPaymentsForLedgerSpec(tenantId, supplierId, clinicId, accessibleClinicIds), ct);
        return SupplierLedger.Entries(purchases, payments);
    }

    /// <summary>Bir kliniğin tedarikçiye bugünkü borcu; ödeme sınırı ve alış iptali bununla denetlenir.</summary>
    public static async Task<decimal> ClinicBalanceAsync(
        IReadRepositoryBase<SupplierBill> bills,
        IReadRepositoryBase<Expense> expenses,
        Guid tenantId,
        Guid supplierId,
        Guid clinicId,
        CancellationToken ct)
        => SupplierLedger.Balance(await LoadEntriesAsync(bills, expenses, tenantId, supplierId, clinicId, null, ct));

    public static SupplierDto ToDto(Supplier s, SupplierPosition p)
        => new(
            s.Id, s.Name, s.TaxIdentity, s.Phone, s.Email, s.Address, s.Notes, s.IsActive, s.CreatedAtUtc, CashCount.DefaultCurrency,
            p.Balance, p.OverdueAmount, p.OldestOverdueDueDate, p.NextDueDate, p.LastMovementDate);

    public static bool Matches(Supplier s, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;
        var key = TurkishTextKey.Normalize(search);
        var digits = new string(search.Where(char.IsDigit).ToArray());
        return s.NameKey.Contains(key, StringComparison.Ordinal)
               || (digits.Length >= 3 && ((s.TaxIdentity?.Contains(digits, StringComparison.Ordinal) ?? false)
                                          || (s.Phone is { } phone && new string(phone.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal))));
    }
}

/// <summary>Tedarikçi okuyucuları (DI ile tek parça).</summary>
public sealed class SupplierReaders(
    IReadRepository<Supplier> suppliers,
    IReadRepository<SupplierBill> bills,
    IReadRepository<Expense> expenses,
    IReadRepository<User> users)
{
    public IReadRepository<Supplier> Suppliers { get; } = suppliers;
    public IReadRepository<SupplierBill> Bills { get; } = bills;
    public IReadRepository<Expense> Expenses { get; } = expenses;
    public IReadRepository<User> Users { get; } = users;
}

public sealed class GetSuppliersQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    SupplierReaders readers,
    TimeProvider timeProvider)
    : IRequestHandler<GetSuppliersQuery, Result<SupplierListDto>>
{
    public async ValueTask<Result<SupplierListDto>> Handle(GetSuppliersQuery request, CancellationToken ct)
    {
        var resolved = await SupplierRules.ResolveReadScopeAsync(tenantContext, clinicContext, scopeResolver, request.ClinicId, ct);
        if (!resolved.IsSuccess)
            return Result<SupplierListDto>.Failure(resolved.Error);
        var (tenantId, scope) = resolved.Value;

        var suppliers = (await readers.Suppliers.ListAsync(new SuppliersByTenantSpec(tenantId, request.Status), ct))
            .Where(s => SupplierRules.Matches(s, request.Search))
            .ToList();
        var entries = (await SupplierRules.LoadEntriesAsync(
                readers.Bills, readers.Expenses, tenantId, null, scope.SingleClinicId, scope.AccessibleClinicIds, ct))
            .ToLookup(e => e.SupplierId);
        var today = OperationDayBounds.ToLocalDate(timeProvider.GetUtcNow().UtcDateTime);

        var rows = suppliers
            .Select(s => SupplierRules.ToDto(s, SupplierLedger.Position(entries[s.Id].ToList(), today)))
            .Where(d => !request.WithBalanceOnly || d.Balance != 0m)
            .OrderBy(d => TurkishTextKey.Normalize(d.Name), StringComparer.Ordinal)
            .ThenBy(d => d.Id)
            .ToList();

        var pageSize = Math.Clamp(request.PageSize, 1, RegisterReportConstants.MaxPageSize);
        var totalPages = (int)Math.Ceiling(rows.Count / (double)pageSize);
        return Result<SupplierListDto>.Success(new SupplierListDto(
            rows.Skip((request.Page - 1) * pageSize).Take(pageSize).ToList(),
            request.Page,
            pageSize,
            rows.Count,
            totalPages,
            rows.Sum(r => r.Balance),
            rows.Sum(r => r.OverdueAmount)));
    }
}

public sealed class GetSupplierByIdQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    SupplierReaders readers,
    TimeProvider timeProvider)
    : IRequestHandler<GetSupplierByIdQuery, Result<SupplierDto>>
{
    public async ValueTask<Result<SupplierDto>> Handle(GetSupplierByIdQuery request, CancellationToken ct)
    {
        var resolved = await SupplierRules.ResolveReadScopeAsync(tenantContext, clinicContext, scopeResolver, null, ct);
        if (!resolved.IsSuccess)
            return Result<SupplierDto>.Failure(resolved.Error);
        var (tenantId, scope) = resolved.Value;

        var supplier = await SupplierRules.FindAsync(readers.Suppliers, tenantId, request.Id, ct);
        if (!supplier.IsSuccess)
            return Result<SupplierDto>.Failure(supplier.Error);

        var entries = await SupplierRules.LoadEntriesAsync(
            readers.Bills, readers.Expenses, tenantId, request.Id, scope.SingleClinicId, scope.AccessibleClinicIds, ct);
        var today = OperationDayBounds.ToLocalDate(timeProvider.GetUtcNow().UtcDateTime);
        return Result<SupplierDto>.Success(SupplierRules.ToDto(supplier.Value!, SupplierLedger.Position(entries.ToList(), today)));
    }
}

public sealed class CreateSupplierCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IReadRepository<Tenant> tenants,
    IRepository<Supplier> suppliers,
    TimeProvider timeProvider)
    : IRequestHandler<CreateSupplierCommand, Result<SupplierDto>>
{
    public async ValueTask<Result<SupplierDto>> Handle(CreateSupplierCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result<SupplierDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var created = Supplier.Create(
            tenantId, request.Name, request.TaxIdentity, request.Phone, request.Email, request.Address, request.Notes, userId,
            timeProvider.GetUtcNow().UtcDateTime);
        if (!created.IsSuccess)
            return Result<SupplierDto>.Failure(created.Error);
        var supplier = created.Value!;

        if (await suppliers.AnyAsync(new SupplierByNameKeySpec(tenantId, supplier.NameKey), ct))
            return Result<SupplierDto>.Failure(SupplierRules.DuplicateName());

        await suppliers.AddAsync(supplier, ct);
        try
        {
            await suppliers.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Eşzamanlı aynı ad: benzersiz indeks ikinciyi reddeder.
            return Result<SupplierDto>.Failure(SupplierRules.DuplicateName());
        }

        return Result<SupplierDto>.Success(SupplierRules.ToDto(supplier, SupplierPosition.Empty));
    }
}

public sealed class UpdateSupplierCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IReadRepository<Tenant> tenants,
    IRepository<Supplier> suppliers,
    ISender sender,
    TimeProvider timeProvider)
    : IRequestHandler<UpdateSupplierCommand, Result<SupplierDto>>
{
    public async ValueTask<Result<SupplierDto>> Handle(UpdateSupplierCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result<SupplierDto>.Failure(actor.Error);
        var tenantId = actor.Value.TenantId;

        var found = await SupplierRules.FindAsync(suppliers, tenantId, request.Id, ct);
        if (!found.IsSuccess)
            return Result<SupplierDto>.Failure(found.Error);
        var supplier = found.Value!;

        var updated = supplier.Update(
            request.Name, request.TaxIdentity, request.Phone, request.Email, request.Address, request.Notes, request.IsActive,
            timeProvider.GetUtcNow().UtcDateTime);
        if (!updated.IsSuccess)
            return Result<SupplierDto>.Failure(updated.Error);

        var sameName = await suppliers.FirstOrDefaultAsync(new SupplierByNameKeySpec(tenantId, supplier.NameKey), ct);
        if (sameName is not null && sameName.Id != supplier.Id)
            return Result<SupplierDto>.Failure(SupplierRules.DuplicateName());

        try
        {
            await suppliers.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<SupplierDto>.Failure(SupplierRules.DuplicateName());
        }

        return await sender.Send(new GetSupplierByIdQuery(supplier.Id), ct);
    }
}

public sealed class CreateSupplierBillCommandHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClientContext clientContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Tenant> tenants,
    IRepository<Supplier> suppliers,
    IRepository<SupplierBill> bills,
    SupplierReaders readers,
    ITransactionLock locks,
    TimeProvider timeProvider)
    : IRequestHandler<CreateSupplierBillCommand, Result<SupplierBillDto>>
{
    public async ValueTask<Result<SupplierBillDto>> Handle(CreateSupplierBillCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result<SupplierBillDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var scope = await CashRegisterRules.ResolveClinicAsync(
            tenantContext, clinicContext, scopeResolver, request.BillDate, request.BillDate, request.ClinicId, "SupplierBills", ct);
        if (!scope.IsSuccess)
            return Result<SupplierBillDto>.Failure(scope.Error);

        var supplier = await SupplierRules.FindAsync(suppliers, tenantId, request.SupplierId, ct);
        if (!supplier.IsSuccess)
            return Result<SupplierBillDto>.Failure(supplier.Error);

        if (request.RequestId is { } requestId)
        {
            // Aynı isteğin tekrarı ikinci borç yazmaz; aynı anda gelen iki tekrar tedarikçi kilidinde sıraya girer.
            await SupplierRules.LockAsync(locks, tenantId, supplier.Value!.Id, ct);
            var existing = await bills.FirstOrDefaultAsync(new SupplierBillByRequestIdSpec(tenantId, requestId), ct);
            if (existing is not null)
            {
                return IsSameRequest(existing, request, scope.Value!.ClinicId!.Value)
                    ? Result<SupplierBillDto>.Success(await SupplierBillDtos.LoadAsync(readers, existing, ct))
                    : Result<SupplierBillDto>.Failure("SupplierBills.RequestIdConflict", "Bu alış daha önce farklı bilgilerle kaydedilmiş; ekstreyi yenileyip kontrol edin.");
            }
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var created = SupplierBill.Create(
            supplier.Value!, scope.Value!.ClinicId!.Value, request.BillDate, OperationDayBounds.ToLocalDate(nowUtc), request.DueDate,
            request.Amount, request.DocumentNumber, request.Description, SupplierBillSource.Manual, request.RequestId, userId, nowUtc);
        if (!created.IsSuccess)
            return Result<SupplierBillDto>.Failure(created.Error);

        await bills.AddAsync(created.Value!, ct);
        await bills.SaveChangesAsync(ct);
        return Result<SupplierBillDto>.Success(await SupplierBillDtos.LoadAsync(readers, created.Value!, ct));
    }

    private static bool IsSameRequest(SupplierBill existing, CreateSupplierBillCommand request, Guid clinicId)
        => existing.Source == SupplierBillSource.Manual && existing.SupplierId == request.SupplierId && existing.ClinicId == clinicId
           && existing.BillDate == request.BillDate && existing.Amount == request.Amount;
}

public sealed class VoidSupplierBillCommandHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClientContext clientContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Tenant> tenants,
    IRepository<SupplierBill> bills,
    IReadRepository<Expense> expenses,
    ITransactionLock locks,
    TimeProvider timeProvider)
    : IRequestHandler<VoidSupplierBillCommand, Result>
{
    public async ValueTask<Result> Handle(VoidSupplierBillCommand request, CancellationToken ct)
    {
        var actor = await FinanceCorrectionActor.ResolveAsync(tenantContext, clientContext, tenants, ct);
        if (!actor.IsSuccess)
            return Result.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        var bill = await bills.FirstOrDefaultAsync(new SupplierBillByIdSpec(tenantId, request.Id), ct);
        if (bill is null || (clinicContext.ClinicId is { } contextClinicId && bill.ClinicId != contextClinicId)
            || !(await scopeResolver.ResolveAsync(tenantId, bill.ClinicId, ct)).IsSuccess)
        {
            return Result.Failure("SupplierBills.NotFound", "Alış bulunamadı.");
        }

        await SupplierRules.LockAsync(locks, tenantId, bill.SupplierId, ct);
        var voided = bill.Void(userId, request.Reason, timeProvider.GetUtcNow().UtcDateTime);
        if (!voided.IsSuccess)
            return voided;

        // Alış iptal edilince kliniğin ödemeleri kalan alışları aşamaz (borç eksiye düşmez); önce fazla kalan ödeme iptal edilir.
        var balance = await SupplierRules.ClinicBalanceAsync(bills, expenses, tenantId, bill.SupplierId, bill.ClinicId, ct);
        if (balance - bill.Amount < 0m)
        {
            return Result.Failure(
                "SupplierBills.VoidBlockedByPayments",
                "Bu alışın ödemesi yapılmış; alışı iptal etmeden önce ilgili ödemeyi (gideri) iptal edin.");
        }

        try
        {
            await bills.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure("SupplierBills.ConcurrencyConflict", "Alış eşzamanlı olarak değişti; yeniden okunup işlem tekrarlanmalı.");
        }

        return Result.Success();
    }
}

/// <summary>Alış satırını DTO'ya çevirir (kalan tutar ve kaydeden adı ile).</summary>
internal static class SupplierBillDtos
{
    public static async Task<SupplierBillDto> LoadAsync(SupplierReaders readers, SupplierBill bill, CancellationToken ct)
    {
        var entries = await SupplierRules.LoadEntriesAsync(readers.Bills, readers.Expenses, bill.TenantId, bill.SupplierId, null, null, ct);
        var open = SupplierLedger.OpenAmounts(entries).GetValueOrDefault(bill.Id);
        var user = (await readers.Users.ListAsync(new CashCountUsersSpec([bill.CreatedByUserId]), ct)).FirstOrDefault();
        return new SupplierBillDto(
            bill.Id, bill.SupplierId, bill.ClinicId, bill.BillDate, bill.DueDate, bill.Amount, bill.Currency, bill.DocumentNumber,
            bill.Description, bill.Source, bill.IsVoided ? 0m : open, bill.CreatedByUserId,
            user is null ? null : UserDisplayName.Resolve(user.DisplayName, user.Email), bill.CreatedAtUtc, bill.IsVoided, bill.VoidedAtUtc,
            bill.VoidReason);
    }
}
