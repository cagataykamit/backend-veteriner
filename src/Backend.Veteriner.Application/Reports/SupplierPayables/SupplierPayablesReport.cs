using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Suppliers;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.CashCounts;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Reports.SupplierPayables;

/// <summary>Bir tedarikçiye bugünkü borcumuz (M5). Gecikme vadesi geçmiş en eski alışa göredir; vadesi geçen yoksa null.</summary>
public sealed record SupplierPayableItemDto(
    Guid SupplierId,
    string SupplierName,
    string? Phone,
    decimal Balance,
    decimal OverdueAmount,
    DateOnly? OldestOverdueDueDate,
    int? DaysOverdue,
    DateOnly? NextDueDate,
    DateOnly? LastMovementDate);

/// <param name="TotalCount">Süzgeçlere uyan tedarikçi sayısı (tüm sayfalar).</param>
/// <param name="TotalBalance">Süzgeçlere uyan tüm tedarikçilere borç toplamı (yalnız sayfa değil).</param>
/// <param name="TotalOverdueAmount">Aynı kümede vadesi geçen borç toplamı.</param>
public sealed record SupplierPayablesReportResultDto(
    string Currency,
    int TotalCount,
    decimal TotalBalance,
    decimal TotalOverdueAmount,
    IReadOnlyList<SupplierPayableItemDto> Items);

/// <summary>Tedarikçi borçları (anlık durum, tarih parametresi yok): borcu olan tedarikçiler. <c>OnlyOverdue</c> vadesi geçenler.</summary>
public sealed record GetSupplierPayablesReportQuery(Guid? ClinicId, string? Search, bool OnlyOverdue, int Page, int PageSize)
    : IRequest<Result<SupplierPayablesReportResultDto>>;

/// <summary>Aynı süzgeçlerle tüm satırlar seçilen biçimde (CSV, XLSX, PDF); sıralama JSON ile aynı.</summary>
public sealed record ExportSupplierPayablesReportQuery(Guid? ClinicId, string? Search, bool OnlyOverdue, RegisterExportFormat Format)
    : IRequest<Result<RegisterExportResult>>;

/// <summary>Dışa aktarma sütunları, dosya adı ve PDF başlığı (CSV, XLSX ve PDF tek tanımdan).</summary>
internal static class SupplierPayablesReportExport
{
    public static readonly RegisterExportSpec<SupplierPayableItemDto> Spec = new(
        [
            RegisterColumn<SupplierPayableItemDto>.Text(null, "Tedarikçi", r => r.SupplierName),
            RegisterColumn<SupplierPayableItemDto>.Text(null, "Telefon", r => r.Phone),
            RegisterColumn<SupplierPayableItemDto>.Money(null, "Borç", r => r.Balance),
            RegisterColumn<SupplierPayableItemDto>.Money(null, "Vadesi Geçen", r => r.OverdueAmount),
            RegisterColumn<SupplierPayableItemDto>.Text(null, "Para Birimi", _ => CashCount.DefaultCurrency),
            RegisterColumn<SupplierPayableItemDto>.CalendarDate(null, "En Eski Geçmiş Vade", r => r.OldestOverdueDueDate),
            RegisterColumn<SupplierPayableItemDto>.Number(null, "Gecikme (Gün)", r => r.DaysOverdue),
            RegisterColumn<SupplierPayableItemDto>.CalendarDate(null, "Sıradaki Vade", r => r.NextDueDate),
            RegisterColumn<SupplierPayableItemDto>.CalendarDate(null, "Son Hareket", r => r.LastMovementDate),
        ],
        SheetName: "TedarikciBorclari",
        FileBaseName: "tedarikci-borclari",
        Title: "Tedarikçi Borçları");
}

