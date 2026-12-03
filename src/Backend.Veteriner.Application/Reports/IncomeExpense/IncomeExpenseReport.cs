using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.Access;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Reports.DailyTransactions.Queries;
using Backend.Veteriner.Application.Reports.Payments;
using Backend.Veteriner.Application.Reports.Performance.Queries;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Reports.IncomeExpense;

/// <summary>Türe göre gider; tutar azalan.</summary>
public sealed record IncomeExpenseCategoryDto(Guid CategoryId, string Name, decimal Amount, int Count);

/// <summary>Ödeme yöntemine göre gider (nakit, kart, havale; üçü de her zaman döner).</summary>
public sealed record IncomeExpenseMethodDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PaymentMethod Method, decimal Amount, int Count);

/// <summary>
/// Dönemin gelir-gideri (M2). <c>CollectedAmount</c>: kasa özetinin net tahsilatı (tahsilat − iptal − kredi iadesi); tahsilatı görme
/// yetkisi yoksa <c>null</c>, o zaman <c>NetAmount</c> da <c>null</c>. <c>NetAmount</c> = tahsilat − gider. İptal edilen gider girmez.
/// </summary>
public sealed record IncomeExpensePeriodDto(
    DateOnly From,
    DateOnly To,
    decimal? CollectedAmount,
    decimal ExpenseAmount,
    int ExpenseCount,
    decimal? NetAmount,
    IReadOnlyList<IncomeExpenseCategoryDto> ByCategory,
    IReadOnlyList<IncomeExpenseMethodDto> ByMethod);

/// <summary>GET /api/v1/reports/income-expense (docs/EXPENSES_API_CONTRACT.md §5).</summary>
public sealed record IncomeExpenseReportDto(string Currency, IncomeExpensePeriodDto Current, IncomeExpensePeriodDto? Previous);

/// <summary>Seçilen dönem ve (<c>Compare</c>) aynı uzunlukta önceki dönem; süzgeç gün sonu raporlarıyla aynı (en çok 366 gün).</summary>
public sealed record GetIncomeExpenseReportQuery(DateOnly From, DateOnly To, Guid? ClinicId, bool Compare)
    : IRequest<Result<IncomeExpenseReportDto>>;

/// <summary>Excel ya da PDF; satırlar ekranla aynı rapordan, önceki dönem ve farkla.</summary>
public sealed record ExportIncomeExpenseReportQuery(DateOnly From, DateOnly To, Guid? ClinicId, RegisterExportFormat Format)
    : IRequest<Result<RegisterExportResult>>;

public sealed record ExpenseReportRow(Guid CategoryId, PaymentMethod Method, decimal Amount);

/// <summary>Dönemin iptal edilmemiş giderleri; klinik verilmezse kullanıcının erişebildiği klinikler.</summary>
public sealed class ExpenseReportRowsSpec : Specification<Expense, ExpenseReportRow>
{
    public ExpenseReportRowsSpec(FinanceEventFilter filter, DateOnly from, DateOnly to)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == filter.TenantId && e.ExpenseDate >= from && e.ExpenseDate <= to && e.VoidedAtUtc == null);
        if (filter.ClinicId is { } clinicId)
            Query.Where(e => e.ClinicId == clinicId);
        else if (filter.AccessibleClinicIds is { } clinicIds)
            Query.Where(e => clinicIds.Contains(e.ClinicId));
        Query.Select(e => new ExpenseReportRow(e.CategoryId, e.Method, e.Amount));
    }
}

