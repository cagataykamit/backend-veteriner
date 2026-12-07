using Backend.Veteriner.Application;
using Backend.Veteriner.Application.Tenants.ExampleClinic;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Infrastructure;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Infrastructure.Files;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Backend.Veteriner.Infrastructure.Persistence.TenantPurge;
using Backend.Veteriner.Infrastructure.Projections.Appointments;
using Backend.Veteriner.Infrastructure.Projections.Clients;
using Backend.Veteriner.Infrastructure.Projections.Payments;
using Backend.Veteriner.Infrastructure.Projections.Pets;
using Backend.Veteriner.Domain.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

var cmd = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "help";

if (cmd is "help" or "-h" or "--help")
{
    PrintHelp();
    return 0;
}

var builder = Host.CreateApplicationBuilder(args);

if (builder.Environment.IsDevelopment())
    builder.Configuration.AddUserSecrets<Program>();

// Infrastructure bazı uygulama servislerine bağlıdır (ör. ödeme uzlaştırma).
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

// Mediator yalnız API'de kayıtlıdır; ISender isteyen uygulama servisleri (ör. AI taslakları) bu araçta hiç çözülmez.
// Açılıştaki tam DI doğrulaması Development'ta bu yüzden komutları düşürüyordu; Production'daki gibi kapalı, kapsam doğrulaması açık.
builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions
{
    ValidateOnBuild = false,
    ValidateScopes = builder.Environment.IsDevelopment(),
}));

using var host = builder.Build();

using var scope = host.Services.CreateScope();
var sp = scope.ServiceProvider;
// Migration, seed, bakım ve yeniden kurma komutları kiracılar arasıdır (ADR-040): kiracı filtresi kapalı.
using var systemScope = sp.GetRequiredService<ITenantScope>().AsSystem();
var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbMigrator");
var db = sp.GetRequiredService<AppDbContext>();
var hasher = sp.GetRequiredService<IPasswordHasher>();

