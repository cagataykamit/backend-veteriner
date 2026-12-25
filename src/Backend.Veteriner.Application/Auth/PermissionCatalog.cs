using System.Linq;
using System;
namespace Backend.Veteriner.Application.Auth;

public sealed record PermissionDefinition(
    string Code,
    string Description,
    string Group);

public static class PermissionCatalog
{
    public static class Permissions
    {
        public const string Read = "Permissions.Read";
        public const string Write = "Permissions.Write";
    }

    public static class Users
    {
        public const string Read = "Users.Read";
        public const string Write = "Users.Write";
    }

    public static class Roles
    {
        public const string Read = "Roles.Read";
        public const string Write = "Roles.Write";
    }

    public static class Outbox
    {
        public const string Read = "Outbox.Read";
        public const string Write = "Outbox.Write";
    }

    public static class Tenants
    {
        public const string Read = "Tenants.Read";
        public const string Create = "Tenants.Create";
        public const string InviteCreate = "Tenants.InviteCreate";
    }

    public static class Subscriptions
    {
        public const string Read = "Subscriptions.Read";
        public const string Manage = "Subscriptions.Manage";
    }

    /// <summary>Dış API anahtarları (TIER-009): oluşturma, listeleme ve iptal tek izinde; anahtar kiracının tüm müşteri verisini okur.</summary>
    public static class ApiKeys
    {
        public const string Manage = "ApiKeys.Manage";
    }

    /// <summary>Cihaz köprüleri (ADR-059 K3): köprü kaydı, anahtar döndürme ve iptal tek izinde (yönetici düzeyi).</summary>
    public static class DeviceBridges
    {
        public const string Manage = "DeviceBridges.Manage";
    }

    /// <summary>Cihaz sonuçları (ADR-059 K7): eşleşmeyen sonuçlar kutusu; görme, hastaya bağlama, yok sayma.</summary>
    public static class DeviceResults
    {
        public const string Manage = "DeviceResults.Manage";
    }

    /// <summary>Size özel geliştirme talepleri (TIER-010): kiracının taleplerini listeleme ve yeni talep açma tek izinde.</summary>
    public static class CustomDevelopmentRequests
    {
        public const string Manage = "CustomDevelopmentRequests.Manage";
    }

    public static class Clinics
    {
        public const string Read = "Clinics.Read";
        public const string Create = "Clinics.Create";
        public const string Update = "Clinics.Update";
    }

    public static class Clients
    {
        public const string Read = "Clients.Read";
        public const string Create = "Clients.Create";
        public const string Update = "Clients.Update";

        /// <summary>Yumuşak silme, "Silinenler" listesi ve geri yükleme (ADR-054 K8).</summary>
        public const string Delete = "Clients.Delete";

        /// <summary>KVKK silme talebi için geri alınamaz anonimleştirme ve önizlemesi (ADR-055 K7).</summary>
        public const string Anonymize = "Clients.Anonymize";
    }

    /// <summary>Müşteri görüşme notları (P4-14; CLIENT_CONTACT_NOTES_API_CONTRACT.md). Okuma <c>Clients.Read</c> ile.</summary>
    public static class ClientContactNotes
    {
        /// <summary>Not yazma; kendi notunu düzenleme ve silme.</summary>
        public const string Create = "ClientContactNotes.Create";

        /// <summary>Başkasının notunu düzenleme ve silme (yönetici düzeyi).</summary>
        public const string Manage = "ClientContactNotes.Manage";
    }

    /// <summary>Hasta sahibiyle mesajlaşma (ADR-060; MESSAGING_API_CONTRACT.md). Klinik anahtarı <c>Clinics.Update</c> ile.</summary>
    public static class Messages
    {
        public const string Read = "Messages.Read";

        /// <summary>Yazma, üstlenme, devretme, kapatma ve hasta bağlama.</summary>
        public const string Reply = "Messages.Reply";
    }

    public static class Pets
    {
        public const string Read = "Pets.Read";
        public const string Create = "Pets.Create";
        public const string Update = "Pets.Update";

        /// <summary>Yumuşak silme, "Silinenler" listesi ve geri yükleme (ADR-054 K8).</summary>
        public const string Delete = "Pets.Delete";
    }

