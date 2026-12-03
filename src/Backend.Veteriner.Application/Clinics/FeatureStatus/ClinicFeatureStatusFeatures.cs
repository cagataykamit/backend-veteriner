using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Ai;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.OnlineBooking;
using Backend.Veteriner.Application.ClinicSites;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.EDocuments.Specs;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.Reminders.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.VetFinder;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.ClinicSites;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.VetFinder;
using Backend.Veteriner.Domain.WhatsApp;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Clinics.FeatureStatus;

// Ayarlar kartlarındaki durum etiketleri (docs/CLINIC_FEATURE_STATUS_API_CONTRACT.md). Yalnız okur; her alan özelliğin kendi ayar
// ucunun kullandığı kayıt ve varsayılandan gelir, yeni kural yoktur.

/// <summary>Web sayfasının durumu (sözleşme §3); sıra herkese açık sitenin karar sırasıyla aynıdır (<c>PublicSiteResolver</c>).</summary>
public enum ClinicSiteFeatureState
{
    None,
    Draft,
    TemporarilyClosed,
    ClosedBySubscription,
    Published,
}

public sealed record OnlineBookingFeatureStatusDto(bool IsEnabled);

/// <param name="Slug">Sitenin adresi (<c>/k/{slug}</c>); site kaydı yoksa <c>null</c>. Panel "Siteyi aç" bağlantısını yalnız yayındayken gösterir.</param>
public sealed record ClinicSiteFeatureStatusDto([property: JsonConverter(typeof(JsonStringEnumConverter))] ClinicSiteFeatureState State, string? Slug);

public sealed record VetFinderFeatureStatusDto(bool IsListed);

public sealed record EDocumentFeatureStatusDto([property: JsonConverter(typeof(JsonStringEnumConverter))] EDocumentConnectionStatus Status);

/// <summary>Etkin değerler: anahtar ve e-posta kanalı açık (<see cref="TenantReminderSettings.SendsAppointmentReminders"/>).</summary>
public sealed record RemindersFeatureStatusDto(bool AppointmentRemindersEnabled, bool VaccinationRemindersEnabled);

public sealed record WhatsAppFeatureStatusDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppConnectionStatus Status,
    bool SendingEnabled,
    bool CanSendReminders);

public sealed record AiFeatureStatusDto(bool IsEnabled, bool IsAvailable);

public sealed record OwnerPortalFeatureStatusDto(bool IsEnabled);

/// <param name="Reminders">Kullanıcının <c>Reminders.Read</c> izni yoksa <c>null</c>.</param>
public sealed record ClinicFeatureStatusDto(
    Guid ClinicId,
    OnlineBookingFeatureStatusDto OnlineBooking,
    ClinicSiteFeatureStatusDto ClinicSite,
    VetFinderFeatureStatusDto VetFinder,
    EDocumentFeatureStatusDto EDocument,
    RemindersFeatureStatusDto? Reminders,
    WhatsAppFeatureStatusDto WhatsApp,
    AiFeatureStatusDto Ai,
    OwnerPortalFeatureStatusDto OwnerPortal);

/// <summary>GET /clinics/{clinicId}/feature-status. <c>Clinics.Read</c> ve klinik kapsamı.</summary>
public sealed record GetClinicFeatureStatusQuery(Guid ClinicId) : IRequest<Result<ClinicFeatureStatusDto>>;

public sealed class GetClinicFeatureStatusQueryValidator : AbstractValidator<GetClinicFeatureStatusQuery>
{
    public GetClinicFeatureStatusQueryValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

public sealed class GetClinicFeatureStatusQueryHandler : IRequestHandler<GetClinicFeatureStatusQuery, Result<ClinicFeatureStatusDto>>
{
    private readonly ClinicDefinitionAccess _access;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IReadRepository<ClinicOnlineBookingSettings> _onlineBooking;
    private readonly IReadRepository<ClinicSite> _sites;
    private readonly TenantSubscriptionEffectiveWriteEvaluator _subscription;
    private readonly IReadRepository<ClinicVetFinderListing> _vetFinder;
    private readonly IReadRepository<EDocumentConnection> _eDocument;
    private readonly IReadRepository<TenantReminderSettings> _reminders;
    private readonly IReadRepository<WhatsAppConnection> _whatsApp;
    private readonly AiUsageGuard _ai;
    private readonly IReadRepository<ClinicPortalSettings> _portal;
    private readonly TimeProvider _timeProvider;