/// <summary>
/// Tedarikçi borçları okuyucusu: tedarikçi listesiyle aynı kapsam ve aynı hesap (<see cref="SupplierLedger"/>). Sıra: vadesi geçen
/// en eski vade (önce), borç (azalan), ad.
/// </summary>
internal static class SupplierPayablesReportReader
{
    public static async Task<Result<IReadOnlyList<SupplierPayableItemDto>>> ReadAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        SupplierReaders readers,
        Guid? clinicId,
        string? search,
        bool onlyOverdue,
        DateOnly today,
        CancellationToken ct)
    {
        var resolved = await SupplierRules.ResolveReadScopeAsync(tenantContext, clinicContext, scopeResolver, clinicId, ct);
        if (!resolved.IsSuccess)
            return Result<IReadOnlyList<SupplierPayableItemDto>>.Failure(resolved.Error);
        var (tenantId, scope) = resolved.Value;

        var entries = (await SupplierRules.LoadEntriesAsync(
                readers.Bills, readers.Expenses, tenantId, null, scope.SingleClinicId, scope.AccessibleClinicIds, ct))
            .ToLookup(e => e.SupplierId);
        var suppliers = await readers.Suppliers.ListAsync(new SuppliersByTenantSpec(tenantId, SupplierStatusFilter.All), ct);

        var items = suppliers
            .Where(s => SupplierRules.Matches(s, search))
            .Select(s => (Supplier: s, Position: SupplierLedger.Position(entries[s.Id].ToList(), today)))
            .Where(x => x.Position.Balance > 0m && (!onlyOverdue || x.Position.OverdueAmount > 0m))
            .Select(x => new SupplierPayableItemDto(
                x.Supplier.Id, x.Supplier.Name, x.Supplier.Phone, x.Position.Balance, x.Position.OverdueAmount,
                x.Position.OldestOverdueDueDate,
                x.Position.OldestOverdueDueDate is { } due ? today.DayNumber - due.DayNumber : null,
                x.Position.NextDueDate, x.Position.LastMovementDate))
            .OrderBy(i => i.OldestOverdueDueDate ?? DateOnly.MaxValue)
            .ThenByDescending(i => i.Balance)
            .ThenBy(i => i.SupplierName, StringComparer.Create(RegisterDisplay.Turkish, ignoreCase: true))
            .ThenBy(i => i.SupplierId)
            .ToList();
        return Result<IReadOnlyList<SupplierPayableItemDto>>.Success(items);
    }
}

public sealed class GetSupplierPayablesReportQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    SupplierReaders readers,
    TimeProvider timeProvider)
    : IRequestHandler<GetSupplierPayablesReportQuery, Result<SupplierPayablesReportResultDto>>
{
    public async ValueTask<Result<SupplierPayablesReportResultDto>> Handle(GetSupplierPayablesReportQuery request, CancellationToken ct)
    {
        var read = await SupplierPayablesReportReader.ReadAsync(
            tenantContext, clinicContext, scopeResolver, readers, request.ClinicId, request.Search, request.OnlyOverdue,
            OperationDayBounds.ToLocalDate(timeProvider.GetUtcNow().UtcDateTime), ct);
        if (!read.IsSuccess)
            return Result<SupplierPayablesReportResultDto>.Failure(read.Error);

        var items = read.Value!;
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, RegisterReportConstants.MaxPageSize);
        return Result<SupplierPayablesReportResultDto>.Success(new SupplierPayablesReportResultDto(
            CashCount.DefaultCurrency,
            items.Count,
            items.Sum(i => i.Balance),
            items.Sum(i => i.OverdueAmount),
            items.Skip((page - 1) * pageSize).Take(pageSize).ToList()));
    }
}

public sealed class ExportSupplierPayablesReportQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    SupplierReaders readers,
    ITrialLimitPolicy trialLimitPolicy,
    TimeProvider timeProvider)
    : IRequestHandler<ExportSupplierPayablesReportQuery, Result<RegisterExportResult>>
{
    public async ValueTask<Result<RegisterExportResult>> Handle(ExportSupplierPayablesReportQuery request, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var read = await SupplierPayablesReportReader.ReadAsync(
            tenantContext, clinicContext, scopeResolver, readers, request.ClinicId, request.Search, request.OnlyOverdue,
            OperationDayBounds.ToLocalDate(utcNow), ct);
        if (!read.IsSuccess)
            return Result<RegisterExportResult>.Failure(read.Error);

        // Satır tavanı kiracıya ve biçime göre (TRIAL-004, REPORT-007); borç raporuyla aynı.
        var tenantId = tenantContext.TenantId!.Value;
        var rowLimit = (await trialLimitPolicy.GetExportRowLimitAsync(tenantId, ct)).ForFormat(request.Format);
        var withinLimit = rowLimit.Ensure(read.Value!.Count, "SupplierPayables.ReportExportTooManyRows");
        if (!withinLimit.IsSuccess)
            return Result<RegisterExportResult>.Failure(withinLimit.Error);

        return Result<RegisterExportResult>.Success(
            RegisterReportRunner.BuildFile(SupplierPayablesReportExport.Spec, read.Value!, request.Format, from: null, to: null, utcNow));
    }
}
