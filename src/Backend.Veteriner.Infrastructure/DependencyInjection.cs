// src/Backend.Veteriner.Infrastructure/DependencyInjection.cs
using Microsoft.AspNetCore.DataProtection;
using Backend.Veteriner.Infrastructure.EDocuments.Nilvera;
using Backend.Veteriner.Infrastructure.EDocuments.Parasut;
using Backend.Veteriner.Infrastructure.EDocuments;
using Backend.Veteriner.Infrastructure.Ai;
using Backend.Veteriner.Infrastructure.Ai.Anthropic;
using Backend.Veteriner.Application.Ai;
using Backend.Veteriner.Application.EDocuments.Providers;
using Backend.Veteriner.Application.EDocuments;
using Backend.Veteriner.Application.Appointments.IntegrationEvents;
using Backend.Veteriner.Application.Appointments.ReadModels;
using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Payments.IntegrationEvents;
using Backend.Veteriner.Application.Payments.Queries;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Infrastructure.DataExports;
using Backend.Veteriner.Infrastructure.AppointmentRequests;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Clinics;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Notifications;
using Backend.Veteriner.Application.Visits.ReadModels;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Visits;
using Backend.Veteriner.Application.Auth.Contracts;                              // IPermissionReader
using Backend.Veteriner.Application.Common.Abstractions;                        // IPasswordHasher, IJwtTokenService, ITokenHashService, IClientContext, IUser..., IRefreshTokenRepository, IVerificationTokenRepository, IEmailSender, IEmailSenderImmediate, IAppUrlProvider
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Common.Outbox;                               // IOutboxBuffer
using Backend.Veteriner.Application.Outbox;                                      // IOutboxAdminRepository
using Backend.Veteriner.Application.Common.Auditing;                            // IAuditLogWriter, IAuditContext
using Backend.Veteriner.Infrastructure.Caching;                                  // PermissionReader
using Backend.Veteriner.Infrastructure.Security.Turnstile;
using Backend.Veteriner.Infrastructure.Mailing;                                   // MailKitEmailSender, TransactionalEmailSender, SmtpOptions
using Backend.Veteriner.Infrastructure.Outbox;                                    // EfOutbox, OutboxProcessor, OutboxOptions, OutboxBuffer, OutboxSaveChangesInterceptor
using Backend.Veteriner.Infrastructure.Projections.Appointments;
using Backend.Veteriner.Infrastructure.Projections.Clients;
using Backend.Veteriner.Infrastructure.Projections.Pets;
using Backend.Veteriner.Infrastructure.Query.Appointments;
using Backend.Veteriner.Infrastructure.Query.Clients;
using Backend.Veteriner.Infrastructure.Query.Pets;
using Backend.Veteriner.Application.Clients.ReadModels;
using Backend.Veteriner.Application.Pets.ReadModels;
using Backend.Veteriner.Application.Projections.Appointments;
using Backend.Veteriner.Application.Projections.Clients;
using Backend.Veteriner.Application.Projections.Pets;
using Backend.Veteriner.Application.Payments.ReadModels;
using Backend.Veteriner.Application.Projections.Payments;
using Backend.Veteriner.Infrastructure.Projections.Payments;
using Backend.Veteriner.Infrastructure.Query.Payments;
using Backend.Veteriner.Infrastructure.Query.Reports;
using Backend.Veteriner.Application.Reports.Payments.ReadModels;
using Backend.Veteriner.Infrastructure.Persistence.Query;
using Backend.Veteriner.Infrastructure.Query.Dashboard;
using Backend.Veteriner.Infrastructure.Persistence;                               // AppDbContext
using Backend.Veteriner.Infrastructure.Persistence.Seeding;                       // ExampleClinicDataGenerator, ExampleClinicDataCleaner
using Backend.Veteriner.Application.Tenants.ExampleClinic;                        // IExampleClinicLoader, IExampleClinicCleaner
using Backend.Veteriner.Application.Tenants.Activation;                           // ITenantActivationRecorder, ITrialActivationMetricsReader
using Backend.Veteriner.Infrastructure.Tenants;                                   // TenantActivationRecorder, TrialActivationMetricsReader
using Backend.Veteriner.Infrastructure.Persistence.Repositories;                 // EfRepository, EfReadRepository, UserRepository, RefreshTokenRepository, VerificationTokenRepository
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Dashboard;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Payments;
using Backend.Veteriner.Application.Dashboard;
using Backend.Veteriner.Application.Dashboard.ReadModels;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Reports;
using Backend.Veteriner.Application.Reports.Appointments;
using Backend.Veteriner.Application.Reports.OutstandingBalances;
using Backend.Veteriner.Application.Reports.OverdueCharges;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Reports.Performance.Breakdowns;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Application.Reports.Registers.ControlledSubstances;
using Backend.Veteriner.Application.Reports.Registers.Hbs;
using Backend.Veteriner.Application.Hbs;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Hbs;
using Backend.Veteriner.Application.Reports.Registers.Examinations;
using Backend.Veteriner.Application.Reports.Registers.Medications;
using Backend.Veteriner.Application.Reports.Registers.Prescriptions;
using Backend.Veteriner.Application.Reports.Registers.VaccineInfo;
using Backend.Veteriner.Application.Reports.Registers.Vaccines;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.OperationClaimPermissions;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.OperationClaims;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Outbox;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.Permissions;
using Backend.Veteriner.Infrastructure.Persistence.Repositories.UserOperationClaims;
using Backend.Veteriner.Infrastructure.Reminders;
using Backend.Veteriner.Infrastructure.WhatsApp;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Infrastructure.Waitlist;
using Backend.Veteriner.Application.Imports;
using Backend.Veteriner.Application.Imports.Commit;
using Backend.Veteriner.Application.Imports.Rollback;
using Backend.Veteriner.Infrastructure.Imports;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Infrastructure.Files;
using Microsoft.Extensions.Logging;
using Backend.Veteriner.Infrastructure.Security;                                  // JwtOptions, JwtTokenService, Sha256TokenHashService, BcryptPasswordHasher, JwtOptionsProvider
using Backend.Veteriner.Infrastructure.RecordHistory;                             // RecordHistorySaveChangesInterceptor
using Backend.Veteriner.Infrastructure.Web;                                       // ClientContext, TenantContext, ClinicContext, AppUrlProvider, HttpAuditContext, CurrentUserPermissionChecker
using Backend.Veteriner.Infrastructure.Auditing;                                  // AuditLogWriter
using Backend.Veteriner.Infrastructure.Billing;
using Backend.Veteriner.Application.Common.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // ===== Connection string =====
        // Kurumsal standart: DefaultConnection
        var connStr = configuration.GetConnectionString("DefaultConnection");

        // Geriye dönük uyumluluk: eski key varsa onu da kabul et
        if (string.IsNullOrWhiteSpace(connStr))
            connStr = configuration.GetConnectionString("SqlServer")
                     ?? configuration["ConnectionStrings:SqlServer"];

        if (string.IsNullOrWhiteSpace(connStr))
            throw new InvalidOperationException(
                "Connection string bulunamadı. 'ConnectionStrings:DefaultConnection' (önerilen) veya 'ConnectionStrings:SqlServer' tanımlayın.");

        var queryConnStr = configuration.GetConnectionString("QueryConnection");
        if (string.IsNullOrWhiteSpace(queryConnStr))
            throw new InvalidOperationException(
                "Connection string bulunamadı. 'ConnectionStrings:QueryConnection' tanımlayın.");

        // ===== Outbox =====
        services.Configure<OutboxOptions>(configuration.GetSection("Outbox"));
        services.Configure<AppointmentProjectionOptions>(
            configuration.GetSection(AppointmentProjectionOptions.SectionName));
        services.AddSingleton<IValidateOptions<AppointmentProjectionOptions>, AppointmentProjectionOptionsValidator>();
        services.AddOptions<AppointmentProjectionOptions>().ValidateOnStart();
        services.Configure<ClientProjectionOptions>(
            configuration.GetSection(ClientProjectionOptions.SectionName));
        services.Configure<PetProjectionOptions>(
            configuration.GetSection(PetProjectionOptions.SectionName));
        services.Configure<PaymentProjectionOptions>(
            configuration.GetSection(PaymentProjectionOptions.SectionName));
        services.Configure<PaymentProjectionHealthOptions>(
            configuration.GetSection(PaymentProjectionHealthOptions.SectionName));
        services.Configure<ClientProjectionHealthOptions>(
            configuration.GetSection(ClientProjectionHealthOptions.SectionName));
        services.Configure<PetProjectionHealthOptions>(
            configuration.GetSection(PetProjectionHealthOptions.SectionName));
        services.Configure<QueryReadModelsOptions>(
            configuration.GetSection(QueryReadModelsOptions.SectionName));
        services.Configure<AppointmentProjectionHealthOptions>(
            configuration.GetSection(AppointmentProjectionHealthOptions.SectionName));
        services.Configure<AppointmentProjectionMonitoringOptions>(
            configuration.GetSection(AppointmentProjectionMonitoringOptions.SectionName));
        services.AddSingleton<IValidateOptions<AppointmentProjectionMonitoringOptions>, AppointmentProjectionMonitoringOptionsValidator>();
        services.AddOptions<AppointmentProjectionMonitoringOptions>().ValidateOnStart();
        services.Configure<PerformanceDiagnosticsOptions>(
            configuration.GetSection(PerformanceDiagnosticsOptions.SectionName));

        services.AddSingleton<AppointmentProjectionMetricsSnapshotHolder>();
        services.AddSingleton<AppointmentProjectionMetrics>();

        services.AddSingleton(TimeProvider.System);

        services.AddScoped<OutboxBuffer>();
        services.AddScoped<IOutboxBuffer>(sp => sp.GetRequiredService<OutboxBuffer>());
        services.AddScoped<IAppointmentIntegrationEventOutbox, AppointmentIntegrationEventOutbox>();
        services.AddScoped<IClientIntegrationEventOutbox, ClientIntegrationEventOutbox>();
        services.AddScoped<IPetIntegrationEventOutbox, PetIntegrationEventOutbox>();
        services.AddScoped<IPaymentIntegrationEventOutbox, PaymentIntegrationEventOutbox>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<ChangeTrackedSaveChangesInterceptor>();
        services.AddScoped<RecordHistorySaveChangesInterceptor>();
        services.AddScoped<ExpectedRowVersionSaveChangesInterceptor>();
        services.AddSingleton<RefreshTokenRevokeConflictInterceptor>();
        services.AddScoped<SlowQueryLoggingInterceptor>();
        services.AddScoped<DbConnectionSlowOpenInterceptor>();

        // ===== DbContext (command) =====
        services.AddDbContext<AppDbContext>((sp, opt) =>
        {
            opt.UseSqlServer(connStr);
            opt.AddInterceptors(
                sp.GetRequiredService<ChangeTrackedSaveChangesInterceptor>(),
                sp.GetRequiredService<OutboxSaveChangesInterceptor>(),
                sp.GetRequiredService<RecordHistorySaveChangesInterceptor>(),
                sp.GetRequiredService<ExpectedRowVersionSaveChangesInterceptor>(),
                sp.GetRequiredService<RefreshTokenRevokeConflictInterceptor>(),
                sp.GetRequiredService<SlowQueryLoggingInterceptor>(),
                sp.GetRequiredService<DbConnectionSlowOpenInterceptor>());
        });

        // ===== DbContext (query — projection read-model; interceptor yok) =====
        services.AddDbContext<QueryDbContext>(opt => opt.UseSqlServer(queryConnStr));

        // ===== Repositories =====
        services.AddScoped(typeof(IReadRepository<>), typeof(EfReadRepository<>));
        services.AddScoped(typeof(IRepository<>), typeof(EfRepository<>));
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserReadRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IVerificationTokenRepository, VerificationTokenRepository>();
        services.AddScoped<IPermissionRepository, PermissionRepository>();
        services.AddScoped<IOperationClaimPermissionRepository, OperationClaimPermissionRepository>();
        services.AddScoped<IOperationClaimReadRepository, OperationClaimReadRepository>();
        services.AddScoped<IOutboxAdminRepository, OutboxAdminRepository>();
        services.AddScoped<IUserOperationClaimRepository, UserOperationClaimRepository>();
        services.AddScoped<IUserTenantRepository, UserTenantRepository>();
        services.AddScoped<IUserClinicRepository, UserClinicRepository>();
        services.AddScoped<IExampleClinicLoader, ExampleClinicDataGenerator>();
        services.AddScoped<IExampleClinicCleaner, ExampleClinicDataCleaner>();
        services.AddScoped<ITenantActivationRecorder, TenantActivationRecorder>();
        services.AddScoped<ITrialActivationMetricsReader, TrialActivationMetricsReader>();
        services.AddScoped<Application.Tenants.Closure.ITenantClosureFacts, TenantClosureFacts>();
        services.AddScoped<Application.Tenants.Owners.ITenantOwnerDirectory, TenantOwnerDirectory>();
        services.AddScoped<Application.Tenants.Accounts.IAdminTenantAccountReader, AdminTenantAccountReader>();
        services.AddScoped<IDashboardTodayAppointmentStatusCountsReader, DashboardTodayAppointmentStatusCountsReader>();
        services.AddScoped<IDashboardClinicScopedReader, DashboardClinicScopedReader>();
        services.AddScoped<IVisitTodayReader, VisitTodayReader>();
        services.AddScoped<IVisitOpenItemsReader, VisitOpenItemsReader>();
        services.AddScoped<IClinicVeterinarianReader, ClinicVeterinarianReader>();
        services.AddScoped<IUserNotificationRecipientReader, UserNotificationRecipientReader>();
        AddPushNotifications(services, configuration);
        services.AddScoped<IDashboardFinancePaymentAggregatesReader, DashboardFinancePaymentAggregatesReader>();
        services.AddScoped<IPaymentPetCountReader, PaymentPetCountReader>();
        services.AddScoped<IAppointmentsReportStatusBreakdownReader, AppointmentsReportStatusBreakdownReader>();
        services.AddScoped<IOutstandingBalancesReportReader, OutstandingBalancesReportReader>();
        services.AddScoped<IOverdueChargesReportReader, OverdueChargesReportReader>();
        services.AddScoped<DailyTransactionsReader>();
        services.AddScoped<IDailyTransactionsReader>(sp => sp.GetRequiredService<DailyTransactionsReader>());
        services.AddScoped<ICashEventsReader>(sp => sp.GetRequiredService<DailyTransactionsReader>());
        services.AddScoped<IPerformanceBreakdownReader, PerformanceBreakdownReader>();
        services.AddScoped<IRegisterReader<ExaminationRegisterItemDto>, ExaminationRegisterReader>();
        services.AddScoped<IRegisterReader<PrescriptionRegisterEntryDto>, PrescriptionRegisterReader>();
        services.AddScoped<IRegisterReader<VaccineRegisterItemDto>, VaccineRegisterReader>();
        services.AddScoped<IRegisterReader<MedicationRegisterItemDto>, MedicationRegisterReader>();
        services.AddScoped<IRegisterReader<ControlledSubstanceRegisterItemDto>, ControlledSubstanceRegisterReader>();
        services.AddScoped<IRegisterReader<VaccineInfoRegisterItemDto>, VaccineInfoRegisterReader>();
        services.AddScoped<IRegisterReader<HbsPrescriptionRegisterItemDto>, HbsPrescriptionRegisterReader>();
        services.AddScoped<IRegisterReader<HbsVaccinationRegisterItemDto>, HbsVaccinationRegisterReader>();
        services.AddScoped<IHbsSourceReader, HbsSourceReader>();
        services.AddScoped<IOutbox, EfOutbox>();



        // ===== Security =====
        services.AddScoped<IPasswordHasher, BcryptPasswordHasher>();
        services.AddScoped<ITokenHashService, Sha256TokenHashService>();


        // ===== JWT =====
        services.Configure<JwtOptions>(configuration.GetSection("Jwt"));
        services.Configure<AppOptions>(configuration.GetSection("App"));
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IJwtOptionsProvider, JwtOptionsProvider>();

        // ===== Hasta sahibi portalı (ADR-031): ayrı hedef kitleli token, jeton/kod üretimi =====
        services.Configure<OwnerPortalOptions>(configuration.GetSection(OwnerPortalOptions.SectionName));
        services.Configure<DemoRequestOptions>(configuration.GetSection(DemoRequestOptions.SectionName));
        services.AddScoped<IOwnerPortalTokenService, OwnerPortalTokenService>();
        services.AddSingleton<IOwnerPortalSecretGenerator, OwnerPortalSecretGenerator>();

        // ===== HttpContext & App URL & Audit =====
        services.AddHttpContextAccessor();
        services.AddScoped<IClientContext, ClientContext>();
        // Etkin kiracı ve kiracı filtresi kapsamı aynı örnektir (ADR-040).
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantScope>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<IClinicContext, ClinicContext>();
        services.AddScoped<ICurrentUserPermissionChecker, CurrentUserPermissionChecker>();
        services.AddScoped<ICurrentUserRoleAccessor, CurrentUserRoleAccessor>();
        services.AddScoped<IAppUrlProvider, AppUrlProvider>();
        services.AddScoped<IAuditContext, HttpAuditContext>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();

        // ===== Mail =====
        services.Configure<SmtpOptions>(configuration.GetSection("Smtp"));
        services.AddSingleton<IValidateOptions<SmtpOptions>, SmtpOptionsValidator>();
        services.AddScoped<IEmailSenderImmediate, MailKitEmailSender>(); // SMTP ile gönderir
        services.AddScoped<IEmailSender, TransactionalEmailSender>();    // Outbox'a yazar

        // ===== İnsan doğrulaması (Cloudflare Turnstile) =====
        // Gizli anahtar ve jeton içerdiği için varsayılan HttpClient günlükleri kapalı.
        services.Configure<TurnstileOptions>(configuration.GetSection(TurnstileOptions.SectionName));
        services.Configure<TrialSignupOptions>(configuration.GetSection(TrialSignupOptions.SectionName));
        services.Configure<HumanVerificationOptions>(configuration.GetSection(HumanVerificationOptions.SectionName));
        services.AddHttpClient(TurnstileHumanVerifier.HttpClientName, (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(Math.Clamp(sp.GetRequiredService<IOptions<TurnstileOptions>>().Value.TimeoutSeconds, 2, 15)))
            .RemoveAllLoggers();
        services.AddScoped<TurnstileHumanVerifier>();
        services.AddScoped<IHumanVerifier>(HumanVerifierSelector.Select);
        services.AddHostedService<TurnstileConfigurationReporter>();

        // ===== Permissions cache/reader =====
        services.AddMemoryCache();
        services.AddScoped<IPermissionReader, PermissionReader>();

        // Permission cache invalidation (rol/permission değişince cache düşürmek için)
        services.AddScoped<IPermissionCacheInvalidator, PermissionCacheInvalidator>();

        // İzin değişim damgası (SEC-002): süreç belleğinde, tek API süreci varsayımı
        services.AddSingleton<PermissionChangeStamps>();

        // Global species/breed katalog liste cache
        services.AddSingleton<CatalogListCache>();
        services.AddSingleton<ICatalogListCache>(sp => sp.GetRequiredService<CatalogListCache>());
        services.AddSingleton<ICatalogCacheInvalidator>(sp => sp.GetRequiredService<CatalogListCache>());

        // ===== Outbox background worker =====
        services.AddScoped<SqlGenericOutboxClaimRepository>();
        services.AddHostedService<OutboxProcessor>();

        services.AddScoped<IAppointmentProjectionSnapshotFactory, AppointmentProjectionSnapshotFactory>();
        services.AddScoped<IAppointmentProjectionProcessor, AppointmentProjectionProcessor>();
        services.AddScoped<IAppointmentOutboxClaimRepository, SqlAppointmentOutboxClaimRepository>();
        services.AddSingleton<IAppointmentProjectionWorkerIdentity, AppointmentProjectionWorkerIdentity>();
        services.AddScoped<IAppointmentProjectionRebuildService, AppointmentProjectionRebuildService>();
        services.AddScoped<IAppointmentProjectionStatusReader, AppointmentProjectionStatusReader>();
        services.AddScoped<IQueryDatabaseStatusReader, QueryDatabaseStatusReader>();
        services.AddScoped<IAppointmentReadModelReader, AppointmentReadModelReader>();
        services.AddScoped<IDashboardAppointmentReadModelReader, DashboardAppointmentReadModelReader>();
        services.AddScoped<IDashboardFinanceReadModelReader, DashboardFinanceReadModelReader>();
        services.AddScoped<IDashboardRecentPaymentsReadModelReader, DashboardRecentPaymentsReadModelReader>();
        services.AddHostedService<AppointmentProjectionHostedService>();

        // ===== Client projection (CQRS-12B-3) =====
        services.AddScoped<IClientProjectionProcessor, ClientProjectionProcessor>();
        services.AddScoped<IClientOutboxClaimRepository, SqlClientOutboxClaimRepository>();
        services.AddSingleton<IClientProjectionWorkerIdentity, ClientProjectionWorkerIdentity>();
        services.AddHostedService<ClientProjectionHostedService>();

        // ===== Client query read-model reader (CQRS-12B-4) =====
        services.AddScoped<IClientReadModelReader, ClientReadModelReader>();
        services.AddScoped<IClientReadModelLookupReader, ClientReadModelReader>();

        // ===== Pet query read-model reader (CQRS-12C-4) =====
        services.AddScoped<IPetReadModelReader, PetReadModelReader>();
        services.AddScoped<IPetReadModelLookupReader, PetReadModelReader>();

        // ===== Client projection health / parity (CQRS-12B-5) =====
        services.AddScoped<IClientProjectionStatusReader, ClientProjectionStatusReader>();
        services.AddScoped<IClientReadModelParityReader, ClientReadModelParityReader>();

        // ===== Pet projection health / parity (CQRS-12C-5) =====
        services.AddScoped<IPetProjectionStatusReader, PetProjectionStatusReader>();
        services.AddScoped<IPetReadModelParityReader, PetReadModelParityReader>();

        // ===== Client read-model backfill / rebuild (CQRS-12B-6) =====
        services.AddScoped<IClientReadModelBackfillService, ClientReadModelBackfillService>();

        // ===== Pet read-model backfill / rebuild (CQRS-12C-6) =====
        services.AddScoped<IPetReadModelBackfillService, PetReadModelBackfillService>();

        // ===== Pet projection (CQRS-12C-3) =====
        services.AddScoped<IPetProjectionProcessor, PetProjectionProcessor>();
        services.AddScoped<IPetOutboxClaimRepository, SqlPetOutboxClaimRepository>();
        services.AddSingleton<IPetProjectionWorkerIdentity, PetProjectionWorkerIdentity>();
        services.AddHostedService<PetProjectionHostedService>();

        // ===== Payment finance projection (CQRS-13C) =====
        services.AddScoped<IPaymentProjectionProcessor, PaymentProjectionProcessor>();
        services.AddScoped<IPaymentOutboxClaimRepository, SqlPaymentOutboxClaimRepository>();
        services.AddSingleton<IPaymentProjectionWorkerIdentity, PaymentProjectionWorkerIdentity>();
        services.AddHostedService<PaymentProjectionHostedService>();

        // ===== Payment finance projection health / parity / backfill (CQRS-13D) =====
        services.AddScoped<IPaymentProjectionStatusReader, PaymentProjectionStatusReader>();
        services.AddScoped<IPaymentFinanceParityReader, PaymentFinanceParityReader>();
        services.AddScoped<IPaymentFinanceBackfillService, PaymentFinanceBackfillService>();

        // ===== Payment list query read-model reader (CQRS-14D) =====
        services.AddScoped<IPaymentsListReadModelReader, PaymentsListReadModelReader>();

        // ===== Payment detail get-by-id query read-model reader (CQRS-16B) =====
        services.AddScoped<IPaymentGetByIdReadModelReader, PaymentGetByIdReadModelReader>();

        // ===== Client payment summary query read-model reader (CQRS-15E) =====
        services.AddScoped<IClientPaymentSummaryReadModelReader, ClientPaymentSummaryReadModelReader>();

        // ===== Payment report JSON query read-model reader (CQRS-15G) =====
        services.AddScoped<IPaymentsReportReadModelReader, PaymentsReportReadModelReader>();

        // ===== Payment export CSV/XLSX query read-model reader (CQRS-15J) =====
        services.AddScoped<IPaymentsReportExportReadModelReader, PaymentsReportExportReadModelReader>();

        // ===== Payment list read-model backfill / parity / health (CQRS-14F) =====
        services.AddScoped<IPaymentReadModelBackfillService, PaymentReadModelBackfillService>();
        services.AddScoped<IPaymentReadModelParityReader, PaymentReadModelParityReader>();
        services.AddScoped<IPaymentReadModelHealthReader, PaymentReadModelHealthReader>();

        // ===== RefreshToken cleanup background worker =====
        services.Configure<AppointmentRequestExpiryOptions>(configuration.GetSection("AppointmentRequestExpiry"));
        services.AddHostedService<AppointmentRequestExpiryHostedService>();

        services.Configure<RefreshTokenCleanupOptions>(configuration.GetSection("RefreshTokenCleanup"));
        services.AddHostedService<RefreshTokenCleanupHostedService>();

        // ===== Session options =====
        services.Configure<SessionOptions>(configuration.GetSection("Session"));

        services.Configure<BillingOptions>(configuration.GetSection("Billing"));
        services.Configure<ScheduledPlanChangeProcessorOptions>(configuration.GetSection("Billing:ScheduledPlanChangeProcessor"));
        services.AddScoped<IBillingCheckoutProvider, ManualBillingCheckoutProvider>();
        services.AddScoped<IBillingCheckoutProvider, StripeBillingCheckoutProvider>();
        services.AddScoped<IBillingCheckoutProvider, IyzicoBillingCheckoutProvider>();
        services.AddScoped<IBillingCheckoutProviderResolver, BillingCheckoutProviderResolver>();
        services.AddScoped<IBillingWebhookSignatureVerifier, BillingWebhookSignatureVerifier>();
        services.AddScoped<IBillingWebhookPayloadParser, BillingWebhookPayloadParser>();
        services.AddHostedService<ScheduledPlanChangeProcessorHostedService>();
        services.Configure<CheckoutReconciliationOptions>(configuration.GetSection("Billing:CheckoutReconciliation"));
        services.AddScoped<CheckoutReconciliationProcessor>();
        services.AddHostedService<CheckoutReconciliationHostedService>();

        // ===== e-belge (ADR-036 Dilim 3–4): şifreli kimlik bilgisi, Paraşüt adaptörü, bekleyen belge işi =====
        // Anahtar halkası kalıcı ve yedekli olmalı (DataProtection:KeysPath); kaybolursa klinikler entegratörü yeniden bağlar.
        var dataProtection = services.AddDataProtection().SetApplicationName("Vetinity");
        var dataProtectionKeysPath = configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.Configure<ParasutOptions>(configuration.GetSection(ParasutOptions.SectionName));
        // İstek adresi vergi kimliği içerebilir: varsayılan HttpClient günlükleri kapalı (ParasutClient kendi şablonunu yazar).
        services.AddHttpClient(ParasutClient.HttpClientName, (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(Math.Max(5, sp.GetRequiredService<IOptions<ParasutOptions>>().Value.TimeoutSeconds)))
            .RemoveAllLoggers();
        services.AddScoped<ParasutClient>();
        services.AddScoped<ParasutEDocumentProvider>();
        services.AddScoped<IEDocumentProvider>(sp => sp.GetRequiredService<ParasutEDocumentProvider>());
        services.AddScoped<IEDocumentOAuthProvider>(sp => sp.GetRequiredService<ParasutEDocumentProvider>());
        services.Configure<NilveraOptions>(configuration.GetSection(NilveraOptions.SectionName));
        // API anahtarı başlıkta, vergi kimliği adreste: varsayılan HttpClient günlükleri kapalı (NilveraClient kendi şablonunu yazar).
        services.AddHttpClient(NilveraClient.HttpClientName, (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(Math.Max(5, sp.GetRequiredService<IOptions<NilveraOptions>>().Value.TimeoutSeconds)))
            .RemoveAllLoggers();
        services.AddScoped<NilveraClient>();
        services.AddScoped<NilveraEDocumentProvider>();
        services.AddScoped<IEDocumentProvider>(sp => sp.GetRequiredService<NilveraEDocumentProvider>());
        // Test örneği (varsayılandan sonra kaydedilir): EDocuments:TestTenantIds listesindeki kiracı canlı API'de de Nilvera test
        // ortamına bağlanır (EDocumentEnvironmentOptions).
        services.AddScoped<IEDocumentProvider>(sp => new NilveraEDocumentProvider(new NilveraClient(
            sp.GetRequiredService<IHttpClientFactory>(),
            Microsoft.Extensions.Options.Options.Create(sp.GetRequiredService<IOptions<NilveraOptions>>().Value.ForTest()),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<NilveraClient>>())));
        services.Configure<EDocumentEnvironmentOptions>(configuration.GetSection(EDocumentEnvironmentOptions.SectionName));
        services.Configure<EDocumentProcessorOptions>(configuration.GetSection(EDocumentProcessorOptions.SectionName));
        services.AddSingleton<EDocumentStatusProcessor>();
        services.AddHostedService<EDocumentStatusHostedService>();
        services.AddSingleton<EDocumentAutomationProcessor>();
        services.AddHostedService<EDocumentAutomationHostedService>();

        // ===== AI (ADR-008, ADR-044) =====
        // Anahtar başlıkta, istem gövdesi klinik veri: varsayılan HttpClient günlükleri kapalı (istemci yalnız durum kodunu yazar).
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.SectionName));
        services.Configure<AnthropicOptions>(configuration.GetSection(AnthropicOptions.SectionName));
        services.AddHttpClient(AnthropicTextGenerator.HttpClientName, (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(Math.Clamp(sp.GetRequiredService<IOptions<AnthropicOptions>>().Value.TimeoutSeconds, 10, 300)))
            .RemoveAllLoggers();
        services.AddScoped<IAiTextGenerator, AnthropicTextGenerator>();
        services.AddScoped<IAiUsageReader, AiUsageReader>();
        services.Configure<AiDraftExpiryOptions>(configuration.GetSection(AiDraftExpiryOptions.SectionName));
        services.AddHostedService<AiDraftExpiryHostedService>();

        services.Configure<ReminderProcessorOptions>(configuration.GetSection("Reminders:Processor"));
        services.AddScoped<IReminderEmailOutboxEnqueuer, ReminderEmailOutboxEnqueuer>();
        services.AddScoped<ReminderProcessorService>();
        services.AddHostedService<ReminderProcessorHostedService>();

        // ===== WhatsApp Cloud API (ADR-057): kliniğin kendi numarası; belirteç başlıkta, alıcı telefonu gövdede =====
        // Varsayılan HttpClient günlükleri kapalı (istemci yalnız yöntem, yol şablonu ve durum kodunu yazar).
        services.Configure<WhatsAppOptions>(configuration.GetSection(WhatsAppOptions.SectionName));
        services.AddHttpClient(WhatsAppCloudApiClient.HttpClientName, (sp, client) =>
                client.Timeout = TimeSpan.FromSeconds(Math.Clamp(sp.GetRequiredService<IOptions<WhatsAppOptions>>().Value.TimeoutSeconds, 5, 120)))
            .RemoveAllLoggers();
        services.AddScoped<IWhatsAppCloudApi, WhatsAppCloudApiClient>();
        services.AddScoped<WhatsAppReminderProcessor>();
        services.AddHostedService<WhatsAppReminderHostedService>();

        // Bekleme listesi (TIER-018): süresi dolan teklif ve boşalan saate otomatik teklif.
        services.Configure<WaitlistOfferProcessorOptions>(configuration.GetSection("Waitlist:Processor"));
        services.AddHostedService<WaitlistOfferProcessorHostedService>();

        // ===== Veri içe aktarma uygulama işi (ADR-019 K11; iş kuyruğu = ImportBatches, kira + geri basınç) =====
        services.Configure<ImportCommitOptions>(configuration.GetSection(ImportCommitOptions.SectionName));
        services.AddScoped<IImportBackpressureProbe, ImportBackpressureProbe>();
        services.AddSingleton(sp => new ImportCommitProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IOptions<ImportCommitOptions>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ImportCommitProcessor>>(),
            ImportCommitProcessor.NewWorkerId()));
        services.AddHostedService<ImportCommitHostedService>();

        // Doğrulama (kuru çalıştırma) işi (ADR-019 K13; aynı iş kuyruğu ve kira deseni, outbox yazmadığından geri basınç yok).
        services.AddSingleton(sp => new ImportValidationProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ImportValidationProcessor>>(),
            ImportCommitProcessor.NewWorkerId()));
        services.AddHostedService<ImportValidationHostedService>();

        // Geri alma işi (ADR-019 K7; uygulama işiyle aynı ayarlar ve desen) ve bakım işi (K9: Expired; satır ve kapanmış parti saklaması geri alma süresiyle, ADR-051 eki).
        services.AddScoped<IImportRollbackDependencyReader, ImportRollbackDependencyReader>();
        services.AddScoped<IImportRollbackRecordReader, ImportRollbackRecordReader>();
        services.AddScoped<IImportBatchRowBulkWriter, ImportBatchRowBulkWriter>();
        services.AddSingleton(sp => new ImportRollbackProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IOptions<ImportCommitOptions>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ImportRollbackProcessor>>(),
            ImportCommitProcessor.NewWorkerId()));
        services.AddHostedService<ImportRollbackHostedService>();
        services.Configure<ImportMaintenanceOptions>(configuration.GetSection(ImportMaintenanceOptions.SectionName));
        services.AddSingleton<ImportMaintenanceProcessor>();
        services.AddHostedService<ImportMaintenanceHostedService>();

        // Tüm veri dışa aktarma (DATA_EXPORT_API_CONTRACT.md; iş kuyruğu = DataExportJobs, kira + süre dolumu bakımı).
        services.Configure<DataExportWorkerOptions>(configuration.GetSection(DataExportWorkerOptions.SectionName));
        services.AddScoped<DataExportPackageWriter>();
        services.AddSingleton(sp => new DataExportProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IFileStorage>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<DataExportProcessor>>(),
            DataExportProcessor.NewWorkerId()));
        services.AddHostedService<DataExportHostedService>();

        // ===== Dosya katmanı (IMAGING_API_CONTRACT.md): yerel disk deposu, imzalı URL, virüs taraması, yarım yükleme temizliği =====
        services.Configure<FileStorageOptions>(configuration.GetSection(FileStorageOptions.SectionName));
        services.AddSingleton<IFileStorage, LocalDiskFileStorage>();
        services.AddSingleton<Application.Devices.IDicomInstanceReader, Devices.FoDicomInstanceReader>();
        services.AddSingleton<IFileAccessSigner, HmacFileAccessSigner>();
        AddFileScanning(services, configuration);
        services.Configure<StoredFileMaintenanceOptions>(configuration.GetSection(StoredFileMaintenanceOptions.SectionName));
        services.AddSingleton<StoredFileMaintenanceProcessor>();
        services.AddHostedService<StoredFileMaintenanceHostedService>();

        // ===== Permission options =====
        services.Configure<PermissionChangeOptions>(configuration.GetSection("PermissionChange"));

        /// ===== Unit of Work =====
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<ITransactionLock, SqlTransactionLock>();


        return services;
    }

    /// <summary>
    /// Virüs taraması: <c>FileScanning:Enabled</c> açıksa ClamAV (clamd TCP), kapalıysa her içeriği geçiren uygulama. Seçim
    /// ayardan çözümleme anında yapılır (sağlık kontrolü de aynı ayarı okur). Açıkken clamd'ye ulaşılamazsa yükleme reddedilir
    /// (<c>UploadMalwareGuard</c>); API'nin açılışı clamd'yi beklemez.
    /// </summary>
    private static void AddFileScanning(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FileScanningOptions>(configuration.GetSection(FileScanningOptions.SectionName));
        services.AddSingleton<ClamAvFileScanner>();
        services.AddSingleton<NoMalwareScanner>();
        services.AddSingleton<IFileMalwareScanner>(sp => sp.GetRequiredService<IOptions<FileScanningOptions>>().Value.Enabled
            ? sp.GetRequiredService<ClamAvFileScanner>()
            : sp.GetRequiredService<NoMalwareScanner>());
    }

    /// <summary>
    /// Push (MOBILE-003): <c>Push:Fcm</c> hizmet hesabı varsa FCM HTTP v1, yoksa yalnız log yazan sağlayıcı. Anahtar var ama geçersizse
    /// açılış durur. Gönderim her iki durumda outbox üzerindendir.
    /// </summary>
    private static void AddPushNotifications(IServiceCollection services, IConfiguration configuration)
    {
        var fcmAccount = Notifications.FcmServiceAccount.Load(configuration);
        if (fcmAccount is null)
        {
            services.AddSingleton<IPushNotificationProvider, Notifications.NotConfiguredPushNotificationProvider>();
        }
        else
        {
            services.AddHttpClient(Notifications.FcmPushNotificationProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
            services.AddSingleton(fcmAccount);
            services.AddSingleton<IPushNotificationProvider, Notifications.FcmPushNotificationProvider>();
        }

        services.AddScoped<IPushNotificationSender, Notifications.OutboxPushNotificationSender>();
    }
}