try
{
    switch (cmd)
    {
        case "migrate":
            await db.Database.MigrateAsync();
            logger.LogInformation("EF Core MigrateAsync completed.");
            break;
        case "migrate-query":
            {
                var queryDb = sp.GetRequiredService<QueryDbContext>();
                await queryDb.Database.MigrateAsync();
                logger.LogInformation("Query DB MigrateAsync completed.");
                break;
            }
        case "seed":
            await RunSeedPipelineAsync(db, hasher, logger, CancellationToken.None);
            logger.LogInformation("Seed pipeline completed.");
            break;
        case "seed-dev-staff":
        case "seed-dev-veterinarian":
            {
                var seeded = await DevTestStaffSeeder.SeedAsync(
                    db, hasher, sp.GetRequiredService<IHostEnvironment>(), logger, CancellationToken.None);
                logger.LogInformation("Dev test staff seed finished (ready: {Ready}).", seeded);
                break;
            }
        case "seed-dev-sample-data":
            {
                var summary = await DevSampleDataSeeder.SeedAsync(
                    db,
                    sp.GetRequiredService<IOutboxBuffer>(),
                    sp.GetRequiredService<IOptions<PaymentProjectionOptions>>(),
                    sp.GetRequiredService<IHostEnvironment>(),
                    logger,
                    CancellationToken.None);
                logger.LogInformation("Dev sample data seed finished (ready: {Ready}).", summary is not null);
                break;
            }
        case "seed-dev-drug-guide":
            {
                var added = await DevDrugGuideSeeder.SeedAsync(
                    db, sp.GetRequiredService<IHostEnvironment>(), TimeProvider.System, logger, CancellationToken.None);
                logger.LogInformation("Dev drug guide seed finished (added: {Added}).", added);
                break;
            }
        case "create-platform-admin":
            {
                var email = ReadOption(args, "--email") ?? Environment.GetEnvironmentVariable("VETINITY_FIRST_ADMIN_EMAIL");
                var password = Environment.GetEnvironmentVariable("VETINITY_FIRST_ADMIN_PASSWORD") ?? ReadPasswordInteractively();
                if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
                {
                    Console.Error.WriteLine("E-posta (--email veya VETINITY_FIRST_ADMIN_EMAIL) ve parola (VETINITY_FIRST_ADMIN_PASSWORD ya da etkilesimli giris) gerekli.");
                    return 1;
                }

                await PlatformAdminBootstrapper.CreateAsync(
                    db, hasher, new PlatformAdminBootstrapper.Input(email, password), logger, CancellationToken.None);
                logger.LogInformation("Platform admin creation completed.");
                break;
            }
        case "all":
            await db.Database.MigrateAsync();
            await RunSeedPipelineAsync(db, hasher, logger, CancellationToken.None);
            logger.LogInformation("Migrate + seed pipeline completed.");
            break;
        case "loadtest-seed":
            if (args.Length < 2)
            {
                Console.Error.WriteLine("loadtest-seed requires a profile argument (e.g. 'small').");
                PrintHelp();
                return 1;
            }

            var profile = args[1].Trim().ToLowerInvariant();
            if (profile != "small")
            {
                Console.Error.WriteLine(
                    $"Unknown load test profile: '{args[1]}'. Supported profiles: small");
                PrintHelp();
                return 1;
            }

            await LoadTestDataSeeder.SeedSmallAsync(db, logger, CancellationToken.None);
            logger.LogInformation("Load test seed ({Profile}) completed.", profile);
            break;
        case "rebuild-appointment-projections":
            {
                var batchSize = AppointmentProjectionRebuildService.DefaultBatchSize;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--batch-size"
                        && i + 1 < args.Length
                        && int.TryParse(args[i + 1], out var parsedBatchSize))
                    {
                        batchSize = Math.Max(1, parsedBatchSize);
                        i++;
                    }
                }

                var rebuild = sp.GetRequiredService<IAppointmentProjectionRebuildService>();
                var result = await rebuild.RebuildAsync(batchSize, CancellationToken.None);

                Console.WriteLine("Appointment projection rebuild completed successfully.");
                Console.WriteLine($"  Command appointments : {result.CommandAppointmentCount}");
                Console.WriteLine($"  Query appointments   : {result.QueryAppointmentCount}");
                Console.WriteLine($"  Pet activity rows    : {result.PetActivityCount}");
                Console.WriteLine($"  Client activity rows : {result.ClientActivityCount}");
                Console.WriteLine($"  Daily stats rows     : {result.DailyStatsCount}");
                Console.WriteLine($"  Pending outbox       : {result.PendingAppointmentOutboxCount}");
                Console.WriteLine($"  Dead-letter outbox   : {result.DeadLetterAppointmentOutboxCount}");
                Console.WriteLine($"  Duration             : {result.Duration.TotalSeconds:F2}s");
                logger.LogInformation(
                    "Appointment projection rebuild completed. Command={Command} Query={Query} DurationSec={DurationSec}",
                    result.CommandAppointmentCount,
                    result.QueryAppointmentCount,
                    result.Duration.TotalSeconds);
                break;
            }
        case "backfill-client-projections":
            {
                var batchSize = ClientReadModelBackfillService.DefaultBatchSize;
                Guid? tenantId = null;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--batch-size"
                        && i + 1 < args.Length
                        && int.TryParse(args[i + 1], out var parsedBatchSize))
                    {
                        batchSize = Math.Max(1, parsedBatchSize);
                        i++;
                    }
                    else if (args[i] == "--tenant"
                        && i + 1 < args.Length
                        && Guid.TryParse(args[i + 1], out var parsedTenant))
                    {
                        tenantId = parsedTenant;
                        i++;
                    }
                }

                var backfill = sp.GetRequiredService<IClientReadModelBackfillService>();
                var result = await backfill.BackfillAsync(tenantId, batchSize, CancellationToken.None);

                Console.WriteLine("Client read-model backfill completed successfully.");
                Console.WriteLine($"  Scope tenant         : {(result.ScopeTenantId?.ToString() ?? "<all tenants>")}");
                Console.WriteLine($"  Command clients      : {result.CommandClientCount}");
                Console.WriteLine($"  Query clients        : {result.QueryClientCount}");
                Console.WriteLine($"  Inserted             : {result.InsertedCount}");
                Console.WriteLine($"  Updated              : {result.UpdatedCount}");
                Console.WriteLine($"  Skipped (stale)      : {result.SkippedStaleCount}");
                Console.WriteLine($"  Parity in-sync       : {result.ParityInSync}");
                Console.WriteLine($"  Duration             : {result.Duration.TotalSeconds:F2}s");
                logger.LogInformation(
                    "Client read-model backfill completed. Command={Command} Query={Query} ParityInSync={ParityInSync} DurationSec={DurationSec}",
                    result.CommandClientCount,
                    result.QueryClientCount,
                    result.ParityInSync,
                    result.Duration.TotalSeconds);

                if (!result.ParityInSync)
                {
                    Console.Error.WriteLine(
                        "UYARI: Backfill sonrası parity in-sync değil. ClientsEnabled açmadan önce parity'yi doğrulayın.");
                    return 2;
                }

                break;
            }
        case "backfill-pet-projections":
            {
                var batchSize = PetReadModelBackfillService.DefaultBatchSize;
                Guid? tenantId = null;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--batch-size"
                        && i + 1 < args.Length
                        && int.TryParse(args[i + 1], out var parsedBatchSize))
                    {
                        batchSize = Math.Max(1, parsedBatchSize);
                        i++;
                    }
                    else if (args[i] == "--tenant"
                        && i + 1 < args.Length
                        && Guid.TryParse(args[i + 1], out var parsedTenant))
                    {
                        tenantId = parsedTenant;
                        i++;
                    }
                }

                var backfill = sp.GetRequiredService<IPetReadModelBackfillService>();
                var result = await backfill.BackfillAsync(tenantId, batchSize, CancellationToken.None);

                Console.WriteLine("Pet read-model backfill completed successfully.");
                Console.WriteLine($"  Scope tenant         : {(result.ScopeTenantId?.ToString() ?? "<all tenants>")}");
                Console.WriteLine($"  Command pets         : {result.CommandPetCount}");
                Console.WriteLine($"  Query pets           : {result.QueryPetCount}");
                Console.WriteLine($"  Inserted             : {result.InsertedCount}");
                Console.WriteLine($"  Updated              : {result.UpdatedCount}");
                Console.WriteLine($"  Skipped (stale)      : {result.SkippedStaleCount}");
                Console.WriteLine($"  Parity in-sync       : {result.ParityInSync}");
                Console.WriteLine($"  Duration             : {result.Duration.TotalSeconds:F2}s");
                logger.LogInformation(
                    "Pet read-model backfill completed. Command={Command} Query={Query} ParityInSync={ParityInSync} DurationSec={DurationSec}",
                    result.CommandPetCount,
                    result.QueryPetCount,
                    result.ParityInSync,
                    result.Duration.TotalSeconds);

                if (!result.ParityInSync)
                {
                    Console.Error.WriteLine(
                        "UYARI: Backfill sonrası parity in-sync değil. PetsEnabled açmadan önce parity'yi doğrulayın.");
                    return 2;
                }

                break;
            }
        case "backfill-payment-finance-projections":
            {
                var batchSize = PaymentFinanceBackfillService.DefaultBatchSize;
                Guid? tenantId = null;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--batch-size"
                        && i + 1 < args.Length
                        && int.TryParse(args[i + 1], out var parsedBatchSize))
                    {
                        batchSize = Math.Max(1, parsedBatchSize);
                        i++;
                    }
                    else if (args[i] == "--tenant"
                        && i + 1 < args.Length
                        && Guid.TryParse(args[i + 1], out var parsedTenant))
                    {
                        tenantId = parsedTenant;
                        i++;
                    }
                }

                var backfill = sp.GetRequiredService<IPaymentFinanceBackfillService>();
                var result = await backfill.BackfillAsync(tenantId, batchSize, CancellationToken.None);

                Console.WriteLine("Payment finance backfill completed successfully.");
                Console.WriteLine($"  Scope tenant         : {(result.ScopeTenantId?.ToString() ?? "<all tenants>")}");
                Console.WriteLine($"  Command payments     : {result.CommandPaymentCount}");
                Console.WriteLine($"  Query contributions  : {result.QueryContributionCount}");
                Console.WriteLine($"  Inserted             : {result.InsertedCount}");
                Console.WriteLine($"  Updated              : {result.UpdatedCount}");
                Console.WriteLine($"  Skipped (stale)      : {result.SkippedStaleCount}");
                Console.WriteLine($"  Recomputed buckets   : {result.RecomputedBucketCount}");
                Console.WriteLine($"  Count parity in-sync : {result.CountParityInSync}");
                Console.WriteLine($"  Daily bucket in-sync : {result.DailyBucketParityInSync}");
                Console.WriteLine($"  Duration             : {result.Duration.TotalSeconds:F2}s");
                logger.LogInformation(
                    "Payment finance backfill completed. Command={Command} QueryContribution={QueryContribution} CountParityInSync={CountParityInSync} DailyBucketParityInSync={DailyBucketParityInSync} DurationSec={DurationSec}",
                    result.CommandPaymentCount,
                    result.QueryContributionCount,
                    result.CountParityInSync,
                    result.DailyBucketParityInSync,
                    result.Duration.TotalSeconds);

                if (!result.CountParityInSync || !result.DailyBucketParityInSync)
                {
                    Console.Error.WriteLine(
                        "UYARI: Backfill sonrası parity in-sync değil. PaymentProjection açmadan önce parity'yi doğrulayın.");
                    return 2;
                }

                break;
            }
        case "backfill-payment-read-models":
            {
                var batchSize = PaymentReadModelBackfillService.DefaultBatchSize;
                Guid? tenantId = null;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--batch-size"
                        && i + 1 < args.Length
                        && int.TryParse(args[i + 1], out var parsedBatchSize))
                    {
                        batchSize = Math.Max(1, parsedBatchSize);
                        i++;
                    }
                    else if (args[i] == "--tenant"
                        && i + 1 < args.Length
                        && Guid.TryParse(args[i + 1], out var parsedTenant))
                    {
                        tenantId = parsedTenant;
                        i++;
                    }
                }

                var backfill = sp.GetRequiredService<IPaymentReadModelBackfillService>();
                var result = await backfill.BackfillAsync(tenantId, batchSize, CancellationToken.None);

                Console.WriteLine("Payment list read-model backfill completed successfully.");
                Console.WriteLine($"  Scope tenant         : {(result.ScopeTenantId?.ToString() ?? "<all tenants>")}");
                Console.WriteLine($"  Command payments     : {result.CommandPaymentCount}");
                Console.WriteLine($"  Query read-models    : {result.QueryReadModelCount}");
                Console.WriteLine($"  Inserted             : {result.InsertedCount}");
                Console.WriteLine($"  Updated              : {result.UpdatedCount}");
                Console.WriteLine($"  Skipped (stale)      : {result.SkippedStaleCount}");
                Console.WriteLine($"  Parity in-sync       : {result.ParityInSync}");
                Console.WriteLine($"  Duration             : {result.Duration.TotalSeconds:F2}s");
                logger.LogInformation(
                    "Payment list read-model backfill completed. Command={Command} Query={Query} ParityInSync={ParityInSync} DurationSec={DurationSec}",
                    result.CommandPaymentCount,
                    result.QueryReadModelCount,
                    result.ParityInSync,
                    result.Duration.TotalSeconds);

                if (!result.ParityInSync)
                {
                    Console.Error.WriteLine(
                        "UYARI: Backfill sonrası count parity in-sync değil. PaymentsListReadEnabled açmadan önce parity'yi doğrulayın.");
                    return 2;
                }

                break;
            }
        case "fix-product-names":
            {
                if (!Guid.TryParse(ReadOption(args, "--tenant"), out var tenantId))
                {
                    Console.Error.WriteLine("fix-product-names requires --tenant <guid>.");
                    return 1;
                }

                var dryRun = args.Contains("--dry-run");
                var changes = await ProductNameRepair.RunAsync(db, tenantId, dryRun, TimeProvider.System, logger, CancellationToken.None);

                Console.WriteLine("ProductId\tOnce\tSonra");
                foreach (var change in changes)
                    Console.WriteLine($"{change.ProductId}\t{change.Before}\t{change.After}");
                Console.WriteLine(dryRun
                    ? $"Dry-run: {changes.Count} urun adi degisecek (veritabanina yazilmadi)."
                    : $"{changes.Count} urun adi duzeltildi.");
                break;
            }
        case "prune-site-versions":
            {
                var dryRun = args.Contains("--dry-run");
                var pruned = await ClinicSiteVersionPrune.RunAsync(db, dryRun, logger, CancellationToken.None);

                Console.WriteLine("TenantId	SiteId	Adres	Surum	Silinen");
                foreach (var site in pruned)
                    Console.WriteLine($"{site.TenantId}	{site.SiteId}	{site.Slug}	{site.Total}	{site.Removed}");
                var removed = pruned.Sum(s => s.Removed);
                Console.WriteLine(dryRun
                    ? $"Dry-run: {pruned.Count} sitede {removed} eski surum silinecek (veritabanina yazilmadi)."
                    : $"{pruned.Count} sitede {removed} eski surum silindi.");
                break;
            }
        case "seed-demo-clinic":
            {
                if (!Guid.TryParse(ReadOption(args, "--tenant"), out var tenantId))
                {
                    Console.Error.WriteLine("seed-demo-clinic requires --tenant <guid>.");
                    return 1;
                }

                var aiCredits = int.TryParse(ReadOption(args, "--ai-credits"), out var parsedCredits) ? parsedCredits : 2000;
                // Portal vitrini hesabı parolasızdır (kodla ya da "Parolamı unuttum" ile girilir); yalnız e-posta verilir.
                var portalEmail = ReadOption(args, "--portal-email");
                var seeder = ActivatorUtilities.CreateInstance<DemoClinicSeeder>(sp);
                // --only karamel: mevcut tanıtım verisine dokunmadan yalnız Karamel'in geçmişini ekler.
                var lines = string.Equals(ReadOption(args, "--only"), "karamel", StringComparison.OrdinalIgnoreCase)
                    ? await seeder.ExtendKaramelAsync(tenantId, CancellationToken.None)
                    : await seeder.RunAsync(tenantId, portalEmail, aiCredits, CancellationToken.None);
                foreach (var line in lines)
                    Console.WriteLine(line);
                break;
            }
        case "set-internal-tenant":
            {
                if (!Guid.TryParse(ReadOption(args, "--tenant"), out var tenantId))
                {
                    Console.Error.WriteLine("set-internal-tenant requires --tenant <guid>.");
                    return 1;
                }

                var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId);
                if (tenant is null || Tenant.IsReservedName(tenant.Name))
                {
                    Console.Error.WriteLine($"Klinik hesabi bulunamadi: {tenantId}.");
                    return 1;
                }

                var isInternal = !args.Contains("--off");
                var changed = tenant.SetInternal(isInternal);
                if (changed)
                    await db.SaveChangesAsync();
                Console.WriteLine(changed
                    ? $"{tenant.Name}: ic hesap {(isInternal ? "isaretlendi" : "isareti kaldirildi")}."
                    : $"{tenant.Name}: degisiklik yok (ic hesap={isInternal}).");
                break;
            }
        case "clear-example-clinic":
            return await ClearExampleClinicAsync(args, db, sp);
        case "purge-tenant":
            return await PurgeTenantAsync(args, db, sp.GetRequiredService<QueryDbContext>(), sp);
        case "export-tenant":
            return await ExportTenantAsync(args, sp);
        default:
            Console.Error.WriteLine($"Unknown command: {args[0]}");
            PrintHelp();
            return 1;
    }

    return 0;
}
catch (Exception ex)
{
    logger.LogCritical(ex, "DbMigrator failed.");
    return 1;
}

