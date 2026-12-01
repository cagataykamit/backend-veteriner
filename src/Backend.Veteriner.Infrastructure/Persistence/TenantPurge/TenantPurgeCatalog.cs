using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Authorization;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.DemoRequests;
using Backend.Veteriner.Domain.DrugGuide;
using Backend.Veteriner.Domain.Legal;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence.Entities;
using Backend.Veteriner.Infrastructure.Persistence.Query.Models;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

/// <summary>Veritabanında yabancı anahtarı olmayan kiracı bağı: <c>Child.ChildProperty</c> değeri <c>Parent.ParentProperty</c>'dir.</summary>
public sealed record TenantPurgeSoftReference(Type Child, string ChildProperty, Type Parent, string ParentProperty = "Id");

/// <summary>
/// Kiracı silme planının elle verilen kısmı (gerisi EF modelinden çıkar, bkz. <see cref="TenantPurgePlan"/>). Modeldeki her tablo
/// <c>TenantId</c> taşır, yabancı anahtarla silinen bir satıra bağlıdır, burada yazılı bir bağla bulunur ya da
/// <see cref="KeptTypes"/>'tadır; kapsam testi sınıflanmamış tablo kalmadığını doğrular.
/// </summary>
public static class TenantPurgeCatalog
{
    /// <summary>Kiracı kimliğinin geçtiği outbox yükü kiracıya aittir (yük JSON'unda <c>tenantId</c> alanı).</summary>
    public static readonly Type OutboxType = typeof(OutboxMessage);

    /// <summary>Kökler: kiracı satırı, kurala göre seçilen kullanıcılar ve portal hesapları (<see cref="TenantPurgeRules"/>).</summary>
    public static readonly Type TenantType = typeof(Tenant);
    public static readonly Type UserType = typeof(User);
    public static readonly Type OwnerAccountType = typeof(OwnerAccount);

    public static readonly IReadOnlyList<TenantPurgeSoftReference> SoftReferences =
    [
        new(typeof(AuditLog), nameof(AuditLog.ActorUserId), typeof(User)),
        new(typeof(LegalAcceptance), nameof(LegalAcceptance.OwnerAccountId), typeof(OwnerAccount)),
        new(typeof(BillingWebhookReceipt), nameof(BillingWebhookReceipt.BillingCheckoutSessionId), typeof(BillingCheckoutSession)),
        // Deneme kimliği kiracı silinse de kalacak biçimde tasarlandı (TRIAL-001); kalıcı silmede aynı e-posta ve vergi
        // numarasıyla yeniden kayıt açılabilsin diye silinir.
        new(typeof(TrialSignupIdentity), nameof(TrialSignupIdentity.TrialTenantId), typeof(Tenant)),
        new(typeof(SignupEmailVerification), nameof(SignupEmailVerification.Email), typeof(User), nameof(User.Email)),
    ];

    /// <summary>Kiracıyı gösteren ama silinmeyen satırlar: bağ boşaltılır (<c>NULL</c>).</summary>
    public static readonly IReadOnlyList<(Type Type, string Property)> DetachedReferences =
    [
        (typeof(SalesPartner), nameof(SalesPartner.LinkedTenantId)),
    ];

    /// <summary>Kiracıya ait olmayan tablolar (platform kataloğu ve yetki tanımları); silinmez.</summary>
    public static readonly IReadOnlyDictionary<Type, string> KeptTypes = new Dictionary<Type, string>
    {
        [typeof(Species)] = "ortak katalog",
        [typeof(Breed)] = "ortak katalog",
        [typeof(PetColor)] = "ortak katalog",
        [typeof(ActiveIngredient)] = "ilaç rehberi",
        [typeof(LicensedProduct)] = "ilaç rehberi",
        [typeof(LicensedProductIngredient)] = "ilaç rehberi",
        [typeof(LicensedProductTargetSpecies)] = "ilaç rehberi",
        [typeof(OperationClaim)] = "yetki tanımı",
        [typeof(Permission)] = "yetki tanımı",
        [typeof(OperationClaimPermission)] = "yetki tanımı",
        [typeof(SalesPartner)] = "satış ortağı; yalnız kiracı bağı boşaltılır",
        [typeof(DiscountCode)] = "satış ortağının kodu",
        [typeof(DemoRequest)] = "tanıtım sitesi talebi; kiracıya bağlı değil",
        [typeof(TenantDeletionRequest)] = "silme talebi ve silme izi; kiracı silindikten sonra da kalır (ADR-058 K7)",
        [typeof(ProcessedProjectionEvent)] = "sorgu DB işlenmiş olay kaydı; kiracının outbox olay kimlikleriyle ayrıca silinir",
    };
}
