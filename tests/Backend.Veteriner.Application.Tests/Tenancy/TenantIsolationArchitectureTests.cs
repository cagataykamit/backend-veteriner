using System.Reflection;
using System.Text.RegularExpressions;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.Shared;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Tenancy;

/// <summary>
/// Kiracı izolasyonu mimari kuralları (ADR-040): kiracılı varlık işaretsiz kalamaz ve kiracı filtresini kapatan sistem
/// kapsamı yalnız gerekçesi bilinen yerlerde kullanılır. Yeni kullanım bu listeye bilinçli olarak eklenir.
/// </summary>
public sealed class TenantIsolationArchitectureTests
{
    /// <summary>
    /// Sistem kapsamı (<c>AsSystem</c>, <c>CreateSystemScope</c>, <c>[PlatformTenantScope]</c>) kullanılan kaynak dosyalar
    /// (src'ye göre) ve gerekçesi.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AllowedSystemScopeFiles = new Dictionary<string, string>
    {
        // Yardımcılar (çağıranları da bu listededir)
        ["Backend.Veteriner.Infrastructure/Persistence/TenantServiceScopes.cs"] = "Arka plan kapsam yardımcısı",
        ["Backend.Veteriner.Api/Auth/PlatformTenantScopeAttribute.cs"] = "Platform yönetimi eylem filtresi",
        // Kimlik ve anonim uçlar: kiracı JWT'den değil kayıttan çözülür
        ["Backend.Veteriner.Infrastructure/Persistence/Repositories/UserTenantRepository.cs"] = "Kullanıcının üyelikleri (giriş, tek kiracı kuralı)",
        ["Backend.Veteriner.Application/OwnerPortal/Access/OwnerPortalAccess.cs"] = "Portal bağı hesaba göre aranır",
        ["Backend.Veteriner.Application/OwnerPortal/Invites/OwnerPortalInviteResolver.cs"] = "Portal daveti token ile aranır",
        ["Backend.Veteriner.Application/OwnerPortal/Commands/DeletePortalAccount/DeletePortalAccountCommand.cs"] = "Hesap silme: hesabın tüm kiracılardaki bağları kapanır",
        ["Backend.Veteriner.Application/Public/Commands/AcceptInvite/AcceptTenantInviteCommandHandler.cs"] = "Personel daveti token ile aranır",
        ["Backend.Veteriner.Application/Public/Commands/SignupAndAcceptInvite/SignupAndAcceptTenantInviteCommandHandler.cs"] = "Personel daveti token ile aranır",
        ["Backend.Veteriner.Application/Public/Queries/InviteDetail/GetPublicTenantInviteDetailQueryHandler.cs"] = "Personel daveti token ile aranır",
        ["Backend.Veteriner.Application/Files/Queries/GetSignedContent/GetSignedStoredFileContentQuery.cs"] = "İmzalı dosya bağlantısı",
        ["Backend.Veteriner.Application/Tenants/Billing/SubscriptionCheckoutActivationService.cs"] = "Webhook: oturum kimlikle aranır",
        ["Backend.Veteriner.Application/Tenants/Commands/Billing/ProcessBillingWebhookCommandHandler.cs"] = "Webhook: oturum kimlikle aranır",
        ["Backend.Veteriner.Application/Tenants/Commands/Billing/ConfirmCheckoutReturnCommandHandler.cs"] = "Sağlayıcı dönüşü: oturum kimlik ya da token ile aranır",
        ["Backend.Veteriner.Application/SalesPartners/DiscountCodeRedemptionService.cs"] = "Kod kullanım limiti tüm kiracılarda sayılır",
        ["Backend.Veteriner.Application/ExternalApi/ExternalApiAccess.cs"] = "Dış API anahtarı ön ekle aranır; ön ek tüm kiracılarda benzersiz",
        ["Backend.Veteriner.Application/Devices/DeviceBridgeAccess.cs"] = "Köprü anahtarı ön ekle aranır; ön ek tüm kiracılarda benzersiz (ADR-059)",
        ["Backend.Veteriner.Application/Clinics/OnlineBooking/OnlineBookingClinicResolver.cs"] = "Online randevu bağlantısı kodla aranır; kod tüm kiracılarda benzersiz",
        ["Backend.Veteriner.Application/Appointments/OwnerLinks/AppointmentOwnerLinkResolver.cs"] = "Hatırlatma onayla/iptal bağlantısı token ile aranır",
        ["Backend.Veteriner.Application/Waitlist/WaitlistOfferLinkFeatures.cs"] = "Bekleme listesi teklif bağlantısı token ile aranır",
        ["Backend.Veteriner.Application/OwnerPortal/MarketingOptOut/MarketingOptOutLinkResolver.cs"] = "Ticari ileti ret bağlantısı token ile aranır",
        ["Backend.Veteriner.Application/ClinicSites/ClinicSiteAddressBook.cs"] = "Site adresi tüm kiracılarda benzersiz; adres kiracılar arası aranır",
        ["Backend.Veteriner.Application/VetFinder/Public/VetFinderDirectory.cs"] = "Veteriner bul: listelenmeyi açmış klinikler tüm kiracılardan okunur",
        // Platform yönetimi
        ["Backend.Veteriner.Api/Controllers/SalesPartnersAdminController.cs"] = "Satış ortakları (platform yöneticisi)",
        ["Backend.Veteriner.Api/Controllers/BillingAdminController.cs"] = "Çift ödemeler ve iadeler (platform yöneticisi)",
        ["Backend.Veteriner.Api/Controllers/ClinicSitesAdminController.cs"] = "Adres değiştirme hakkı desteği (platform yöneticisi)",
        ["Backend.Veteriner.Api/Controllers/CustomDevelopmentRequestsAdminController.cs"] = "Özel geliştirme talepleri (platform yöneticisi)",
        ["Backend.Veteriner.Infrastructure/Tenants/TrialActivationMetricsReader.cs"] = "Deneme metrikleri (platform yöneticisi)",
        ["Backend.Veteriner.Api/Controllers/TenantsAdminController.cs"] = "Klinik hesabı kapatma ve kalıcı silme talebi (platform yöneticisi, ADR-058)",
        ["Backend.Veteriner.Infrastructure/Persistence/TenantPurge/TenantPurgeBackup.cs"] = "Silme öncesi DB yedeği (DbMigrator purge-tenant, ADR-058)",
        ["Backend.Veteriner.Infrastructure/Tenants/TenantClosureFacts.cs"] = "Kapatılacak kiracının etkinliği ve oturumları (platform yöneticisi, DbMigrator)",
        ["Backend.Veteriner.Infrastructure/Tenants/AdminTenantAccountReader.cs"] = "Klinik hesapları listesi ve kayıt bilgileri (platform yöneticisi, §9)",
        ["Backend.Veteriner.Infrastructure/Tenants/TenantOwnerDirectory.cs"] = "Klinik adresleri listesinde kiracı sahibi (platform yöneticisi, §4.1)",
        ["Backend.Veteriner.Api/Controllers/AiAdminController.cs"] = "AI denemesi: klinik açma/kapama ve kullanım (platform yöneticisi)",
        ["Backend.Veteriner.Infrastructure/Ai/AiUsageReader.cs"] = "AI sistem harcama sınırı tüm kiracılarda toplanır; klinik dökümü (platform yöneticisi)",
        // Arka plan ve bakım
        ["Backend.Veteriner.Application/Waitlist/WaitlistOfferProcessor.cs"] = "Bekleme listesi işleyicisi: sıradaki kaydı ya da açık teklifi olan kiracıları tarar",
        ["Backend.Veteriner.Infrastructure/Imports/ImportValidationProcessor.cs"] = "Kuyruk taraması",
        ["Backend.Veteriner.Infrastructure/Imports/ImportCommitProcessor.cs"] = "Kuyruk taraması",
        ["Backend.Veteriner.Infrastructure/Imports/ImportRollbackProcessor.cs"] = "Kuyruk taraması",
        ["Backend.Veteriner.Infrastructure/Imports/ImportMaintenanceProcessor.cs"] = "Bakım taraması",
        ["Backend.Veteriner.Infrastructure/Files/StoredFileMaintenanceProcessor.cs"] = "Bakım taraması",
        ["Backend.Veteriner.Infrastructure/DataExports/DataExportProcessor.cs"] = "Tüm veri dışa aktarma: kuyruk ve süre dolumu taraması",
        ["Backend.Veteriner.Infrastructure/AppointmentRequests/AppointmentRequestExpiryHostedService.cs"] = "Süresi dolan randevu talepleri taraması",
        ["Backend.Veteriner.Infrastructure/Ai/AiDraftExpiryHostedService.cs"] = "Süresi dolan AI taslakları taraması",
        ["Backend.Veteriner.Infrastructure/Billing/ScheduledPlanChangeProcessorHostedService.cs"] = "Vadesi gelen plan değişiklikleri",
        ["Backend.Veteriner.Infrastructure/Billing/CheckoutReconciliationProcessor.cs"] = "Ödeme oturumlarının sağlayıcıyla uzlaştırması",
        ["Backend.Veteriner.Infrastructure/EDocuments/EDocumentStatusProcessor.cs"] = "Bekleyen e-belgeler: sonucu gelmeyen ve iptali süren belgelerin taraması",
        ["Backend.Veteriner.Infrastructure/EDocuments/EDocumentAutomationProcessor.cs"] = "Otomatik e-belge ve gün sonu özeti: bağlı kliniklerin taraması",
        ["Backend.Veteriner.Infrastructure/Reminders/ReminderProcessorService.cs"] = "Hatırlatması açık kiracılar ve günlük uzlaştırması",
        ["Backend.Veteriner.Infrastructure/WhatsApp/WhatsAppReminderProcessor.cs"] = "WhatsApp hatırlatma: gönderimi açık bağlantılar ve takılı iletilerin taraması",
        ["Backend.Veteriner.Application/WhatsApp/WhatsAppWebhookFeatures.cs"] = "WhatsApp webhook: bağlantı adresteki anahtarla aranır; anahtar tüm kiracılarda benzersiz",
        ["Backend.Veteriner.Infrastructure/Projections/Appointments/AppointmentProjectionRebuildService.cs"] = "Okuma modelini yeniden kurma",
        ["Backend.Veteriner.Infrastructure/Projections/Clients/ClientReadModelBackfillService.cs"] = "Okuma modeli doldurma (kiracısız çağrı)",
        ["Backend.Veteriner.Infrastructure/Projections/Payments/PaymentFinanceBackfillService.cs"] = "Okuma modeli doldurma (kiracısız çağrı)",
        ["Backend.Veteriner.Infrastructure/Projections/Payments/PaymentReadModelBackfillService.cs"] = "Okuma modeli doldurma (kiracısız çağrı)",
        ["Backend.Veteriner.Infrastructure/Projections/Payments/PaymentReadModelHealthReader.cs"] = "Sağlık sinyali sayımı",
        ["Backend.Veteriner.Infrastructure/Projections/Pets/PetReadModelBackfillService.cs"] = "Okuma modeli doldurma (kiracısız çağrı)",
        ["Backend.Veteriner.Infrastructure/Projections/Appointments/AppointmentProjectionHostedService.cs"] = "Projeksiyon işçisi",
        ["Backend.Veteriner.Infrastructure/Projections/Clients/ClientProjectionHostedService.cs"] = "Projeksiyon işçisi",
        ["Backend.Veteriner.Infrastructure/Projections/Payments/PaymentProjectionHostedService.cs"] = "Projeksiyon işçisi",
        ["Backend.Veteriner.Infrastructure/Projections/Pets/PetProjectionHostedService.cs"] = "Projeksiyon işçisi",
        ["Backend.Veteriner.DbMigrator/Program.cs"] = "Migration, seed, bakım komutları",
    };

