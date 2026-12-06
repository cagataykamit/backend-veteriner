using System.Text.Json.Serialization;

namespace Backend.Veteriner.Application.Tenants;

/// <summary>
/// Pakete bağlı özellikler (TIER-001). Yeni üst paket işi buraya ve <see cref="SubscriptionPlanCatalog"/> tablosuna eklenir.
/// Yasal kayıt defterleri, KVKK araçları ve klinik web sitesi bu listeye girmez: hiçbir pakette kilitlenmez (ADR-035, ADR-045 K13).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlanFeature>))]
public enum PlanFeature
{
    /// <summary>
    /// Hasta sahibi portalı: yeni davet, bekleyen davetin kabulü, mevcut bağda okuma ve hizmet. 2026-11-16 kullanıcı kararıyla tüm
    /// paketlerde açık (ADR-035); değer ve kapılar ileride yeniden kilitlenebilsin diye durur. Pakette yoksa davranış
    /// docs/PLAN_FEATURES_API_CONTRACT.md §4: okuma kapanır, sahip hakları açık kalır.
    /// </summary>
    OwnerPortal = 0,

    /// <summary>
    /// Portaldan randevu talebi; <see cref="OwnerPortal"/> gibi tüm paketlerde açık (2026-11-16). Ayrı kapısı yoktur: bağ üzerinden
    /// talep <see cref="OwnerPortal"/> kapısıyla kapanır (docs/PLAN_FEATURES_API_CONTRACT.md §4). Kliniğe özel kimliksiz bağlantı bu
    /// kuralın dışındadır; her pakette açık (ADR-042).
    /// </summary>
    PortalAppointmentRequests = 1,

    /// <summary>Kiracıda birden fazla aktif klinik.</summary>
    MultiClinic = 2,

    /// <summary>
    /// Ticari ileti sayılan otomatik hatırlatıcı kuralları (TIER-003; docs/AUTOMATED_REMINDERS_API_CONTRACT.md): bugün yalnız "uzun süredir
    /// gelmeyen" (<c>NoReturn</c>). Kontrol ve borç hatırlatıcısı 2026-12-06 kullanıcı kararıyla tüm paketlerde açık (ADR-035); hangi kuralın
    /// bu özelliği istediği tek yerde: <see cref="Reminders.Rules.ClinicReminderRulePlan"/>. Bugünkü aşı ve randevu e-posta hatırlatması da
    /// bu kuralın dışındadır; her pakette kalır.
    /// </summary>
    AutomatedReminders = 3,

    /// <summary>
    /// Gelişmiş raporlar (TIER-004; docs/PERFORMANCE_BREAKDOWNS_API_CONTRACT.md): hekim, kalem, tür kırılımı ve dönem karşılaştırması.
    /// Bugünkü raporlar ve işletme performansı özeti (önceki dönemle) bu kuralın dışındadır; her pakette kalır.
    /// </summary>
    AdvancedReports = 4,

    /// <summary>
    /// Otomatik aşı sihirbazı (TIER-005; docs/VACCINATION_SCHEDULE_API_CONTRACT.md): klinik aşı takvimi ve takvimden önerilen plan.
    /// 2026-12-06 kullanıcı kararıyla tüm paketlerde açık (ADR-035); değer ve kapılar ileride yeniden kilitlenebilsin diye durur.
    /// </summary>
    VaccinationWizard = 5,

    /// <summary>
    /// Telefon kamerasıyla barkod okutma (TIER-006; docs/MOBILE_BARCODE_API_CONTRACT.md). Okuma tarayıcıda yapılır, ayrı sunucu kapısı
    /// yoktur; satır <c>access-state</c> ve paket tablosu içindir. Ürün kartındaki barkod alanı ve elle ya da okuyucuyla girilen
    /// barkodla arama bu kuralın dışındadır; her pakette açık. 2026-11-23 kullanıcı kararıyla kamera da tüm paketlerde açık (ADR-035);
    /// değer ileride yeniden kilitlenebilsin diye durur.
    /// </summary>
    MobileBarcode = 6,

    /// <summary>
    /// Patron ekranı (TIER-007; docs/CLINICS_OVERVIEW_API_CONTRACT.md): erişilebilen tüm aktif şubelerin ciro, tahsilat, açık alacak ve
    /// iş yükü tek tabloda, önceki dönemle. Şube başına işletme performansı özeti her pakette kalır.
    /// </summary>
    ClinicsOverview = 7,

    /// <summary>
    /// Kasa ve nakit yönetimi (TIER-008; docs/CASH_REGISTERS_API_CONTRACT.md, CASH_COUNT_API_CONTRACT.md), Profesyonel ve Kurumsal: kasa ve tür
    /// tanımı, Ana kasa dışında kasa seçimi, giriş/çıkış, aktarım, sayım kaydı/düzeltme/iptal. Okumalar, gün sonu raporu ve Ana kasaya nakit tahsilat
    /// her pakette açık; paket düşünce kayıtlar silinmez, yeni işlem yalnız Ana kasaya.
    /// </summary>
    CashManagement = 8,

    /// <summary>
    /// Dış API (TIER-009; docs/EXTERNAL_API_CONTRACT.md): kiracıya özel anahtarla salt okunur uçlar ve yeni anahtar oluşturma. Paket
    /// düşünce anahtarlar silinmez, istekleri 403 döner; anahtar listesi ve iptal her pakette açık.
    /// </summary>
    ExternalApi = 9,

    /// <summary>
    /// Size özel geliştirmeler (TIER-010; docs/CUSTOM_DEVELOPMENT_REQUESTS_API_CONTRACT.md): Vetinity içinde kalan ekran, rapor ve çıktı
    /// düzenlemesi için yeni talep açma. Paket düşünce talepler silinmez; liste her pakette açık.
    /// </summary>
    CustomDevelopment = 10,

    /// <summary>
    /// Bekleme listesi (TIER-018; docs/WAITLIST_API_CONTRACT.md): listeye ekleme, sıra, boşalan saate otomatik ya da elle teklif.
    /// Paket düşünce kayıtlar silinmez; liste ve kayıt geçmişi her pakette okunur, açık teklifin kabul bağlantısı kapanır.
    /// </summary>
    Waitlist = 11,

    /// <summary>
    /// Ücretsiz geçiş desteği ve kurulum görüşmesi (TIER-021; docs/CUSTOM_DEVELOPMENT_REQUESTS_API_CONTRACT.md §11). Talep her pakette açılır,
    /// hazır eşleme profilleri ve içe aktarma kilitlenmez; bu özellik yalnız ücreti belirler: pakette varsa ücretsiz, yoksa ücretli
    /// (fiyat kliniğe bildirilir). Ücret kuralının tek yeri bu satır ve <see cref="SubscriptionPlanCatalog"/> tablosudur.
    /// </summary>
    FreeMigrationSupport = 12,

    /// <summary>
    /// Cihaz entegrasyonu (ADR-059; docs/DEVICE_INTEGRATION_API_CONTRACT.md): klinik köprüsü kaydı ve köprünün sonuç/görüntü yüklemeleri.
    /// Ücret kararı verilmedi; pilot boyunca tüm paketlerde açık. Paket düşünce köprü ve sonuçlar silinmez; yeni köprü ve yüklemeler
    /// 403 döner (köprü kuyrukta biriktirir), okuma, köprü listesi ve iptal açık kalır.
    /// </summary>
    DeviceIntegration = 13,
}
