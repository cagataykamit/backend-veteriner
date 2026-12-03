using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Clinics;

/// <summary>
/// Klinik özellik durumu (docs/CLINIC_FEATURE_STATUS_API_CONTRACT.md): yeni klinikte varsayılanlar, ayar uçlarıyla açılınca alanların
/// değişmesi, site durum sırası, hatırlatmanın e-posta kanalına bağlı etkin değeri, <c>Reminders.Read</c> yoksa boş alan ve kiracı
/// izolasyonu.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class ClinicFeatureStatusIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] AdminPermissions =
    [
        PermissionCatalog.Clinics.Read, PermissionCatalog.Clinics.Update,
        PermissionCatalog.Reminders.Read, PermissionCatalog.Reminders.Manage,
    ];

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public ClinicFeatureStatusIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed record Ctx(string Token, Guid TenantId, Guid ClinicId)
    {
        public string Url => $"/api/v1/clinics/{ClinicId}/feature-status";
        public string ClinicUrl => $"/api/v1/clinics/{ClinicId}";
    }

    private async Task<Ctx> SeedAsync(IReadOnlyCollection<string>? permissions = null)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTime.UtcNow;

        var tenant = new Tenant($"Fs-{Guid.NewGuid():N}"[..16], now);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, now, trialDays: 14));
        var clinic = new Clinic(tenant.Id, $"Durum Veteriner {Guid.NewGuid():N}"[..28], "İstanbul", "05550000000", "klinik@example.com", "Moda Cad. 1", "tanıtım", "Kadıköy");
        db.Clinics.Add(clinic);
        db.ClinicWorkingHours.Add(ClinicWorkingHour.Create(
            tenant.Id, clinic.Id, DayOfWeek.Monday, false, new TimeOnly(9, 0), new TimeOnly(18, 0), null, null, now));
        await db.SaveChangesAsync();

        var token = await IntegrationTestAuthHelper.SeedTenantWideAdminAndIssueTokenAsync(db, jwt, hasher, tenant.Id, permissions ?? AdminPermissions);
        return new Ctx(token, tenant.Id, clinic.Id);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private static async Task<JsonElement> OkJsonAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> StatusAsync(Ctx ctx) => await OkJsonAsync(await SendAsync(HttpMethod.Get, ctx.Url, ctx.Token));

    private static string SiteState(JsonElement status) => status.GetProperty("clinicSite").GetProperty("state").GetString()!;

    private static readonly object SiteConfig = new
    {
        schemaVersion = 1,
        content = new { clinic = new { slogan = "durum" } },
        design = new { conceptKey = "modern", sections = new { hero = "alt-1" } },
    };

    private async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    [Fact]
    public async Task New_Clinic_Should_Return_Defaults()
    {
        var ctx = await SeedAsync();

        var status = await StatusAsync(ctx);

        status.GetProperty("clinicId").GetGuid().Should().Be(ctx.ClinicId);
        status.GetProperty("onlineBooking").GetProperty("isEnabled").GetBoolean().Should().BeFalse("ADR-042: varsayılan kapalı");
        SiteState(status).Should().Be("None");
        status.GetProperty("clinicSite").GetProperty("slug").ValueKind.Should().Be(JsonValueKind.Null);
        status.GetProperty("vetFinder").GetProperty("isListed").GetBoolean().Should().BeFalse();
        status.GetProperty("eDocument").GetProperty("status").GetString().Should().Be("NotConnected");
        status.GetProperty("reminders").GetProperty("appointmentRemindersEnabled").GetBoolean().Should().BeFalse();
        status.GetProperty("reminders").GetProperty("vaccinationRemindersEnabled").GetBoolean().Should().BeFalse();
        status.GetProperty("whatsApp").GetProperty("status").GetString().Should().Be("NotConnected");
        status.GetProperty("whatsApp").GetProperty("canSendReminders").GetBoolean().Should().BeFalse();
        status.GetProperty("ai").GetProperty("isEnabled").GetBoolean().Should().BeFalse();
        status.GetProperty("ownerPortal").GetProperty("isEnabled").GetBoolean().Should().BeTrue("PORTAL-009: kayıt yoksa açık");
    }

    [Fact]
    public async Task Fields_Should_Follow_Their_Own_Settings_Endpoints()
    {
        var ctx = await SeedAsync();

        await OkJsonAsync(await SendAsync(HttpMethod.Put, $"{ctx.ClinicUrl}/online-booking", ctx.Token,
            new { isEnabled = true, minLeadMinutes = 60, maxAdvanceDays = 30 }));
        await OkJsonAsync(await SendAsync(HttpMethod.Put, $"{ctx.ClinicUrl}/vet-finder", ctx.Token,
            new { isListed = true, services = new[] { "asi" } }));
        await OkJsonAsync(await SendAsync(HttpMethod.Put, "/api/v1/reminders/settings", ctx.Token, new
        {
            appointmentRemindersEnabled = false,
            appointmentReminderHoursBefore = 24,
            vaccinationRemindersEnabled = true,
            vaccinationReminderDaysBefore = 3,
            emailChannelEnabled = true,
        }));

        var status = await StatusAsync(ctx);

        status.GetProperty("onlineBooking").GetProperty("isEnabled").GetBoolean().Should().BeTrue();
        status.GetProperty("vetFinder").GetProperty("isListed").GetBoolean().Should().BeTrue();
        status.GetProperty("reminders").GetProperty("appointmentRemindersEnabled").GetBoolean().Should().BeFalse();
        status.GetProperty("reminders").GetProperty("vaccinationRemindersEnabled").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Reminders_Should_Be_Off_When_Email_Channel_Is_Off()
    {
        var ctx = await SeedAsync();
        await OkJsonAsync(await SendAsync(HttpMethod.Put, "/api/v1/reminders/settings", ctx.Token, new
        {
            appointmentRemindersEnabled = true,
            appointmentReminderHoursBefore = 24,
            vaccinationRemindersEnabled = true,
            vaccinationReminderDaysBefore = 3,
            emailChannelEnabled = false,
        }));

        var reminders = (await StatusAsync(ctx)).GetProperty("reminders");

        reminders.GetProperty("appointmentRemindersEnabled").GetBoolean().Should().BeFalse("gönderici e-posta kanalı kapalıyken göndermez");
        reminders.GetProperty("vaccinationRemindersEnabled").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Site_State_Should_Follow_Draft_Publish_Close_And_Subscription()
    {
        var ctx = await SeedAsync();

        var draft = await OkJsonAsync(await SendAsync(HttpMethod.Put, $"{ctx.ClinicUrl}/site/draft", ctx.Token, new { config = SiteConfig }));
        var drafted = await StatusAsync(ctx);
        SiteState(drafted).Should().Be("Draft");
        drafted.GetProperty("clinicSite").GetProperty("slug").GetString().Should().Be(draft.GetProperty("slug").GetString(), "site ucundaki adresle aynı");

        await OkJsonAsync(await SendAsync(HttpMethod.Post, $"{ctx.ClinicUrl}/site/publish", ctx.Token,
            new { rowVersion = draft.GetProperty("rowVersion").GetString() }));
        SiteState(await StatusAsync(ctx)).Should().Be("Published");

        await OkJsonAsync(await SendAsync(HttpMethod.Post, $"{ctx.ClinicUrl}/site/close", ctx.Token));
        SiteState(await StatusAsync(ctx)).Should().Be("TemporarilyClosed");

        await OkJsonAsync(await SendAsync(HttpMethod.Post, $"{ctx.ClinicUrl}/site/reopen", ctx.Token));
        await WithDbAsync(db => db.TenantSubscriptions.Where(s => s.TenantId == ctx.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TrialEndsAtUtc, DateTime.UtcNow.AddMinutes(-1))));
        SiteState(await StatusAsync(ctx)).Should().Be("ClosedBySubscription");
    }

    [Fact]
    public async Task Reminders_Should_Be_Null_Without_Reminders_Read()
    {
        var ctx = await SeedAsync([PermissionCatalog.Clinics.Read]);

        var status = await StatusAsync(ctx);

        status.GetProperty("reminders").ValueKind.Should().Be(JsonValueKind.Null);
        status.GetProperty("onlineBooking").GetProperty("isEnabled").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Other_Tenants_Clinic_Should_Be_NotFound()
    {
        var mine = await SeedAsync();
        var other = await SeedAsync();

        var response = await SendAsync(HttpMethod.Get, other.Url, mine.Token);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Clinics.NotFound");
    }
}
