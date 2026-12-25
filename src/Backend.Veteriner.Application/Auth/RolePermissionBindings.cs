using System.Collections.Generic;

namespace Backend.Veteriner.Application.Auth;

/// <summary>
/// Ürün varsayılan rol -> permission bağlama tablosu. Yeni rol izin atamalarını kodda
/// merkezi olarak tutar ve seed/backfill üzerinden idempotent uygular.
/// <para>
/// Kapsam (Faz 4B-5):
/// <list type="bullet">
///   <item><c>Admin</c>: tenant içi yönetici. Tüm klinik operasyon modüllerinin Read/Create/Update,
///   randevu lifecycle, klinik yönetimi (Read/Create/Update), reminder yönetimi, tenant okuma + üye davet,
///   abonelik bilgisini okuma. <b>Sistem yetkileri</b> (Permissions/Roles/Users yazma, Outbox, Diagnostics)
///   <b>verilmez</b>; bu yetkiler platform yöneticisine aittir ve platform Admin claim'i için
///   <c>AdminClaimSeeder</c> tarafından tüm permission'lar zaten otomatik bağlanır.</item>
///   <item><c>Owner</c>: tenant sahibi; <c>Admin</c> ile aynı operasyonel paket. (DB'de Owner OperationClaim
///   yoksa <c>RolePermissionBindingSeeder</c> skip eder; mevcut idempotent davranış korunur.)</item>
///   <item><c>ClinicAdmin</c>: klinik operasyon yöneticisi. Tüm klinik modüllerinin Read/Create/Update,
///   randevu lifecycle, klinik okuma + güncelleme (klinik profili/working hours), reminder yönetimi.
///   <b>Verilmez:</b> <c>Clinics.Create</c> (yeni klinik açma yalnız tenant Admin/Owner),
///   <c>Tenants.InviteCreate</c> dışındaki <c>Tenants.*</c> (davet ve üye yönetimi kendi kliniğiyle sınırlı, <c>TenantMemberManagementAccess</c>) / <c>Subscriptions.Manage</c> / <c>Roles.*</c> / <c>Permissions.*</c> / <c>Users.*</c>
///   / <c>Outbox.*</c> / <c>Admin.Diagnostics</c>.</item>
///   <item><c>Veteriner</c>: tıbbi operasyon rolü. Klinik kayıtlarının (muayene, aşı, tedavi, reçete, lab,
///   yatış, vital ölçümü) Read/Create/Update; randevu Read/Create/Complete/Reschedule ve gerekçeli kural aşma (Override; acil vaka)
///   (Cancel verilmez); pet okuma + güncelleme
///   (kilo/medikal not); müşteri ve hasta açma (Create). <b>Verilmez:</b> müşteri güncelleme, ödeme C/U, klinik/tenant/abonelik ve sistem yetkileri,
    ///   düzeltme izinleri (<c>*.Correct</c>; yönetici düzeyi: Admin, Owner, ClinicAdmin), müşteri/hasta silme (<c>Clients.Delete</c>, <c>Pets.Delete</c>; ADR-054), KVKK anonimleştirme (<c>Clients.Anonymize</c>; ADR-055).</item>