static async Task RunSeedPipelineAsync(
    AppDbContext db,
    IPasswordHasher hasher,
    ILogger logger,
    CancellationToken ct)
{
    // ConfigureBackendAsync ile aynı sıra (PermissionSeeder ayrıca DataSeeder içinde de çağrılır; davranış korunur).
    await PermissionSeeder.SeedAsync(db, logger, ct);
    // Sabit parolali yonetici olusturulmaz (yalniz test altyapisi kullanir); yonetici her ortamda create-platform-admin ile.
    await DataSeeder.SeedAsync(db, hasher, logger, ct, seedDefaultAdmin: false);
    await AdminClaimSeeder.SeedAsync(db, ct, platformAdminEmail: null);
    await InviteAssignableOperationClaimsSeeder.SeedAsync(db, ct);
    // Invite-assignable rollerin (Admin, ClinicAdmin, Veteriner, Sekreter, …) minimum permission bağlarını uygular.
    // Faz 4B-6: AdminClaimSeeder yalnızca PlatformAdmin claim'ine tüm permission'ları bağlar.
    // RolePermissionBindingSeeder ise Map'teki rolleri seed eder ve "Admin" claim'i için whitelist-dışı (sistem)
    // permission bağlarını idempotent biçimde temizler — tenant Admin ile platform yöneticisi ayrımını korur.
    await RolePermissionBindingSeeder.SeedAsync(db, logger, ct);
    // Türü olmayan kiracıya varsayılan gelir/gider türleri (M1); kayıt dışı açılan kiracılar (tohum, platform yönetimi) için.
    await CashMovementCategorySeeder.SeedAsync(db, logger, ct);
}

