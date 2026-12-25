using System.Reflection;
using Backend.Veteriner.Application.AppointmentRequests;
using Backend.Veteriner.Application.AppointmentRequests.Public;
using Backend.Veteriner.Application.AppointmentRequests.Staff;
using Backend.Veteriner.Application.Appointments;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.Appointments.Availability;
using Backend.Veteriner.Application.Appointments.OwnerLinks;
using Backend.Veteriner.Application.Waitlist;
using Backend.Veteriner.Application.Clinics.OnlineBooking;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.ClinicSites;
using Backend.Veteriner.Application.ClinicSites.Public;
using Backend.Veteriner.Application.VetFinder.Public;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Billing;
using Backend.Veteriner.Application.Reports.Hub;
using Backend.Veteriner.Application.Reports.IncomeExpense;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Access;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Hospitalizations.Wards.Access;
using Backend.Veteriner.Application.Imaging.Access;
using Backend.Veteriner.Application.Imports;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Application.Imports.Reading;
using Backend.Veteriner.Application.Imports.Rollback;
using Backend.Veteriner.Application.Imports.Validation;
using Backend.Veteriner.Application.LabResults.Access;
using Backend.Veteriner.Application.ExternalApi;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Invites;
using Backend.Veteriner.Application.OwnerPortal.MarketingOptOut;
using Backend.Veteriner.Application.OwnerPortal.Sessions;
using Backend.Veteriner.Application.Pets.Timeline;
using Backend.Veteriner.Application.Public.TrialSignup;
using Backend.Veteriner.Application.Common.Security;
using Backend.Veteriner.Application.Reminders.Marketing;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Sales;
using Backend.Veteriner.Application.SalesPartners;
using Backend.Veteriner.Application.StockBatches;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Billing;
using Backend.Veteriner.Application.Tenants.Invites;
using Backend.Veteriner.Application.VaccinationSchedules;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Veteriner.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = Assembly.GetExecutingAssembly();

        // Mediator kaydı ve pipeline sırası Api bileşim kökünde (MediatorConfiguration, ADR-038): kaynak üretici yalnız orada çalışır.

        services.AddScoped<TenantSubscriptionEffectiveWriteEvaluator>();
        services.AddScoped<ITrialLimitPolicy, TrialLimitPolicy>();
        services.AddScoped<ITrialQuotaGuard, TrialQuotaGuard>();
        services.AddScoped<TenantSubscriptionSeatEvaluator>();
        services.AddScoped<TenantPlanFeatureEvaluator>();
        services.AddScoped<TenantInviteAcceptanceService>();
        services.AddScoped<TenantMemberManagementAccess>();
        services.AddScoped<Tenants.Closure.TenantDeletionGate>();
        services.AddScoped<Tenants.Closure.AdminTenantDetailReader>();
        services.AddScoped<Tenants.Accounts.AdminTenantAccounts>();
        services.AddScoped<Tenants.Closure.TenantClosureWrites>();
        services.AddScoped<ISubscriptionCheckoutActivationService, SubscriptionCheckoutActivationService>();
        services.AddScoped<ICheckoutPaymentReconciler, CheckoutPaymentReconciler>();
        services.AddScoped<IDuplicatePaymentRefunder, DuplicatePaymentRefunder>();

        // Satış ortağı indirim kodu (ADR-037): kod kullanımı, checkout indirimi ve tahsilat komisyonu.
        services.AddScoped<DiscountCodeRedemptionService>();
        services.AddScoped<ISalesPartnerDiscountBilling, SalesPartnerDiscountBilling>();
        services.AddScoped<IClinicAssignmentAccessGuard, ClinicAssignmentAccessGuard>();
        services.AddScoped<IClinicReadScopeResolver, ClinicReadScopeResolver>();
        services.AddScoped<IHospitalizationWardClinicAccess, HospitalizationWardClinicAccess>();
        services.AddScoped<ClinicDefinitionAccess>();
        services.AddScoped<VaccinationScheduleReader>();
        services.AddScoped<AppointmentAssignment>();
        // Gerekçeli planlama kuralı aşma (süreç denetimi bulgu 5/52).
        services.AddScoped<AppointmentScheduleOverridePolicy>();
        services.AddScoped<AppointmentAvailabilityService>();
        services.AddScoped<OnlineBookingClinicResolver>();
        services.AddScoped<AppointmentOwnerLinkIssuer>();
        services.AddScoped<AppointmentOwnerLinkResolver>();
        services.AddScoped<AppointmentOwnerLinkActions>();

        // Müşteri/hasta yumuşak silme engelleri (ADR-054 K5).
        services.AddScoped<Clients.Deletion.RecordDeletionBlockerReader>();
        // KVKK anonimleştirme önizleme sayıları (ADR-055 K4).
        services.AddScoped<Clients.Anonymization.ClientAnonymizationCounter>();
        // Müşteri hesap ekstresi (M4): ekran, PDF, e-posta ve WhatsApp bakiye özeti aynı okuyucuyu kullanır.
        services.AddScoped<Clients.Statements.ClientStatementReader>();

        // Bekleme listesi (TIER-018): teklif gönderimi, panel erişimi, kabul bağlantısı ve işleyici.
        services.AddScoped<Waitlist.WaitlistOfferService>();
        services.AddScoped<Waitlist.WaitlistAccess>();
        services.AddScoped<Waitlist.WaitlistSlotReader>();
        services.AddScoped<Waitlist.WaitlistOfferLinkResolver>();
        services.AddScoped<Waitlist.WaitlistOfferLinkActions>();
        services.AddScoped<Waitlist.WaitlistOfferProcessor>();

        // Bekleme listesi (TIER-018): teklif gönderimi, kabul bağlantısı ve işleyici.
        services.AddScoped<WaitlistOfferService>();
        services.AddScoped<WaitlistAccess>();
        services.AddScoped<WaitlistSlotReader>();
        services.AddScoped<WaitlistOfferLinkResolver>();
        services.AddScoped<WaitlistOfferLinkActions>();
        services.AddScoped<WaitlistOfferProcessor>();

        // Ticari ileti (ADR-046): klinik kapısı ve iletideki ret bağlantısı.
        services.AddScoped<ClinicMarketingGate>();
        services.AddScoped<MarketingOptOutLinkIssuer>();
        services.AddScoped<MarketingOptOutLinkResolver>();

        services.AddScoped<ClinicSiteAddressBook>();
        services.AddScoped<ClinicSiteImageContentReader>();
        services.AddScoped<PublicSiteResolver>();
        services.AddScoped<VetFinderDirectory>();
        services.AddScoped<IUserNotificationPublisher, UserNotificationPublisher>();
        services.AddScoped<IOwnerNotificationDispatcher, OwnerNotificationDispatcher>();
        services.AddScoped<OwnerPushDelivery>();
        services.AddScoped<AppointmentRequestEmailComposer>();
        services.AddScoped<AppointmentRequestVerificationService>();
        services.AddScoped<SignupEmailVerificationService>();
        services.AddScoped<TrialSignupIdentityService>();
        services.AddScoped<HumanVerificationGuard>();
        services.AddScoped<AppointmentRequestIntake>();
        services.AddScoped<OnlineBookingBrandReader>();
        services.AddScoped<Clinics.PrintHeader.ClinicPrintHeaderReader>();
        services.AddScoped<StaffAppointmentRequestAccess>();
        services.AddScoped<StaffAppointmentRequestMapper>();
        services.AddScoped<StockBatchResolver>();
        services.AddScoped<Examinations.Fees.ExaminationFeeService>();
        services.AddScoped<LabResults.Catalog.LabTestCatalogService>();
        services.AddScoped<StockCounts.StockCountAccess>();
        services.AddScoped<ExpiredStockReader>();
        // Rapor Merkezi ana ekran özeti (ADR-052): bölüm yükleyicileri.
        services.AddScoped<ReportHubFinanceLoader>();
        services.AddScoped<ReportHubWorkLoader>();
        services.AddScoped<SaleDtoAssembler>();

        // e-belge (ADR-036 Dilim 3–4): sağlayıcı seçimi, şifreli kimlik bilgisi geçidi, taslak, gönderim ve bağlantı.
        services.AddScoped<EDocuments.Providers.IEDocumentProviderResolver, EDocuments.Providers.EDocumentProviderResolver>();
        services.AddScoped<EDocuments.EDocumentProviderGateway>();
        services.AddScoped<EDocuments.EDocumentAccess>();
        services.AddScoped<EDocuments.EDocumentDraftBuilder>();
        services.AddScoped<EDocuments.EDocumentSender>();
        services.AddScoped<EDocuments.EDocumentIssuer>();
        services.AddScoped<EDocuments.EDocumentBatchIssuer>();
        services.AddScoped<EDocuments.Automation.EDocumentAutomation>();
        services.AddScoped<EDocuments.Automation.EDocumentAutoIssueGuard>();
        services.AddScoped<EDocuments.EDocumentActionRunner>();
        services.AddScoped<EDocuments.Connections.EDocumentConnectionService>();
        services.AddScoped<RegisterReportRunner>();

        // WhatsApp Cloud API (ADR-057): belirteç kaynağı tek arayüz arkasında (bugün kliniğin girdiği belirteç; Embedded Signup sonra
        // ikinci IWhatsAppCredentialSource olarak eklenir). Meta istemcisi Infrastructure'da.
        services.AddScoped<WhatsApp.ClinicOwnedTokenCredentialSource>();
        services.AddScoped<WhatsApp.IWhatsAppCredentialSource>(sp => sp.GetRequiredService<WhatsApp.ClinicOwnedTokenCredentialSource>());
        services.AddScoped<WhatsApp.WhatsAppCredentials>();
        services.AddScoped<WhatsApp.WhatsAppConnectionService>();
        services.AddScoped<WhatsApp.WhatsAppMessageSender>();
        // Gelen ileti adımları (K8): bugün yalnız "İPTAL" / "DUR"; gelen kutusu gelirse ikinci adım olarak eklenir.
        services.AddScoped<WhatsApp.IWhatsAppInboundMessageHandler, WhatsApp.WhatsAppStopWordConsentHandler>();

        // AI (ADR-008, ADR-044): kredi hesabı (AI-007), sınır denetimi ve hasta geçmişi özeti girdisi; sağlayıcı istemcisi Infrastructure'da.
        services.AddScoped<Ai.AiCreditAccount>();
        services.AddScoped<Ai.AiUsageGuard>();
        services.AddScoped<Ai.AiAdminClinicReader>();
        services.AddScoped<Ai.ClinicAiSettingsReader>();
        services.AddScoped<Ai.PetHistorySummary.PetHistoryAiContextBuilder>();
        // AI çağrısı + kullanım/denetim kaydı (AI-010) ve taslak erişimi (AI-009). Özellik uygulayıcıları (IAiDraftApplier) özellikle birlikte eklenir.
        services.AddScoped<Ai.AiInvoker>();
        services.AddScoped<Ai.Drafts.AiDraftAccess>();
        services.AddScoped<Ai.Drafts.AiDraftGenerator>();
        services.AddScoped<Ai.Drafts.IAiProvenanceReader, Ai.Drafts.AiProvenanceReader>();
        // Taslak üreten klinik özellikler (AI-001/003/004): ortak girdi ve özellik başına uygulayıcı.
        services.AddScoped<Ai.ClinicalDrafts.ClinicalAiContextBuilder>();
        // Doğal dille hasta araması (AI-006): ortak bağlam ve yapılandırılmış arama.
        services.AddScoped<Ai.PatientSearch.PetSearchContext>();
        services.AddScoped<Ai.PatientSearch.PetSearchRunner>();
        services.AddScoped<Ai.Drafts.IAiDraftApplier, Ai.ClinicalDrafts.ExamNoteDraftApplier>();
        services.AddScoped<Ai.Drafts.IAiDraftApplier, Ai.ClinicalDrafts.OwnerExplanationDraftApplier>();
        services.AddScoped<Ai.Drafts.IAiDraftApplier, Ai.ClinicalDrafts.DischargeInstructionsDraftApplier>();

        // Hasta sahibi portalı (ADR-031): sahiplik kontrolü, davet çözümü, oturum ve kod.
        services.AddScoped<OwnerPortalAccess>();
        services.AddScoped<ClinicPortalGate>();
        services.AddScoped<OwnerPortalStaffAccess>();
        services.AddScoped<OwnerPortalInviteResolver>();
        services.AddScoped<OwnerPortalInviteIssuer>();
        services.AddScoped<OwnerPortalBulkInvitePlanner>();
        services.AddScoped<OwnerPortalSessionIssuer>();
        services.AddScoped<OwnerPortalCodeService>();
        // Sonucun hasta sahibiyle paylaşımı (PORTAL-012): sonuç çözümü, kart durumu, bildirim ve portal okuması.
        services.AddScoped<OwnerPortal.ResultShares.OwnerResultSubjectResolver>();
        services.AddScoped<OwnerPortal.ResultShares.OwnerResultShareStatusReader>();
        services.AddScoped<OwnerPortal.ResultShares.OwnerResultSharedNotifier>();
        services.AddScoped<OwnerPortal.ResultShares.PortalSharedResultReader>();

        // Klinik–hasta sahibi mesajlaşması (ADR-060): kapsam, açık/kapalı, konuşma yazımı, ekler ve bildirim.
        services.AddScoped<Messaging.MessagingStaffAccess>();
        services.AddScoped<Messaging.MessagingAvailability>();
        services.AddScoped<Messaging.ConversationThreads>();
        services.AddScoped<Messaging.ConversationActionRunner>();
        services.AddScoped<Messaging.ConversationNotifier>();
        services.AddScoped<Messaging.ConversationFileFinder>();
        services.AddScoped<Messaging.MessageAttachmentStore>();
        services.AddScoped<Messaging.MessagingAssigneeReader>();
        services.AddScoped<Messaging.ClinicOpenStateReader>();
        services.AddScoped<Messaging.OwnerMessageGate>();
        services.AddScoped<Messaging.ClientConversationCloser>();

        // Dış API (TIER-009): anahtar doğrulama, kiracı bağlama ve paket kapısı.
        services.AddScoped<ExternalApiAccess>();

        // Cihaz entegrasyonu (ADR-059): köprü kimliği ve paket kapısı, yükleme akışı, eşleştirme, numara verme.
        services.AddScoped<Devices.DeviceBridgeAccess>();
        services.AddScoped<Devices.DeviceUploadPipeline>();
        services.AddScoped<Devices.DeviceResultLinker>();
        services.AddScoped<Devices.DeviceResultReader>();
        services.AddScoped<Devices.DeviceMatchCodeIssuer>();

        // Veri içe aktarma (ADR-019): dosya okuma, katalog çözümü, parti yanıtı sütun bilgisi.
        services.AddOptions<ImportFileLimits>();
        services.AddScoped<ImportUploadReader>();
        services.AddScoped<ImportCatalogLoader>();
        services.AddScoped<ImportTableInfoLoader>();
        services.AddScoped<ImportExistingDataLoader>();
        services.AddScoped<ImportValidationRunner>();
        services.AddScoped<ImportReminderImpactReader>();
        services.AddScoped<ImportRollbackPlanLoader>();

        // Pet timeline: her kayıt türü kendi okuyucusuyla bağlanır (ödeme okuyucusu Aşama 3 sonrası eklenecek).
        services.AddScoped<IPetTimelineSource, VisitTimelineSource>();
        services.AddScoped<IPetTimelineSource, ExaminationTimelineSource>();
        services.AddScoped<IPetTimelineSource, TreatmentTimelineSource>();
        services.AddScoped<IPetTimelineSource, PrescriptionTimelineSource>();
        services.AddScoped<IPetTimelineSource, LabResultTimelineSource>();
        services.AddScoped<IPetTimelineSource, VaccinationTimelineSource>();
        services.AddScoped<IPetTimelineSource, HospitalizationTimelineSource>();
        services.AddScoped<IPetTimelineSource, AdministrationTimelineSource>();
        services.AddScoped<IPetTimelineSource, ImagingTimelineSource>();
        services.AddScoped<IPetTimelineSource, ImportedClinicalRecordTimelineSource>();
        services.AddScoped<IPetTimelineSource, VitalMeasurementTimelineSource>();

        // Dosya katmanı (IMAGING_API_CONTRACT.md): sahip türü başına erişim kuralı, ortak okuma, iptalde erişim kapatma ve tüm
        // yüklemelerin virüs taraması kuralı.
        services.AddScoped<IStoredFileOwnerAccess, ImagingRecordFileOwnerAccess>();
        services.AddScoped<IStoredFileOwnerAccess, LabResultFileOwnerAccess>();
        services.AddScoped<IStoredFileOwnerAccess, ExpenseFileOwnerAccess>();
        services.AddScoped<IStoredFileOwnerAccess, CardDocuments.CardDocumentFileOwnerAccess>();
        services.AddScoped<ExpenseReaders>();
        services.AddScoped<Suppliers.SupplierReaders>();
        services.AddScoped<Suppliers.SupplierStatementReader>();
        services.AddScoped<IncomeExpenseLoader>();
        services.AddScoped<Reports.AccountantPackage.AccountantPackageReaders>();
        services.AddScoped<IStoredFileOwnerAccess, Messaging.ConversationMessageFileOwnerAccess>();
        services.AddScoped<StoredFileContentReader>();
        services.AddScoped<StoredFileWriter>();
        services.AddScoped<StoredFileAccessCloser>();
        services.AddScoped<UploadMalwareGuard>();

        // =========================================================
        // FluentValidation
        // - T�m validator'lar? bu assembly �zerinden otomatik kaydeder.
        // - ValidationBehavior pipeline'? bu validator'lar? �al??t?r?r.
        // =========================================================
        services.AddValidatorsFromAssembly(assembly);

        return services;
    }
}