///   <item><c>Sekreter</c>: resepsiyon/operasyon rolü. Müşteri/pet R/C/U; randevu R/C/Cancel/Reschedule (gerekçeli kural aşma verilmez)
///   (Complete verilmez); ödeme R/C/U; tıbbi modüller sadece Read. <b>Verilmez:</b> randevu Complete,
///   muayene/aşı/tedavi/reçete/lab/yatış C/U, müşteri/hasta silme (ADR-054), klinik/tenant/abonelik ve sistem yetkileri.</item>
/// </list>
/// </para>
/// <para>
/// <b>Kural:</b> Buraya sadece ürün varsayılan minimum seti girer. Operasyonel olarak kullanıcı bazlı
/// özel atamalar mevcut admin permission yönetim API'si (<c>/api/v1/operation-claim-permissions</c>)
/// üzerinden yapılmaya devam eder. Tablo ROL eşleşmesiyle sınırlıdır; global admin mantığına kaymaz.
/// </para>
/// <para>
/// <b>Seed davranışı:</b> <see cref="Backend.Veteriner.Application.Auth.RolePermissionBindings"/>'ı uygulayan
/// seeder mevcut bağları silmez; sadece eksik olanları ekler — idempotent (bkz.
/// <c>RolePermissionBindingSeeder</c>).
/// </para>
/// </summary>
public static class RolePermissionBindings
{
    /// <summary>
    /// OperationClaim adı -> bağlanacak permission kodu listesi. Anahtar karşılaştırma
    /// <see cref="StringComparer.OrdinalIgnoreCase"/>; permission kodları
    /// <see cref="PermissionCatalog"/> ile birebir eşleşmelidir.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Map { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            // Tenant içi yönetici. Operasyonun tamamı + tenant okuma + üye davet + abonelik bilgisi okuma.
            // Sistem yetkileri (Permissions/Roles/Users yazma, Outbox, Diagnostics) verilmez.
            // Not: Platform Admin claim'i AdminClaimSeeder ile zaten tüm permission'lara erişir; bu set
            // doğal "Admin rolü"nün ürün anlamını dokümante eder ve idempotent seed sırasında ek garanti üretir.
            ["Admin"] =
            [
                PermissionCatalog.Dashboard.Read,

                PermissionCatalog.Clients.Read,
                PermissionCatalog.Clients.Create,
                PermissionCatalog.Clients.Update,
                PermissionCatalog.Clients.Delete,
                PermissionCatalog.Clients.Anonymize,
                PermissionCatalog.ClientContactNotes.Create,
                PermissionCatalog.ClientContactNotes.Manage,

                PermissionCatalog.Messages.Read,
                PermissionCatalog.Messages.Reply,

                PermissionCatalog.Pets.Read,
                PermissionCatalog.Pets.Create,
                PermissionCatalog.Pets.Update,
                PermissionCatalog.Pets.Delete,

                PermissionCatalog.Appointments.Read,
                PermissionCatalog.Appointments.Create,
                PermissionCatalog.Appointments.Cancel,
                PermissionCatalog.Appointments.NoShow,
                PermissionCatalog.Appointments.Complete,
                PermissionCatalog.Appointments.Reschedule,
                PermissionCatalog.Appointments.Override,

                PermissionCatalog.Examinations.Read,
                PermissionCatalog.Examinations.Create,
                PermissionCatalog.Examinations.Update,
                PermissionCatalog.Examinations.Finalize,
                PermissionCatalog.Examinations.Addendum,
                PermissionCatalog.Visits.Read,
                PermissionCatalog.Visits.Create,
                PermissionCatalog.Visits.Update,
                PermissionCatalog.Visits.Correct,

                PermissionCatalog.Vaccinations.Read,
                PermissionCatalog.Vaccinations.Create,
                PermissionCatalog.Vaccinations.Update,

                PermissionCatalog.VaccineDefinitions.Read,
                PermissionCatalog.VaccineDefinitions.Create,
                PermissionCatalog.VaccineDefinitions.Update,

                PermissionCatalog.Payments.Read,
                PermissionCatalog.Payments.Create,
                PermissionCatalog.Payments.Update,
                PermissionCatalog.Payments.Correct,

                PermissionCatalog.Charges.Read,
                PermissionCatalog.EDocuments.Read,
                PermissionCatalog.EDocuments.Issue,
                PermissionCatalog.EDocuments.Cancel,
                PermissionCatalog.Charges.Create,
                PermissionCatalog.Charges.Correct,

                PermissionCatalog.CashCounts.Read,
                PermissionCatalog.CashCounts.Create,
                PermissionCatalog.CashCounts.Correct,
                PermissionCatalog.CashRegisters.Read,
                PermissionCatalog.CashRegisters.Manage,
                PermissionCatalog.CashMovements.Create,
                PermissionCatalog.CashMovements.Void,
                PermissionCatalog.Expenses.Read,
                PermissionCatalog.Expenses.Create,
                PermissionCatalog.Expenses.Void,

                PermissionCatalog.Administrations.Read,
                PermissionCatalog.Administrations.Create,
                PermissionCatalog.Administrations.Correct,

                PermissionCatalog.Sales.Read,
                PermissionCatalog.Sales.Create,
                PermissionCatalog.Sales.Correct,

                PermissionCatalog.Treatments.Read,
                PermissionCatalog.Treatments.Create,
                PermissionCatalog.Treatments.Update,

                PermissionCatalog.Prescriptions.Read,
                PermissionCatalog.Prescriptions.Create,
                PermissionCatalog.Prescriptions.Update,

                PermissionCatalog.LabResults.Read,
                PermissionCatalog.LabResults.Create,
                PermissionCatalog.LabResults.Update,

                PermissionCatalog.Imaging.Read,
                PermissionCatalog.Imaging.Create,
                PermissionCatalog.Imaging.Update,
                PermissionCatalog.Imaging.Cancel,

                PermissionCatalog.Hospitalizations.Read,
                PermissionCatalog.Hospitalizations.Create,
                PermissionCatalog.Hospitalizations.Update,
                PermissionCatalog.Hospitalizations.Discharge,
                PermissionCatalog.CareInstructions.Read,
                PermissionCatalog.CareInstructions.Create,
                PermissionCatalog.CareInstructions.Update,
                PermissionCatalog.VitalMeasurements.Read,
                PermissionCatalog.VitalMeasurements.Create,
                PermissionCatalog.VitalMeasurements.Update,

                PermissionCatalog.Clinics.Read,
                PermissionCatalog.Clinics.Create,
                PermissionCatalog.Clinics.Update,

                PermissionCatalog.Reminders.Read,
                PermissionCatalog.Reminders.Manage,
                PermissionCatalog.Reports.Performance,

                PermissionCatalog.Tenants.Read,
                PermissionCatalog.Tenants.InviteCreate,

                PermissionCatalog.Subscriptions.Read,
                PermissionCatalog.Subscriptions.Manage,

                PermissionCatalog.ApiKeys.Manage,
                PermissionCatalog.CustomDevelopmentRequests.Manage,

                PermissionCatalog.Species.Read,
                PermissionCatalog.Species.Create,
                PermissionCatalog.Species.Update,
                PermissionCatalog.Breeds.Read,
                PermissionCatalog.Breeds.Create,
                PermissionCatalog.Breeds.Update,

                PermissionCatalog.ProductCategories.Read,
                PermissionCatalog.ProductCategories.Create,
                PermissionCatalog.ProductCategories.Update,
                PermissionCatalog.ProductCategories.Deactivate,

                PermissionCatalog.ClinicalTerms.Read,
                PermissionCatalog.DrugGuide.Read,
                PermissionCatalog.ClinicalTerms.Create,
                PermissionCatalog.ClinicalTerms.Update,
                PermissionCatalog.ClinicalTerms.Deactivate,

                PermissionCatalog.ClinicalSnippets.Read,
                PermissionCatalog.ClinicalSnippets.Create,
                PermissionCatalog.ClinicalSnippets.Update,
                PermissionCatalog.ClinicalSnippets.Deactivate,

                PermissionCatalog.ExaminationTemplates.Read,
                PermissionCatalog.ExaminationTemplates.Create,
                PermissionCatalog.ExaminationTemplates.Update,
                PermissionCatalog.ExaminationTemplates.Deactivate,
                PermissionCatalog.ExaminationTemplates.Apply,

                PermissionCatalog.Products.Read,
                PermissionCatalog.Products.Create,
                PermissionCatalog.Products.Update,
                PermissionCatalog.Products.Deactivate,

                PermissionCatalog.StockMovements.Read,
                PermissionCatalog.StockMovements.Create,
                PermissionCatalog.StockMovements.Correct,

                // İçe aktarma yalnız yönetici düzeyi (ADR-019 K8).
                PermissionCatalog.Imports.Read,
                PermissionCatalog.Imports.Manage,
                PermissionCatalog.Imports.Commit,

                // Hasta sahibi portalı: davet herkesin, iptal/kapatma/toplu davet yönetici düzeyi (ADR-031, 2026-12-03).
                PermissionCatalog.OwnerPortal.Invite,
                PermissionCatalog.OwnerPortal.Manage,

                // Online randevu talep kuyruğu (ADR-042 K4).
                PermissionCatalog.AppointmentRequests.Manage,

                // Cihaz entegrasyonu (ADR-059 K3): köprü yönetimi ve eşleşmeyen sonuçlar kutusu.
                PermissionCatalog.DeviceBridges.Manage,
                PermissionCatalog.DeviceResults.Manage,

                // Tüm veri dışa aktarma yalnız kiracı yönetimi (Admin, Owner); veri taşınabilirliği pakete bağlı değildir.
                PermissionCatalog.DataExport.Manage,

                // AI taslak özellikleri (ADR-008, ADR-044); kullanım ayrıca kliniğin AI'si açıksa mümkündür.
                PermissionCatalog.Ai.Use,
            ],