static async Task<int> ClearExampleClinicAsync(string[] args, AppDbContext db, IServiceProvider sp)
{
    // Paneldeki "Örnek veriyi temizle" ile aynı kural (IExampleClinicCleaner tek yer); kiracı sahibi giriş yapamadığında
    // destek ekibi sunucudan çalıştırır. Kiracının kendi eklediği kayıtlar silinmez.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    if (!Guid.TryParse(ReadOption(args, "--tenant"), out var tenantId))
    {
        Console.Error.WriteLine("clear-example-clinic requires --tenant <guid>.");
        return 1;
    }

    var tenantName = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Name).SingleOrDefaultAsync();
    if (tenantName is null)
    {
        Console.Error.WriteLine($"Kiracı bulunamadı: {tenantId}");
        return 1;
    }

    var cleaner = sp.GetRequiredService<IExampleClinicCleaner>();
    var status = await cleaner.GetStatusAsync(tenantId, CancellationToken.None);
    Console.WriteLine($"Kiracı: {tenantName}");
    Console.WriteLine($"Örnek veri var: {(status.HasExampleData ? "evet" : "hayır")}");
    if (!status.HasExampleData)
        return 0;

    if (args.Contains("--dry-run"))
    {
        Console.WriteLine("--dry-run: veritabanına yazılmadı.");
        return 0;
    }

    if (!string.Equals(ReadOption(args, "--confirm"), tenantName, StringComparison.Ordinal))
    {
        Console.Error.WriteLine("Silmek için --confirm \"<kiracı adı>\" birebir verilmeli.");
        return 1;
    }

    await using var transaction = await db.Database.BeginTransactionAsync();
    var cleared = await cleaner.ClearAsync(tenantId, CancellationToken.None);
    await db.SaveChangesAsync();
    await transaction.CommitAsync();
    Console.WriteLine($"Temizlendi: {cleared.Clients} müşteri, {cleared.Pets} hasta.");
    return 0;
}