    private static readonly Regex SystemScopeUsage = new(@"\.AsSystem\(\)|CreateSystemScope\(|\[PlatformTenantScope\]", RegexOptions.Compiled);

    [Fact]
    public void Domain_Entities_With_TenantId_Should_Implement_ITenantOwned()
    {
        var unmarked = typeof(ITenantOwned).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                        && t.GetProperty(nameof(ITenantOwned.TenantId), BindingFlags.Public | BindingFlags.Instance)?.PropertyType == typeof(Guid)
                        && !typeof(ITenantOwned).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .ToList();

        unmarked.Should().BeEmpty("TenantId taşıyan varlık kiracı filtresine girmek için ITenantOwned uygulamalıdır (ADR-040)");
    }

    [Fact]
    public void Tenantless_Domain_Entities_Should_Not_Carry_TenantId()
    {
        string[] tenantless = ["Tenant", "User", "Species", "Breed", "PetColor", "DiscountCode"];
        var carrying = typeof(ITenantOwned).Assembly.GetTypes()
            .Where(t => tenantless.Contains(t.Name) && t.GetProperty(nameof(ITenantOwned.TenantId)) is not null)
            .Select(t => t.FullName)
            .ToList();

        carrying.Should().BeEmpty();
    }

    [Fact]
    public void System_Scope_Should_Only_Be_Used_In_Allowed_Files()
    {
        var used = RepositoryPaths.SourceFiles()
            .Where(f => SystemScopeUsage.IsMatch(File.ReadAllText(f)))
            .Select(RepositoryPaths.RelativeToSrc)
            .ToHashSet();

        used.Except(AllowedSystemScopeFiles.Keys).Should().BeEmpty(
            "kiracı filtresini kapatan sistem kapsamı gerekçesiyle izinli listeye eklenmelidir (ADR-040)");
        AllowedSystemScopeFiles.Keys.Except(used).Should().BeEmpty("kullanımı kalkan dosya listeden çıkarılmalıdır");
    }
}