            // Tenant sahibi: Admin ile aynı operasyonel paket (ürün kararı: Owner ≈ Admin).
            ["Owner"] =
            [
                PermissionCatalog.Dashboard.Read,

                PermissionCatalog.Clients.Read,
                PermissionCatalog.Clients.Create,
                PermissionCatalog.Clients.Update,
                PermissionCatalog.Clients.Delete,
                PermissionCatalog.Clients.Anonymize,
                PermissionCatalog.ClientContactNotes.Create,
                PermissionCatalog.ClientContactNotes.Manage,

                PermissionCatalog.Messages.Read,
                PermissionCatalog.Messages.Reply,

                PermissionCatalog.Pets.Read,
                PermissionCatalog.Pets.Create,
                PermissionCatalog.Pets.Update,
                PermissionCatalog.Pets.Delete,

                PermissionCatalog.Appointments.Read,
                PermissionCatalog.Appointments.Create,
                PermissionCatalog.Appointments.Cancel,
                PermissionCatalog.Appointments.NoShow,
                PermissionCatalog.Appointments.Complete,
                PermissionCatalog.Appointments.Reschedule,
                PermissionCatalog.Appointments.Override,

                PermissionCatalog.Examinations.Read,
                PermissionCatalog.Examinations.Create,
                PermissionCatalog.Examinations.Update,
                PermissionCatalog.Examinations.Finalize,
                PermissionCatalog.Examinations.Addendum,
                PermissionCatalog.Visits.Read,
                PermissionCatalog.Visits.Create,
                PermissionCatalog.Visits.Update,
                PermissionCatalog.Visits.Correct,

                PermissionCatalog.Vaccinations.Read,
                PermissionCatalog.Vaccinations.Create,
                PermissionCatalog.Vaccinations.Update,

                PermissionCatalog.VaccineDefinitions.Read,
                PermissionCatalog.VaccineDefinitions.Create,
                PermissionCatalog.VaccineDefinitions.Update,

                PermissionCatalog.Payments.Read,
                PermissionCatalog.Payments.Create,
                PermissionCatalog.Payments.Update,
                PermissionCatalog.Payments.Correct,

                PermissionCatalog.Charges.Read,
                PermissionCatalog.EDocuments.Read,
                PermissionCatalog.EDocuments.Issue,
                PermissionCatalog.EDocuments.Cancel,
                PermissionCatalog.Charges.Create,
                PermissionCatalog.Charges.Correct,

                PermissionCatalog.CashCounts.Read,
                PermissionCatalog.CashCounts.Create,
                PermissionCatalog.CashCounts.Correct,
                PermissionCatalog.CashRegisters.Read,
                PermissionCatalog.CashRegisters.Manage,
                PermissionCatalog.CashMovements.Create,
                PermissionCatalog.CashMovements.Void,
                PermissionCatalog.Expenses.Read,
                PermissionCatalog.Expenses.Create,
                PermissionCatalog.Expenses.Void,

                PermissionCatalog.Administrations.Read,
                PermissionCatalog.Administrations.Create,
                PermissionCatalog.Administrations.Correct,

                PermissionCatalog.Sales.Read,
                PermissionCatalog.Sales.Create,
                PermissionCatalog.Sales.Correct,

                PermissionCatalog.Treatments.Read,
                PermissionCatalog.Treatments.Create,
                PermissionCatalog.Treatments.Update,

                PermissionCatalog.Prescriptions.Read,
                PermissionCatalog.Prescriptions.Create,
                PermissionCatalog.Prescriptions.Update,

                PermissionCatalog.LabResults.Read,
                PermissionCatalog.LabResults.Create,
                PermissionCatalog.LabResults.Update,

                PermissionCatalog.Imaging.Read,
                PermissionCatalog.Imaging.Create,
                PermissionCatalog.Imaging.Update,
                PermissionCatalog.Imaging.Cancel,

                PermissionCatalog.Hospitalizations.Read,
                PermissionCatalog.Hospitalizations.Create,
                PermissionCatalog.Hospitalizations.Update,
                PermissionCatalog.Hospitalizations.Discharge,
                PermissionCatalog.CareInstructions.Read,
                PermissionCatalog.CareInstructions.Create,
                PermissionCatalog.CareInstructions.Update,
                PermissionCatalog.VitalMeasurements.Read,
                PermissionCatalog.VitalMeasurements.Create,
                PermissionCatalog.VitalMeasurements.Update,

                PermissionCatalog.Clinics.Read,
                PermissionCatalog.Clinics.Create,
                PermissionCatalog.Clinics.Update,

                PermissionCatalog.Reminders.Read,
                PermissionCatalog.Reminders.Manage,
                PermissionCatalog.Reports.Performance,

                PermissionCatalog.Tenants.Read,
                PermissionCatalog.Tenants.InviteCreate,

                PermissionCatalog.Subscriptions.Read,
                PermissionCatalog.Subscriptions.Manage,

                PermissionCatalog.ApiKeys.Manage,
                PermissionCatalog.CustomDevelopmentRequests.Manage,

                PermissionCatalog.Species.Read,
                PermissionCatalog.Species.Create,
                PermissionCatalog.Species.Update,
                PermissionCatalog.Breeds.Read,
                PermissionCatalog.Breeds.Create,
                PermissionCatalog.Breeds.Update,

                PermissionCatalog.ProductCategories.Read,
                PermissionCatalog.ProductCategories.Create,
                PermissionCatalog.ProductCategories.Update,
                PermissionCatalog.ProductCategories.Deactivate,

                PermissionCatalog.ClinicalTerms.Read,
                PermissionCatalog.DrugGuide.Read,
                PermissionCatalog.ClinicalTerms.Create,
                PermissionCatalog.ClinicalTerms.Update,
                PermissionCatalog.ClinicalTerms.Deactivate,

                PermissionCatalog.ClinicalSnippets.Read,
                PermissionCatalog.ClinicalSnippets.Create,
                PermissionCatalog.ClinicalSnippets.Update,
                PermissionCatalog.ClinicalSnippets.Deactivate,

                PermissionCatalog.ExaminationTemplates.Read,
                PermissionCatalog.ExaminationTemplates.Create,
                PermissionCatalog.ExaminationTemplates.Update,
                PermissionCatalog.ExaminationTemplates.Deactivate,
                PermissionCatalog.ExaminationTemplates.Apply,

                PermissionCatalog.Products.Read,
                PermissionCatalog.Products.Create,
                PermissionCatalog.Products.Update,
                PermissionCatalog.Products.Deactivate,

                PermissionCatalog.StockMovements.Read,
                PermissionCatalog.StockMovements.Create,
                PermissionCatalog.StockMovements.Correct,

                PermissionCatalog.Imports.Read,
                PermissionCatalog.Imports.Manage,
                PermissionCatalog.Imports.Commit,

                // Hasta sahibi portalı: davet herkesin, iptal/kapatma/toplu davet yönetici düzeyi (ADR-031, 2026-12-03).
                PermissionCatalog.OwnerPortal.Invite,
                PermissionCatalog.OwnerPortal.Manage,

                // Online randevu talep kuyruğu (ADR-042 K4).
                PermissionCatalog.AppointmentRequests.Manage,

                // Cihaz entegrasyonu (ADR-059 K3): köprü yönetimi ve eşleşmeyen sonuçlar kutusu.
                PermissionCatalog.DeviceBridges.Manage,
                PermissionCatalog.DeviceResults.Manage,

                // Tüm veri dışa aktarma yalnız kiracı yönetimi (Admin, Owner); veri taşınabilirliği pakete bağlı değildir.
                PermissionCatalog.DataExport.Manage,

                // AI taslak özellikleri (ADR-008, ADR-044); kullanım ayrıca kliniğin AI'si açıksa mümkündür.
                PermissionCatalog.Ai.Use,
            ],

