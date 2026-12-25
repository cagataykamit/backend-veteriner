using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Messaging;

/// <param name="IsPortalOpen">Kliniğin portalı açık ve paketinde var; <c>false</c> iken anahtar hasta sahibi tarafında etkisizdir.</param>
public sealed record ClinicMessagingSettingsDto(
    Guid ClinicId, bool IsEnabled, bool AfterHoursNoticeEnabled, bool IsPortalOpen, DateTime? UpdatedAtUtc);

public sealed record GetClinicMessagingSettingsQuery(Guid ClinicId) : IRequest<Result<ClinicMessagingSettingsDto>>;

/// <summary>Mesajlaşmayı açar/kapatır (ADR-060 K1). Kapatınca yazışmalar silinmez; mevcut klinik ayar yetkisiyle (<c>Clinics.Update</c>).</summary>
public sealed record UpdateClinicMessagingSettingsCommand(Guid ClinicId, bool IsEnabled, bool AfterHoursNoticeEnabled)
    : IRequest<Result<ClinicMessagingSettingsDto>>, IAuditableRequest
{
    public string AuditAction => "Messaging.ClinicSettings.Update";
    public string? AuditTarget => $"ClinicId={ClinicId};IsEnabled={IsEnabled}";
}

public sealed class GetClinicMessagingSettingsQueryValidator : AbstractValidator<GetClinicMessagingSettingsQuery>
{
    public GetClinicMessagingSettingsQueryValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

public sealed class UpdateClinicMessagingSettingsCommandValidator : AbstractValidator<UpdateClinicMessagingSettingsCommand>
{
    public UpdateClinicMessagingSettingsCommandValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

public sealed class GetClinicMessagingSettingsQueryHandler(ClinicDefinitionAccess access, MessagingAvailability availability)
    : IRequestHandler<GetClinicMessagingSettingsQuery, Result<ClinicMessagingSettingsDto>>
{
    public async ValueTask<Result<ClinicMessagingSettingsDto>> Handle(GetClinicMessagingSettingsQuery request, CancellationToken ct)
    {
        var tenant = await access.EnsureReadAccessAsync(request.ClinicId, ct);
        if (!tenant.IsSuccess)
            return Result<ClinicMessagingSettingsDto>.Failure(tenant.Error);

        var row = await availability.SettingsAsync(tenant.Value, request.ClinicId, ct);
        return Result<ClinicMessagingSettingsDto>.Success(await ToDtoAsync(availability, tenant.Value, request.ClinicId, row, ct));
    }

    internal static async Task<ClinicMessagingSettingsDto> ToDtoAsync(
        MessagingAvailability availability, Guid tenantId, Guid clinicId, ClinicMessagingSettings? row, CancellationToken ct)
        => new(
            clinicId,
            ClinicMessagingSettings.IsOpen(row),
            ClinicMessagingSettings.ShowsAfterHoursNotice(row),
            await availability.IsPortalOpenAsync(tenantId, clinicId, ct),
            row?.UpdatedAtUtc);
}

public sealed class UpdateClinicMessagingSettingsCommandHandler(
    ClinicDefinitionAccess access,
    IClientContext clientContext,
    MessagingAvailability availability,
    IRepository<ClinicMessagingSettings> settings,
    TimeProvider timeProvider)
    : IRequestHandler<UpdateClinicMessagingSettingsCommand, Result<ClinicMessagingSettingsDto>>
{
    public async ValueTask<Result<ClinicMessagingSettingsDto>> Handle(UpdateClinicMessagingSettingsCommand request, CancellationToken ct)
    {
        var tenant = await access.EnsureWriteAccessAsync(request.ClinicId, ct);
        if (!tenant.IsSuccess)
            return Result<ClinicMessagingSettingsDto>.Failure(tenant.Error);
        if (clientContext.UserId is not { } userId)
            return Result<ClinicMessagingSettingsDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var row = await settings.FirstOrDefaultAsync(new ClinicMessagingSettingsByClinicSpec(tenant.Value, request.ClinicId), ct);
        if (row is null)
        {
            row = ClinicMessagingSettings.Create(tenant.Value, request.ClinicId, utcNow);
            await settings.AddAsync(row, ct);
        }

        row.Update(request.IsEnabled, request.AfterHoursNoticeEnabled, userId, utcNow);
        await settings.SaveChangesAsync(ct);
        return Result<ClinicMessagingSettingsDto>.Success(
            await GetClinicMessagingSettingsQueryHandler.ToDtoAsync(availability, tenant.Value, request.ClinicId, row, ct));
    }
}
