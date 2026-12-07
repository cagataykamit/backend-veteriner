using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.AccountantPackage;
using Backend.Veteriner.Application.Reports.IncomeExpense;
using Backend.Veteriner.Application.Reports.Performance;
using Backend.Veteriner.Application.Reports.Performance.Breakdowns;
using Backend.Veteriner.Application.Reports.Performance.ClinicsOverview;
using Backend.Veteriner.Application.Reports.Performance.Queries;
using Backend.Veteriner.Application.Reports.Registers;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// İşletme performansı özeti (REPORT-008). Sözleşme: <c>docs/PERFORMANCE_SUMMARY_API_CONTRACT.md</c>. Uç tek izne bağlı değildir;
/// her bölüm ilgili raporun iznine göre dolar ya da <c>null</c> kalır (yeni veri açılmaz).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reports")]
[Produces("application/json")]
[Authorize]
public sealed class PerformanceReportsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public PerformanceReportsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet("performance-summary")]
    [ProducesResponseType(typeof(PerformanceSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetPerformanceSummary(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] bool compare = true,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetPerformanceSummaryQuery(from, to, clinicId, compare), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Gelişmiş raporlar (TIER-004; <c>docs/PERFORMANCE_BREAKDOWNS_API_CONTRACT.md</c>): hekim, satır türü, kalem, tür ve geliş, önceki dönemle.
    /// 403 <c>Subscriptions.FeatureNotInPlan</c>: pakette yok. Bölümler özetle aynı izin kuralıyla dolar.
    /// </summary>
    [HttpGet("performance-breakdowns")]
    [ProducesResponseType(typeof(PerformanceBreakdownsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetPerformanceBreakdowns(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] bool compare = true,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetPerformanceBreakdownsQuery(from, to, clinicId, compare), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Gelir-gider raporu (M2; <c>docs/EXPENSES_API_CONTRACT.md</c> §5): dönemin tahsilatı, gideri ve neti; türe ve yönteme göre gider,
    /// önceki dönemle. Her pakette. Tahsilat, tahsilatı görme yetkisi yoksa <c>null</c>.
    /// </summary>
    [HttpGet("income-expense")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(IncomeExpenseReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetIncomeExpense(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] bool compare = true,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetIncomeExpenseReportQuery(from, to, clinicId, compare), ct)).ToActionResult(this);
    }

    /// <summary>Gelir-gider Excel (önceki dönem ve farkla). Filtreler ekranla aynı.</summary>
    [HttpGet("income-expense/export-xlsx")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> ExportIncomeExpenseXlsx(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] Guid? clinicId = null, CancellationToken ct = default)
        => SendExportAsync(new ExportIncomeExpenseReportQuery(from, to, clinicId, RegisterExportFormat.Xlsx), ReportFileContentTypes.Xlsx, ct);

    /// <summary>Gelir-gider PDF. Filtreler ekranla aynı.</summary>
    [HttpGet("income-expense/export-pdf")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> ExportIncomeExpensePdf(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] Guid? clinicId = null, CancellationToken ct = default)
        => SendExportAsync(new ExportIncomeExpenseReportQuery(from, to, clinicId, RegisterExportFormat.Pdf), ReportFileContentTypes.Pdf, ct);

    /// <summary>
    /// Muhasebeci dökümü (M6; <c>docs/ACCOUNTANT_PACKAGE_API_CONTRACT.md</c>): tek klinik, dönemin e-belgeleri, tahsilatları, giderleri ve
    /// kasa/banka hareketleri tek Excel'de (özet + bölüm sayfaları). Her pakette. Bölüm, okuma izni yoksa dosyaya girmez.
    /// </summary>
    [HttpGet("accountant-package/export-xlsx")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public Task<IActionResult> ExportAccountantPackageXlsx(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] Guid? clinicId = null, CancellationToken ct = default)
        => SendExportAsync(new ExportAccountantPackageQuery(from, to, clinicId), ReportFileContentTypes.Xlsx, ct);

    /// <summary>
    /// Patron ekranı (TIER-007; <c>docs/CLINICS_OVERVIEW_API_CONTRACT.md</c>): erişilebilen tüm aktif şubeler, şube başına ve toplam, önceki dönemle.
    /// Klinik filtresi yoktur; aktif klinik bağlamı kullanılmaz. 403 <c>Subscriptions.FeatureNotInPlan</c>: pakette yok.
    /// </summary>
    [HttpGet("clinics-overview")]
    [ProducesResponseType(typeof(ClinicsOverviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetClinicsOverview(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] bool compare = true,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClinicsOverviewQuery(from, to, compare), ct);
        return result.ToActionResult(this);
    }

    private async Task<IActionResult> SendExportAsync(IRequest<Backend.Veteriner.Domain.Shared.Result<RegisterExportResult>> query, string contentType, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(query, ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var v = result.Value!;
        return File(v.Content, contentType, v.FileDownloadName);
    }
}