/// <summary>
/// Gelir-gider hesabının tek yeri: rapor ucu, dışa aktarma ve işletme performansı bölümü bundan geçer. Tahsilat kasa özetinden
/// (<see cref="CashSummaryLoader"/>) gelir, yeniden hesaplanmaz. Gider yalnız gider kaydıdır; gidere bağlı olmayan kasa çıkışı
/// (bankaya yatırma gibi para aktarımı) gider sayılmaz.
/// </summary>
public sealed class IncomeExpenseLoader(
    ICurrentUserPermissionChecker permissions,
    ICashEventsReader cashEvents,
    IReadRepository<Expense> expenses,
    IReadRepository<CashMovementCategory> categories)
{
    private static readonly PaymentMethod[] Methods = [PaymentMethod.Cash, PaymentMethod.Card, PaymentMethod.Transfer];

    public bool CanSee => permissions.HasPermission(PermissionCatalog.Expenses.Read);

    /// <summary>Tahsilat çağıranın yüklediği kasa özetinden gelir (performans); <c>null</c> ise tahsilat ve net boş kalır.</summary>
    public async Task<IncomeExpensePeriodDto> LoadAsync(
        FinanceEventFilter filter, DateOnly from, DateOnly to, decimal? collectedAmount, CancellationToken ct)
    {
        var rows = await expenses.ListAsync(new ExpenseReportRowsSpec(filter, from, to), ct);
        var categoryIds = rows.Select(r => r.CategoryId).Distinct().ToArray();
        var names = categoryIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await categories.ListAsync(new CashMovementCategoriesByIdsSpec(filter.TenantId, categoryIds), ct)).ToDictionary(c => c.Id, c => c.Name);
        return Build(from, to, collectedAmount, rows, names);
    }

    /// <summary>Tahsilatı da yükler (yetkisi varsa).</summary>
    public async Task<Result<IncomeExpensePeriodDto>> LoadWithCollectionsAsync(
        FinanceEventFilter filter, DateOnly from, DateOnly to, CancellationToken ct)
    {
        decimal? collected = null;
        if (FinanceReportAccess.CanSeeCollections(permissions))
        {
            var summary = await CashSummaryLoader.LoadAsync(cashEvents, filter, from, to, ct);
            if (!summary.IsSuccess)
                return Result<IncomeExpensePeriodDto>.Failure(summary.Error);
            collected = summary.Value!.Totals.NetAmount;
        }

        return Result<IncomeExpensePeriodDto>.Success(await LoadAsync(filter, from, to, collected, ct));
    }

    public static IncomeExpensePeriodDto Build(
        DateOnly from, DateOnly to, decimal? collectedAmount, IReadOnlyList<ExpenseReportRow> rows, IReadOnlyDictionary<Guid, string> categoryNames)
    {
        var expenseAmount = rows.Sum(r => r.Amount);
        var byCategory = rows
            .GroupBy(r => r.CategoryId)
            .Select(g => new IncomeExpenseCategoryDto(g.Key, categoryNames.GetValueOrDefault(g.Key, "Bilinmiyor"), g.Sum(r => r.Amount), g.Count()))
            .OrderByDescending(c => c.Amount)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var byMethod = Methods
            .Select(m => new IncomeExpenseMethodDto(m, rows.Where(r => r.Method == m).Sum(r => r.Amount), rows.Count(r => r.Method == m)))
            .ToList();

        return new IncomeExpensePeriodDto(
            from, to, collectedAmount, expenseAmount, rows.Count, collectedAmount - expenseAmount, byCategory, byMethod);
    }

    public static readonly RegisterExportSpec<IncomeExpenseExportRow> ExportSpec = new(
    [
        RegisterColumn<IncomeExpenseExportRow>.Text(null, "Bölüm", r => r.Section),
        RegisterColumn<IncomeExpenseExportRow>.Text(null, "Kalem", r => r.Name),
        RegisterColumn<IncomeExpenseExportRow>.Money(null, "Bu Dönem", r => r.Current),
        RegisterColumn<IncomeExpenseExportRow>.Money(null, "Önceki Dönem", r => r.Previous),
        RegisterColumn<IncomeExpenseExportRow>.Money(null, "Fark", r => r.Current - r.Previous),
    ],
    "Gelir Gider",
    "gelir-gider-raporu",
    "Gelir-Gider Raporu");

    /// <summary>Özet (tahsilat, gider, net), türe göre ve yönteme göre gider; önceki dönemde olmayan tür de satır alır.</summary>
    public static IReadOnlyList<IncomeExpenseExportRow> ToExportRows(IncomeExpenseReportDto report)
    {
        var current = report.Current;
        var previous = report.Previous;
        var rows = new List<IncomeExpenseExportRow>
        {
            new("Özet", "Tahsilat", current.CollectedAmount, previous?.CollectedAmount),
            new("Özet", "Gider", current.ExpenseAmount, previous?.ExpenseAmount),
            new("Özet", "Net", current.NetAmount, previous?.NetAmount),
        };

        var previousByCategory = previous?.ByCategory.ToDictionary(c => c.CategoryId) ?? new Dictionary<Guid, IncomeExpenseCategoryDto>();
        rows.AddRange(current.ByCategory.Select(c =>
            new IncomeExpenseExportRow("Türe göre gider", c.Name, c.Amount, previousByCategory.GetValueOrDefault(c.CategoryId)?.Amount ?? (previous is null ? null : 0m))));
        rows.AddRange((previous?.ByCategory ?? [])
            .Where(c => current.ByCategory.All(x => x.CategoryId != c.CategoryId))
            .Select(c => new IncomeExpenseExportRow("Türe göre gider", c.Name, 0m, c.Amount)));

        rows.AddRange(current.ByMethod.Select(m => new IncomeExpenseExportRow(
            "Yönteme göre gider", PaymentMethodTurkishDisplay.ToLabel(m.Method), m.Amount, previous?.ByMethod.First(p => p.Method == m.Method).Amount)));
        return rows;
    }
}