    public GetClinicFeatureStatusQueryHandler(
        ClinicDefinitionAccess access,
        ICurrentUserPermissionChecker permissions,
        IReadRepository<ClinicOnlineBookingSettings> onlineBooking,
        IReadRepository<ClinicSite> sites,
        TenantSubscriptionEffectiveWriteEvaluator subscription,
        IReadRepository<ClinicVetFinderListing> vetFinder,
        IReadRepository<EDocumentConnection> eDocument,
        IReadRepository<TenantReminderSettings> reminders,
        IReadRepository<WhatsAppConnection> whatsApp,
        AiUsageGuard ai,
        IReadRepository<ClinicPortalSettings> portal,
        TimeProvider timeProvider)
    {
        _access = access;
        _permissions = permissions;
        _onlineBooking = onlineBooking;
        _sites = sites;
        _subscription = subscription;
        _vetFinder = vetFinder;
        _eDocument = eDocument;
        _reminders = reminders;
        _whatsApp = whatsApp;
        _ai = ai;
        _portal = portal;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClinicFeatureStatusDto>> Handle(GetClinicFeatureStatusQuery request, CancellationToken ct)
    {
        var access = await _access.EnsureReadAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<ClinicFeatureStatusDto>.Failure(access.Error);
        var tenantId = access.Value;
        var clinicId = request.ClinicId;

        var booking = await _onlineBooking.FirstOrDefaultAsync(new ClinicOnlineBookingSettingsByClinicSpec(tenantId, clinicId), ct);
        var listing = await _vetFinder.FirstOrDefaultAsync(new ClinicVetFinderListingByClinicSpec(tenantId, clinicId), ct);
        var eDocument = await _eDocument.FirstOrDefaultAsync(new EDocumentConnectionByClinicSpec(tenantId, clinicId), ct);
        var whatsApp = await _whatsApp.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(tenantId, clinicId), ct);
        var portal = await _portal.FirstOrDefaultAsync(new ClinicPortalSettingsByClinicSpec(tenantId, clinicId), ct);
        var ai = await _ai.GetAvailabilityAsync(tenantId, clinicId, ct);

        return Result<ClinicFeatureStatusDto>.Success(new ClinicFeatureStatusDto(
            clinicId,
            new OnlineBookingFeatureStatusDto(booking?.IsEnabled ?? false),
            await SiteAsync(tenantId, clinicId, ct),
            new VetFinderFeatureStatusDto(listing?.IsListed ?? false),
            new EDocumentFeatureStatusDto(eDocument?.Status ?? EDocumentConnectionStatus.NotConnected),
            await RemindersAsync(tenantId, ct),
            new WhatsAppFeatureStatusDto(
                whatsApp?.Status ?? WhatsAppConnectionStatus.NotConnected,
                whatsApp?.SendingEnabled ?? false,
                whatsApp?.CanSendReminders ?? false),
            new AiFeatureStatusDto(ai.IsClinicEnabled, ai.Blocker is null),
            new OwnerPortalFeatureStatusDto(ClinicPortalSettings.IsEnabledOrDefault(portal))));
    }

    private async Task<ClinicSiteFeatureStatusDto> SiteAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
    {
        var site = await _sites.FirstOrDefaultAsync(new ClinicSiteByClinicUntrackedSpec(tenantId, clinicId), ct);
        return site is null
            ? new ClinicSiteFeatureStatusDto(ClinicSiteFeatureState.None, null)
            : new ClinicSiteFeatureStatusDto(await SiteStateAsync(tenantId, site, ct), site.Slug);
    }

    private async Task<ClinicSiteFeatureState> SiteStateAsync(Guid tenantId, ClinicSite site, CancellationToken ct)
    {
        if (site.PublishedVersionNumber is null)
            return ClinicSiteFeatureState.Draft;
        if (site.IsTemporarilyClosed)
            return ClinicSiteFeatureState.TemporarilyClosed;
        if (!(await _subscription.EnsureWriteAllowedAsync(tenantId, ct)).IsSuccess)
            return ClinicSiteFeatureState.ClosedBySubscription;
        return ClinicSiteFeatureState.Published;
    }

    private async Task<RemindersFeatureStatusDto?> RemindersAsync(Guid tenantId, CancellationToken ct)
    {
        if (!_permissions.HasPermission(PermissionCatalog.Reminders.Read))
            return null;

        var settings = await _reminders.FirstOrDefaultAsync(new TenantReminderSettingsByTenantSpec(tenantId), ct)
                       ?? TenantReminderSettings.CreateDefault(tenantId, _timeProvider.GetUtcNow().UtcDateTime);
        return new RemindersFeatureStatusDto(settings.SendsAppointmentReminders, settings.SendsVaccinationReminders);
    }
}
