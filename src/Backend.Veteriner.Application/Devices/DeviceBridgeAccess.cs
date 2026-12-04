using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Security;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Devices;

/// <summary>
/// Köprü kimlik şeması, başlığı, politika ve claim adları (ADR-059 K3). Personel JWT'si ve dış API şemasından ayrıdır: köprü uçları
/// yalnız bu şemayı, panel uçları yalnız personel JWT'sini doğrular.
/// </summary>
public static class DeviceBridgeAuth
{
    public const string Scheme = "DeviceBridgeKey";
    public const string HeaderName = "X-Bridge-Key";
    public const string Policy = "DeviceBridgeKey";
    public const string PrincipalTypeClaim = "principal_type";
    public const string BridgePrincipalType = "device_bridge";
    public const string BridgeIdClaim = "device_bridge_id";

    /// <summary>Köprü anahtarı biçimi: <c>vtb_</c> + 8 karakter ön ek + <c>_</c> + 43 karakter (dış API anahtarıyla aynı kural).</summary>
    public static readonly PrefixedSecretKey KeyFormat = new("vtb_");
}

/// <summary>Doğrulanmış köprü: kiracı ve klinik yalnız anahtardan gelir.</summary>
public sealed record DeviceBridgeCaller(Guid BridgeId, Guid TenantId, Guid ClinicId);

public static class DeviceBridgeErrors
{
    public static readonly Error KeyMissing = new("DeviceBridges.KeyMissing", $"Köprü anahtarı gerekli ({DeviceBridgeAuth.HeaderName} başlığı).");
    public static readonly Error KeyInvalid = new("DeviceBridges.KeyInvalid", "Köprü anahtarı geçersiz.");
    public static readonly Error Revoked = new("DeviceBridges.Revoked", "Köprü iptal edilmiş.");
    public static readonly Error BearerNotAccepted = new(
        "DeviceBridges.BearerNotAccepted",
        $"Köprü uçları panel oturumu (Authorization başlığı) kabul etmez; yalnız {DeviceBridgeAuth.HeaderName} kullanılır.");
}

public sealed class DeviceBridgeByPrefixSpec : Specification<DeviceBridge>, ISingleResultSpecification<DeviceBridge>
{
    public DeviceBridgeByPrefixSpec(string prefix) => Query.Where(b => b.KeyPrefix == prefix);
}

/// <summary>
/// Köprü erişim kuralı — tek yer (ADR-059 K3, K10). Anahtar ön ekle kiracılar arası bulunur (sistem kapsamı), özet sabit zamanlı
/// karşılaştırılır; geçerliyse isteğin geri kalanı köprünün kiracısına bağlanır ve ADR-040 kiracı filtresi bu kiracıyla çalışır.
/// Paket ve abonelik kapısı kimlikten ayrıdır: kimlik 401, paket ve abonelik 403. Durum bildirimi paket kapısına girmez (panel köprünün
/// çalıştığını görsün); yüklemeler girer.
/// </summary>
public sealed class DeviceBridgeAccess
{
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly ITenantScope _tenantScope;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly TenantSubscriptionEffectiveWriteEvaluator _subscriptions;

    public DeviceBridgeAccess(
        IRepository<DeviceBridge> bridges,
        ITenantScope tenantScope,
        TenantPlanFeatureEvaluator planFeatures,
        TenantSubscriptionEffectiveWriteEvaluator subscriptions)
    {
        _bridges = bridges;
        _tenantScope = tenantScope;
        _planFeatures = planFeatures;
        _subscriptions = subscriptions;
    }

    public async Task<Result<DeviceBridgeCaller>> AuthenticateAsync(string? presentedKey, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(presentedKey))
            return Result<DeviceBridgeCaller>.Failure(DeviceBridgeErrors.KeyMissing);
        if (!DeviceBridgeAuth.KeyFormat.TryGetPrefix(presentedKey, out var prefix))
            return Result<DeviceBridgeCaller>.Failure(DeviceBridgeErrors.KeyInvalid);

        DeviceBridge? bridge;
        using (_tenantScope.AsSystem())
            bridge = await _bridges.FirstOrDefaultAsync(new DeviceBridgeByPrefixSpec(prefix), ct);

        // Ön ek bulunmasa da özet hesaplanıp karşılaştırılır; yanıt yalnız tam eşleşmede değişir.
        if (!PrefixedSecretKey.Verify(presentedKey, bridge?.KeySecretHash) || bridge is null)
            return Result<DeviceBridgeCaller>.Failure(DeviceBridgeErrors.KeyInvalid);
        if (bridge.IsRevoked)
            return Result<DeviceBridgeCaller>.Failure(DeviceBridgeErrors.Revoked);

        // İsteğin geri kalanı köprünün kiracısına bağlanır; kapsam DI kapsamıyla (istekle) biter.
        _ = _tenantScope.UseTenant(bridge.TenantId);
        return Result<DeviceBridgeCaller>.Success(new DeviceBridgeCaller(bridge.Id, bridge.TenantId, bridge.ClinicId));
    }

    /// <summary>Pakette <see cref="PlanFeature.DeviceIntegration"/> yoksa ya da abonelik yazmaya kapalıysa 403.</summary>
    public async Task<Result> EnsureUploadAllowedAsync(Guid tenantId, CancellationToken ct)
    {
        var plan = await _planFeatures.EnsureAllowedAsync(tenantId, PlanFeature.DeviceIntegration, ct);
        if (!plan.IsSuccess)
            return plan;

        return await _subscriptions.EnsureWriteAllowedAsync(tenantId, ct);
    }
}