            // Klinik operasyon paneli: dashboard + çekirdek modüller; klinik profilini
            // güncelleme yetkisi ürün gereği ClinicAdmin'de tutulur (working hours / break time / vb.).
            // Tenants.InviteCreate (2026-11-22): kendi kliniğine personel daveti ve üye yönetimi; işletme yöneticisi rolü, kurum ayarları ve
            // işletme yöneticisinin üyeliği hariç (kural TenantMemberManagementAccess).
            // Diğer Tenants.* / Subscriptions.Manage / Users.Roles.Permissions / Outbox / Clinics.Create verilmez (Create: Admin/Owner).
            // Species/Breeds Create/Update tür-ırk kataloğu yönetimi için ClinicAdmin'de verilir (Faz 11B-3).
            // Subscriptions.Read ek bilgi amacıyla verilir.
            ["ClinicAdmin"] =
            [
                PermissionCatalog.Dashboard.Read,

                PermissionCatalog.Tenants.InviteCreate,

                PermissionCatalog.Appointments.Read,
                PermissionCatalog.Appointments.Create,
                PermissionCatalog.Appointments.Cancel,
                PermissionCatalog.Appointments.NoShow,
                PermissionCatalog.Appointments.Complete,
                PermissionCatalog.Appointments.Reschedule,
                PermissionCatalog.Appointments.Override,

                PermissionCatalog.Clients.Read,
                PermissionCatalog.Clients.Create,
                PermissionCatalog.Clients.Update,
                PermissionCatalog.Clients.Delete,
                PermissionCatalog.Clients.Anonymize,
                PermissionCatalog.ClientContactNotes.Create,
                PermissionCatalog.ClientContactNotes.Manage,

                PermissionCatalog.Messages.Read,
                PermissionCatalog.Messages.Reply,

                PermissionCatalog.Pets.Read,
                PermissionCatalog.Pets.Create,
                PermissionCatalog.Pets.Update,
                PermissionCatalog.Pets.Delete,

                PermissionCatalog.Clinics.Read,
                PermissionCatalog.Clinics.Update,

                PermissionCatalog.Examinations.Read,
                PermissionCatalog.Examinations.Create,
                PermissionCatalog.Examinations.Update,
                PermissionCatalog.Examinations.Finalize,
                PermissionCatalog.Examinations.Addendum,
                PermissionCatalog.Visits.Read,
                PermissionCatalog.Visits.Create,
                PermissionCatalog.Visits.Update,
                PermissionCatalog.Visits.Correct,

                PermissionCatalog.Vaccinations.Read,
                PermissionCatalog.Vaccinations.Create,
                PermissionCatalog.Vaccinations.Update,

                PermissionCatalog.VaccineDefinitions.Read,
                PermissionCatalog.VaccineDefinitions.Create,
                PermissionCatalog.VaccineDefinitions.Update,

                PermissionCatalog.Payments.Read,
                PermissionCatalog.Payments.Create,
                PermissionCatalog.Payments.Update,
                PermissionCatalog.Payments.Correct,

                PermissionCatalog.Charges.Read,
                PermissionCatalog.EDocuments.Read,
                PermissionCatalog.EDocuments.Issue,
                PermissionCatalog.EDocuments.Cancel,
                PermissionCatalog.Charges.Create,
                PermissionCatalog.Charges.Correct,

                PermissionCatalog.CashCounts.Read,
                PermissionCatalog.CashCounts.Create,
                PermissionCatalog.CashCounts.Correct,
                PermissionCatalog.CashRegisters.Read,
                PermissionCatalog.CashRegisters.Manage,
                PermissionCatalog.CashMovements.Create,
                PermissionCatalog.CashMovements.Void,
                PermissionCatalog.Expenses.Read,
                PermissionCatalog.Expenses.Create,
                PermissionCatalog.Expenses.Void,

                PermissionCatalog.Prescriptions.Read,
                PermissionCatalog.Prescriptions.Create,
                PermissionCatalog.Prescriptions.Update,

                PermissionCatalog.Administrations.Read,
                PermissionCatalog.Administrations.Create,
                PermissionCatalog.Administrations.Correct,

                PermissionCatalog.Sales.Read,
                PermissionCatalog.Sales.Create,
                PermissionCatalog.Sales.Correct,

                PermissionCatalog.Treatments.Read,
                PermissionCatalog.Treatments.Create,
                PermissionCatalog.Treatments.Update,

                PermissionCatalog.LabResults.Read,
                PermissionCatalog.LabResults.Create,
                PermissionCatalog.LabResults.Update,

                PermissionCatalog.Imaging.Read,
                PermissionCatalog.Imaging.Create,
                PermissionCatalog.Imaging.Update,
                PermissionCatalog.Imaging.Cancel,

                PermissionCatalog.Hospitalizations.Read,
                PermissionCatalog.Hospitalizations.Create,
                PermissionCatalog.Hospitalizations.Update,
                PermissionCatalog.Hospitalizations.Discharge,
                PermissionCatalog.CareInstructions.Read,
                PermissionCatalog.CareInstructions.Create,
                PermissionCatalog.CareInstructions.Update,
                PermissionCatalog.VitalMeasurements.Read,
                PermissionCatalog.VitalMeasurements.Create,
                PermissionCatalog.VitalMeasurements.Update,

                PermissionCatalog.Species.Read,
                PermissionCatalog.Species.Create,
                PermissionCatalog.Species.Update,
                PermissionCatalog.Breeds.Read,
                PermissionCatalog.Breeds.Create,
                PermissionCatalog.Breeds.Update,

                PermissionCatalog.ProductCategories.Read,
                PermissionCatalog.ProductCategories.Create,
                PermissionCatalog.ProductCategories.Update,
                PermissionCatalog.ProductCategories.Deactivate,

                PermissionCatalog.ClinicalTerms.Read,
                PermissionCatalog.DrugGuide.Read,
                PermissionCatalog.ClinicalTerms.Create,
                PermissionCatalog.ClinicalTerms.Update,
                PermissionCatalog.ClinicalTerms.Deactivate,

                PermissionCatalog.ClinicalSnippets.Read,
                PermissionCatalog.ClinicalSnippets.Create,
                PermissionCatalog.ClinicalSnippets.Update,
                PermissionCatalog.ClinicalSnippets.Deactivate,

                PermissionCatalog.ExaminationTemplates.Read,
                PermissionCatalog.ExaminationTemplates.Create,
                PermissionCatalog.ExaminationTemplates.Update,
                PermissionCatalog.ExaminationTemplates.Deactivate,
                PermissionCatalog.ExaminationTemplates.Apply,

                PermissionCatalog.Products.Read,
                PermissionCatalog.Products.Create,
                PermissionCatalog.Products.Update,
                PermissionCatalog.Products.Deactivate,

                PermissionCatalog.StockMovements.Read,
                PermissionCatalog.StockMovements.Create,
                PermissionCatalog.StockMovements.Correct,

                PermissionCatalog.Reminders.Read,
                PermissionCatalog.Reminders.Manage,
                PermissionCatalog.Reports.Performance,

                PermissionCatalog.Subscriptions.Read,

                PermissionCatalog.Imports.Read,
                PermissionCatalog.Imports.Manage,
                PermissionCatalog.Imports.Commit,

                // Hasta sahibi portalı: davet herkesin, iptal/kapatma/toplu davet yönetici düzeyi (ADR-031, 2026-12-03).
                PermissionCatalog.OwnerPortal.Invite,
                PermissionCatalog.OwnerPortal.Manage,

                // Online randevu talep kuyruğu (ADR-042 K4).
                PermissionCatalog.AppointmentRequests.Manage,

                // Cihaz entegrasyonu (ADR-059 K3): köprü yönetimi ve eşleşmeyen sonuçlar kutusu.
                PermissionCatalog.DeviceBridges.Manage,
                PermissionCatalog.DeviceResults.Manage,

                // AI taslak özellikleri (ADR-008, ADR-044); kullanım ayrıca kliniğin AI'si açıksa mümkündür.
                PermissionCatalog.Ai.Use,
            ],