    public static class Species
    {
        public const string Read = "Species.Read";
        public const string Create = "Species.Create";
        public const string Update = "Species.Update";
    }

    public static class Breeds
    {
        public const string Read = "Breeds.Read";
        public const string Create = "Breeds.Create";
        public const string Update = "Breeds.Update";
    }

    public static class Appointments
    {
        public const string Read = "Appointments.Read";
        public const string Create = "Appointments.Create";
        public const string Cancel = "Appointments.Cancel";
        public const string NoShow = "Appointments.NoShow";
        public const string Complete = "Appointments.Complete";
        public const string Reschedule = "Appointments.Reschedule";

        /// <summary>Gerekçeyle çakışan, çift, mesai dışı ya da kapalı günde randevu (süreç denetimi bulgu 5/52).</summary>
        public const string Override = "Appointments.Override";
    }

    public static class Dashboard
    {
        public const string Read = "Dashboard.Read";
    }

    /// <summary>Kişi performansı raporları (TIER-004; UX taslağı S1): hekim bazlı muayene ve ciro.</summary>
    public static class Reports
    {
        public const string Performance = "Reports.Performance";
    }

    public static class Reminders
    {
        public const string Read = "Reminders.Read";
        public const string Manage = "Reminders.Manage";
    }

    public static class Examinations
    {
        public const string Read = "Examinations.Read";
        public const string Create = "Examinations.Create";
        public const string Update = "Examinations.Update";
        public const string Finalize = "Examinations.Finalize";
        public const string Addendum = "Examinations.Addendum";
    }

    public static class Visits
    {
        public const string Read = "Visits.Read";
        public const string Create = "Visits.Create";
        public const string Update = "Visits.Update";
        public const string Correct = "Visits.Correct";
    }

    public static class Vaccinations
    {
        public const string Read = "Vaccinations.Read";
        public const string Create = "Vaccinations.Create";
        public const string Update = "Vaccinations.Update";
    }

    public static class VaccineDefinitions
    {
        public const string Read = "VaccineDefinitions.Read";
        public const string Create = "VaccineDefinitions.Create";
        public const string Update = "VaccineDefinitions.Update";
    }

    public static class Payments
    {
        public const string Read = "Payments.Read";
        public const string Create = "Payments.Create";
        public const string Update = "Payments.Update";
        public const string Correct = "Payments.Correct";
    }

    public static class Charges
    {
        public const string Read = "Charges.Read";
        public const string Create = "Charges.Create";
        public const string Correct = "Charges.Correct";
    }

    /// <summary>e-belge (ADR-036 Dilim 3–4): okuma, kesme (yeniden deneme ve vazgeçme dahil) ve iptal ayrı.</summary>
    public static class EDocuments
    {
        public const string Read = "EDocuments.Read";
        public const string Issue = "EDocuments.Issue";
        public const string Cancel = "EDocuments.Cancel";
    }

    /// <summary>Günlük kasa sayımı (TIER-008): okuma, kaydetme ve gerekçeli düzeltme/iptal ayrı.</summary>
    public static class CashCounts
    {
        public const string Read = "CashCounts.Read";
        public const string Create = "CashCounts.Create";
        public const string Correct = "CashCounts.Correct";
    }

    /// <summary>Kasa tanımları ve gelir/gider türleri (TIER-008): okuma; tanım ve hareket iptali yönetici düzeyinde.</summary>
    public static class CashRegisters
    {
        public const string Read = "CashRegisters.Read";
        public const string Manage = "CashRegisters.Manage";
    }

    /// <summary>Kasa giriş/çıkışı ve kasalar arası aktarım (TIER-008): kayıt ve gerekçeli iptal ayrı.</summary>
    public static class CashMovements
    {
        public const string Create = "CashMovements.Create";
        public const string Void = "CashMovements.Void";
    }

    /// <summary>Gider kaydı (M1): kliniğin yaptığı ödemeler ve gelir-gider raporu; her pakette, yönetici düzeyinde.</summary>
    public static class Expenses
    {
        public const string Read = "Expenses.Read";
        public const string Create = "Expenses.Create";
        public const string Void = "Expenses.Void";
    }

    public static class Administrations
    {
        public const string Read = "Administrations.Read";
        public const string Create = "Administrations.Create";
        public const string Correct = "Administrations.Correct";
    }