public sealed record IncomeExpenseExportRow(string Section, string Name, decimal? Current, decimal? Previous);

public sealed class GetIncomeExpenseReportQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IncomeExpenseLoader loader)
    : IRequestHandler<GetIncomeExpenseReportQuery, Result<IncomeExpenseReportDto>>
{
    public ValueTask<Result<IncomeExpenseReportDto>> Handle(GetIncomeExpenseReportQuery request, CancellationToken ct)
        => new(IncomeExpenseReportRunner.LoadAsync(tenantContext, clinicContext, scopeResolver, loader, request.From, request.To, request.ClinicId, request.Compare, ct));
}

public sealed class ExportIncomeExpenseReportQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IncomeExpenseLoader loader,
    TimeProvider timeProvider)
    : IRequestHandler<ExportIncomeExpenseReportQuery, Result<RegisterExportResult>>
{
    public async ValueTask<Result<RegisterExportResult>> Handle(ExportIncomeExpenseReportQuery request, CancellationToken ct)
    {
        var report = await IncomeExpenseReportRunner.LoadAsync(
            tenantContext, clinicContext, scopeResolver, loader, request.From, request.To, request.ClinicId, true, ct);
        if (!report.IsSuccess)
            return Result<RegisterExportResult>.Failure(report.Error);

        return Result<RegisterExportResult>.Success(RegisterReportRunner.BuildFile(
            IncomeExpenseLoader.ExportSpec, IncomeExpenseLoader.ToExportRows(report.Value!), request.Format, request.From, request.To,
            timeProvider.GetUtcNow().UtcDateTime));
    }
}

internal static class IncomeExpenseReportRunner
{
    public static async Task<Result<IncomeExpenseReportDto>> LoadAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        IncomeExpenseLoader loader,
        DateOnly from,
        DateOnly to,
        Guid? clinicId,
        bool compare,
        CancellationToken ct)
    {
        var current = await LoadPeriodAsync(tenantContext, clinicContext, scopeResolver, loader, from, to, clinicId, ct);
        if (!current.IsSuccess)
            return Result<IncomeExpenseReportDto>.Failure(current.Error);

        IncomeExpensePeriodDto? previous = null;
        if (compare)
        {
            var (previousFrom, previousTo) = GetPerformanceSummaryQueryHandler.PreviousPeriod(from, to);
            var loaded = await LoadPeriodAsync(tenantContext, clinicContext, scopeResolver, loader, previousFrom, previousTo, clinicId, ct);
            if (!loaded.IsSuccess)
                return Result<IncomeExpenseReportDto>.Failure(loaded.Error);
            previous = loaded.Value;
        }

        return Result<IncomeExpenseReportDto>.Success(new IncomeExpenseReportDto("TRY", current.Value!, previous));
    }

    private static async Task<Result<IncomeExpensePeriodDto>> LoadPeriodAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        IncomeExpenseLoader loader,
        DateOnly from,
        DateOnly to,
        Guid? clinicId,
        CancellationToken ct)
    {
        var filter = await DailyTransactionsReportFilter.ResolveAsync(tenantContext, clinicContext, scopeResolver, from, to, clinicId, null, null, null, ct);
        return filter.IsSuccess
            ? await loader.LoadWithCollectionsAsync(filter.Value!, from, to, ct)
            : Result<IncomeExpensePeriodDto>.Failure(filter.Error);
    }
}
