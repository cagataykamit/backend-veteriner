using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Constants;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Tenants;

/// <summary>
/// Klinik hesapları ve deneme ölçümleri (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9): HTTP + gerçek SQL Server. Ücretli plana geçiş
/// yalnız doğrulanmış tahsilattır; iç hesap ölçümlere girmez; açık/kapalı ana filtresi sayılarıyla gelir; iç hesap işareti denetim
/// kaydıyla değişir. Her test kendi kiracılarını benzersiz adla kurar.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class TenantAccountsEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly WebApplicationFactory<global::Program> _factory;

    public TenantAccountsEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Trial_Metrics_Count_Only_Verified_Collections_And_Skip_Internal_Accounts()
    {
        // Diğer testlerin kiracılarıyla karışmasın diye geçmişte benzersiz bir saatlik pencere.
        var windowStart = new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(Random.Shared.Next(0, 50_000));
        var prefix = Unique("Ölçüm");
        await SeedAsync($"{prefix} tahsilatlı", trialStartUtc: windowStart.AddMinutes(1), activate: true, collection: BillingProvider.Iyzico);
        await SeedAsync($"{prefix} tahsilatsız", trialStartUtc: windowStart.AddMinutes(2), activate: true);
        await SeedAsync($"{prefix} elle", trialStartUtc: windowStart.AddMinutes(3), activate: true, collection: BillingProvider.Manual);
        await SeedAsync($"{prefix} tanıtım", trialStartUtc: windowStart.AddMinutes(4), activate: true, isInternal: true);
        var admin = await ClientAsync(platformAdmin: true);

        var metrics = await JsonAsync(
            await admin.GetAsync($"/api/v1/admin/trial-metrics?fromUtc={Iso(windowStart)}&toUtc={Iso(windowStart.AddHours(1))}"),
            HttpStatusCode.OK);

        metrics.GetProperty("trialStarts").GetInt32().Should().Be(3, "iç hesap kohorta girmez");
        var conversion = metrics.GetProperty("conversion");
        conversion.GetProperty("count").GetInt32().Should().Be(1, "yalnız sağlayıcının doğruladığı tahsilat dönüşümdür");
    }

    [Fact]
    public async Task List_Splits_Open_And_Closed_With_Counts_And_Uses_The_Same_Paid_Rule()
    {
        var prefix = Unique("Hesap");
        var paid = await SeedAsync($"{prefix} ödeyen", activate: true, collection: BillingProvider.Iyzico);
        var complimentary = await SeedAsync($"{prefix} ücretsiz", activate: true);
        var closed = await SeedAsync($"{prefix} kapalı", closedDaysAgo: 3, isInternal: true);
        var admin = await ClientAsync(platformAdmin: true);
        var search = Uri.EscapeDataString(prefix);

        var open = await JsonAsync(await admin.GetAsync($"/api/v1/admin/tenants?search={search}"), HttpStatusCode.OK);
        Names(open).Should().BeEquivalentTo([complimentary.Name, paid.Name]);
        open.GetProperty("counts").GetProperty("open").GetInt32().Should().Be(2);
        open.GetProperty("counts").GetProperty("closed").GetInt32().Should().Be(1);
        Item(open, paid.Name).GetProperty("accountState").GetString().Should().Be("Paid");
        Item(open, complimentary.Name).GetProperty("accountState").GetString().Should().Be("Complimentary");

        var paidOnly = await JsonAsync(await admin.GetAsync($"/api/v1/admin/tenants?search={search}&state=Paid"), HttpStatusCode.OK);
        Names(paidOnly).Should().Equal(paid.Name);

        var closedList = await JsonAsync(await admin.GetAsync($"/api/v1/admin/tenants?search={search}&status=Closed"), HttpStatusCode.OK);
        var closedItem = closedList.GetProperty("items").EnumerateArray().Single();
        closedItem.GetProperty("name").GetString().Should().Be(closed.Name);
        closedItem.GetProperty("isInternal").GetBoolean().Should().BeTrue();
        var closedAt = closedItem.GetProperty("closedAtUtc").GetDateTime();
        closedItem.GetProperty("deletionRequestableAtUtc").GetDateTime().Should().Be(closedAt.AddDays(30));

        var external = await JsonAsync(
            await admin.GetAsync($"/api/v1/admin/tenants?search={search}&status=All&excludeInternal=true"), HttpStatusCode.OK);
        Names(external).Should().NotContain(closed.Name);
        external.GetProperty("counts").GetProperty("closed").GetInt32().Should().Be(0);

        await ProblemAsync(await admin.GetAsync("/api/v1/admin/tenants?status=Deleted"), HttpStatusCode.BadRequest, "TenantAccounts.InvalidStatus");

        var detail = await JsonAsync(await admin.GetAsync($"/api/v1/admin/tenants/{complimentary.TenantId}"), HttpStatusCode.OK);
        var registration = detail.GetProperty("registration");
        registration.GetProperty("accountState").GetString().Should().Be("Complimentary");
        registration.GetProperty("firstPaidCollectionAtUtc").ValueKind.Should().Be(JsonValueKind.Null);
        registration.GetProperty("activation").GetProperty("converted").GetBoolean().Should().BeFalse();
        registration.GetProperty("owner").GetProperty("email").GetString().Should().Be(complimentary.OwnerEmail);
        registration.GetProperty("city").GetString().Should().Be("İzmir");
    }

    [Fact]
    public async Task Internal_Flag_Is_Toggled_By_Platform_Admin_And_Audited()
    {
        var seed = await SeedAsync(Unique("İç hesap"));
        var admin = await ClientAsync(platformAdmin: true);
        var url = $"/api/v1/admin/tenants/{seed.TenantId}/internal";

        (await (await ClientAsync(platformAdmin: false)).PutAsJsonAsync(url, new { isInternal = true }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var marked = await JsonAsync(await admin.PutAsJsonAsync(url, new { isInternal = true }), HttpStatusCode.OK);
        marked.GetProperty("isInternal").GetBoolean().Should().BeTrue();
        var cleared = await JsonAsync(await admin.PutAsJsonAsync(url, new { isInternal = false }), HttpStatusCode.OK);
        cleared.GetProperty("isInternal").GetBoolean().Should().BeFalse();

        await ProblemAsync(
            await admin.PutAsJsonAsync($"/api/v1/admin/tenants/{Guid.NewGuid()}/internal", new { isInternal = true }),
            HttpStatusCode.NotFound, "Tenants.NotFound");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var targets = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AdminTenants.Internal.Set" && a.Success && a.TargetId!.StartsWith($"TenantId={seed.TenantId}"))
            .Select(a => a.TargetId)
            .ToListAsync();
        targets.Should().BeEquivalentTo([$"TenantId={seed.TenantId};IsInternal=True", $"TenantId={seed.TenantId};IsInternal=False"]);
    }

    private static string Unique(string label) => $"{label} {Guid.NewGuid():N}"[..(label.Length + 13)];

    private static string Iso(DateTime utc) => Uri.EscapeDataString(utc.ToString("O"));

    private static IEnumerable<string?> Names(JsonElement list)
        => list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();

    private static JsonElement Item(JsonElement list, string name)
        => list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("name").GetString() == name);

    private sealed record Seed(Guid TenantId, string Name, string OwnerEmail);

    private async Task<Seed> SeedAsync(
        string name,
        DateTime? trialStartUtc = null,
        bool activate = false,
        BillingProvider? collection = null,
        bool isInternal = false,
        int? closedDaysAgo = null)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var trialStart = trialStartUtc ?? now.AddDays(-20);

        var tenant = new Tenant(name, trialStart);
        tenant.SetInternal(isInternal);
        if (closedDaysAgo is { } days)
            tenant.Close(null, "Test kapanış nedeni", now.AddDays(-days));
        db.Tenants.Add(tenant);
        db.Clinics.Add(new Clinic(tenant.Id, "Merkez", "İzmir"));

        var owner = new User($"hesap-{Guid.NewGuid():N}@example.com", hasher.Hash("123456"), trialStart);
        db.Users.Add(owner);
        db.UserTenants.Add(new UserTenant(owner.Id, tenant.Id, trialStart));

        var subscription = TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Pro, trialStart, 14);
        if (activate)
            subscription.ActivatePaidPlan(SubscriptionPlanCode.Premium, BillingPeriodKind.Yearly, now.AddDays(-1));
        db.TenantSubscriptions.Add(subscription);

        if (collection is { } provider)
        {
            var session = BillingCheckoutSession.CreatePending(
                tenant.Id, SubscriptionPlanCode.Pro, SubscriptionPlanCode.Premium, provider, now.AddDays(-1), now.AddDays(-1).AddMinutes(30));
            if (provider == BillingProvider.Manual)
                session.MarkCompleted(now.AddDays(-1).AddMinutes(5));
            else
                session.MarkCompletedByVerifiedPayment(now.AddDays(-1).AddMinutes(5), $"pay-{Guid.NewGuid():N}");
            db.BillingCheckoutSessions.Add(session);
        }

        await db.SaveChangesAsync();
        return new Seed(tenant.Id, name, owner.Email);
    }

    private async Task<HttpClient> ClientAsync(bool platformAdmin)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var (token, _, _) = jwt.Create(
            Guid.NewGuid(),
            $"hesaplar-{Guid.NewGuid():N}@example.com",
            Array.Empty<string>(),
            platformAdmin ? [new Claim(VeterinerClaims.PlatformAdmin, bool.TrueString)] : []);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task ProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
        => (await JsonAsync(response, expected)).GetProperty("code").GetString().Should().Be(code);
}