static async Task<int> PurgeTenantAsync(string[] args, AppDbContext db, QueryDbContext queryDb, IServiceProvider sp)
{
    // Türkçe kiracı adları Windows konsolunda da okunur yazılsın.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var dryRun = args.Contains("--dry-run");
    var skipFiles = args.Contains("--skip-files");

    // Gerçek silme yalnız panelde onaylanmış talep numarasıyla yapılır (ADR-058 K5); --tenant yalnız sayar.
    Guid tenantId;
    var hasRequest = Guid.TryParse(ReadOption(args, "--request"), out var requestId);
    if (hasRequest)
    {
        var request = await db.TenantDeletionRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId);
        if (request is null)
        {
            Console.Error.WriteLine($"Silme talebi bulunamadı: {requestId}");
            return 1;
        }

        tenantId = request.TargetTenantId;
    }
    else if (Guid.TryParse(ReadOption(args, "--tenant"), out tenantId))
    {
        if (!dryRun)
        {
            Console.Error.WriteLine("Gerçek silme yalnız panelde onaylanmış talep numarasıyla yapılır: "
                + "purge-tenant --request <talep> --confirm \"<kiracı adı>\" --by <e-posta>. --tenant yalnız --dry-run ile çalışır.");
            return 1;
        }
    }
    else
    {
        Console.Error.WriteLine("purge-tenant requires --request <guid> (ya da sayım için --tenant <guid> --dry-run).");
        return 1;
    }

    var tenantName = await TenantPurger.FindTenantNameAsync(db, tenantId, CancellationToken.None);
    if (tenantName is not null && TenantPurgeRules.IsProtectedTenant(tenantName))
    {
        Console.Error.WriteLine($"'{tenantName}' kiracısı platform yöneticilerinindir; silinemez.");
        return 1;
    }

    var fileOptions = sp.GetRequiredService<IOptions<FileStorageOptions>>();
    string? tenantDirectory = null;
    if (!string.IsNullOrWhiteSpace(fileOptions.Value.RootPath))
        tenantDirectory = new LocalDiskFileStorage(fileOptions).ResolveTenantDirectory(tenantId);
    else if (!skipFiles)
    {
        Console.Error.WriteLine("FileStorage:RootPath yapılandırılmamış (FileStorage__RootPath); kiracının dosyaları bulunamaz. "
            + "Dosya deposu yoksa --skip-files ile çalıştırın.");
        return 1;
    }

    var analysis = await TenantPurger.AnalyzeAsync(db, queryDb, tenantId, tenantDirectory, CancellationToken.None);
    Console.WriteLine($"Kiracı: {tenantId} ({tenantName ?? "kiracı satırı yok"})");
    PrintTenantPurgeReport(analysis);
    if (dryRun)
    {
        Console.WriteLine("Dry-run: veritabanına ve dosyalara dokunulmadı.");
        return 0;
    }

    var options = sp.GetRequiredService<IConfiguration>().GetSection(TenantPurgeOptions.SectionName).Get<TenantPurgeOptions>()
                  ?? new TenantPurgeOptions();
    var executor = ActivatorUtilities.CreateInstance<TenantDeletionExecutor>(sp, ActivatorUtilities.CreateInstance<TenantPurgeBackup>(sp));
    var result = await executor.ExecuteAsync(
        requestId, ReadOption(args, "--confirm"), ReadOption(args, "--by"), tenantDirectory, options, CancellationToken.None);
    if (!result.Succeeded)
    {
        Console.Error.WriteLine(result.Failure);
        return 1;
    }

    if (result.Backup is { } backup)
    {
        Console.WriteLine($"Yedek: {backup.Directory}");
        foreach (var file in backup.Files)
            Console.WriteLine($"  {file.Kind,-9} {file.Path}" + (file.Bytes is { } bytes ? $"  {bytes:N0} bayt  sha256 {file.Sha256}" : "  (RESTORE VERIFYONLY geçti)"));
    }

    Console.WriteLine("Silindi:");
    PrintTenantPurgeReport(result.Report!);
    return 0;
}

