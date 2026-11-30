using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Appointments.OwnerLinks;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Entities;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Backend.Veteriner.Infrastructure.Reminders;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.IntegrationTests.Reminders;

public sealed class ReminderProcessorServiceTests : IAsyncLifetime
{
    private const string CommandDatabasePrefix = "VetinityCommandDb_ReminderProcessor_";

    // Test başına açılan izole LocalDB veritabanları; test bitince (başarılı/başarısız) silinir, .mdf/.ldf kalmaz.
    private readonly List<string> _connectionStrings = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var connectionString in _connectionStrings)
            await IntegrationTestDatabaseReset.EnsureDroppedAsync(connectionString);
    }

    [Fact]
    public async Task ProcessOnce_Should_NoOp_When_Disabled()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var service = CreateService(db, email, enabled: false);

        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotSend_When_SettingsMissing()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_Skip_When_EmailChannelDisabled()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, true, 3, false, DateTime.UtcNow);
        db.TenantReminderSettings.Add(settings);
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_AppointmentReminder()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(24), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderType.Should().Be(ReminderType.Appointment);
        log.Status.Should().Be(ReminderDispatchStatus.Enqueued);
        log.OutboxMessageId.Should().NotBeNull();
        (await db.OutboxMessages.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessOnce_Should_Add_OneTime_Owner_Link_To_AppointmentReminder(bool cancelLinkEnabled)
    {
        // TIER-019: tek bağlantı iki eylemi taşır; depoda yalnız özet, süre randevu saatinde dolar. İptal kapalıysa "kliniği arayın".
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", now);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", now, "905555555555", "ali@example.com");
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", await GetAnySpeciesIdAsync(db));
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(24), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, now);
        settings.Update(true, 24, false, 3, true, now);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        if (!cancelLinkEnabled)
            db.ClinicAppointmentSettings.Add(ClinicAppointmentSettings.Create(tenant.Id, clinic.Id, 30, 15, false, now, ownerCancelLinkEnabled: false));
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);

        var body = email.Enqueued.Single().Body;
        body.Should().Contain("Pamuk").And.Contain($"{TestAppointmentOwnerLinks.PortalBaseUrl}/randevu-yanit?token=").And.Contain("islem=onayla");
        if (cancelLinkEnabled)
            body.Should().Contain("islem=iptal").And.NotContain("kliniği arayın");
        else
            body.Should().NotContain("islem=iptal").And.Contain("iptal için lütfen kliniği arayın");

        var link = await db.AppointmentOwnerLinks.AsNoTracking().SingleAsync(l => l.Purpose == AppointmentOwnerLinkPurpose.Respond);
        link.AppointmentId.Should().Be(appt.Id);
        link.ExpiresAtUtc.Should().Be(appt.ScheduledAtUtc);
        link.ClosedAtUtc.Should().BeNull();
        var rawToken = System.Text.RegularExpressions.Regex.Match(body, "token=([^&\\s]+)").Groups[1].Value;
        rawToken.Length.Should().BeGreaterThanOrEqualTo(43, "256 bit");
        body.Should().NotContain(link.TokenHash);
        link.TokenHash.Should().Be(new Sha256TokenHashService().ComputeSha256(Uri.UnescapeDataString(rawToken)));

        // TIER-020: Google Takvim ve ayrı takvim tokeniyle .ics bağlantısı (onay tokeni adreste API'ye gitmez).
        body.Should().Contain("Google Takvim: https://calendar.google.com/calendar/render?action=TEMPLATE&text=Klinik%20randevusu")
            .And.Contain($"&dates={appt.ScheduledAtUtc:yyyyMMdd'T'HHmmss'Z'}/{appt.ScheduledAtUtc.AddMinutes(30):yyyyMMdd'T'HHmmss'Z'}");
        var calendarToken = System.Text.RegularExpressions.Regex
            .Match(body, $"{TestAppointmentOwnerLinks.ApiBaseUrl}/{AppointmentOwnerLinkUrls.CalendarFilePath}\\?token=([^&\\s]+)").Groups[1].Value;
        calendarToken.Should().NotBeEmpty().And.NotBe(rawToken);
        var calendarLink = await db.AppointmentOwnerLinks.AsNoTracking().SingleAsync(l => l.Purpose == AppointmentOwnerLinkPurpose.Calendar);
        calendarLink.AppointmentId.Should().Be(appt.Id);
        calendarLink.ExpiresAtUtc.Should().Be(appt.ScheduledAtUtc);
        calendarLink.TokenHash.Should().Be(new Sha256TokenHashService().ComputeSha256(Uri.UnescapeDataString(calendarToken)));

        // Aynı hatırlatma ikinci turda gitmez; yeni bağlantı da oluşmaz.
        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        (await db.AppointmentOwnerLinks.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task ProcessOnce_Should_Send_Reminder_Once_For_New_Time_When_Appointment_Rescheduled()
    {
        // Eski saatin bağlantıları yeniden zamanlamada geçersizdir; yeni saat için yeni bağlantılı hatırlatma bir kez gider.
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", now);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", now, "905555555555", "ali@example.com");
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", await GetAnySpeciesIdAsync(db));
        var oldTime = now.AddHours(20);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, oldTime, 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, now);
        settings.Update(true, 24, false, 3, true, now);
        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();
        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        email.Enqueued.Should().HaveCount(1);

        // Yeni saat yakın: hatırlatma anı geçmiş ama randevu gelecekte (mevcut "kaçan pencere" kuralı).
        var newTime = now.AddHours(2);
        appt.RescheduleTo(newTime).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();
        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Should().HaveCount(2, "yeni saat için bir kez gider");
        var body = email.Enqueued[1].Body;
        body.Should().Contain($"&dates={appt.ScheduledAtUtc:yyyyMMdd'T'HHmmss'Z'}");
        var token = System.Text.RegularExpressions.Regex.Match(body, "token=([^&\\s]+)").Groups[1].Value;
        var respond = await db.AppointmentOwnerLinks.AsNoTracking()
            .SingleAsync(l => l.Purpose == AppointmentOwnerLinkPurpose.Respond && l.ExpiresAtUtc == appt.ScheduledAtUtc);
        respond.TokenHash.Should().Be(new Sha256TokenHashService().ComputeSha256(Uri.UnescapeDataString(token)));
        (await db.AppointmentOwnerLinks.AsNoTracking()
                .CountAsync(l => l.Purpose == AppointmentOwnerLinkPurpose.Calendar && l.ExpiresAtUtc == appt.ScheduledAtUtc))
            .Should().Be(1);

        // Eski saatin günlüğü silinmez.
        var logs = await db.ReminderDispatchLogs.AsNoTracking().OrderBy(l => l.CreatedAtUtc).ToListAsync();
        logs.Should().HaveCount(2);
        logs[0].ScheduledForUtc.Should().BeCloseTo(oldTime, TimeSpan.FromMilliseconds(1));
        logs[1].ScheduledForUtc.Should().Be(appt.ScheduledAtUtc);
        logs.Select(l => l.DedupeKey).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_VaccinationReminder()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(3), null, DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderType.Should().Be(ReminderType.Vaccination);
        log.Status.Should().Be(ReminderDispatchStatus.Enqueued);
        log.OutboxMessageId.Should().NotBeNull();
        (await db.OutboxMessages.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ProcessOnce_Should_Skip_Beyond_TrialDailyLimit_And_Log_Reason_When_TrialTenant()
    {
        // TRIAL-004: deneme kiracısında günde en fazla 20 e-posta; 21. aday gönderilmez, log Skipped + "TrialDailyLimit".
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        db.AddRange(tenant, SeedAppointmentsForTenant(db, tenant.Id, TrialLimits.ReminderEmailsPerDay + 1, now, await GetAnySpeciesIdAsync(db)));
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(TrialLimits.ReminderEmailsPerDay);
        var logs = await db.ReminderDispatchLogs.AsNoTracking().ToListAsync();
        logs.Count(l => l.Status == ReminderDispatchStatus.Enqueued).Should().Be(TrialLimits.ReminderEmailsPerDay);
        var skipped = logs.Single(l => l.Status == ReminderDispatchStatus.Skipped);
        skipped.LastError.Should().Be(TrialLimits.ReminderDailyLimitSkipReason);

        // Aynı gün ikinci tur: günlük bütçe dolu, atlanan kayıt yeniden aday olmaz, yeni e-posta çıkmaz.
        await service.ProcessOnceAsync(CancellationToken.None);
        email.Enqueued.Count.Should().Be(TrialLimits.ReminderEmailsPerDay);
    }

    [Fact]
    public async Task ProcessOnce_Should_Not_Apply_DailyLimit_When_PaidTenant()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        db.AddRange(tenant, SeedAppointmentsForTenant(db, tenant.Id, TrialLimits.ReminderEmailsPerDay + 1, now, await GetAnySpeciesIdAsync(db)));
        var subscription = TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now.AddDays(-1), 14);
        subscription.ActivatePaidPlan(SubscriptionPlanCode.Basic, now);
        db.TenantSubscriptions.Add(subscription);
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(TrialLimits.ReminderEmailsPerDay + 1);
        (await db.ReminderDispatchLogs.CountAsync(l => l.Status == ReminderDispatchStatus.Skipped)).Should().Be(0);
    }

    /// <summary>Kiracıya klinik, e-postalı müşteri, hatırlatma ayarı ve 24 saat penceresinde <paramref name="count"/> randevu (ayrı hayvanlar) ekler.</summary>
    private static TenantReminderSettings SeedAppointmentsForTenant(AppDbContext db, Guid tenantId, int count, DateTime nowUtc, Guid speciesId)
    {
        var clinic = new Clinic(tenantId, "Klinik", "Istanbul");
        var client = new Client(tenantId, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        db.AddRange(clinic, client);
        for (var i = 0; i < count; i++)
        {
            var pet = new Pet(tenantId, client.Id, $"Pamuk {i}", speciesId);
            var appt = new Appointment(
                tenantId, clinic.Id, pet.Id, nowUtc.AddHours(2).AddMinutes(30 * i), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
            db.AddRange(pet, appt);
        }

        var settings = TenantReminderSettings.CreateDefault(tenantId, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);
        return settings;
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_VaccinationReminder_When_Applied_WithFutureDueAt()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var dueAt = now.AddDays(3);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Applied,
            now.AddHours(-2),
            dueAt,
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderType.Should().Be(ReminderType.Vaccination);
        log.SourceEntityType.Should().Be(ReminderSourceEntityType.Vaccination);
        log.SourceEntityId.Should().Be(vaccination.Id);
        log.Status.Should().Be(ReminderDispatchStatus.Enqueued);
        log.OutboxMessageId.Should().NotBeNull();
        (await db.OutboxMessages.CountAsync()).Should().Be(1);
        email.Enqueued[0].Body.Should().Contain("Pamuk için").And.Contain("sonraki dozu").And.Contain("tarihinde yapılmalı");
    }

    /// <summary>
    /// VaccinationDueRule: aynı aşı hayvana sonra uygulandıysa ya da planlandıysa önceki dozun sonraki tarihi karşılanmıştır (hatırlatılmaz);
    /// hatırlatma yalnız planlı kayıttan, kendi vadesi gelince gider (aynı aşı iki kez gönderilmez).
    /// </summary>
    [Fact]
    public async Task ProcessOnce_Should_Skip_Fulfilled_NextDue_And_Remind_Same_Vaccine_Once()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var fulfilledPet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var duplicatePet = new Pet(tenant.Id, client.Id, "Boncuk", speciesId);
        var laterPlannedPet = new Pet(tenant.Id, client.Id, "Zeytin", speciesId);
        var nextDueBeforePlan = new Vaccination(
            tenant.Id, laterPlannedPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, now.AddDays(-30), now.AddDays(2), null, DateTime.UtcNow);
        var plannedAfterWindow = new Vaccination(
            tenant.Id, laterPlannedPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(60), null, DateTime.UtcNow);
        var earlier = new Vaccination(
            tenant.Id, fulfilledPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, now.AddDays(-30), now.AddDays(2), null, DateTime.UtcNow);
        var later = new Vaccination(
            tenant.Id, fulfilledPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, now.AddDays(-1), null, null, DateTime.UtcNow);
        var nextDue = new Vaccination(
            tenant.Id, duplicatePet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, now.AddDays(-30), now.AddDays(2), null, DateTime.UtcNow);
        var planned = new Vaccination(
            tenant.Id, duplicatePet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(2).AddHours(1), null, DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(
            tenant, clinic, client, fulfilledPet, duplicatePet, laterPlannedPet, earlier, later, nextDue, planned, nextDueBeforePlan,
            plannedAfterWindow, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Should().ContainSingle();
        (await db.ReminderDispatchLogs.SingleAsync()).SourceEntityId.Should().Be(planned.Id);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_VaccinationReminder_When_Applied_WithNullDueAt()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Applied,
            now.AddHours(-2),
            null,
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_VaccinationReminder_When_Applied_WithPastDueAt()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Applied,
            now.AddDays(-5),
            now.AddDays(-1),
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_VaccinationReminder_When_Cancelled_WithFutureDueAt()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Cancelled,
            null,
            now.AddDays(3),
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotDuplicate_VaccinationReminder_When_DedupeExists()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var dueAt = now.AddDays(3);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Applied,
            now.AddHours(-2),
            dueAt,
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);
        var daysBefore = 3;
        var dedupe = $"vaccination:{vaccination.Id:D}:days-before:{daysBefore}";
        var existing = new ReminderDispatchLog(
            tenant.Id,
            clinic.Id,
            ReminderType.Vaccination,
            ReminderSourceEntityType.Vaccination,
            vaccination.Id,
            "ali@example.com",
            "Ali Veli",
            dueAt,
            dueAt.AddDays(-daysBefore),
            ReminderDispatchStatus.Enqueued,
            dedupe,
            DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings, existing);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_Scheduled_VaccinationReminder_WithPlanlananMetni()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(3), null, DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        email.Enqueued[0].Body.Should().Contain("tarihine planlandı.");
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_Applied_Vaccination_When_ReminderDueMissed_But_DueAtStillFuture()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        const int daysBefore = 1;
        var dueAt = now.AddHours(18);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Applied,
            now.AddHours(-2),
            dueAt,
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, daysBefore, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderDueAtUtc.Should().BeBefore(now);
        log.ReminderDueAtUtc.Should().Be(dueAt.AddDays(-daysBefore));
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_Scheduled_Vaccination_When_ReminderDueMissed_But_DueAtStillFuture()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        const int daysBefore = 1;
        var dueAt = now.AddHours(20);
        var vaccination = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, dueAt, null, DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, daysBefore, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderDueAtUtc.Should().BeBefore(now);
        email.Enqueued[0].Body.Should().Contain("tarihine planlandı.");
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_Vaccination_When_DueAtTooFarBeyondLookahead()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var vaccination = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(3), null, DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 1, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotDuplicate_MissedWindow_Vaccination_When_DedupeExists()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        const int daysBefore = 1;
        var dueAt = now.AddHours(18);
        var vaccination = new Vaccination(
            tenant.Id,
            pet.Id,
            clinic.Id,
            null,
            rabies.Id,
            rabies.Name,
            VaccinationStatus.Scheduled,
            null,
            dueAt,
            null,
            DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, daysBefore, true, DateTime.UtcNow);
        var dedupe = $"vaccination:{vaccination.Id:D}:days-before:{daysBefore}";
        var existing = new ReminderDispatchLog(
            tenant.Id,
            clinic.Id,
            ReminderType.Vaccination,
            ReminderSourceEntityType.Vaccination,
            vaccination.Id,
            "ali@example.com",
            "Ali Veli",
            dueAt,
            dueAt.AddDays(-daysBefore),
            ReminderDispatchStatus.Enqueued,
            dedupe,
            DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, vaccination, settings, existing);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ProcessOnce_Should_Enqueue_Appointment_When_ReminderDueMissed_But_ScheduledAtStillFuture()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        const int hoursBefore = 24;
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(12), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, hoursBefore, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(1);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.ReminderType.Should().Be(ReminderType.Appointment);
        log.ReminderDueAtUtc.Should().BeBefore(now);
        log.ReminderDueAtUtc.Should().Be(appt.ScheduledAtUtc.AddHours(-hoursBefore));
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_Appointment_When_ScheduledAtInPast()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(-2), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_NotEnqueue_Appointment_When_ScheduledAtTooFarBeyondLookahead()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(48), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_MarkSkipped_When_EmailMissing()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "No Mail", DateTime.UtcNow);
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(24), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        var log = await db.ReminderDispatchLogs.SingleAsync();
        log.Status.Should().Be(ReminderDispatchStatus.Skipped);
        log.LastError.Should().Contain("missing");
    }

    [Fact]
    public async Task ProcessOnce_Should_NotDuplicate_When_DedupeExists()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(24), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);
        var dedupe = $"appointment:{appt.Id:D}:hours-before:24";
        var existing = new ReminderDispatchLog(
            tenant.Id,
            clinic.Id,
            ReminderType.Appointment,
            ReminderSourceEntityType.Appointment,
            appt.Id,
            "ali@example.com",
            "Ali Veli",
            appt.ScheduledAtUtc,
            appt.ScheduledAtUtc.AddHours(-24),
            ReminderDispatchStatus.Enqueued,
            dedupe,
            DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings, existing);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ProcessOnce_Should_Skip_ReadOnlyTenant()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appt = new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(24), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, appt, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now.AddDays(-40), 7));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Count.Should().Be(0);
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProcessOnce_Should_MarkSent_When_OutboxProcessed()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var outboxId = Guid.NewGuid();
        var log = new ReminderDispatchLog(
            tenant.Id,
            null,
            ReminderType.Appointment,
            ReminderSourceEntityType.Appointment,
            Guid.NewGuid(),
            "ali@example.com",
            "Ali",
            now.AddHours(1),
            now,
            ReminderDispatchStatus.Enqueued,
            $"dedupe:{Guid.NewGuid():N}",
            DateTime.UtcNow);
        log.MarkEnqueued(DateTime.UtcNow, outboxId);

        db.AddRange(tenant, settings, log);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = outboxId,
            Type = "Email",
            Payload = "{}",
            CreatedAtUtc = now.AddMinutes(-10),
            ProcessedAtUtc = now
        });
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updated = await db.ReminderDispatchLogs.SingleAsync();
        updated.Status.Should().Be(ReminderDispatchStatus.Sent);
        updated.SentAtUtc.Should().Be(now);
    }

    [Fact]
    public async Task ProcessOnce_Should_MarkFailed_When_OutboxDeadLettered()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var outboxId = Guid.NewGuid();
        var log = new ReminderDispatchLog(
            tenant.Id,
            null,
            ReminderType.Vaccination,
            ReminderSourceEntityType.Vaccination,
            Guid.NewGuid(),
            "ali@example.com",
            "Ali",
            now.AddHours(1),
            now,
            ReminderDispatchStatus.Enqueued,
            $"dedupe:{Guid.NewGuid():N}",
            DateTime.UtcNow);
        log.MarkEnqueued(DateTime.UtcNow, outboxId);

        db.AddRange(tenant, settings, log);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = outboxId,
            Type = "Email",
            Payload = "{}",
            CreatedAtUtc = now.AddMinutes(-10),
            DeadLetterAtUtc = now,
            LastError = "535 BadCredentials"
        });
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updated = await db.ReminderDispatchLogs.SingleAsync();
        updated.Status.Should().Be(ReminderDispatchStatus.Failed);
        updated.FailedAtUtc.Should().Be(now);
        updated.LastError.Should().Contain("535");
    }

    [Fact]
    public async Task ProcessOnce_Should_KeepEnqueued_When_OutboxInRetry()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var outboxId = Guid.NewGuid();
        var log = new ReminderDispatchLog(
            tenant.Id,
            null,
            ReminderType.Appointment,
            ReminderSourceEntityType.Appointment,
            Guid.NewGuid(),
            "ali@example.com",
            "Ali",
            now.AddHours(1),
            now,
            ReminderDispatchStatus.Enqueued,
            $"dedupe:{Guid.NewGuid():N}",
            DateTime.UtcNow);
        log.MarkEnqueued(DateTime.UtcNow, outboxId);

        db.AddRange(tenant, settings, log);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = outboxId,
            Type = "Email",
            Payload = "{}",
            CreatedAtUtc = now.AddMinutes(-10),
            RetryCount = 2,
            NextAttemptAtUtc = now.AddMinutes(5)
        });
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updated = await db.ReminderDispatchLogs.SingleAsync();
        updated.Status.Should().Be(ReminderDispatchStatus.Enqueued);
    }

    [Fact]
    public async Task ProcessOnce_Should_KeepEnqueued_When_OutboxMessageIdNullAndRecent()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var log = new ReminderDispatchLog(
            tenant.Id,
            null,
            ReminderType.Appointment,
            ReminderSourceEntityType.Appointment,
            Guid.NewGuid(),
            "ali@example.com",
            "Ali",
            now.AddHours(1),
            now,
            ReminderDispatchStatus.Enqueued,
            $"dedupe:{Guid.NewGuid():N}",
            DateTime.UtcNow);

        db.AddRange(tenant, settings, log);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updated = await db.ReminderDispatchLogs.SingleAsync();
        updated.Status.Should().Be(ReminderDispatchStatus.Enqueued);
        updated.SentAtUtc.Should().BeNull();
        updated.FailedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task ProcessOnce_Should_MarkFailed_When_OutboxMessageIdNullAndStale()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var log = new ReminderDispatchLog(
            tenant.Id,
            null,
            ReminderType.Appointment,
            ReminderSourceEntityType.Appointment,
            Guid.NewGuid(),
            "ali@example.com",
            "Ali",
            now.AddHours(1),
            now,
            ReminderDispatchStatus.Enqueued,
            $"dedupe:{Guid.NewGuid():N}",
            DateTime.UtcNow);

        db.AddRange(tenant, settings, log);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        db.Entry(log).Property(x => x.CreatedAtUtc).CurrentValue = now.AddMinutes(-45);
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updated = await db.ReminderDispatchLogs.SingleAsync();
        updated.Status.Should().Be(ReminderDispatchStatus.Failed);
        updated.LastError.Should().Contain("Gönderim sonucu doğrulanamadı");
        updated.FailedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task ProcessOnce_Should_NotUpdateOtherTenantLog()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenantA = new Tenant("Tenant A", DateTime.UtcNow);
        var tenantB = new Tenant("Tenant B", DateTime.UtcNow);
        var settingsA = TenantReminderSettings.CreateDefault(tenantA.Id, DateTime.UtcNow);
        settingsA.Update(false, 24, false, 3, true, DateTime.UtcNow);
        var settingsB = TenantReminderSettings.CreateDefault(tenantB.Id, DateTime.UtcNow);
        settingsB.Update(false, 24, false, 3, true, DateTime.UtcNow);

        var outboxA = Guid.NewGuid();
        var outboxB = Guid.NewGuid();
        var logA = new ReminderDispatchLog(
            tenantA.Id, null, ReminderType.Appointment, ReminderSourceEntityType.Appointment, Guid.NewGuid(),
            "a@example.com", "A", now.AddHours(1), now, ReminderDispatchStatus.Enqueued, $"dedupe:{Guid.NewGuid():N}", DateTime.UtcNow);
        logA.MarkEnqueued(DateTime.UtcNow, outboxA);
        var logB = new ReminderDispatchLog(
            tenantB.Id, null, ReminderType.Appointment, ReminderSourceEntityType.Appointment, Guid.NewGuid(),
            "b@example.com", "B", now.AddHours(1), now, ReminderDispatchStatus.Enqueued, $"dedupe:{Guid.NewGuid():N}", DateTime.UtcNow);
        logB.MarkEnqueued(DateTime.UtcNow, outboxB);

        db.AddRange(tenantA, tenantB, settingsA, settingsB, logA, logB);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenantA.Id, SubscriptionPlanCode.Basic, now, 14));
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenantB.Id, SubscriptionPlanCode.Basic, now, 14));
        db.OutboxMessages.Add(new OutboxMessage { Id = outboxA, Type = "Email", Payload = "{}", CreatedAtUtc = now, ProcessedAtUtc = now });
        db.OutboxMessages.Add(new OutboxMessage { Id = outboxB, Type = "Email", Payload = "{}", CreatedAtUtc = now, RetryCount = 1, NextAttemptAtUtc = now.AddMinutes(2) });
        await db.SaveChangesAsync();

        var service = CreateService(db, email);
        await service.ProcessOnceAsync(CancellationToken.None);

        var updatedA = await db.ReminderDispatchLogs.SingleAsync(x => x.TenantId == tenantA.Id);
        var updatedB = await db.ReminderDispatchLogs.SingleAsync(x => x.TenantId == tenantB.Id);
        updatedA.Status.Should().Be(ReminderDispatchStatus.Sent);
        updatedB.Status.Should().Be(ReminderDispatchStatus.Enqueued);
    }

    /// <summary>
    /// ADR-019 K3: içe aktarılan aşı, partisinin hatırlatmaları serbest bırakılana kadar aday değildir (dispatch log da
    /// yazılmaz); günlük girişli aşı ve serbest bırakılmış partinin aşısı mevcut kuralla aday olur.
    /// </summary>
    [Fact]
    public async Task ProcessOnce_Should_Exclude_Imported_Vaccinations_Until_Batch_Reminders_Released()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);

        var unreleased = CommittedBatch(tenant.Id, clinic.Id, now, release: false);
        var released = CommittedBatch(tenant.Id, clinic.Id, now, release: true);
        var applied = now.AddYears(-1);
        var manual = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, applied, now.AddDays(2), null, DateTime.UtcNow);
        var importedHeld = Vaccination.CreateImported(tenant.Id, pet.Id, clinic.Id, rabies.Id, rabies.Name, applied, now.AddDays(2), null, unreleased.Id, DateTime.UtcNow);
        var importedReleased = Vaccination.CreateImported(tenant.Id, pet.Id, clinic.Id, rabies.Id, rabies.Name, applied, now.AddDays(1), null, released.Id, DateTime.UtcNow);

        db.AddRange(tenant, clinic, client, pet, settings, unreleased, released, manual, importedHeld, importedReleased);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);

        var sources = await db.ReminderDispatchLogs.Select(x => x.SourceEntityId).ToListAsync();
        sources.Should().BeEquivalentTo([manual.Id, importedReleased.Id]);
        sources.Should().NotContain(importedHeld.Id, "serbest bırakılmamış içe aktarma aşısı için log da yazılmaz");
        email.Enqueued.Should().HaveCount(2);

        // Yönetici serbest bırakınca sonraki turda aday olur.
        var held = await db.ImportBatches.SingleAsync(b => b.Id == unreleased.Id);
        held.ReleaseReminders(DateTime.UtcNow).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);

        (await db.ReminderDispatchLogs.Select(x => x.SourceEntityId).ToListAsync()).Should().Contain(importedHeld.Id);
        email.Enqueued.Should().HaveCount(3);
    }

    /// <summary>
    /// İçe aktarma Dilim T bulgusu: pencerede tur sınırından (<c>BatchSize</c>) fazla aday varsa, günlüğü yazılmış
    /// adaylar sonraki turlarda kalanların önünü tıkamamalı. İçe aktarılan aşıların vadesi aynı ana (İstanbul 12:00)
    /// düştüğünden, eski davranışta ilk turdan sonra kalanlar vade geçene kadar hiç seçilmiyordu.
    /// </summary>
    [Fact]
    public async Task ProcessOnce_Should_Reach_All_Vaccination_Candidates_When_Window_Exceeds_BatchSize()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(false, 24, true, 3, true, DateTime.UtcNow);
        db.AddRange(tenant, clinic, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));

        var dueAt = now.AddDays(2);
        for (var i = 0; i < 5; i++)
        {
            // İkisi e-postasız (Skipped günlüğü de tur sınırına sayılır).
            var client = new Client(tenant.Id, $"Sahip {i}", DateTime.UtcNow, $"90555555550{i}", i < 2 ? null : $"sahip{i}@example.com");
            var pet = new Pet(tenant.Id, client.Id, $"Pamuk {i}", speciesId);
            db.AddRange(client, pet,
                new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Applied, now.AddYears(-1), dueAt, null, DateTime.UtcNow));
        }

        await db.SaveChangesAsync();

        for (var turn = 0; turn < 3; turn++)
            await CreateService(db, email, batchSize: 2).ProcessOnceAsync(CancellationToken.None);

        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(5, "her tur günlüğü olmayan sıradaki adayları almalı");
        email.Enqueued.Should().HaveCount(3);
        (await db.ReminderDispatchLogs.CountAsync(l => l.Status == ReminderDispatchStatus.Skipped)).Should().Be(2);
    }

    [Fact]
    public async Task ProcessOnce_Should_Reach_All_Appointment_Candidates_When_Window_Exceeds_BatchSize()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);
        db.AddRange(tenant, clinic, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));

        var scheduledAt = now.AddHours(12);
        for (var i = 0; i < 5; i++)
        {
            var client = new Client(tenant.Id, $"Sahip {i}", DateTime.UtcNow, $"90555555550{i}", $"sahip{i}@example.com");
            var pet = new Pet(tenant.Id, client.Id, $"Pamuk {i}", speciesId);
            db.AddRange(client, pet,
                new Appointment(tenant.Id, clinic.Id, pet.Id, scheduledAt, 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        }

        await db.SaveChangesAsync();

        for (var turn = 0; turn < 3; turn++)
            await CreateService(db, email, batchSize: 2).ProcessOnceAsync(CancellationToken.None);

        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(5);
        email.Enqueued.Should().HaveCount(5);
    }

    /// <summary>
    /// ADR-020 S5: vefat eden hayvan ve hatırlatma istemeyen müşteri aday değildir; günlük yazılmaz ve dışlanan kayıtlar
    /// tur sınırını tüketmez (en erken vadeli adaylar dışlananlar olsa da uygun aday ilk turda seçilir).
    /// </summary>
    [Fact]
    public async Task ProcessOnce_Should_Exclude_DeceasedPets_And_OptedOutClients_Without_Starving_Others()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, true, 3, true, DateTime.UtcNow);
        db.AddRange(tenant, clinic, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));

        var deceasedOwner = new Client(tenant.Id, "Vefat Sahibi", DateTime.UtcNow, "905555555501", "vefat@example.com");
        var deceasedPet = new Pet(tenant.Id, deceasedOwner.Id, "Boncuk", speciesId);
        deceasedPet.SetStatus(PetStatus.Deceased, today, today).IsSuccess.Should().BeTrue();

        var optedOutOwner = new Client(tenant.Id, "İstemez Sahibi", DateTime.UtcNow, "905555555502", "istemez@example.com");
        optedOutOwner.ApplyContactPreferences(ContactChannel.Phone, remindersOptedOut: true).IsSuccess.Should().BeTrue();
        var optedOutPet = new Pet(tenant.Id, optedOutOwner.Id, "Tarçın", speciesId);

        var activeOwner = new Client(tenant.Id, "Aktif Sahibi", DateTime.UtcNow, "905555555503", "aktif@example.com");
        var activePet = new Pet(tenant.Id, activeOwner.Id, "Pamuk", speciesId);

        db.AddRange(deceasedOwner, deceasedPet, optedOutOwner, optedOutPet, activeOwner, activePet);
        db.AddRange(
            new Vaccination(tenant.Id, deceasedPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(1), null, DateTime.UtcNow),
            new Vaccination(tenant.Id, optedOutPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(1).AddMinutes(1), null, DateTime.UtcNow),
            new Vaccination(tenant.Id, activePet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(2), null, DateTime.UtcNow),
            new Appointment(tenant.Id, clinic.Id, deceasedPet.Id, now.AddHours(2), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(tenant.Id, clinic.Id, optedOutPet.Id, now.AddHours(3), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(tenant.Id, clinic.Id, activePet.Id, now.AddHours(12), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        await db.SaveChangesAsync();

        await CreateService(db, email, batchSize: 1).ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Should().HaveCount(2, "tek turda yalnız uygun hayvanın aşı ve randevu hatırlatması gider");
        email.Enqueued.Should().OnlyContain(e => e.To == "aktif@example.com");
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(2, "dışlanan kayıt için günlük yazılmaz");
    }

    /// <summary>ADR-054 K2: silinen hasta ve silinen müşteri (hastalarıyla) aday değildir; dışlama aynı tek kuraldadır.</summary>
    [Fact]
    public async Task ProcessOnce_Should_Exclude_Deleted_Pets_And_Deleted_Clients()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var deletedBy = Guid.NewGuid();
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var rabies = await GetRabiesVaccineDefinitionAsync(db);
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, true, 3, true, DateTime.UtcNow);
        db.AddRange(tenant, clinic, settings);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));

        var petOwner = new Client(tenant.Id, "Hasta Silinen", DateTime.UtcNow, "905555555511", "hasta-silinen@example.com");
        var deletedPet = new Pet(tenant.Id, petOwner.Id, "Boncuk", speciesId);
        deletedPet.Delete(deletedBy, now, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();

        var deletedOwner = new Client(tenant.Id, "Müşteri Silinen", DateTime.UtcNow, "905555555512", "musteri-silinen@example.com");
        var cascadedPet = new Pet(tenant.Id, deletedOwner.Id, "Tarçın", speciesId);
        deletedOwner.Delete(deletedBy, now, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();
        cascadedPet.DeleteWithClient(deletedBy, now);

        var activeOwner = new Client(tenant.Id, "Aktif Sahibi", DateTime.UtcNow, "905555555513", "aktif@example.com");
        var activePet = new Pet(tenant.Id, activeOwner.Id, "Pamuk", speciesId);

        db.AddRange(petOwner, deletedPet, deletedOwner, cascadedPet, activeOwner, activePet);
        db.AddRange(
            new Vaccination(tenant.Id, deletedPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(1), null, DateTime.UtcNow),
            new Vaccination(tenant.Id, cascadedPet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(1).AddMinutes(1), null, DateTime.UtcNow),
            new Vaccination(tenant.Id, activePet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(2), null, DateTime.UtcNow),
            new Appointment(tenant.Id, clinic.Id, deletedPet.Id, now.AddHours(2), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(tenant.Id, clinic.Id, cascadedPet.Id, now.AddHours(3), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled),
            new Appointment(tenant.Id, clinic.Id, activePet.Id, now.AddHours(12), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        await db.SaveChangesAsync();

        await CreateService(db, email, batchSize: 1).ProcessOnceAsync(CancellationToken.None);

        email.Enqueued.Should().HaveCount(2, "yalnız silinmemiş hastanın aşı ve randevu hatırlatması gider");
        email.Enqueued.Should().OnlyContain(e => e.To == "aktif@example.com");
        (await db.ReminderDispatchLogs.CountAsync()).Should().Be(2, "dışlanan kayıt için günlük yazılmaz");
    }

    [Fact]
    public async Task ProcessOnce_Should_Include_Pet_Again_When_Status_Reverted_To_Active()
    {
        await using var db = await CreateDbContextAsync();
        var email = new FakeReminderEmailOutboxEnqueuer();
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var tenant = new Tenant("Tenant A", DateTime.UtcNow);
        var clinic = new Clinic(tenant.Id, "Klinik", "Istanbul");
        var speciesId = await GetAnySpeciesIdAsync(db);
        var client = new Client(tenant.Id, "Ali Veli", DateTime.UtcNow, "905555555555", "ali@example.com");
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        pet.SetStatus(PetStatus.Deceased, null, today).IsSuccess.Should().BeTrue();
        var settings = TenantReminderSettings.CreateDefault(tenant.Id, DateTime.UtcNow);
        settings.Update(true, 24, false, 3, true, DateTime.UtcNow);
        db.AddRange(tenant, clinic, client, pet, settings,
            new Appointment(tenant.Id, clinic.Id, pet.Id, now.AddHours(12), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled));
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14));
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        email.Enqueued.Should().BeEmpty();

        pet.SetStatus(PetStatus.Active, null, today).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();

        await CreateService(db, email).ProcessOnceAsync(CancellationToken.None);
        email.Enqueued.Should().HaveCount(1);
    }

    private static ImportBatch CommittedBatch(Guid tenantId, Guid clinicId, DateTime now, bool release)
    {
        var counts = new ImportTableCounts { Total = 1, Valid = 1, WillCreate = 1 };
        var batch = ImportBatch.Create(tenantId, clinicId, Guid.NewGuid(), null, Guid.NewGuid(), now).Value!;
        batch.AttachFile(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), 0, 0, 1);
        batch.ApplyMapping("{}", null, now);
        batch.StartValidation(now);
        var validationId = Guid.NewGuid();
        batch.CompleteValidation(validationId, counts, counts, counts, now);
        batch.StartCommit(validationId, now);
        batch.CompleteCommit(counts, counts, counts, now).IsSuccess.Should().BeTrue();
        if (release)
            batch.ReleaseReminders(now).IsSuccess.Should().BeTrue();
        return batch;
    }

    private static ReminderProcessorService CreateService(
        AppDbContext db, FakeReminderEmailOutboxEnqueuer enqueuer, bool enabled = true, int batchSize = 100)
    {
        enqueuer.Db = db;
        return new ReminderProcessorService(
            db,
            IntegrationTestDbContexts.TenantScopeOf(db),
            enqueuer,
            TestAppointmentOwnerLinks.Issuer(),
            TestAppointmentOwnerLinks.MarketingOptOutIssuer(),
            Options.Create(new ReminderProcessorOptions
            {
                Enabled = enabled,
                IntervalMinutes = 5,
                BatchSize = batchSize,
                WindowToleranceMinutes = 10
            }),
            NullLogger<ReminderProcessorService>.Instance,
            TimeProvider.System);
    }

    private static async Task<(Guid Id, string Name)> GetRabiesVaccineDefinitionAsync(AppDbContext db)
    {
        var row = await db.VaccineDefinitions
            .AsNoTracking()
            .Where(v => v.TenantId == null && v.Code == "RABIES")
            .Select(v => new { v.Id, v.Name })
            .FirstAsync();
        return (row.Id, row.Name);
    }

    private async Task<AppDbContext> CreateDbContextAsync()
    {
        var commandDbName = IntegrationTestDatabaseNames.WithRunId($"{CommandDatabasePrefix}{Guid.NewGuid():N}");
        var connectionString = IntegrationTestDatabaseNames.ConnectionString(commandDbName);
        IntegrationTestDatabaseGuard.EnsureSafeDatabase(connectionString, allowedPrefix: CommandDatabasePrefix);
        _connectionStrings.Add(connectionString);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        var db = IntegrationTestDbContexts.CreateSystem(options);
        await db.Database.MigrateAsync();
        await VaccineDefinitionSeeder.SeedAsync(db, logger: null);
        return db;
    }

    private static async Task<Guid> GetAnySpeciesIdAsync(AppDbContext db)
        => await db.Species
            .AsNoTracking()
            .OrderBy(x => x.DisplayOrder)
            .Select(x => x.Id)
            .FirstAsync();

    private sealed class FakeReminderEmailOutboxEnqueuer : IReminderEmailOutboxEnqueuer
    {
        public List<(Guid Id, string To, string Subject, string Body)> Enqueued { get; } = new();

        public Task<Guid> EnqueueReminderEmailAsync(string to, string subject, string body, bool isHtml, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            Enqueued.Add((id, to, subject, body));
            Db.OutboxMessages.Add(new OutboxMessage
            {
                Id = id,
                Type = "Email",
                Payload = "{}",
                CreatedAtUtc = DateTime.UtcNow
            });
            return Task.FromResult(id);
        }

        public AppDbContext Db { get; set; } = default!;
    }
}
