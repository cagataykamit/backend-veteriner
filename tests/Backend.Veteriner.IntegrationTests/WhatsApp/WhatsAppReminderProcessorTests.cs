using Backend.IntegrationTests.Infrastructure;
using Backend.IntegrationTests.WhatsApp;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Domain.WhatsApp;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Repositories;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Backend.Veteriner.Infrastructure.WhatsApp;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.IntegrationTests.WhatsApp;

/// <summary>
/// ADR-057 K5: WhatsApp hatırlatma işi (LocalDB, sahte Meta). Aday kuralı e-postayla ortak; ileti bir kez yazılır, geçersiz numara
/// atlanır, hatırlatma istemeyen ve vefat eden hariç, yeniden zamanlanan randevuya yeni ileti, kapalı gönderim ve eksik klinik telefonu,
/// yetki kaybı ve takılan gönderim. K7: yalnız WhatsApp izni olan müşteriye gider; izin sonradan kapanırsa bekleyen ileti atlanır.
/// </summary>
public sealed class WhatsAppReminderProcessorTests : IAsyncLifetime
{
    private const string CommandDatabasePrefix = "VetinityCommandDb_WhatsAppProcessor_";

    private readonly List<string> _connectionStrings = [];
    private readonly FakeWhatsAppCloudApi _api = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var connectionString in _connectionStrings)
            await IntegrationTestDatabaseReset.EnsureDroppedAsync(connectionString);
    }

    [Fact]
    public async Task Appointment_Reminder_Is_Sent_Once_With_Minimum_Data_Even_When_Email_Channel_Is_Off()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db, emailChannel: false);
        var client = Consented(seed.TenantId, "Ali Veli", now, "905321112233", "ali@example.com");
        var pet = new Pet(seed.TenantId, client.Id, "Pamuk", await SpeciesAsync(db));
        var appointment = new Appointment(seed.TenantId, seed.ClinicId, pet.Id, now.AddHours(20), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        db.AddRange(client, pet, appointment);
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);
        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var message = await db.WhatsAppMessages.AsNoTracking().SingleAsync();
        message.Kind.Should().Be(WhatsAppMessageKind.AppointmentReminder);
        message.Status.Should().Be(WhatsAppMessageStatus.Accepted);
        message.SourceEntityId.Should().Be(appointment.Id);
        message.ExpiresAtUtc.Should().Be(appointment.ScheduledAtUtc);
        var sent = _api.Sent.Single();
        sent.RecipientPhone.Should().Be("905321112233");
        sent.TemplateName.Should().Be(WhatsAppTemplateCatalog.DefaultAppointmentTemplateName);
        sent.BodyParameters.Should().Equal("Pamuk", WhatsAppTime.ToLocalText(appointment.ScheduledAtUtc), "Deneme Klinik", "0212 999 88 77");
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0, "e-posta kanalı ayrı anahtardır");
    }

    [Fact]
    public async Task Vaccination_Reminder_Uses_Due_Date_And_No_Vaccine_Name()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db);
        var client = Consented(seed.TenantId, "Ali Veli", now, "905321112233");
        var pet = new Pet(seed.TenantId, client.Id, "Pamuk", await SpeciesAsync(db));
        var rabies = await db.VaccineDefinitions.AsNoTracking().FirstAsync(v => v.TenantId == null && v.Code == "RABIES");
        var vaccination = new Vaccination(seed.TenantId, pet.Id, seed.ClinicId, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(2), null, now);
        db.AddRange(client, pet, vaccination);
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var sent = _api.Sent.Single();
        sent.TemplateName.Should().Be(WhatsAppTemplateCatalog.DefaultVaccinationTemplateName);
        sent.BodyParameters.Should().Equal("Pamuk", WhatsAppTime.ToLocalDateText(vaccination.DueAtUtc!.Value), "Deneme Klinik", "0212 999 88 77");
        sent.BodyParameters.Should().NotContain(p => p.Contains(rabies.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Excludes_Opted_Out_And_Deceased_And_Skips_Missing_Number_Without_Retry()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var seed = await SeedAsync(db);
        var speciesId = await SpeciesAsync(db);

        var optedOut = Consented(seed.TenantId, "İstemez", now, "905555555502");
        optedOut.ApplyContactPreferences(ContactChannel.Phone, remindersOptedOut: true).IsSuccess.Should().BeTrue();
        var optedOutPet = new Pet(seed.TenantId, optedOut.Id, "Tarçın", speciesId);
        var deceasedOwner = Consented(seed.TenantId, "Vefat", now, "905555555501");
        var deceasedPet = new Pet(seed.TenantId, deceasedOwner.Id, "Boncuk", speciesId);
        deceasedPet.SetStatus(PetStatus.Deceased, today, today).IsSuccess.Should().BeTrue();
        var noPhone = Consented(seed.TenantId, "Telefonsuz", now);
        var noPhonePet = new Pet(seed.TenantId, noPhone.Id, "Duman", speciesId);
        db.AddRange(optedOut, optedOutPet, deceasedOwner, deceasedPet, noPhone, noPhonePet);
        db.AddRange(
            new Appointment(seed.TenantId, seed.ClinicId, optedOutPet.Id, now.AddHours(10), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(seed.TenantId, seed.ClinicId, deceasedPet.Id, now.AddHours(11), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(seed.TenantId, seed.ClinicId, noPhonePet.Id, now.AddHours(12), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);
        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var message = await db.WhatsAppMessages.AsNoTracking().SingleAsync();
        message.ClientId.Should().Be(noPhone.Id);
        message.Status.Should().Be(WhatsAppMessageStatus.Skipped);
        message.LastErrorMessage.Should().Be(WhatsAppReminderProcessor.InvalidPhoneReason);
        _api.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Rescheduled_Appointment_Gets_A_New_Message_For_The_New_Time()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db);
        var client = Consented(seed.TenantId, "Ali Veli", now, "905321112233");
        var pet = new Pet(seed.TenantId, client.Id, "Pamuk", await SpeciesAsync(db));
        var appointment = new Appointment(seed.TenantId, seed.ClinicId, pet.Id, now.AddHours(20), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        db.AddRange(client, pet, appointment);
        await db.SaveChangesAsync();
        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Appointments SET ScheduledAtUtc = {now.AddHours(22)} WHERE Id = {appointment.Id}");
        db.ChangeTracker.Clear();
        await Processor(db).ProcessOnceAsync(CancellationToken.None);
        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        (await db.WhatsAppMessages.CountAsync()).Should().Be(2);
        _api.Sent.Should().HaveCount(2);
    }

    [Fact]
    public async Task Nothing_Is_Written_When_Sending_Is_Off_Or_Clinic_Phone_Is_Missing()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var off = await SeedAsync(db, sendingEnabled: false);
        var noPhone = await SeedAsync(db, clinicPhone: null);
        foreach (var seed in new[] { off, noPhone })
        {
            var client = Consented(seed.TenantId, "Ali Veli", now, "905321112233");
            var pet = new Pet(seed.TenantId, client.Id, "Pamuk", await SpeciesAsync(db));
            db.AddRange(client, pet, new Appointment(seed.TenantId, seed.ClinicId, pet.Id, now.AddHours(5), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        }

        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        (await db.WhatsAppMessages.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Authorization_Error_Stops_Clinic_And_Keeps_Message_For_Later()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db);
        var speciesId = await SpeciesAsync(db);
        for (var i = 0; i < 2; i++)
        {
            var client = Consented(seed.TenantId, $"Sahip {i}", now, $"90532111223{i}");
            var pet = new Pet(seed.TenantId, client.Id, $"Hayvan {i}", speciesId);
            db.AddRange(client, pet, new Appointment(seed.TenantId, seed.ClinicId, pet.Id, now.AddHours(5 + i), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        }

        await db.SaveChangesAsync();
        _api.NextSendError = WhatsAppErrorCatalog.Map(401, 190, null);

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var connection = await db.WhatsAppConnections.AsNoTracking().SingleAsync(c => c.ClinicId == seed.ClinicId);
        connection.Status.Should().Be(WhatsAppConnectionStatus.ReauthorizationRequired);
        connection.ProtectedAccessToken.Should().BeNull();
        var messages = await db.WhatsAppMessages.AsNoTracking().ToListAsync();
        messages.Should().HaveCount(2).And.AllSatisfy(m => m.Status.Should().Be(WhatsAppMessageStatus.Pending));
        _api.Sent.Should().BeEmpty("yetki kaybından sonra kalan iletiler denenmez");
    }

    [Fact]
    public async Task Client_Without_WhatsApp_Consent_Gets_No_Message()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db);
        var client = new Client(seed.TenantId, "İzinsiz", now, "905321112233");
        var pet = new Pet(seed.TenantId, client.Id, "Pamuk", await SpeciesAsync(db));
        db.AddRange(client, pet,
            new Appointment(seed.TenantId, seed.ClinicId, pet.Id, now.AddHours(10), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        (await db.WhatsAppMessages.CountAsync()).Should().Be(0, "izinsiz müşteri aday değildir; ileti kaydı da yazılmaz");
        _api.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Pending_Message_Is_Skipped_When_Consent_Is_Revoked_Before_Sending()
    {
        await using var db = await CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var seed = await SeedAsync(db);
        var client = Consented(seed.TenantId, "Vazgeçen", now, "905321112233");
        client.SetWhatsAppConsent(false, WhatsAppConsentSource.Reply, null, now).Should().BeTrue();
        db.Clients.Add(client);
        var message = WhatsAppMessage.Create(
            seed.TenantId, seed.ClinicId, WhatsAppMessageKind.AppointmentReminder, Guid.NewGuid(), client.Id, "905321112233",
            "randevu", "tr", "[]", "wa:revoked", now.AddDays(1), null, now.AddMinutes(-5));
        db.WhatsAppMessages.Add(message);
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var stored = await db.WhatsAppMessages.AsNoTracking().SingleAsync();
        stored.Status.Should().Be(WhatsAppMessageStatus.Skipped);
        stored.LastErrorMessage.Should().Be(WhatsAppReminderProcessor.NoConsentReason);
        _api.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Message_Stuck_In_Sending_Fails_Instead_Of_Being_Resent()
    {
        await using var db = await CreateDbContextAsync();
        var seed = await SeedAsync(db);
        var message = WhatsAppMessage.Create(
            seed.TenantId, seed.ClinicId, WhatsAppMessageKind.AppointmentReminder, Guid.NewGuid(), null, "905321112233",
            "randevu", "tr", "[]", "wa:stuck", DateTime.UtcNow.AddDays(1), null, DateTime.UtcNow.AddHours(-1));
        message.BeginSending(DateTime.UtcNow.AddHours(-1));
        db.WhatsAppMessages.Add(message);
        await db.SaveChangesAsync();

        await Processor(db).ProcessOnceAsync(CancellationToken.None);

        var stored = await db.WhatsAppMessages.AsNoTracking().SingleAsync();
        stored.Status.Should().Be(WhatsAppMessageStatus.Failed);
        stored.LastErrorMessage.Should().Be(WhatsAppReminderProcessor.StuckReason);
        _api.Sent.Should().BeEmpty();
    }

    private WhatsAppReminderProcessor Processor(AppDbContext db)
    {
        var sender = new WhatsAppMessageSender(
            _api, new WhatsAppCredentials([new StubSource()]), new EfReadRepository<WhatsAppMessage>(db), new EfUnitOfWork(db), TimeProvider.System);
        return new WhatsAppReminderProcessor(
            db,
            IntegrationTestDbContexts.TenantScopeOf(db),
            sender,
            Options.Create(new WhatsAppOptions { Processor = new WhatsAppProcessorOptions { Enabled = true, BatchSize = 100, StuckSendingMinutes = 15 } }),
            NullLogger<WhatsAppReminderProcessor>.Instance,
            TimeProvider.System);
    }

    private static async Task<(Guid TenantId, Guid ClinicId)> SeedAsync(
        AppDbContext db, bool emailChannel = true, bool sendingEnabled = true, string? clinicPhone = "0212 999 88 77")
    {
        var now = DateTime.UtcNow;
        var tenant = new Tenant($"Wa-{Guid.NewGuid():N}"[..12], now);
        var clinic = new Clinic(tenant.Id, "Deneme Klinik", "Istanbul", phone: clinicPhone);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, now);
        settings.Update(true, 24, true, 3, emailChannel, now);
        var connection = WhatsAppConnection.Create(
            tenant.Id, clinic.Id, WhatsAppTemplateCatalog.DefaultAppointmentTemplateName, WhatsAppTemplateCatalog.DefaultVaccinationTemplateName, now);
        connection.Connect(
            WhatsAppConnectionMethod.ClinicOwnedToken, FakeWhatsAppCloudApi.PhoneNumberId, FakeWhatsAppCloudApi.BusinessAccountId,
            "korunmus-belirtec", "1234", "korunmus-gizli", Guid.NewGuid(), now);
        connection.UpdateSettings(sendingEnabled, connection.AppointmentTemplateName, connection.VaccinationTemplateName, "tr", now).IsSuccess.Should().BeTrue();
        db.AddRange(tenant, clinic, settings, connection);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();
        return (tenant.Id, clinic.Id);
    }

    /// <summary>WhatsApp izni personelce işaretlenmiş müşteri (K7).</summary>
    private static Client Consented(Guid tenantId, string fullName, DateTime now, string? phone = null, string? email = null)
    {
        var client = new Client(tenantId, fullName, now, phone, email);
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, null, now).Should().BeTrue();
        return client;
    }

    private static Task<Guid> SpeciesAsync(AppDbContext db)
        => db.Species.AsNoTracking().OrderBy(x => x.DisplayOrder).Select(x => x.Id).FirstAsync();

    private async Task<AppDbContext> CreateDbContextAsync()
    {
        var commandDbName = IntegrationTestDatabaseNames.WithRunId($"{CommandDatabasePrefix}{Guid.NewGuid():N}");
        var connectionString = IntegrationTestDatabaseNames.ConnectionString(commandDbName);
        IntegrationTestDatabaseGuard.EnsureSafeDatabase(connectionString, allowedPrefix: CommandDatabasePrefix);
        _connectionStrings.Add(connectionString);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connectionString).Options;
        var db = IntegrationTestDbContexts.CreateSystem(options);
        await db.Database.MigrateAsync();
        await VaccineDefinitionSeeder.SeedAsync(db, logger: null);
        return db;
    }

    private sealed class StubSource : IWhatsAppCredentialSource
    {
        public WhatsAppConnectionMethod Method => WhatsAppConnectionMethod.ClinicOwnedToken;

        public string? AccessToken(WhatsAppConnection connection) => FakeWhatsAppCloudApi.ValidToken;

        public string? WebhookSecret(WhatsAppConnection connection) => "gizli";
    }
}