            // Tıbbi operasyon: klinik kayıtlarını (muayene/aşı/tedavi/reçete/lab/yatış) yönetir.
            // Randevu Cancel verilmez (resepsiyon/clinic admin işi). Müşteri ve hasta açabilir (Create, 2026-11-22); müşteri Update verilmez.
            // Pets.Update verilir (kilo/medikal not güncellemesi). Payments sadece Read.
            ["Veteriner"] =
            [
                PermissionCatalog.Dashboard.Read,

                PermissionCatalog.Clients.Read,
                PermissionCatalog.Clients.Create,
                PermissionCatalog.ClientContactNotes.Create,

                PermissionCatalog.Messages.Read,
                PermissionCatalog.Messages.Reply,

                PermissionCatalog.Pets.Read,
                PermissionCatalog.Pets.Create,
                PermissionCatalog.Pets.Update,

                PermissionCatalog.Appointments.Read,
                PermissionCatalog.Appointments.Create,
                PermissionCatalog.Appointments.Complete,
                PermissionCatalog.Appointments.Reschedule,
                PermissionCatalog.Appointments.Override,

                PermissionCatalog.Examinations.Read,
                PermissionCatalog.Examinations.Create,
                PermissionCatalog.Examinations.Update,
                PermissionCatalog.Examinations.Finalize,
                PermissionCatalog.Examinations.Addendum,
                PermissionCatalog.Visits.Read,
                PermissionCatalog.Visits.Create,
                PermissionCatalog.Visits.Update,

                PermissionCatalog.Vaccinations.Read,
                PermissionCatalog.Vaccinations.Create,
                PermissionCatalog.Vaccinations.Update,

                PermissionCatalog.VaccineDefinitions.Read,

                PermissionCatalog.Administrations.Read,
                PermissionCatalog.Administrations.Create,

                PermissionCatalog.Treatments.Read,
                PermissionCatalog.Treatments.Create,
                PermissionCatalog.Treatments.Update,

                PermissionCatalog.Prescriptions.Read,
                PermissionCatalog.Prescriptions.Create,
                PermissionCatalog.Prescriptions.Update,

                PermissionCatalog.LabResults.Read,
                PermissionCatalog.LabResults.Create,
                PermissionCatalog.LabResults.Update,

                PermissionCatalog.Imaging.Read,
                PermissionCatalog.Imaging.Create,
                PermissionCatalog.Imaging.Update,
                PermissionCatalog.Imaging.Cancel,

                PermissionCatalog.Hospitalizations.Read,
                PermissionCatalog.Hospitalizations.Create,
                PermissionCatalog.Hospitalizations.Update,
                PermissionCatalog.Hospitalizations.Discharge,
                PermissionCatalog.CareInstructions.Read,
                PermissionCatalog.CareInstructions.Create,
                PermissionCatalog.CareInstructions.Update,
                PermissionCatalog.VitalMeasurements.Read,
                PermissionCatalog.VitalMeasurements.Create,
                PermissionCatalog.VitalMeasurements.Update,

                PermissionCatalog.Payments.Read,

                PermissionCatalog.Charges.Read,
                PermissionCatalog.EDocuments.Read,

                PermissionCatalog.Species.Read,
                PermissionCatalog.Breeds.Read,

                PermissionCatalog.ClinicalTerms.Read,
                PermissionCatalog.DrugGuide.Read,
                PermissionCatalog.ClinicalTerms.Create,
                PermissionCatalog.ClinicalTerms.Update,

                PermissionCatalog.ClinicalSnippets.Read,
                PermissionCatalog.ClinicalSnippets.Create,
                PermissionCatalog.ClinicalSnippets.Update,

                PermissionCatalog.ExaminationTemplates.Read,
                PermissionCatalog.ExaminationTemplates.Create,
                PermissionCatalog.ExaminationTemplates.Update,
                PermissionCatalog.ExaminationTemplates.Apply,

                PermissionCatalog.ProductCategories.Read,
                PermissionCatalog.Products.Read,
                PermissionCatalog.StockMovements.Read,

                PermissionCatalog.Reminders.Read,

                // AI taslak özellikleri (ADR-008, ADR-044); kullanım ayrıca kliniğin AI'si açıksa mümkündür.
                PermissionCatalog.Ai.Use,

                // Hasta sahibine portal daveti gönderir; iptal/kapatma/toplu davet verilmez (2026-12-03).
                PermissionCatalog.OwnerPortal.Invite,

                // Eşleşmeyen cihaz sonuçlarını hastaya bağlar (ADR-059 K3); köprü yönetimi verilmez.
                PermissionCatalog.DeviceResults.Manage,
            ],

