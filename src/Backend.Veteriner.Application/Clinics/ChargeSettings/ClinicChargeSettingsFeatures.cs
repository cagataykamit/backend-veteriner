using Backend.Veteriner.Application.Appointments.Reasons;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Fees;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Clinics.ChargeSettings;

public sealed record ReasonExaminationFeeDto(Guid AppointmentReasonId, Guid ProductId);

/// <summary>Kliniğin muayene ücreti ayarı (ADR-056 K4): varsayılan ücret hizmeti ve randevu nedenine göre ücretler.</summary>
public sealed record ClinicChargeSettingsDto(Guid? DefaultExaminationFeeProductId, IReadOnlyList<ReasonExaminationFeeDto> ReasonFees);

/// <summary>GET /api/v1/clinics/{clinicId}/charge-settings — kayıt yoksa boş ayar (ücret önerilmez).</summary>
public sealed record GetClinicChargeSettingsQuery(Guid ClinicId) : IRequest<Result<ClinicChargeSettingsDto>>;

public sealed class GetClinicChargeSettingsQueryHandler : IRequestHandler<GetClinicChargeSettingsQuery, Result<ClinicChargeSettingsDto>>
{
    private readonly ClinicDefinitionAccess _access;
    private readonly IReadRepository<ClinicChargeSettings> _settings;

    public GetClinicChargeSettingsQueryHandler(ClinicDefinitionAccess access, IReadRepository<ClinicChargeSettings> settings)
    {
        _access = access;
        _settings = settings;
    }

    public async ValueTask<Result<ClinicChargeSettingsDto>> Handle(GetClinicChargeSettingsQuery request, CancellationToken ct)
    {
        var access = await _access.EnsureReadAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<ClinicChargeSettingsDto>.Failure(access.Error);

        var settings = await _settings.FirstOrDefaultAsync(new ClinicChargeSettingsByClinicSpec(access.Value, request.ClinicId, track: false), ct);
        return Result<ClinicChargeSettingsDto>.Success(ClinicChargeSettingsMapping.ToDto(settings));
    }
}

/// <summary>
/// PUT /api/v1/clinics/{clinicId}/charge-settings — <c>Clinics.Update</c>. Ayarın tamamı yazılır. Ürünler kiracının aktif hizmeti, nedenler
/// bu kliniğin nedeni olmalıdır. Sonraki muayenelere uygulanır; mevcut ücret kalemleri değişmez.
/// </summary>
public sealed record UpdateClinicChargeSettingsCommand(
    Guid ClinicId,
    Guid? DefaultExaminationFeeProductId,
    IReadOnlyList<ReasonExaminationFeeDto> ReasonFees)
    : IRequest<Result<ClinicChargeSettingsDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Clinic.ChargeSettings.Update";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

public sealed class UpdateClinicChargeSettingsCommandValidator : AbstractValidator<UpdateClinicChargeSettingsCommand>
{
    public UpdateClinicChargeSettingsCommandValidator()
    {
        RuleFor(x => x.ClinicId).NotEmpty();
        RuleFor(x => x.DefaultExaminationFeeProductId).NotEqual(Guid.Empty).When(x => x.DefaultExaminationFeeProductId.HasValue);
        RuleFor(x => x.ReasonFees).NotNull();
        RuleFor(x => x.ReasonFees.Count).LessThanOrEqualTo(ClinicChargeSettings.MaxReasonFees).When(x => x.ReasonFees is not null);
    }
}

public sealed class UpdateClinicChargeSettingsCommandHandler : IRequestHandler<UpdateClinicChargeSettingsCommand, Result<ClinicChargeSettingsDto>>
{
    private readonly ClinicDefinitionAccess _access;
    private readonly IClientContext _clientContext;
    private readonly IRepository<ClinicChargeSettings> _settings;
    private readonly IReadRepository<Domain.Appointments.AppointmentReason> _reasons;
    private readonly ExaminationFeeService _fees;
    private readonly TimeProvider _timeProvider;

    public UpdateClinicChargeSettingsCommandHandler(
        ClinicDefinitionAccess access,
        IClientContext clientContext,
        IRepository<ClinicChargeSettings> settings,
        IReadRepository<Domain.Appointments.AppointmentReason> reasons,
        ExaminationFeeService fees,
        TimeProvider timeProvider)
    {
        _access = access;
        _clientContext = clientContext;
        _settings = settings;
        _reasons = reasons;
        _fees = fees;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClinicChargeSettingsDto>> Handle(UpdateClinicChargeSettingsCommand request, CancellationToken ct)
    {
        var access = await _access.EnsureWriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<ClinicChargeSettingsDto>.Failure(access.Error);
        var tenantId = access.Value;

        if (_clientContext.UserId is not { } userId)
            return Result<ClinicChargeSettingsDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        foreach (var productId in request.ReasonFees.Select(f => f.ProductId).Append(request.DefaultExaminationFeeProductId ?? Guid.Empty).Distinct())
        {
            if (productId == Guid.Empty)
                continue;
            var service = await _fees.ResolveServiceAsync(tenantId, productId, ct);
            if (!service.IsSuccess)
                return Result<ClinicChargeSettingsDto>.Failure(service.Error);
        }

        var clinicReasonIds = (await _reasons.ListAsync(new AppointmentReasonsByClinicSpec(tenantId, request.ClinicId), ct)).Select(r => r.Id).ToHashSet();
        if (request.ReasonFees.Any(f => !clinicReasonIds.Contains(f.AppointmentReasonId)))
            return Result<ClinicChargeSettingsDto>.Failure("AppointmentReasons.NotFound", "Randevu nedeni bulunamadı.");

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var settings = await _settings.FirstOrDefaultAsync(new ClinicChargeSettingsByClinicSpec(tenantId, request.ClinicId, track: true), ct);
        var isNew = settings is null;
        settings ??= ClinicChargeSettings.Create(tenantId, request.ClinicId, utcNow);

        var replaced = settings.Replace(
            request.DefaultExaminationFeeProductId,
            request.ReasonFees.Select(f => (f.AppointmentReasonId, f.ProductId)).ToList(),
            userId,
            utcNow);
        if (!replaced.IsSuccess)
            return Result<ClinicChargeSettingsDto>.Failure(replaced.Error);

        if (isNew)
            await _settings.AddAsync(settings, ct);
        else
            await _settings.UpdateAsync(settings, ct);
        await _settings.SaveChangesAsync(ct);

        return Result<ClinicChargeSettingsDto>.Success(ClinicChargeSettingsMapping.ToDto(settings));
    }
}

internal static class ClinicChargeSettingsMapping
{
    public static ClinicChargeSettingsDto ToDto(ClinicChargeSettings? settings)
        => settings is null
            ? new ClinicChargeSettingsDto(null, [])
            : new ClinicChargeSettingsDto(
                settings.DefaultExaminationFeeProductId,
                settings.ReasonFees.Select(f => new ReasonExaminationFeeDto(f.AppointmentReasonId, f.ProductId)).ToList());
}
