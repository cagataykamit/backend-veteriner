using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Reports.OverdueCharges;

/// <summary>Bir müşterinin vadesi geçmiş açık ücretleri (M7, <see cref="Charge.OverdueOn"/>); gecikme en eski vadeye göredir.</summary>
public sealed record OverdueChargeItemDto(
    Guid ClientId,
    string ClientName,
    string? Phone,
    decimal OverdueAmount,
    int OverdueChargeCount,
    DateOnly OldestDueDate,
    int DaysOverdue);

/// <param name="TotalCount">Süzgeçlere uyan müşteri sayısı (tüm sayfalar).</param>
/// <param name="TotalOverdueAmount">Süzgeçlere uyan tüm müşterilerin vadesi geçmiş toplamı (yalnız sayfa değil).</param>
public sealed record OverdueChargesReportResultDto(
    string Currency,
    int TotalCount,
    decimal TotalOverdueAmount,
    IReadOnlyList<OverdueChargeItemDto> Items);

/// <summary>
/// Müşteri bazlı vadesi geçmiş borç okuyucusu (Command DB). JSON rapor ve dışa aktarmalar aynı çağrıyı kullanır.
/// Sıra: en eski vade, vadesi geçen tutar (azalan), ad, kimlik.
/// </summary>
public interface IOverdueChargesReportReader
{
    Task<OverdueChargesReadResult> ReadAsync(OverdueChargesReadRequest request, CancellationToken ct = default);
}

/// <param name="Today">İstanbul takvimine göre bugün; vade bundan önceyse gecikmiştir.</param>
/// <param name="LatestDueDate">Yalnız en eski vadesi bu güne eşit ya da önce olan müşteriler (en az gecikme süzgeci).</param>
public sealed record OverdueChargesReadRequest(
    Guid TenantId,
    Guid? ClinicId,
    IReadOnlyCollection<Guid>? AccessibleClinicIds,
    DateOnly Today,
    DateOnly LatestDueDate,
    DailySearchTerm? Search,
    int Skip,
    int Take);

public sealed record OverdueChargesReadResult(int TotalCount, decimal TotalOverdueAmount, IReadOnlyList<OverdueChargeItemDto> Items);

public static class OverdueChargesReportConstants
{
    public const int MaxPageSize = ReportsSharedLimits.MaxPageSize;
    public const int DefaultPageSize = 50;
    public const int MaxMinDaysOverdue = 3650;
}

/// <summary>Dışa aktarma sütunları, dosya adı ve PDF başlığı (CSV, XLSX ve PDF tek tanımdan).</summary>
internal static class OverdueChargesReportExport
{
    public static readonly RegisterExportSpec<OverdueChargeItemDto> Spec = new(
        [
            RegisterColumn<OverdueChargeItemDto>.Text(null, "Müşteri", r => r.ClientName),
            RegisterColumn<OverdueChargeItemDto>.Text(null, "Telefon", r => r.Phone),
            RegisterColumn<OverdueChargeItemDto>.Money(null, "Vadesi Geçen Tutar", r => r.OverdueAmount),
            RegisterColumn<OverdueChargeItemDto>.Text(null, "Para Birimi", _ => Charge.DefaultCurrency),
            RegisterColumn<OverdueChargeItemDto>.Number(null, "Vadesi Geçen Ücret Sayısı", r => r.OverdueChargeCount),
            RegisterColumn<OverdueChargeItemDto>.CalendarDate(null, "En Eski Vade", r => r.OldestDueDate),
            RegisterColumn<OverdueChargeItemDto>.Number(null, "Gecikme (Gün)", r => r.DaysOverdue),
        ],
        SheetName: "VadesiGecen",
        FileBaseName: "vadesi-gecen-borclar",
        Title: "Vadesi Geçen Borçlar");
}

/// <summary>Doğrulanmış ve klinik kapsamı çözülmüş süzgeç; JSON ve dışa aktarma tek yerden okur.</summary>
internal sealed record OverdueChargesReportFilter(
    Guid TenantId,
    Guid? ClinicId,
    IReadOnlyCollection<Guid>? AccessibleClinicIds,
    DateOnly Today,
    int MinDaysOverdue,
    DailySearchTerm? Search)
{
    public OverdueChargesReadRequest ToReadRequest(int skip, int take)
        => new(TenantId, ClinicId, AccessibleClinicIds, Today, Today.AddDays(-MinDaysOverdue), Search, skip, take);

    public static async Task<Result<OverdueChargesReportFilter>> ResolveAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid? requestClinicId,
        int? minDaysOverdue,
        string? search,
        DateOnly today,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
        {
            return Result<OverdueChargesReportFilter>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (minDaysOverdue is < 1 or > OverdueChargesReportConstants.MaxMinDaysOverdue)
        {
            return Result<OverdueChargesReportFilter>.Failure(
                "OverdueCharges.MinDaysOverdueInvalid",
                $"En az gecikme 1 ile {OverdueChargesReportConstants.MaxMinDaysOverdue} gün arasında olmalıdır.");
        }

        if (ClinicContextRule.Conflicts(requestClinicId, clinicContext.ClinicId))
            return Result<OverdueChargesReportFilter>.Failure(ClinicContextRule.Mismatch("OverdueCharges"));

        var scopeResult = await scopeResolver.ResolveAsync(tenantId, requestClinicId ?? clinicContext.ClinicId, ct);
        if (!scopeResult.IsSuccess)
            return Result<OverdueChargesReportFilter>.Failure(scopeResult.Error);

        var scope = scopeResult.Value!;
        return Result<OverdueChargesReportFilter>.Success(new OverdueChargesReportFilter(
            tenantId, scope.SingleClinicId, scope.AccessibleClinicIds, today, minDaysOverdue ?? 1, DailySearchTerm.Create(search)));
    }
}
