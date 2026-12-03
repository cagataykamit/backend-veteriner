using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.LegalAcceptances;
using Backend.Veteriner.Domain.AppointmentRequests;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.OwnerPortal;

/// <summary>
/// Tanıtım kliniğinin portal vitrini (DbMigrator <c>seed-demo-clinic --portal-email</c>): iç hesap olmayan kiracıda hiçbir şey
/// yazılmaz; tekrar çalıştırmada aynı e-postayla tek hesap, tek aktif bağ; kullanıcının kendi müşterisi korunur; seçeneksiz
/// çalıştırma önceki hesabı ve aydınlatma onayını yeniden bağlar; hesap parolasızdır, kodla girilir ve portal ekranları doludur.
/// </summary>
public sealed partial class OwnerPortalIntegrationTests
{
    [Fact]
    public async Task DemoShowcase_Should_Link_PasswordlessAccount_Idempotently_And_Fill_Portal()
    {
        var tenantId = await SignupDemoTenantAsync();
        var email = $"Vitrin-{Guid.NewGuid():N}@Example.com";
        var normalized = email.ToLowerInvariant();

        // İç hesap değil: komut durur, hiçbir şey yazılmaz.
        var refused = async () => await RunDemoSeederAsync(tenantId, email);
        await refused.Should().ThrowAsync<InvalidOperationException>().WithMessage("*iç hesap*");
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.OwnerAccounts.AnyAsync(a => a.Email == normalized)).Should().BeFalse();
            (await db.Clients.AnyAsync(c => c.TenantId == tenantId)).Should().BeFalse();