static async Task<int> ExportTenantAsync(string[] args, IServiceProvider sp)
{
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var outDirectory = ReadOption(args, "--out");
    if (!Guid.TryParse(ReadOption(args, "--tenant"), out var tenantId) || string.IsNullOrWhiteSpace(outDirectory))
    {
        Console.Error.WriteLine("export-tenant requires --tenant <guid> --out <klasör>.");
        return 1;
    }

    var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
    var path = Path.Combine(Path.GetFullPath(outDirectory), $"vetinity-veri-{tenantId:N}-{now:yyyyMMdd-HHmmss}.zip");
    var file = await ActivatorUtilities.CreateInstance<TenantPurgeBackup>(sp).WriteDataPackageAsync(tenantId, path, now, CancellationToken.None);
    Console.WriteLine($"Veri paketi: {file.Path}  {file.Bytes:N0} bayt  sha256 {file.Sha256}");
    return 0;
}

static void PrintTenantPurgeReport(TenantPurgeReport report)
{
    foreach (var row in report.Rows.Where(r => r.Rows > 0))
    {
        var action = row.Action == TenantPurgeAction.Detach ? " (bağ boşaltılır)" : string.Empty;
        Console.WriteLine($"  {row.Database,-6} {row.Table,-45} {row.Rows,10}{action}");
    }

    Console.WriteLine($"  Toplam satır: {report.TotalRows}");
    var kept = report.Users.Where(u => !u.Delete).GroupBy(u => u.KeepReason).Select(g => $"{g.Count()} {g.Key}");
    var keptCount = report.Users.Count(u => !u.Delete);
    Console.WriteLine($"  Silinecek kullanıcı: {report.Users.Count(u => u.Delete)}, korunan kullanıcı: {keptCount}"
        + (keptCount > 0 ? $" ({string.Join(", ", kept)})" : string.Empty));
    Console.WriteLine(report.Files.Directory is null
        ? "  Dosyalar: atlandı (--skip-files)"
        : $"  Dosyalar: {report.Files.FileCount} dosya, {report.Files.TotalBytes:N0} bayt ({report.Files.Directory})");
}