    public static class Sales
    {
        public const string Read = "Sales.Read";
        public const string Create = "Sales.Create";
        public const string Correct = "Sales.Correct";
    }

    public static class Treatments
    {
        public const string Read = "Treatments.Read";
        public const string Create = "Treatments.Create";
        public const string Update = "Treatments.Update";
    }

    public static class Prescriptions
    {
        public const string Read = "Prescriptions.Read";
        public const string Create = "Prescriptions.Create";
        public const string Update = "Prescriptions.Update";
    }

    public static class LabResults
    {
        public const string Read = "LabResults.Read";
        public const string Create = "LabResults.Create";
        public const string Update = "LabResults.Update";
    }

    public static class Imaging
    {
        public const string Read = "Imaging.Read";
        public const string Create = "Imaging.Create";
        public const string Update = "Imaging.Update";
        public const string Cancel = "Imaging.Cancel";
    }

    public static class Hospitalizations
    {
        public const string Read = "Hospitalizations.Read";
        public const string Create = "Hospitalizations.Create";
        public const string Update = "Hospitalizations.Update";
        public const string Discharge = "Hospitalizations.Discharge";
    }

    public static class CareInstructions
    {
        public const string Read = "CareInstructions.Read";
        public const string Create = "CareInstructions.Create";
        public const string Update = "CareInstructions.Update";
    }

    public static class VitalMeasurements
    {
        public const string Read = "VitalMeasurements.Read";
        public const string Create = "VitalMeasurements.Create";
        public const string Update = "VitalMeasurements.Update";
    }

    public static class ProductCategories
    {
        public const string Read = "ProductCategories.Read";
        public const string Create = "ProductCategories.Create";
        public const string Update = "ProductCategories.Update";
        public const string Deactivate = "ProductCategories.Deactivate";
    }

    /// <summary>Tanı/şikâyet sözlüğü (ADR-020 S3). Etkinleştirme de <see cref="Deactivate"/> ile yapılır (liste düzeni).</summary>
    public static class ClinicalTerms
    {
        public const string Read = "ClinicalTerms.Read";
        public const string Create = "ClinicalTerms.Create";
        public const string Update = "ClinicalTerms.Update";
        public const string Deactivate = "ClinicalTerms.Deactivate";
    }

    /// <summary>İlaç rehberi (REF-001, ADR-049): global ruhsatlı ürün kataloğunu okuma; her rolde.</summary>
    public static class DrugGuide
    {
        public const string Read = "DrugGuide.Read";
    }

    /// <summary>
    /// Klinik metin parçaları (EXAM-011/012): <c>#kısayol</c> ile muayene metin alanına eklenen hazır metinler. Etkinleştirme de
    /// <see cref="Deactivate"/> ile yapılır. Ekleme istemci tarafındadır; <see cref="Read"/> seçici için yeter.
    /// </summary>
    public static class ClinicalSnippets
    {
        public const string Read = "ClinicalSnippets.Read";
        public const string Create = "ClinicalSnippets.Create";
        public const string Update = "ClinicalSnippets.Update";
        public const string Deactivate = "ClinicalSnippets.Deactivate";
    }

    /// <summary>
    /// Muayene şablonu / tedavi paketi (ADR-020 S4). Etkinleştirme de <see cref="Deactivate"/> ile yapılır. <see cref="Apply"/> şablonu
    /// muayeneye uygular (metin + işlem satırları); uç ayrıca <c>Examinations.Update</c> ve <c>Administrations.Create</c> ister.
    /// </summary>
    public static class ExaminationTemplates
    {
        public const string Read = "ExaminationTemplates.Read";
        public const string Create = "ExaminationTemplates.Create";
        public const string Update = "ExaminationTemplates.Update";
        public const string Deactivate = "ExaminationTemplates.Deactivate";
        public const string Apply = "ExaminationTemplates.Apply";
    }

    public static class Products
    {
        public const string Read = "Products.Read";
        public const string Create = "Products.Create";
        public const string Update = "Products.Update";
        public const string Deactivate = "Products.Deactivate";
    }

    public static class StockMovements
    {
        public const string Read = "StockMovements.Read";
        public const string Create = "StockMovements.Create";
        public const string Correct = "StockMovements.Correct";
    }

