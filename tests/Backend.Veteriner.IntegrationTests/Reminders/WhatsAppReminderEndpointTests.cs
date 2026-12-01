using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Domain.WhatsApp;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Veteriner.IntegrationTests.Reminders;

/// <summary>
/// WhatsApp hatırlatma listesi ve gönderim kaydı (docs/WHATSAPP_REMINDERS_API_CONTRACT.md): varsayılan gün/aralık, gecikmiş aşı
/// kapsamı, engel nedeni, "gönderildi" kaydı (kim, ne zaman) ve izinlere göre bölümler. ADR-057: otomatik (Meta) gönderilen satır
/// "otomatik gönderildi" durumuyla gelir ve elle ikinci kez gönderilmez; başarısız otomatik ileti elle gönderime açıktır.
/// </summary>
public sealed class WhatsAppReminderEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string ListUrl = "/api/v1/reminders/whatsapp";
    private const string SendUrl = "/api/v1/reminders/whatsapp/sends";

    private static readonly string[] SecretaryPermissions =
    [
        PermissionCatalog.Clients.Read,
        PermissionCatalog.Appointments.Read,
        PermissionCatalog.Vaccinations.Read,
    ];

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public WhatsAppReminderEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed record Seed(
        string Email, Guid ClinicId, Guid ClientId, Guid AppointmentId, Guid UpcomingVaccinationId, Guid OverdueVaccinationId,
        Guid OptedOutClientId, Guid OptedOutAppointmentId, Guid NoPhoneClientId, Guid NoPhoneAppointmentId);

    private async Task<Seed> SeedAsync()
    {
        var email = $"wa-{Guid.NewGuid():N}@example.com";
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTime.UtcNow;
        var tomorrow = OperationDayBounds.ToLocalDate(now).AddDays(1);
        var tomorrowTenUtc = OperationDayBounds.ForLocalDate(tomorrow).DayStartUtc.AddHours(10);

        var tenant = new Tenant($"WA-{Guid.NewGuid():N}"[..20], now);
        var clinic = new Clinic(tenant.Id, "Merkez", "İzmir");
        var user = new User(email, hasher.Hash("Abc12345!"), now);
        user.SetDisplayName("Sekreter Ayşe", now);
        var adminClaim = await db.OperationClaims.SingleAsync(c => c.Name == "Admin");
        var speciesId = await db.Species.AsNoTracking().OrderBy(x => x.DisplayOrder).Select(x => x.Id).FirstAsync();
        var rabies = await db.VaccineDefinitions.AsNoTracking()
            .Where(v => v.TenantId == null && v.Code == "RABIES").Select(v => new { v.Id, v.Name }).FirstAsync();

        var client = new Client(tenant.Id, "Ali Veli", now, "05321234567");
        var pet = new Pet(tenant.Id, client.Id, "Pamuk", speciesId);
        var appointment = new Appointment(tenant.Id, clinic.Id, pet.Id, tomorrowTenUtc, 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var dayAfter = new Appointment(tenant.Id, clinic.Id, pet.Id, tomorrowTenUtc.AddDays(1), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);
        var upcoming = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(3), null, now);
        var overdue = new Vaccination(tenant.Id, pet.Id, clinic.Id, null, rabies.Id, rabies.Name, VaccinationStatus.Scheduled, null, now.AddDays(-60), null, now);

        var optedOut = new Client(tenant.Id, "Hatırlatma İstemeyen", now, "05329876543");
        optedOut.ApplyContactPreferences(null, true);
        var optedOutPet = new Pet(tenant.Id, optedOut.Id, "Tarçın", speciesId);
        var optedOutAppointment = new Appointment(tenant.Id, clinic.Id, optedOutPet.Id, tomorrowTenUtc.AddHours(1), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);

        var noPhone = new Client(tenant.Id, "Telefonsuz", now);
        var noPhonePet = new Pet(tenant.Id, noPhone.Id, "Duman", speciesId);
        var noPhoneAppointment = new Appointment(tenant.Id, clinic.Id, noPhonePet.Id, tomorrowTenUtc.AddHours(2), 30, AppointmentType.Checkup, AppointmentStatus.Scheduled);

        db.AddRange(
            tenant, clinic, TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, 14), user,
            new UserTenant(user.Id, tenant.Id, now), new UserOperationClaim(user.Id, adminClaim.Id),
            client, pet, appointment, dayAfter, upcoming, overdue,
            optedOut, optedOutPet, optedOutAppointment, noPhone, noPhonePet, noPhoneAppointment);
        await db.SaveChangesAsync();

        return new Seed(email, clinic.Id, client.Id, appointment.Id, upcoming.Id, overdue.Id, optedOut.Id, optedOutAppointment.Id,
            noPhone.Id, noPhoneAppointment.Id);
    }

    private Task<string> TokenAsync(Seed seed, IReadOnlyCollection<string> permissions)
        => IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, seed.Email, permissions, seed.ClinicId);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private async Task<JsonElement> GetListAsync(string token, string query = "")
    {
        var response = await SendAsync(HttpMethod.Get, ListUrl + query, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement Row(JsonElement list, string section, Guid targetId)
        => list.GetProperty(section).EnumerateArray().Single(r => r.GetProperty("targetId").GetGuid() == targetId);

    private static IEnumerable<Guid> Ids(JsonElement list, string section)
        => list.GetProperty(section).EnumerateArray().Select(r => r.GetProperty("targetId").GetGuid());

    [Fact]
    public async Task List_Defaults_To_Tomorrow_And_Seven_Days_And_Shows_Block_Reasons()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);

        var list = await GetListAsync(token);

        Ids(list, "appointments").Should().BeEquivalentTo([seed.AppointmentId, seed.OptedOutAppointmentId, seed.NoPhoneAppointmentId],
            "yalnız yarının planlı randevuları");
        Ids(list, "vaccinations").Should().BeEquivalentTo([seed.UpcomingVaccinationId], "gecikmiş aşı istenmedikçe gelmez");
        list.GetProperty("truncated").GetBoolean().Should().BeFalse();

        var row = Row(list, "appointments", seed.AppointmentId);
        row.GetProperty("targetType").GetString().Should().Be("Appointment");
        row.GetProperty("clientName").GetString().Should().Be("Ali Veli");
        row.GetProperty("petName").GetString().Should().Be("Pamuk");
        row.GetProperty("appointmentType").GetString().Should().Be("Checkup");
        row.GetProperty("blocked").ValueKind.Should().Be(JsonValueKind.Null);
        row.GetProperty("lastSent").ValueKind.Should().Be(JsonValueKind.Null);
        Row(list, "appointments", seed.OptedOutAppointmentId).GetProperty("blocked").GetString().Should().Be("RemindersOptedOut");
        Row(list, "appointments", seed.NoPhoneAppointmentId).GetProperty("blocked").GetString().Should().Be("PhoneMissing");
    }

    [Fact]
    public async Task List_Includes_Old_Overdue_Vaccinations_When_Scope_Is_All()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);

        var recent = await GetListAsync(token, "?overdueScope=Recent");
        Ids(recent, "vaccinations").Should().NotContain(seed.OverdueVaccinationId, "60 gün önceki vade son 1 ayın dışında");

        var all = await GetListAsync(token, "?overdueScope=All");
        Ids(all, "vaccinations").Should().Contain([seed.UpcomingVaccinationId, seed.OverdueVaccinationId]);
        Row(all, "vaccinations", seed.OverdueVaccinationId).GetProperty("isOverdue").GetBoolean().Should().BeTrue();
        Row(all, "vaccinations", seed.UpcomingVaccinationId).GetProperty("isOverdue").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Send_Returns_WhatsApp_Link_And_Records_Who_And_When()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);

        var response = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.ClientId, targetType = "Appointment", targetId = seed.AppointmentId });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("url").GetString().Should().StartWith("https://wa.me/905321234567?text=");
        body.GetProperty("text").GetString().Should().Contain("Pamuk").And.Contain("randevunuzu hatırlatırız");
        body.GetProperty("sent").GetProperty("sentByName").GetString().Should().Be("Sekreter Ayşe");

        var row = Row(await GetListAsync(token), "appointments", seed.AppointmentId);
        row.GetProperty("lastSent").GetProperty("sentByName").GetString().Should().Be("Sekreter Ayşe");
        row.GetProperty("lastSent").GetProperty("sentAtUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.WhatsAppReminderSends.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.TargetId == seed.AppointmentId);
        stored.ClinicId.Should().Be(seed.ClinicId);
        stored.ClientId.Should().Be(seed.ClientId);
        stored.SentByUserId.Should().NotBeNull();
    }

    [Fact]
    public async Task Send_For_Overdue_Vaccination_Says_Time_Has_Come()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);

        var response = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.ClientId, targetType = "Vaccination", targetId = seed.OverdueVaccinationId });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("text").GetString().Should().Contain("zamanı geldi");
    }

    [Fact]
    public async Task Send_Is_Rejected_For_Opted_Out_Or_Missing_Phone_And_Nothing_Is_Recorded()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);

        var optedOut = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.OptedOutClientId, targetType = "Appointment", targetId = seed.OptedOutAppointmentId });
        (await IntegrationTestProblemDetails.ReadCodeAsync(optedOut)).Should().Be("Clients.RemindersOptedOut");

        var noPhone = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.NoPhoneClientId, targetType = "Appointment", targetId = seed.NoPhoneAppointmentId });
        (await IntegrationTestProblemDetails.ReadCodeAsync(noPhone)).Should().Be("Clients.WhatsAppPhoneInvalid");

        var foreignTarget = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.ClientId, targetType = "Appointment", targetId = seed.OptedOutAppointmentId });
        foreignTarget.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await IntegrationTestProblemDetails.ReadCodeAsync(foreignTarget)).Should().Be("Clients.WhatsAppTargetNotFound");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.WhatsAppReminderSends.IgnoreQueryFilters().AnyAsync(s => s.TargetId == seed.OptedOutAppointmentId || s.TargetId == seed.NoPhoneAppointmentId))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Sections_Follow_Read_Permissions_And_Clients_Read_Is_Required()
    {
        var seed = await SeedAsync();

        var clientsOnly = await GetListAsync(await TokenAsync(seed, [PermissionCatalog.Clients.Read]));
        clientsOnly.GetProperty("appointments").ValueKind.Should().Be(JsonValueKind.Null);
        clientsOnly.GetProperty("vaccinations").ValueKind.Should().Be(JsonValueKind.Null);

        var withoutClients = await TokenAsync(seed, [PermissionCatalog.Appointments.Read, PermissionCatalog.Vaccinations.Read]);
        (await SendAsync(HttpMethod.Get, ListUrl, withoutClients)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, SendUrl, withoutClients,
                new { clientId = seed.ClientId, targetType = "Appointment", targetId = seed.AppointmentId }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Automatically_Sent_Row_Shows_Status_And_Blocks_Manual_Send_While_Failed_One_Stays_Open()
    {
        var seed = await SeedAsync();
        var token = await TokenAsync(seed, SecretaryPermissions);
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var appointment = await db.Appointments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == seed.AppointmentId);
            var vaccination = await db.Vaccinations.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.Id == seed.UpcomingVaccinationId);

            var accepted = WhatsAppMessage.Create(
                appointment.TenantId, seed.ClinicId, WhatsAppMessageKind.AppointmentReminder, appointment.Id, seed.ClientId, "905321234567",
                "vetinity_randevu_hatirlatma", "tr", "[]", $"wa:appointment:{appointment.Id:D}:test", appointment.ScheduledAtUtc, null, now);
            accepted.BeginSending(now);
            accepted.MarkAccepted("wamid.otomatik", now);
            var stale = WhatsAppMessage.Create(
                appointment.TenantId, seed.ClinicId, WhatsAppMessageKind.VaccinationReminder, vaccination.Id, seed.ClientId, "905321234567",
                "vetinity_asi_hatirlatma", "tr", "[]", $"wa:vaccination:{vaccination.Id:D}:eski", vaccination.DueAtUtc!.Value.AddDays(-7), null, now);
            var failed = WhatsAppMessage.Create(
                appointment.TenantId, seed.ClinicId, WhatsAppMessageKind.VaccinationReminder, vaccination.Id, seed.ClientId, "905321234567",
                "vetinity_asi_hatirlatma", "tr", "[]", $"wa:vaccination:{vaccination.Id:D}:test", vaccination.DueAtUtc!.Value, null, now);
            failed.BeginSending(now);
            failed.MarkFailed("131026", "Alıcı WhatsApp kullanmıyor.", now);
            db.WhatsAppMessages.AddRange(accepted, stale, failed);
            await db.SaveChangesAsync();
        }

        var list = await GetListAsync(token);

        var appointmentRow = Row(list, "appointments", seed.AppointmentId);
        appointmentRow.GetProperty("blocked").GetString().Should().Be("AutoSent");
        appointmentRow.GetProperty("autoSent").GetProperty("status").GetString().Should().Be("Accepted");
        appointmentRow.GetProperty("autoSent").GetProperty("atUtc").ValueKind.Should().Be(JsonValueKind.String);

        var vaccinationRow = Row(list, "vaccinations", seed.UpcomingVaccinationId);
        vaccinationRow.GetProperty("blocked").ValueKind.Should().Be(JsonValueKind.Null, "başarısız otomatik ileti elle gönderimi engellemez");
        vaccinationRow.GetProperty("autoSent").GetProperty("status").GetString().Should().Be("Failed");
        vaccinationRow.GetProperty("autoSent").GetProperty("errorMessage").GetString().Should().Be("Alıcı WhatsApp kullanmıyor.");

        Row(list, "appointments", seed.OptedOutAppointmentId).GetProperty("autoSent").ValueKind.Should().Be(JsonValueKind.Null);

        var manual = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.ClientId, targetType = "Appointment", targetId = seed.AppointmentId });
        manual.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(manual)).Should().Be("Reminders.WhatsAppAutoSent");

        var afterFailure = await SendAsync(HttpMethod.Post, SendUrl, token,
            new { clientId = seed.ClientId, targetType = "Vaccination", targetId = seed.UpcomingVaccinationId });
        afterFailure.StatusCode.Should().Be(HttpStatusCode.OK, await afterFailure.Content.ReadAsStringAsync());
    }
}