static string? ReadOption(string[] args, string name)
{
    for (var i = 1; i < args.Length - 1; i++)
    {
        if (args[i] == name)
            return args[i + 1];
    }

    return null;
}

static string? ReadPasswordInteractively()
{
    if (Console.IsInputRedirected)
        return null;

    Console.Write("Parola: ");
    var buffer = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
            break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (buffer.Length > 0)
                buffer.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
        {
            buffer.Append(key.KeyChar);
        }
    }

    Console.WriteLine();
    return buffer.ToString();
}

static void PrintHelp()
{
    Console.WriteLine(
        """
        Backend.Veteriner.DbMigrator — şema ve seed (API startup dışında).

        Kullanım:
          dotnet run --project src/Backend.Veteriner.DbMigrator -- <komut>

        Komutlar:
          migrate        — EF Core MigrateAsync (command DB; bekleyen migrationları uygular)
          migrate-query  — QueryDbContext MigrateAsync (QueryConnection)
          seed           — Permission/Data/AdminClaim/InviteAssignable seed zinciri (yonetici hesabi olusturmaz)
          create-platform-admin --email <e-posta> — Ilk PlatformAdmin hesabi (once seed). Parola VETINITY_FIRST_ADMIN_PASSWORD ortam degiskeninden
                           veya etkilesimli (gizli) girilir; loglanmaz
          all            — önce migrate, sonra seed
          seed-dev-staff — YALNIZCA Development: rol başına test kullanıcısı (hekim, sekreter, klinik yöneticisi, işletme
                           yöneticisi; idempotent; kimlik bilgileri DevTestStaffSeeder.cs). Eski adı seed-dev-veterinarian da çalışır
          seed-dev-sample-data  — YALNIZCA Development: örnek randevu/ücret/ödeme (idempotent; DevSampleDataSeeder.cs; kimlik bilgisi yok)
          seed-dev-drug-guide   — YALNIZCA Development: elle yazılmış birkaç ÖRNEK ruhsatlı ürün (idempotent; DevDrugGuideSeeder.cs;
                           Bakanlık verisi değildir, izin gelmeden toplu alım yok — ADR-049)
          loadtest-seed  — yük testi sentetik veri (yalnızca VetinityCommandDb_LoadTest command DB; profil: small)
          rebuild-appointment-projections — Command DB randevularından Query read-model yeniden oluştur
                                            (--batch-size 1000 opsiyonel)
          backfill-client-projections     — Command DB client'larından Query ClientReadModels idempotent doldur
                                            (--batch-size 500 ve --tenant <guid> opsiyonel)
          backfill-pet-projections        — Command DB pet'lerinden Query PetReadModels idempotent doldur
                                            (--batch-size 500 ve --tenant <guid> opsiyonel)
          backfill-payment-finance-projections — Command DB payment'lerinden Query finance contribution +
                                            daily stats idempotent doldur (--batch-size 500 ve --tenant <guid> opsiyonel)
          backfill-payment-read-models    — Command DB payment'lerinden Query PaymentReadModels (list read-model)
                                            idempotent doldur (--batch-size 500 ve --tenant <guid> opsiyonel)
          fix-product-names --tenant <guid> [--dry-run] — Kiracının ürün adlarındaki noktasız ı'yı aktarmayla aynı sözlükle
                                            düzeltir (ProductNameSpelling; idempotent). Önce/sonra listesi stdout'a (sekmeyle ayrılmış);
                                            --dry-run veritabanına yazmaz
          prune-site-versions [--dry-run] — Web sitesi sürüm geçmişini her sitede son ClinicSite.MaxRetainedVersions (3) sürüme
                                            indirir (yayındaki aynı kural, ClinicSiteVersionPrune; tekrar çalıştırılabilir). Yayındaki
                                            sürüm en yenisidir, hep kalır; görseller silinmez. --dry-run yalnız site başına sayar
          seed-demo-clinic --tenant <guid> [--ai-credits 2000] [--portal-email <adres>] — Tanıtım kliniği: kiracının kliniğini
                                            kurgusal veriyle her ekranı dolu olacak biçimde doldurur (DemoClinicSeeder; tekrar çalıştırılabilir:
                                            örnek veriyi silip bugüne göre yeniden üretir). Paketi Kurumsal yapar, yapay zekâyı açar, iç hesap işaretler.
                                            Takvim: ±14 gün, iki tanıtım hekimi (yoksa giriş yapılamayan hesap açılır). Gelişler yalnız klinik
                                            açıkken yazılır; gece sıfırlaması (öneri 00:05) günü planlı randevularla başlatır.
                                            --portal-email: portal vitrini — verilen e-postanın portal hesabını (yoksa parolasız açar, ikinci
                                            hesap açmaz) örnek müşteri Ayşe Yılmaz'a (Karamel, Pamuk) bağlar; giriş e-posta koduyla ya da
                                            "Parolamı unuttum" ile, sözleşmeler ilk girişte kabul edilir. Yalnız iç hesap işaretli kiracıda
                                            çalışır (değilse hiçbir şey yazmaz). Seçeneksiz tekrar çalıştırmada önceki vitrin hesabı yeniden
                                            bağlanır. FileStorage:RootPath API ile aynı mutlak yol olmalı. --only karamel: mevcut veriyi
                                            silmeden yalnız Karamel'in geçmişini ekler (varsa yazmaz)
          set-internal-tenant --tenant <guid> [--off] — Kiracıyı iç hesap (tanıtım/test) olarak işaretler: deneme ölçümlerine ve
                                            dönüşüm oranına girmez, klinik hesapları listesinde rozetle görünür. --off işareti kaldırır.
                                            Panelde ayrıntı sayfasından da değiştirilir (denetim kaydıyla); seed-demo-clinic kendisi koyar
          clear-example-clinic --tenant <guid> [--dry-run] --confirm "<kiracı adı>"
                                          — Kiracının Örnek Veteriner Kliniği verisini paneldeki "Örnek veriyi temizle" ile aynı
                                            kuralla kalıcı siler (IExampleClinicCleaner); kiracının kendi kayıtları kalır.
                                            --dry-run yalnız örnek veri olup olmadığını yazar
          purge-tenant --request <guid> --confirm "<kiracı adı>" --by <e-posta> [--skip-files]
                                          — Panelde onaylanmış kalıcı silme talebini yürütür (ADR-058): koşulları yeniden denetler
                                            (kapalı ≥30 gün, son 30 günde etkinlik yok, onay 30 günden eski değil, --by platform
                                            yöneticisi), ZORUNLU yedek alır (TenantPurge:BackupDirectory/<kiracı>/<an>: veri.zip,
                                            dosyalar.zip, yedek.json; komut ve sorgu DB COPY_ONLY+CHECKSUM yedeği ve RESTORE VERIFYONLY,
                                            TenantPurge:SqlBackupDirectory ya da SQL Server varsayılan yedek klasörü), sonra KALICI siler
                                            ve talebi tamamlar. Yedek alınamazsa hiçbir şey silinmez. Yarıda kalırsa aynı komutla
                                            yeniden çalıştırılır. API'yi durdurup çalıştırın; VERIFYONLY için CREATE DATABASE yetkisi gerekir
          purge-tenant --tenant <guid> --dry-run — Yalnız sayar (tablo başına satır, kullanıcı ve dosya özeti); hiçbir şey yazmaz
          export-tenant --tenant <guid> --out <klasör> — Kiracının tam veri paketini (panel dışa aktarmasıyla aynı ZIP) yazar;
                                            kapalı hesabın veri talebi için

        Load test ortamı (DOTNET_ENVIRONMENT=LoadTest):
          Command DB : VetinityCommandDb_LoadTest  (DefaultConnection / migrate / loadtest-seed)
          Query DB   : VetinityQueryDb_LoadTest    (QueryConnection / migrate-query / rebuild hedefi)
          appsettings.LoadTest.json veya ortam değişkenleri ile sunucu/parola override edilebilir.

        Örnek:
          $env:DOTNET_ENVIRONMENT = "LoadTest"
          dotnet run --project src/Backend.Veteriner.DbMigrator -- migrate
          dotnet run --project src/Backend.Veteriner.DbMigrator -- migrate-query
          dotnet run --project src/Backend.Veteriner.DbMigrator -- loadtest-seed small
          dotnet run --project src/Backend.Veteriner.DbMigrator -- rebuild-appointment-projections --batch-size 1000
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-client-projections --batch-size 500
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-client-projections --tenant 00000000-0000-0000-0000-000000000000
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-pet-projections --batch-size 500
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-pet-projections --tenant 00000000-0000-0000-0000-000000000000
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-payment-finance-projections --batch-size 500
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-payment-finance-projections --tenant 00000000-0000-0000-0000-000000000000
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-payment-read-models --batch-size 500
          dotnet run --project src/Backend.Veteriner.DbMigrator -- backfill-payment-read-models --tenant 00000000-0000-0000-0000-000000000000
          dotnet run --project src/Backend.Veteriner.DbMigrator -- fix-product-names --tenant 00000000-0000-0000-0000-000000000000 --dry-run
          dotnet run --project src/Backend.Veteriner.DbMigrator -- purge-tenant --tenant 00000000-0000-0000-0000-000000000000 --dry-run
          dotnet run --project src/Backend.Veteriner.DbMigrator -- purge-tenant --request 00000000-0000-0000-0000-000000000000 --confirm "Örnek Klinik" --by yonetici@example.com

        Bağlantı: ConnectionStrings:DefaultConnection (command), ConnectionStrings:QueryConnection (query).
        Şema için alternatif: dotnet ef database update --project src/Backend.Veteriner.Infrastructure --startup-project src/Backend.Veteriner.Api
        """);
}

public partial class Program;
