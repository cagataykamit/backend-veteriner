using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Reports.Access;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Reports.DailyTransactions.Queries;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Suppliers;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Reports.AccountantPackage;

/// <summary>
/// GET /api/v1/reports/accountant-package/export-xlsx (M6; docs/ACCOUNTANT_PACKAGE_API_CONTRACT.md): tek klinik, dönemin e-belgeleri,
/// tahsilatları, giderleri ve kasa/banka hareketleri tek Excel dosyasında. Her bölüm kendi okuma iznine bağlı.
/// </summary>
public sealed record ExportAccountantPackageQuery(DateOnly From, DateOnly To, Guid? ClinicId) : IRequest<Result<RegisterExportResult>>;

/// <summary>
/// Dönemde kesilmiş (sonra iptal edilmiş ya da reddedilmiş olsa da) canlı ortam belgeleri; kesilme zamanı sıralı. Taslak, gönderiliyor,
/// hatalı ve vazgeçilen belge kesilmemiştir; test ortamı belgesi gerçek değildir.
/// </summary>
public sealed class EDocumentsIssuedInRangeSpec : Specification<EDocument>
{
    public EDocumentsIssuedInRangeSpec(Guid tenantId, Guid clinicId, DateTime fromUtc, DateTime toUtcExclusive, bool withLines)
    {
        Query.AsNoTracking();
        Query.Where(d => d.TenantId == tenantId && d.ClinicId == clinicId
                         && d.Environment == EDocumentEnvironment.Live
                         && d.IssuedAtUtc >= fromUtc && d.IssuedAtUtc < toUtcExclusive
                         && (d.Status == EDocumentStatus.Issued || d.Status == EDocumentStatus.CancelRequested
                             || d.Status == EDocumentStatus.CancelRejected || d.Status == EDocumentStatus.Cancelled
                             || d.Status == EDocumentStatus.RejectedByBuyer));
        if (withLines)
            Query.Include(d => d.Lines);
        Query.OrderBy(d => d.IssuedAtUtc).ThenBy(d => d.DocumentNumber).ThenBy(d => d.Id);
    }
}

/// <summary>Dökümün okuyucuları (DI ile tek parça).</summary>
public sealed class AccountantPackageReaders(
    ICashEventsReader cashEvents,
    IReadRepository<EDocument> documents,
    IReadRepository<Clinic> clinics,
    IReadRepository<Expense> expenses,
    ExpenseReaders expenseReaders,
    SupplierReaders supplierReaders)
{
    public ICashEventsReader CashEvents { get; } = cashEvents;
    public IReadRepository<EDocument> Documents { get; } = documents;
    public IReadRepository<Clinic> Clinics { get; } = clinics;
    public IReadRepository<Expense> Expenses { get; } = expenses;
    public ExpenseReaders ExpenseReaders { get; } = expenseReaders;
    public SupplierReaders SupplierReaders { get; } = supplierReaders;
}

