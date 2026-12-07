using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Reports.OverdueCharges;

/// <summary>Vadesi geçen borçlar (M7): anlık durum, tarih parametresi yok. <c>MinDaysOverdue</c> boşsa 1.</summary>
public sealed record GetOverdueChargesReportQuery(
    Guid? ClinicId,
    int? MinDaysOverdue,
    string? Search,
    int Page,
    int PageSize) : IRequest<Result<OverdueChargesReportResultDto>>;

/// <summary>Aynı süzgeçlerle tüm satırlar seçilen biçimde (CSV, XLSX, PDF); sıralama JSON ile aynı.</summary>
public sealed record ExportOverdueChargesReportQuery(
    Guid? ClinicId,
    int? MinDaysOverdue,
    string? Search,
    RegisterExportFormat Format) : IRequest<Result<RegisterExportResult>>;

public sealed class GetOverdueChargesReportQueryHandler
    : IRequestHandler<GetOverdueChargesReportQuery, Result<OverdueChargesReportResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IOverdueChargesReportReader _reader;
    private readonly TimeProvider _timeProvider;

    public GetOverdueChargesReportQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IOverdueChargesReportReader reader,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<OverdueChargesReportResultDto>> Handle(GetOverdueChargesReportQuery request, CancellationToken ct)
    {
        var filter = await OverdueChargesReportFilter.ResolveAsync(
            _tenantContext, _clinicContext, _clinicScopeResolver, request.ClinicId, request.MinDaysOverdue, request.Search,
            OperationDayBounds.ToLocalDate(_timeProvider.GetUtcNow().UtcDateTime), ct);
        if (!filter.IsSuccess)
            return Result<OverdueChargesReportResultDto>.Failure(filter.Error);

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, OverdueChargesReportConstants.MaxPageSize);
        var read = await _reader.ReadAsync(filter.Value!.ToReadRequest((page - 1) * pageSize, pageSize), ct);

        return Result<OverdueChargesReportResultDto>.Success(
            new OverdueChargesReportResultDto(Charge.DefaultCurrency, read.TotalCount, read.TotalOverdueAmount, read.Items));
    }
}

public sealed class ExportOverdueChargesReportQueryHandler
    : IRequestHandler<ExportOverdueChargesReportQuery, Result<RegisterExportResult>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IOverdueChargesReportReader _reader;
    private readonly ITrialLimitPolicy _trialLimitPolicy;
    private readonly TimeProvider _timeProvider;

    public ExportOverdueChargesReportQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IOverdueChargesReportReader reader,
        ITrialLimitPolicy trialLimitPolicy,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _reader = reader;
        _trialLimitPolicy = trialLimitPolicy;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<RegisterExportResult>> Handle(ExportOverdueChargesReportQuery request, CancellationToken ct)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var filter = await OverdueChargesReportFilter.ResolveAsync(
            _tenantContext, _clinicContext, _clinicScopeResolver, request.ClinicId, request.MinDaysOverdue, request.Search,
            OperationDayBounds.ToLocalDate(utcNow), ct);
        if (!filter.IsSuccess)
            return Result<RegisterExportResult>.Failure(filter.Error);

        // Satır tavanı kiracıya ve biçime göre (TRIAL-004, REPORT-007); borç raporuyla aynı.
        var rowLimit = (await _trialLimitPolicy.GetExportRowLimitAsync(filter.Value!.TenantId, ct)).ForFormat(request.Format);
        var read = await _reader.ReadAsync(filter.Value.ToReadRequest(0, rowLimit.MaxRows), ct);

        var withinLimit = rowLimit.Ensure(read.TotalCount, "OverdueCharges.ReportExportTooManyRows");
        if (!withinLimit.IsSuccess)
            return Result<RegisterExportResult>.Failure(withinLimit.Error);

        return Result<RegisterExportResult>.Success(
            RegisterReportRunner.BuildFile(OverdueChargesReportExport.Spec, read.Items, request.Format, from: null, to: null, utcNow));
    }
}