    /// <summary>Müşteri/hasta/aşı geçmişi içe aktarma (ADR-019 K8: yalnız yönetici düzeyi).</summary>
    public static class Imports
    {
        public const string Read = "Imports.Read";
        public const string Manage = "Imports.Manage";
        public const string Commit = "Imports.Commit";
    }

    /// <summary>
    /// Hasta sahibi portalı (ADR-031 K6). <c>Invite</c>: bağ durumunu görme ve tek tek davet gönderme (resepsiyon ve hekim de,
    /// 2026-12-03). <c>Manage</c>: davet iptali, erişimi kapatma, toplu davet ve gelen kutusu; yönetici düzeyi.
    /// </summary>
    public static class OwnerPortal
    {
        public const string Invite = "OwnerPortal.Invite";
        public const string Manage = "OwnerPortal.Manage";
    }

    /// <summary>Online randevu talepleri (ADR-042 K4): kuyruğu görme, onay/red. Klinik yöneticisi ve resepsiyon.</summary>
    public static class AppointmentRequests
    {
        public const string Manage = "AppointmentRequests.Manage";
    }

    /// <summary>Kiracının tüm verisini tek pakette dışa aktarma (veri taşınabilirliği; DATA_EXPORT_API_CONTRACT.md). Yalnız Admin ve Owner.</summary>
    public static class DataExport
    {
        public const string Manage = "DataExport.Manage";
    }

    /// <summary>AI taslak özellikleri (ADR-008, ADR-044; AI_HISTORY_SUMMARY_API_CONTRACT.md). Kullanım ayrıca kliniğin AI'sinin açık olmasına bağlıdır.</summary>
    public static class Ai
    {
        public const string Use = "Ai.Use";
    }

    public static class Admin
    {
        public const string Diagnostics = "Admin.Diagnostics";
    }

    public static class Test
    {
        public const string FeatureRun = "Test.Feature.Run";
        public const string ForbiddenProbe = "Test.Forbidden.Probe";
    }