public sealed class ExportAccountantPackageQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    ICurrentUserPermissionChecker permissions,
    ITrialLimitPolicy trialLimitPolicy,
    TimeProvider timeProvider,
    AccountantPackageReaders readers)
    : IRequestHandler<ExportAccountantPackageQuery, Result<RegisterExportResult>>
{
    private const string TooManyRowsCode = "AccountantPackage.TooManyRows";

    public async ValueTask<Result<RegisterExportResult>> Handle(ExportAccountantPackageQuery request, CancellationToken ct)
    {
        var scope = await CashRegisterRules.ResolveClinicAsync(
            tenantContext, clinicContext, scopeResolver, request.From, request.To, request.ClinicId, "AccountantPackage", ct);
        if (!scope.IsSuccess)
            return Result<RegisterExportResult>.Failure(scope.Error);
        var filter = scope.Value!;
        var tenantId = filter.TenantId;
        var clinicId = filter.ClinicId!.Value;
        var rowLimit = (await trialLimitPolicy.GetExportRowLimitAsync(tenantId, ct)).ForFormat(RegisterExportFormat.Xlsx);

        IReadOnlyList<AccountantEDocumentRow>? documents = null;
        if (permissions.HasPermission(PermissionCatalog.EDocuments.Read))
        {
            var count = await readers.Documents.CountAsync(
                new EDocumentsIssuedInRangeSpec(tenantId, clinicId, filter.FromUtc, filter.ToUtcExclusive, withLines: false), ct);
            var within = rowLimit.Ensure(count, TooManyRowsCode);
            if (!within.IsSuccess)
                return Result<RegisterExportResult>.Failure(within.Error);
            documents = (await readers.Documents.ListAsync(
                    new EDocumentsIssuedInRangeSpec(tenantId, clinicId, filter.FromUtc, filter.ToUtcExclusive, withLines: true), ct))
                .Select(AccountantEDocumentRow.From)
                .ToList();
        }

        AccountantCollections? collections = null;
        if (FinanceReportAccess.CanSeeCollections(permissions))
        {
            var loaded = await LoadCollectionsAsync(filter, request.From, request.To, rowLimit, ct);
            if (!loaded.IsSuccess)
                return Result<RegisterExportResult>.Failure(loaded.Error);
            collections = loaded.Value;
        }

        IReadOnlyList<ExpenseDto>? expenses = null;
        if (permissions.HasPermission(PermissionCatalog.Expenses.Read))
        {
            var loaded = await LoadExpensesAsync(tenantId, clinicId, request.From, request.To, rowLimit, ct);
            if (!loaded.IsSuccess)
                return Result<RegisterExportResult>.Failure(loaded.Error);
            expenses = loaded.Value;
        }

        IReadOnlyList<AccountantSupplierRow>? suppliers = null;
        if (permissions.HasPermission(PermissionCatalog.Expenses.Read))
            suppliers = await LoadSuppliersAsync(tenantId, clinicId, request.From, request.To, ct);

        AccountantCash? cash = null;
        if (permissions.HasPermission(PermissionCatalog.CashRegisters.Read))
        {
            var loaded = await LoadCashAsync(tenantId, clinicId, request.From, request.To, rowLimit, ct);
            if (!loaded.IsSuccess)
                return Result<RegisterExportResult>.Failure(loaded.Error);
            cash = loaded.Value;
        }

        var clinic = await readers.Clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct);
        var data = new AccountantPackageData(
            clinic?.Name ?? string.Empty, request.From, request.To, timeProvider.GetUtcNow().UtcDateTime, documents, collections, expenses, cash, suppliers);
        return Result<RegisterExportResult>.Success(
            new RegisterExportResult(AccountantPackageWorkbook.Write(data), AccountantPackageWorkbook.FileName(request.From, request.To)));
    }

    /// <summary>Kasa özetiyle aynı olaylar ve hesap kuralı (kasası boş nakit Ana kasanın).</summary>
    private async Task<Result<AccountantCollections>> LoadCollectionsAsync(
        FinanceEventFilter filter, DateOnly from, DateOnly to, ExportRowLimit rowLimit, CancellationToken ct)
    {
        var events = await readers.CashEvents.ReadAsync(filter, CashSummaryLoader.MaxEvents, ct);
        if (events.Count > CashSummaryLoader.MaxEvents)
            return Result<AccountantCollections>.Failure(TooManyRowsCode, "Tahsilatlar çok fazla satır içeriyor; tarih aralığını daraltın.");
        var within = rowLimit.Ensure(events.Count, TooManyRowsCode);
        if (!within.IsSuccess)
            return Result<AccountantCollections>.Failure(within.Error);

        var clinicId = filter.ClinicId!.Value;
        var accounts = await CashRegisterRules.LoadForPaymentsAsync(
            readers.ExpenseReaders.Registers, filter.TenantId, events.Select(e => (e.PaymentId, clinicId, e.PaymentMethod, e.CashRegisterId)), ct);
        var rows = events
            .OrderBy(e => e.OccurredAtUtc).ThenBy(e => e.PaymentId)
            .Select(e => AccountantCollectionRow.From(e, accounts.GetValueOrDefault(e.PaymentId)?.Name))
            .ToList();
        return Result<AccountantCollections>.Success(new AccountantCollections(CashSummaryBuilder.Build(from, to, events), rows));
    }

    /// <summary>Gider listesiyle aynı satırlar (iptal edilenler hariç), gün ve kayıt zamanı artan.</summary>
    private async Task<Result<IReadOnlyList<ExpenseDto>>> LoadExpensesAsync(
        Guid tenantId, Guid clinicId, DateOnly from, DateOnly to, ExportRowLimit rowLimit, CancellationToken ct)
    {
        var expenseFilter = new ExpenseListFilter(tenantId, clinicId, from, to, null, null, IncludeVoided: false);
        var within = rowLimit.Ensure(await readers.Expenses.CountAsync(new ExpensesFilteredSpec(expenseFilter), ct), TooManyRowsCode);
        if (!within.IsSuccess)
            return Result<IReadOnlyList<ExpenseDto>>.Failure(within.Error);

        var rows = await readers.Expenses.ListAsync(new ExpensesFilteredSpec(expenseFilter), ct);
        var names = await ExpenseNames.LoadAsync(readers.ExpenseReaders, tenantId, rows, ct);
        return Result<IReadOnlyList<ExpenseDto>>.Success(rows.AsEnumerable().Reverse().Select(names.ToDto).ToList());
    }

    /// <summary>
    /// Kliniğin tedarikçi hareketleri (M5): tedarikçi başına devreden borç, dönem alışı, dönem ödemesi ve dönem sonu borcu (tedarikçi
    /// ekstresiyle aynı hesap). Dönemde hareketi olmayan ve borcu sıfır olan tedarikçi yazılmaz.
    /// </summary>
    private async Task<IReadOnlyList<AccountantSupplierRow>> LoadSuppliersAsync(Guid tenantId, Guid clinicId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var r = readers.SupplierReaders;
        var entries = await SupplierRules.LoadEntriesAsync(r.Bills, r.Expenses, tenantId, null, clinicId, null, ct);
        if (entries.Count == 0)
            return [];

        var ids = entries.Select(e => e.SupplierId).Distinct().ToArray();
        var suppliers = (await r.Suppliers.ListAsync(new SuppliersByIdsSpec(tenantId, ids), ct)).ToDictionary(s => s.Id);
        return entries
            .GroupBy(e => e.SupplierId)
            .Select(g => (Supplier: suppliers.GetValueOrDefault(g.Key), Ledger: SupplierLedger.Build(g.ToList(), from, to)))
            .Where(x => x.Ledger.Lines.Count > 0 || x.Ledger.ClosingBalance != 0m)
            .Select(x => new AccountantSupplierRow(
                x.Supplier?.Name ?? "Bilinmiyor", TurkishTaxIdentity.Mask(x.Supplier?.TaxIdentity), x.Ledger.OpeningBalance, x.Ledger.PurchaseTotal,
                x.Ledger.Lines.Count(l => l.Kind == SupplierStatementLineKind.Purchase), x.Ledger.PaymentTotal,
                x.Ledger.Lines.Count(l => l.Kind == SupplierStatementLineKind.Payment), x.Ledger.ClosingBalance))
            .OrderBy(x => x.Name, StringComparer.Create(RegisterDisplay.Turkish, ignoreCase: true))
            .ToList();
    }

    /// <summary>Kasa hareketleri raporu (tüm hesaplar) ve hesap başına devreden/dönem toplamları (kasa raporuyla aynı hesap).</summary>
    private async Task<Result<AccountantCash>> LoadCashAsync(
        Guid tenantId, Guid clinicId, DateOnly from, DateOnly to, ExportRowLimit rowLimit, CancellationToken ct)
    {
        var r = readers.ExpenseReaders;
        var report = await new CashRegisterReportLoader(
                tenantContext, clinicContext, scopeResolver, readers.CashEvents, r.Registers, r.Movements, r.Categories, r.Users)
            .LoadAsync(from, to, clinicId, null, ct);
        if (!report.IsSuccess)
            return Result<AccountantCash>.Failure(report.Error);
        var within = rowLimit.Ensure(report.Value!.Rows.Count, TooManyRowsCode);
        if (!within.IsSuccess)
            return Result<AccountantCash>.Failure(within.Error);

        var registers = (await r.Registers.ListAsync(new CashRegistersByClinicSpec(tenantId, clinicId, includeInactive: true), ct))
            .Select(CashRegisterRules.ToResolved)
            .ToList();
        if (registers.Count == 0)
            registers.Add((await CashRegisterRules.ResolveAsync(r.Registers, tenantId, clinicId, null, ct)).Value!);

        var accounts = new List<AccountantAccountTotals>(registers.Count);
        foreach (var register in registers)
        {
            var opening = await CashRegisterRules.LoadTotalsAsync(readers.CashEvents, r.Movements, tenantId, clinicId, register, null, from.AddDays(-1), ct);
            var period = await CashRegisterRules.LoadTotalsAsync(readers.CashEvents, r.Movements, tenantId, clinicId, register, from, to, ct);
            if (register.Register is { IsActive: false } && opening.NetAmount == 0m && period == CashRegisterTotalsDto.From(0m, []))
                continue;
            accounts.Add(new AccountantAccountTotals(register.Name, opening.NetAmount, period));
        }

        return Result<AccountantCash>.Success(new AccountantCash(report.Value, accounts));
    }
}
