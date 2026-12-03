namespace Backend.Veteriner.Api.Auth;

/// <summary>
/// Birden fazla permission'dan en az birini gerektiren composite authorization policy adları.
/// Bu sabitler <see cref="Application.Auth.PermissionCatalog"/> içinde yer ALMAZ; permission değil
/// policy aggregate adlarıdır. <see cref="PermissionPolicyProvider"/> tarafından tek-permission'a
/// düşmemeleri için <see cref="AuthorizationServiceCollectionExtensions"/> içinde isimle kaydedilirler.
/// </summary>
/// <remarks>
/// Adlandırma kuralı: nokta yerine alt-tire kullanılır ki <see cref="Application.Auth.PermissionCatalog"/>
/// içindeki <c>Modul.Action</c> kodlarıyla görsel/anlamsal çakışma olmasın.
/// </remarks>
public static class AuthorizationPolicyNames
{
    /// <summary>
    /// Klinik çalışma saatleri ve randevu varsayılanları okuma yetkisi: randevu planlama gerekçesiyle
    /// <c>Clinics.Read</c>, <c>Clinics.Update</c>, <c>Appointments.Create</c> veya
    /// <c>Appointments.Reschedule</c> permission'larından en az birine sahip kullanıcıya açıktır.
    /// PUT/UPDATE endpoint'leri buna dahil değildir; onlar <c>Clinics.Update</c> ile korunmaya devam eder.
    /// </summary>
    public const string ClinicsSchedulingRead = "Clinics_SchedulingRead";

    /// <summary>
    /// Klinik hekim listesi okuma: geliş açan (<c>Visits.Create</c>), takvimi gören (<c>Appointments.Read</c>) ve
    /// <see cref="ClinicsSchedulingRead"/> izinlerinden birine sahip kullanıcıya açıktır (takvimde hekim sütunları).
    /// </summary>
    public const string ClinicsVeterinariansRead = "Clinics_VeterinariansRead";

    /// <summary>
    /// Klinik KVKK şablonlarını (açık rıza formu ADR-021, aydınlatma metni ADR-024) okuma: müşteri kartından form yazdıran
    /// (<c>Clients.Read</c>) ve Ayarlar'da metni düzenleyen (<c>Clinics.Read</c> / <c>Clinics.Update</c>)
    /// kullanıcıya açıktır. PUT <c>Clinics.Update</c> ile korunur.
    /// </summary>
    public const string ClinicsKvkkFormRead = "Clinics_KvkkFormRead";

    /// <summary>
    /// Klinik yatış bölüm/oda tanımlarını okuma (HOSP-002): yatış formunda oda seçen (<c>Hospitalizations.Read</c>) ve
    /// Ayarlar &gt; Tanımlar'da listeyi düzenleyen (<c>Clinics.Read</c> / <c>Clinics.Update</c>) kullanıcıya açıktır.
    /// Yazma uçları <c>Clinics.Update</c> ile korunur.
    /// </summary>
    public const string ClinicsHospitalizationWardsRead = "Clinics_HospitalizationWardsRead";

    /// <summary>
    /// Platform yöneticisi (Vetinity'nin kendi yönetimi): JWT'de <c>platform_admin = true</c> claim'i gerekir. İzin tabanlı değildir;
    /// <c>PlatformAdmin</c> claim'i tüm izinlere bağlı olduğundan izinle klinik yöneticisinden ayrılamaz. Satış ortağı uçları (ADR-037).
    /// </summary>
    public const string PlatformAdmin = "Platform_Admin";

    /// <summary>
    /// Para raporları: ödeme alan (<c>Payments.Create</c>) ya da kasayı gören (<c>CashRegisters.Read</c>) kullanıcı (süreç denetimi bulgu 64).
    /// Veri izniyle birlikte (ayrı <c>[Authorize]</c>) uygulanır. Kural <c>Application.Reports.Access.FinanceReportAccess</c>.
    /// </summary>
    public const string FinanceReports = "Reports_Finance";

    /// <summary>
    /// Hasta sahibi portalı daveti (2026-12-03): bağ durumunu görme, tek davet ve klinik davet uygunluğu. <c>OwnerPortal.Invite</c>
    /// (Sekreter, Veteriner, yöneticiler) ya da <c>OwnerPortal.Manage</c> yeter; iptal, kapatma ve toplu davet yalnız <c>Manage</c>.
    /// </summary>
    public const string OwnerPortalInviteAccess = "OwnerPortal_InviteAccess";

    /// <summary>
    /// Gelir/gider türlerini okuma (M1, 2026-12-03): kasayı gören (<c>CashRegisters.Read</c>) ve gider giren (<c>Expenses.Read</c>) aynı
    /// listeyi kullanır.
    /// </summary>
    public const string CashMovementCategoriesRead = "CashMovements_CategoriesRead";

    /// <summary>
    /// Gelir/gider türü ekleme ve düzenleme (M1, 2026-12-03): türler gider kaydının parçası olduğundan gider giren
    /// (<c>Expenses.Create</c>) da yönetir; kasa yöneticisi (<c>CashRegisters.Manage</c>) eskisi gibi. Paket kilidi yok, her pakette açık.
    /// </summary>
    public const string CashMovementCategoriesManage = "CashMovements_CategoriesManage";
}