    public static readonly PermissionDefinition[] All =
    {
        new(Permissions.Read, "Permission kayıtlarını görüntüleme yetkisi", "Permissions"),
        new(Permissions.Write, "Permission kayıtlarını oluşturma ve güncelleme yetkisi", "Permissions"),

        new(Users.Read, "Kullanıcıları görüntüleme yetkisi", "Users"),
        new(Users.Write, "Kullanıcı oluşturma ve güncelleme yetkisi", "Users"),

        new(Roles.Read, "Rol ve claim kayıtlarını görüntüleme yetkisi", "Roles"),
        new(Roles.Write, "Rol ve claim atama/değiştirme yetkisi", "Roles"),

        new(Outbox.Read, "Outbox kayıtlarını görüntüleme yetkisi", "Outbox"),
        new(Outbox.Write, "Outbox üzerinde yönetim işlemleri yapma yetkisi", "Outbox"),

        new(Tenants.Read, "Kiracıları listeleme ve görüntüleme yetkisi", "Tenants"),
        new(Tenants.Create, "Kiracı oluşturma yetkisi", "Tenants"),
        new(Tenants.InviteCreate, "Kiracıya kullanıcı daveti oluşturma yetkisi", "Tenants"),

        new(Subscriptions.Read, "Kiracı abonelik özetini görüntüleme yetkisi", "Subscriptions"),
        new(Subscriptions.Manage, "Kiracı abonelik checkout/aktivasyon yönetimi yetkisi", "Subscriptions"),

        new(ApiKeys.Manage, "Dış API anahtarı oluşturma, listeleme ve iptal etme yetkisi", "ApiKeys"),
        new(DeviceBridges.Manage, "Cihaz köprüsü ekleme, anahtar döndürme ve iptal etme yetkisi", "DeviceBridges"),
        new(DeviceResults.Manage, "Eşleşmeyen cihaz sonuçlarını görme, hastaya bağlama ve yok sayma yetkisi", "DeviceResults"),

        new(CustomDevelopmentRequests.Manage, "Size özel geliştirme taleplerini görüntüleme ve yeni talep açma yetkisi", "CustomDevelopmentRequests"),

        new(Clinics.Read, "Klinikleri listeleme ve görüntüleme yetkisi", "Clinics"),
        new(Clinics.Create, "Klinik oluşturma yetkisi", "Clinics"),
        new(Clinics.Update, "Klinik bilgilerini güncelleme ve aktif/pasif durumunu değiştirme yetkisi", "Clinics"),

        new(Clients.Read, "Müşterileri listeleme ve görüntüleme yetkisi", "Clients"),
        new(Clients.Create, "Müşteri oluşturma yetkisi", "Clients"),
        new(Clients.Update, "Müşteri bilgilerini güncelleme yetkisi", "Clients"),
        new(Clients.Delete, "Müşteriyi silme, silinenleri görme ve geri yükleme yetkisi", "Clients"),
        new(Clients.Anonymize, "KVKK silme talebi için müşteri ve hayvanlarını anonimleştirme yetkisi (geri alınamaz)", "Clients"),
        new(ClientContactNotes.Create, "Müşteri kartına görüşme notu yazma, kendi notunu düzenleme ve silme yetkisi", "Clients"),
        new(ClientContactNotes.Manage, "Başkasının yazdığı görüşme notunu düzenleme ve silme yetkisi", "Clients"),

        new(Messages.Read, "Hasta sahipleriyle yazışmaları görüntüleme yetkisi", "Messages"),
        new(Messages.Reply, "Hasta sahibine yazma, konuşmayı üstlenme, devretme ve kapatma yetkisi", "Messages"),

        new(Pets.Read, "Hayvan kayıtlarını listeleme ve görüntüleme yetkisi", "Pets"),
        new(Pets.Create, "Hayvan kaydı oluşturma yetkisi", "Pets"),
        new(Pets.Update, "Hayvan kaydı güncelleme yetkisi", "Pets"),
        new(Pets.Delete, "Hasta kaydını silme, silinenleri görme ve geri yükleme yetkisi", "Pets"),

        new(Species.Read, "Tür (species) referanslarını listeleme ve görüntüleme yetkisi", "Species"),
        new(Species.Create, "Tür (species) oluşturma yetkisi", "Species"),
        new(Species.Update, "Tür (species) güncelleme yetkisi", "Species"),

        new(Breeds.Read, "Irk (breed) referanslarını listeleme ve görüntüleme yetkisi", "Breeds"),
        new(Breeds.Create, "Irk (breed) oluşturma yetkisi", "Breeds"),
        new(Breeds.Update, "Irk (breed) güncelleme yetkisi", "Breeds"),

        new(Appointments.Read, "Randevuları listeleme ve görüntüleme yetkisi", "Appointments"),
        new(Appointments.Create, "Randevu oluşturma yetkisi", "Appointments"),
        new(Appointments.Cancel, "Planlanmış randevuyu iptal etme yetkisi", "Appointments"),
        new(Appointments.NoShow, "Randevulu hastanın gelmediğini işaretleme ve geri alma yetkisi", "Appointments"),
        new(Appointments.Complete, "Planlanmış randevuyu tamamlama yetkisi", "Appointments"),
        new(Appointments.Reschedule, "Planlanmış randevuyu yeniden zamanlama yetkisi", "Appointments"),
        new(Appointments.Override, "Gerekçe yazarak çakışan, çift, mesai dışı ya da kapalı günde randevu kaydetme yetkisi", "Appointments"),

        new(Dashboard.Read, "Klinik paneli özet dashboard verilerini görüntüleme yetkisi", "Dashboard"),

        new(Reports.Performance, "Hekim bazlı muayene ve ciro raporunu görüntüleme yetkisi", "Reports"),

        new(Reminders.Read, "Reminder ayarlarını ve reminder loglarını görüntüleme yetkisi", "Reminders"),
        new(Reminders.Manage, "Reminder ayarlarını güncelleme yetkisi", "Reminders"),

        new(Examinations.Read, "Muayene kayıtlarını listeleme ve görüntüleme yetkisi", "Examinations"),
        new(Examinations.Create, "Muayene kaydı oluşturma yetkisi", "Examinations"),
        new(Examinations.Update, "Muayene kaydı güncelleme yetkisi", "Examinations"),
        new(Examinations.Finalize, "Muayene kaydını kesinleştirme yetkisi", "Examinations"),
        new(Examinations.Addendum, "Kesinleşmiş muayeneye ek not yazma yetkisi", "Examinations"),

        new(Visits.Read, "Geliş kayıtlarını ve Bugün görünümünü görüntüleme yetkisi", "Visits"),
        new(Visits.Create, "Geliş kaydı oluşturma yetkisi", "Visits"),
        new(Visits.Update, "Geliş bakım durumunu ilerletme yetkisi", "Visits"),
        new(Visits.Correct, "Geliş kaydını gerekçeyle düzeltme yetkisi", "Visits"),

        new(Vaccinations.Read, "Aşı kayıtlarını listeleme ve görüntüleme yetkisi", "Vaccinations"),
        new(Vaccinations.Create, "Aşı kaydı oluşturma yetkisi", "Vaccinations"),
        new(Vaccinations.Update, "Aşı kaydı güncelleme yetkisi", "Vaccinations"),

        new(VaccineDefinitions.Read, "Aşı kataloğu tanımlarını listeleme ve görüntüleme yetkisi", "VaccineDefinitions"),
        new(VaccineDefinitions.Create, "Kiracıya özel aşı kataloğu tanımı oluşturma yetkisi", "VaccineDefinitions"),
        new(VaccineDefinitions.Update, "Kiracıya özel aşı kataloğu tanımını güncelleme ve aktif/pasif yönetimi yetkisi", "VaccineDefinitions"),

        new(Payments.Read, "Ödeme kayıtlarını listeleme ve görüntüleme yetkisi", "Payments"),
        new(Payments.Create, "Ödeme kaydı oluşturma yetkisi", "Payments"),
        new(Payments.Update, "Ödeme kaydı güncelleme yetkisi", "Payments"),
        new(Payments.Correct, "Ödeme tutarı/müşteri/klinik/para birimi düzeltme yetkisi (gerekçeli)", "Payments"),

        new(Charges.Read, "Ücret kayıtlarını listeleme ve görüntüleme yetkisi", "Charges"),
        new(Charges.Create, "Ücret kaydı oluşturma yetkisi", "Charges"),
        new(Charges.Correct, "Ücret kaydını gerekçeyle düzeltme/iptal yetkisi", "Charges"),

        new(EDocuments.Read, "e-belgeleri (e-SMM, e-Arşiv, e-Fatura) ve belgesiz ücretleri görüntüleme, PDF indirme yetkisi", "EDocuments"),
        new(EDocuments.Issue, "Ücret ve satıştan e-belge kesme, hatalı belgeyi yeniden deneme veya vazgeçme yetkisi", "EDocuments"),
        new(EDocuments.Cancel, "Kesilmiş e-belgeyi gerekçeyle iptal etme yetkisi", "EDocuments"),

        new(CashCounts.Read, "Günlük kasa sayımını ve geçmiş sayımları görüntüleme yetkisi", "CashCounts"),
        new(CashCounts.Create, "Günlük kasa sayımını kaydetme yetkisi", "CashCounts"),
        new(CashCounts.Correct, "Kasa sayımını gerekçeyle düzeltme/iptal yetkisi", "CashCounts"),

        new(CashRegisters.Read, "Kasaları, gelir/gider türlerini, kasa hareketlerini ve kasa raporunu görüntüleme yetkisi", "CashRegisters"),
        new(CashRegisters.Manage, "Kasa ve gelir/gider türü tanımlama, düzenleme ve pasife alma yetkisi", "CashRegisters"),
        new(CashMovements.Create, "Kasa giriş/çıkışı ve kasalar arası aktarım kaydetme yetkisi", "CashMovements"),
        new(CashMovements.Void, "Kasa hareketini ve aktarımı gerekçeyle iptal etme yetkisi", "CashMovements"),
        new(Expenses.Read, "Giderleri ve gelir-gider raporunu görüntüleme yetkisi", "Expenses"),
        new(Expenses.Create, "Gider (kira, maaş, fatura vb.) kaydetme ve belge ekleme yetkisi", "Expenses"),
        new(Expenses.Void, "Gideri gerekçeyle iptal etme yetkisi", "Expenses"),

        new(Administrations.Read, "Uygulama kayıtlarını listeleme ve görüntüleme yetkisi", "Administrations"),
        new(Administrations.Create, "Hastaya uygulanan ürünü kaydetme yetkisi (stok düşer)", "Administrations"),
        new(Administrations.Correct, "Uygulama kaydını gerekçeyle iptal etme yetkisi (stok geri verilir)", "Administrations"),

        new(Sales.Read, "Doğrudan satış kayıtlarını listeleme ve görüntüleme yetkisi", "Sales"),
        new(Sales.Create, "Muayenesiz ürün satışı oluşturma yetkisi (stok düşer, ücret ve ödeme yazılır)", "Sales"),
        new(Sales.Correct, "Satışı gerekçeyle iptal etme yetkisi (ödeme/ücret iptal edilir, stok iade veya zarar)", "Sales"),

        new(Treatments.Read, "Tedavi kayıtlarını listeleme ve görüntüleme yetkisi", "Treatments"),
        new(Treatments.Create, "Tedavi kaydı oluşturma yetkisi", "Treatments"),
        new(Treatments.Update, "Tedavi kaydı güncelleme yetkisi", "Treatments"),

        new(Prescriptions.Read, "Reçete kayıtlarını listeleme ve görüntüleme yetkisi", "Prescriptions"),
        new(Prescriptions.Create, "Reçete kaydı oluşturma yetkisi", "Prescriptions"),
        new(Prescriptions.Update, "Reçete kaydı güncelleme yetkisi", "Prescriptions"),

        new(LabResults.Read, "Laboratuvar sonuçlarını listeleme ve görüntüleme yetkisi", "LabResults"),
        new(LabResults.Create, "Laboratuvar sonucu oluşturma yetkisi", "LabResults"),
        new(LabResults.Update, "Laboratuvar sonucu güncelleme yetkisi", "LabResults"),

        new(Imaging.Read, "Görüntüleme kayıtlarını ve dosyalarını listeleme ve görüntüleme yetkisi", "Imaging"),
        new(Imaging.Create, "Görüntüleme kaydı oluşturma ve dosya yükleme yetkisi", "Imaging"),
        new(Imaging.Update, "Görüntüleme kaydını güncelleme yetkisi", "Imaging"),
        new(Imaging.Cancel, "Görüntüleme kaydını gerekçeyle iptal etme yetkisi", "Imaging"),

        new(Hospitalizations.Read, "Yatış kayıtlarını listeleme ve görüntüleme yetkisi", "Hospitalizations"),
        new(Hospitalizations.Create, "Yatış kaydı oluşturma yetkisi", "Hospitalizations"),
        new(Hospitalizations.Update, "Yatış kaydı güncelleme yetkisi", "Hospitalizations"),
        new(Hospitalizations.Discharge, "Yatış kaydını taburcu etme yetkisi", "Hospitalizations"),

        new(CareInstructions.Read, "Bakım talimatlarını listeleme ve görüntüleme yetkisi", "CareInstructions"),
        new(CareInstructions.Create, "Bakım talimatı oluşturma yetkisi", "CareInstructions"),
        new(CareInstructions.Update, "Bakım talimatı güncelleme yetkisi", "CareInstructions"),

        new(VitalMeasurements.Read, "Vital ölçümlerini ve eğilimini listeleme ve görüntüleme yetkisi", "VitalMeasurements"),
        new(VitalMeasurements.Create, "Vital ölçümü kaydetme yetkisi", "VitalMeasurements"),
        new(VitalMeasurements.Update, "Vital ölçümünü güncelleme ve gerekçeyle iptal etme yetkisi", "VitalMeasurements"),

        new(ProductCategories.Read, "Ürün kategorilerini listeleme ve görüntüleme yetkisi", "ProductCategories"),
        new(ProductCategories.Create, "Ürün kategorisi oluşturma yetkisi", "ProductCategories"),
        new(ProductCategories.Update, "Ürün kategorisi güncelleme yetkisi", "ProductCategories"),
        new(ProductCategories.Deactivate, "Ürün kategorisini pasifleştirme yetkisi", "ProductCategories"),

        new(ClinicalTerms.Read, "Tanı/şikâyet sözlüğünü listeleme ve arama yetkisi", "ClinicalTerms"),
        new(ClinicalTerms.Create, "Kliniğe özel tanı/şikâyet sözlük kaydı ekleme yetkisi", "ClinicalTerms"),
        new(ClinicalTerms.Update, "Kliniğe özel tanı/şikâyet sözlük kaydının adını düzeltme yetkisi", "ClinicalTerms"),
        new(ClinicalTerms.Deactivate, "Kliniğe özel tanı/şikâyet sözlük kaydını pasifleştirme ve yeniden etkinleştirme yetkisi", "ClinicalTerms"),

        new(DrugGuide.Read, "İlaç rehberini (ruhsatlı ürün kataloğu) arama ve okuma yetkisi", "DrugGuide"),

        new(ClinicalSnippets.Read, "Klinik metin parçalarını listeleme ve muayenede kullanma yetkisi", "ClinicalSnippets"),
        new(ClinicalSnippets.Create, "Klinik metin parçası ekleme yetkisi", "ClinicalSnippets"),
        new(ClinicalSnippets.Update, "Klinik metin parçasını düzenleme yetkisi", "ClinicalSnippets"),
        new(ClinicalSnippets.Deactivate, "Klinik metin parçasını pasifleştirme ve yeniden etkinleştirme yetkisi", "ClinicalSnippets"),

        new(ExaminationTemplates.Read, "Muayene şablonlarını listeleme ve görüntüleme yetkisi", "ExaminationTemplates"),
        new(ExaminationTemplates.Create, "Kliniğe özel muayene şablonu ekleme yetkisi", "ExaminationTemplates"),
        new(ExaminationTemplates.Update, "Kliniğe özel muayene şablonunu güncelleme yetkisi", "ExaminationTemplates"),
        new(ExaminationTemplates.Deactivate, "Kliniğe özel muayene şablonunu pasifleştirme ve yeniden etkinleştirme yetkisi", "ExaminationTemplates"),
        new(ExaminationTemplates.Apply, "Muayene şablonunu muayeneye uygulama yetkisi", "ExaminationTemplates"),

        new(Products.Read, "Ürünleri listeleme ve görüntüleme yetkisi", "Products"),
        new(Products.Create, "Ürün oluşturma yetkisi", "Products"),
        new(Products.Update, "Ürün güncelleme yetkisi", "Products"),
        new(Products.Deactivate, "Ürünü pasifleştirme yetkisi", "Products"),

        new(StockMovements.Read, "Stok hareketlerini listeleme ve görüntüleme yetkisi", "StockMovements"),
        new(StockMovements.Create, "Stok giriş/çıkış/düzeltme dahil hareket kaydı oluşturma yetkisi", "StockMovements"),
        new(StockMovements.Correct, "Stok hareketini gerekçeyle geri alma (ters hareket) yetkisi", "StockMovements"),

        new(Imports.Read, "İçe aktarma partilerini, önizlemeyi ve hata raporunu görüntüleme yetkisi", "Imports"),
        new(Imports.Manage, "İçe aktarma partisi yükleme, eşleme, doğrulama ve taslak silme yetkisi", "Imports"),
        new(Imports.Commit, "İçe aktarmayı onaylayıp uygulama, hatırlatmaları serbest bırakma ve geri alma yetkisi", "Imports"),

        new(OwnerPortal.Invite, "Hasta sahibinin portal durumunu görme ve müşteriye portal daveti gönderme yetkisi", "OwnerPortal"),
        new(OwnerPortal.Manage, "Hasta sahibi portalı davetini iptal etme, erişimi kapatma, toplu davet ve portal gelen kutusu yetkisi", "OwnerPortal"),

        new(AppointmentRequests.Manage, "Online randevu taleplerini görme, onaylama ve reddetme yetkisi", "AppointmentRequests"),

        new(DataExport.Manage, "Kiracının tüm verisini dışa aktarma paketini isteme, durumunu görme ve indirme yetkisi", "DataExport"),

        new(Ai.Use, "AI taslak özelliklerini (hasta geçmişi özeti) kullanma yetkisi", "Ai"),

        new(Admin.Diagnostics, "Tanılama ve yönetim kontrollerine erişim yetkisi", "Diagnostics"),

        new(Test.FeatureRun, "Test amaçlı özellikleri çalıştırma yetkisi", "Test"),
        new(Test.ForbiddenProbe, "Forbidden test endpoint", "Test"),
    };

    public static IReadOnlyCollection<string> AllCodes =>
        All.Select(x => x.Code).ToArray();

    public static bool Contains(string code) =>
        AllCodes.Contains(code, StringComparer.OrdinalIgnoreCase);
}