            var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId);
            tenant.SetInternal(true);
            db.Clients.Add(new Client(tenantId, "Kendi Müşterim", DateTime.UtcNow, phone: "05559998801", address: "Kendi adresi"));
            await db.SaveChangesAsync();
        }

        await RunDemoSeederAsync(tenantId, email);
        await RunDemoSeederAsync(tenantId, email);

        Guid accountId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = await db.OwnerAccounts.AsNoTracking().SingleAsync(a => a.Email == normalized);
            account.PasswordHash.Should().BeNull("vitrin hesabı parolasızdır");
            accountId = account.Id;
            (await db.LegalAcceptances.AnyAsync(l => l.OwnerAccountId == accountId)).Should().BeFalse("sözleşmeyi hesabın sahibi ilk girişte kabul eder");

            var links = await db.OwnerAccountClientLinks.AsNoTracking().Where(l => l.OwnerAccountId == accountId).ToListAsync();
            links.Should().ContainSingle("temizlik eski bağı siler, yenisi tek kurulur");
            var owner = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == links[0].ClientId);
            owner.FullName.Should().Be("Ayşe Yılmaz");
            links[0].IsActive.Should().BeTrue();
            links[0].DisclosureAcknowledgedAtUtc.Should().BeNull();

            (await db.Clients.CountAsync(c => c.TenantId == tenantId && c.FullName == "Kendi Müşterim")).Should().Be(1, "kullanıcının kaydına dokunulmaz");
            (await db.Clients.CountAsync(c => c.TenantId == tenantId && c.FullName == "Ayşe Yılmaz")).Should().Be(1);
            (await db.OwnerResultShares.CountAsync(s => s.TenantId == tenantId && s.IsShared)).Should().Be(2);
            var requests = await db.AppointmentRequests.AsNoTracking().Where(r => r.OwnerAccountId == accountId).ToListAsync();
            requests.Select(r => r.Status).Should().BeEquivalentTo([AppointmentRequestStatus.Approved, AppointmentRequestStatus.Pending]);
            (await db.AppointmentRequests.CountAsync(r => r.TenantId == tenantId && r.Source == AppointmentRequestSource.Link))
                .Should().Be(2, "bağlantı talepleri her gece çalıştırmada birikmez");

            // Aydınlatma onayı sonraki çalıştırmaya taşınır (bağ yeniden kurulur).
            var link = await db.OwnerAccountClientLinks.SingleAsync(l => l.OwnerAccountId == accountId);
            link.AcknowledgeDisclosure(DateTime.UtcNow.AddHours(-1));
            await db.SaveChangesAsync();
        }

        // Seçeneksiz çalıştırma önceki vitrin hesabını yeniden bağlar.
        await RunDemoSeederAsync(tenantId, null);
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.OwnerAccounts.CountAsync(a => a.Email == normalized)).Should().Be(1);
            var link = await db.OwnerAccountClientLinks.AsNoTracking().SingleAsync(l => l.OwnerAccountId == accountId);
            link.DisclosureAcknowledgedAtUtc.Should().NotBeNull();
        }

        // Kodla giriş ve dolu ekranlar.
        var code = await RequestCodeAsync(normalized);
        var verify = await SendAsync(HttpMethod.Post, "/api/portal/v1/auth/code/verify", body: new { email = normalized, oneTimeCode = code });
        verify.StatusCode.Should().Be(HttpStatusCode.OK, await verify.Content.ReadAsStringAsync());
        var token = (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var legal = await GetJsonAsync("/api/portal/v1/me/legal-acceptances", token);
        legal.GetProperty("requiresAcceptance").GetBoolean().Should().BeTrue();

        var me = await GetJsonAsync("/api/portal/v1/me", token);
        me.GetProperty("hasPassword").GetBoolean().Should().BeFalse();
        var linkId = me.GetProperty("links").EnumerateArray().Single().GetProperty("linkId").GetGuid();
        var root = $"/api/portal/v1/links/{linkId}";

        var pets = (await GetJsonAsync($"{root}/pets", token)).EnumerateArray().ToList();
        pets.Select(p => p.GetProperty("name").GetString()).Should().BeEquivalentTo(["Karamel", "Pamuk"]);
        var karamelId = pets.Single(p => p.GetProperty("name").GetString() == "Karamel").GetProperty("petId").GetGuid();
        var pamukId = pets.Single(p => p.GetProperty("name").GetString() == "Pamuk").GetProperty("petId").GetGuid();

        var pamukVaccines = await GetJsonAsync($"{root}/pets/{pamukId}/vaccinations", token);
        pamukVaccines.GetProperty("history").GetArrayLength().Should().BeGreaterThanOrEqualTo(3);
        pamukVaccines.GetProperty("upcoming").EnumerateArray().Should().Contain(v => v.GetProperty("isOverdue").GetBoolean());
        pamukVaccines.GetProperty("upcoming").EnumerateArray().Should().Contain(v => !v.GetProperty("isOverdue").GetBoolean());

        var results = (await GetJsonAsync($"{root}/pets/{karamelId}/results", token)).EnumerateArray().ToList();
        results.Select(r => r.GetProperty("kind").GetString()).Should().BeEquivalentTo(["Lab", "Imaging"]);
        var labId = results.Single(r => r.GetProperty("kind").GetString() == "Lab").GetProperty("resultId").GetGuid();
        var lab = await GetJsonAsync($"{root}/pets/{karamelId}/results/lab/{labId}", token);
        lab.GetProperty("ownerNote").GetString().Should().NotBeNullOrEmpty();
        lab.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("flag").GetString()).Should().Contain(["High", "Low", "Normal"]);
        lab.GetProperty("files").EnumerateArray().Single().GetProperty("kind").GetString().Should().Be("Pdf");

        (await GetJsonAsync($"{root}/appointments?scope=upcoming", token)).GetProperty("totalItems").GetInt32().Should().BeGreaterThan(0);
        var past = await GetJsonAsync($"{root}/appointments?scope=past", token);
        past.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("status").GetString()).Should().Contain(["Completed", "Cancelled"]);
        (await GetJsonAsync($"{root}/balance", token)).GetProperty("outstanding").GetDecimal().Should().BeGreaterThanOrEqualTo(1850m);
        (await GetJsonAsync($"{root}/payments", token)).GetProperty("totalItems").GetInt32().Should().BeGreaterThan(0);
        (await GetJsonAsync($"{root}/appointment-requests", token)).GetProperty("items").EnumerateArray()
            .Select(r => r.GetProperty("status").GetString()).Should().BeEquivalentTo(["Approved", "Pending"]);
    }

    private async Task<JsonElement> GetJsonAsync(string url, string token)
    {
        var response = await SendAsync(HttpMethod.Get, url, token);
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{url}: {raw}");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private async Task RunDemoSeederAsync(Guid tenantId, string? portalEmail)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var seeder = ActivatorUtilities.CreateInstance<DemoClinicSeeder>(scope.ServiceProvider);
        await seeder.RunAsync(tenantId, portalEmail, aiCredits: 0, CancellationToken.None);
    }

    /// <summary>Boş tanıtım kiracısı (örnek veri seçilmeden kayıt; vitrin komutu iç hesap olmadan reddedilmeli).</summary>
    private async Task<Guid> SignupDemoTenantAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var email = $"demo-vitrin-{suffix}@example.com";
        var documents = LegalDocumentCatalog.CurrentVersions
            .Select(kv => (object)new { documentType = kv.Key.ToString(), version = kv.Value })
            .ToArray();
        var trialSignup = await IntegrationTestTrialSignup.CreateVerifiedAsync(_factory.Services, email);
        var response = await _client.PostAsJsonAsync("/api/v1/public/owner-signup", new
        {
            planCode = "Basic",
            tenantName = $"Demo Vitrin {suffix}",
            clinicName = "Demo Klinik",
            clinicCity = "İstanbul",
            email,
            password = Password,
            emailVerificationToken = trialSignup.Token,
            taxIdentityNumber = trialSignup.TaxNumber,
            acceptedLegalDocuments = documents,
            startWithExampleClinic = false,
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenantId").GetGuid();
    }
}
