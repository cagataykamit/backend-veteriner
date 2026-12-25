using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Messaging;

public static class MessagingErrors
{
    public static readonly Error NotFound = new("Messaging.NotFound", "Konuşma bulunamadı.");

    public static readonly Error Disabled = new("Messaging.Disabled", "Bu klinikte mesajlaşma şu an kapalı.");

    public static readonly Error ClientNotOnPortal = new(
        "Messaging.ClientNotOnPortal", "Müşterinin bu klinikte açık portal hesabı yok; mesaj göndermek için önce portala davet edin.");

    public static readonly Error AnotherConversationOpen = new(
        "Messaging.AnotherConversationOpen", "Bu hasta için açık bir konuşma var; yazışmaya oradan devam edin.");

    public static readonly Error RequestIdConflict = new("Messaging.RequestIdConflict", "Bu istek kimliği başka bir mesajda kullanılmış.");

    public static readonly Error TooManyMessages = new(
        "Messaging.TooManyMessages", "Kısa sürede çok fazla mesaj gönderdiniz. Biraz sonra yeniden deneyin.");

    public static readonly Error ConcurrencyConflict = new(
        "Messaging.ConcurrencyConflict", "Konuşma bu sırada değişti; yenileyip yeniden deneyin.");
}

/// <summary>Panel isteğinin kapsamı: kiracı, aktif klinik (atama denetlenmiş) ve kullanıcı.</summary>
public sealed record MessagingStaffScope(Guid TenantId, Guid ClinicId, Guid UserId);

/// <summary>Panel mesajlaşma uçlarının ortak kapsamı: aktif klinik zorunludur ve kullanıcının kliniğe erişimi her istekte denetlenir.</summary>
public sealed class MessagingStaffAccess(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver)
{
    public async Task<Result<MessagingStaffScope>> ResolveAsync(CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result<MessagingStaffScope>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        if (clientContext.UserId is not { } userId)
            return Result<MessagingStaffScope>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");
        if (clinicContext.ClinicId is not { } clinicId)
            return Result<MessagingStaffScope>.Failure("Messaging.ClinicScopeRequired", "Mesajlar için aktif klinik seçili olmalıdır.");

        var scope = await scopeResolver.ResolveAsync(tenantId, clinicId, ct);
        return scope.IsSuccess
            ? Result<MessagingStaffScope>.Success(new MessagingStaffScope(tenantId, clinicId, userId))
            : Result<MessagingStaffScope>.Failure(scope.Error);
    }
}

/// <summary>Mesajlaşmanın açık olup olmadığı (tek yer): klinik anahtarı, kliniğin portalı ve paketi; hasta sahibi için ayrıca abonelik.</summary>
public sealed class MessagingAvailability(
    IReadRepository<ClinicMessagingSettings> settings,
    ClinicPortalGate clinicPortal,
    TenantPlanFeatureEvaluator planFeatures,
    TenantSubscriptionEffectiveWriteEvaluator subscription,
    IReadRepository<OwnerAccountClientLink> links,
    IReadRepository<OwnerAccount> accounts)
{
    public async Task<bool> IsOpenAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
        => ClinicMessagingSettings.IsOpen(await SettingsAsync(tenantId, clinicId, ct)) && await IsPortalOpenAsync(tenantId, clinicId, ct);

    /// <summary>Kliniğin hasta sahibi portalı açık ve paketinde var; değilse mesaj hasta sahibine ulaşamaz.</summary>
    public async Task<bool> IsPortalOpenAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
        => await clinicPortal.IsEnabledAsync(tenantId, clinicId, ct)
           && await planFeatures.IsAllowedAsync(tenantId, PlanFeature.OwnerPortal, ct);

    /// <summary>Hasta sahibi yazabilir mi: abonelik salt okunurken klinik yanıtlayamayacağı için o da yazamaz.</summary>
    public async Task<bool> CanOwnerWriteAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
        => await IsOpenAsync(tenantId, clinicId, ct) && (await subscription.EnsureWriteAllowedAsync(tenantId, ct)).IsSuccess;

    /// <summary>Müşterinin bu klinikteki açık bağının etkin portal hesabı; yoksa <c>null</c> (klinik yazamaz).</summary>
    public async Task<OwnerAccount?> FindOwnerAccountAsync(Guid tenantId, Guid clinicId, Guid clientId, CancellationToken ct)
    {
        var link = await links.FirstOrDefaultAsync(new ActiveOwnerAccountClientLinkByClientSpec(tenantId, clientId), ct);
        if (link is null || link.ClinicId != clinicId)
            return null;

        var account = await accounts.FirstOrDefaultAsync(new OwnerAccountByIdSpec(link.OwnerAccountId), ct);
        return account is { IsActive: true } ? account : null;
    }

    public Task<ClinicMessagingSettings?> SettingsAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
        => settings.FirstOrDefaultAsync(new ClinicMessagingSettingsByClinicSpec(tenantId, clinicId), ct);
}

public sealed class ClinicMessagingSettingsByClinicSpec : Specification<ClinicMessagingSettings>
{
    public ClinicMessagingSettingsByClinicSpec(Guid tenantId, Guid clinicId)
        => Query.Where(s => s.TenantId == tenantId && s.ClinicId == clinicId);
}
