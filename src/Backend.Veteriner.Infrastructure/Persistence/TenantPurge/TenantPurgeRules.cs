using System.Text;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

/// <summary>Kiracıya bağlı bir kullanıcının silme kararı için gereken bilgiler.</summary>
public sealed record TenantPurgeUserFacts(Guid UserId, int OtherTenantCount, bool IsPlatformAdmin);

/// <summary>Kullanıcı kararı: silinir ya da yalnız bu kiracıyla bağları silinip korunur (<see cref="KeepReason"/>).</summary>
public sealed record TenantPurgeUserDecision(Guid UserId, bool Delete, string? KeepReason);

/// <summary>
/// Kiracı kalıcı silme (DbMigrator <c>purge-tenant</c>) kararları — tek yer: hangi kullanıcı ve portal hesabı silinir, hangi
/// kiracı reddedilir, onay adı nasıl karşılaştırılır.
/// </summary>
public static class TenantPurgeRules
{
    public const string KeepReasonOtherTenant = "başka kiracıya bağlı";
    public const string KeepReasonPlatformAdmin = "platform yöneticisi";

    /// <summary>
    /// Kullanıcı yalnız bu kiracıya bağlıysa ve platform yöneticisi değilse silinir. Aksi halde hesabına dokunulmaz; bu
    /// kiracıyla bağları (üyelik, klinik ataması, oturumlar, bildirimler…) kiracı satırlarıyla birlikte silinir.
    /// </summary>
    public static TenantPurgeUserDecision DecideUser(TenantPurgeUserFacts facts)
    {
        if (facts.IsPlatformAdmin)
            return new TenantPurgeUserDecision(facts.UserId, false, KeepReasonPlatformAdmin);
        if (facts.OtherTenantCount > 0)
            return new TenantPurgeUserDecision(facts.UserId, false, KeepReasonOtherTenant);
        return new TenantPurgeUserDecision(facts.UserId, true, null);
    }

    /// <summary>Hasta sahibi portal hesabı başka kiracının müşterisine de bağlıysa kalır; yalnız bu kiracıdaki bağları silinir.</summary>
    public static bool ShouldDeleteOwnerAccount(bool hasOtherTenantLink) => !hasOtherTenantLink;

    /// <summary>Platform yöneticilerinin bağlandığı kiracı silinemez.</summary>
    public static bool IsProtectedTenant(string tenantName) => Tenant.IsReservedName(tenantName);

    /// <summary>
    /// Onay adı kiracı adıyla birebir aynı olmalı (baş/son boşluk hariç; büyük-küçük harf ve Türkçe karakter dahil). Unicode
    /// birleşik/ayrık yazımı (NFC/NFD) fark sayılmaz. Kiracı satırı artık yoksa (yarım kalmış önceki çalıştırma) onay kiracı
    /// kimliğidir.
    /// </summary>
    public static bool ConfirmationMatches(string? tenantName, Guid tenantId, string? confirmation)
    {
        if (string.IsNullOrWhiteSpace(confirmation))
            return false;

        if (tenantName is null)
            return Guid.TryParse(confirmation.Trim(), out var given) && given == tenantId;

        return string.Equals(
            tenantName.Trim().Normalize(NormalizationForm.FormC),
            confirmation.Trim().Normalize(NormalizationForm.FormC),
            StringComparison.Ordinal);
    }
}