            // Resepsiyon/operasyon: müşteri/pet, randevu (Complete hariç), ödeme yönetimi.
            // Tıbbi modüller (muayene/aşı/tedavi/reçete/lab/yatış) sadece Read. Discharge verilmez.
            ["Sekreter"] =
            [
                PermissionCatalog.Dashboard.Read,

                PermissionCatalog.Clients.Read,
                PermissionCatalog.Clients.Create,
                PermissionCatalog.Clients.Update,
                PermissionCatalog.ClientContactNotes.Create,

                PermissionCatalog.Messages.Read,
                PermissionCatalog.Messages.Reply,

                PermissionCatalog.Pets.Read,
                PermissionCatalog.Pets.Create,
                PermissionCatalog.Pets.Update,

                PermissionCatalog.Appointments.Read,
                PermissionCatalog.Appointments.Create,
                PermissionCatalog.Appointments.Cancel,
                PermissionCatalog.Appointments.NoShow,
                PermissionCatalog.Appointments.Reschedule,

                PermissionCatalog.Examinations.Read,
                PermissionCatalog.Visits.Read,
                PermissionCatalog.Visits.Create,
                PermissionCatalog.Visits.Update,
                PermissionCatalog.Vaccinations.Read,
                PermissionCatalog.VaccineDefinitions.Read,
                PermissionCatalog.Administrations.Read,

                PermissionCatalog.Treatments.Read,
                PermissionCatalog.Prescriptions.Read,
                PermissionCatalog.LabResults.Read,
                PermissionCatalog.Imaging.Read,
                PermissionCatalog.Hospitalizations.Read,
                PermissionCatalog.CareInstructions.Read,
                PermissionCatalog.VitalMeasurements.Read,

                PermissionCatalog.Payments.Read,
                PermissionCatalog.Payments.Create,
                PermissionCatalog.Payments.Update,

                PermissionCatalog.Charges.Read,
                PermissionCatalog.EDocuments.Read,
                PermissionCatalog.EDocuments.Issue,
                PermissionCatalog.Charges.Create,

                // Gün sonu kasayı sayan resepsiyondur; düzeltme ve iptal yönetici düzeyinde (ADR-012 K2).
                PermissionCatalog.CashCounts.Read,
                PermissionCatalog.CashCounts.Create,
                // Resepsiyon kasaya giriş/çıkış ve aktarım girer; kasa tanımı ve iptal yönetici düzeyinde (ADR-012 K2).
                PermissionCatalog.CashRegisters.Read,
                PermissionCatalog.CashMovements.Create,

                PermissionCatalog.Sales.Read,
                PermissionCatalog.Sales.Create,

                PermissionCatalog.Species.Read,
                PermissionCatalog.Breeds.Read,

                PermissionCatalog.ProductCategories.Read,
                PermissionCatalog.Products.Read,
                PermissionCatalog.StockMovements.Read,
                PermissionCatalog.StockMovements.Create,

                PermissionCatalog.ClinicalTerms.Read,
                PermissionCatalog.DrugGuide.Read,
                PermissionCatalog.ClinicalSnippets.Read,
                PermissionCatalog.ExaminationTemplates.Read,

                PermissionCatalog.Reminders.Read,

                // Online randevu talep kuyruğu resepsiyon işidir (ADR-042 K4).
                PermissionCatalog.AppointmentRequests.Manage,

                // Hasta sahibine portal daveti gönderir; iptal/kapatma/toplu davet verilmez (2026-12-03).
                PermissionCatalog.OwnerPortal.Invite,
            ],
        };

    /// <summary>
    /// Varsayılan paketten bilinçli çıkarılan (kullanıcı kararı) rol -> permission bağları. Seed bunları
    /// <see cref="Map"/> dışında kalan eski bağlar olarak bırakmaz, siler; yoksa karar yalnız yeni kurulumlarda geçerli olurdu.
    /// Yalnız burada listelenen çift etkilenir; diğer manuel atamalara dokunulmaz.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Revoked { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            // Uygulama iptali yönetici düzeyine ait (ADR-012, karar 2026-10-13).
            ["Veteriner"] = [PermissionCatalog.Administrations.Correct],
        };
}
