using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Printouts;

/// <summary>
/// Yazdırılabilir çıktıların verisi (reçete, aşı kartı, muayene özeti): hekim kimlik bilgileri, yazan/yapan hekim, okunur belge
/// numarası, aşı kartı ve çıktı başlığı uçları.
/// </summary>
[Collection("products-api")]
public sealed class DocumentPrintoutsIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] Permissions =
        ["Prescriptions.Create", "Prescriptions.Read", "Vaccinations.Create", "Vaccinations.Read", "Pets.Read"];

    private readonly CustomWebApplicationFactory _factory;

    public DocumentPrintoutsIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Professional_Identity_Should_Be_Saved_And_Shown_In_Account_Summary()
    {
        var ctx = await SeedAsync();
        var http = Client(ctx);

        (await SetIdentityAsync(http)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var summary = await http.GetFromJsonAsync<JsonElement>("/api/v1/me/account-summary");
        summary.GetProperty("professionalTitle").GetString().Should().Be("Vet. Hek.");
        summary.GetProperty("diplomaNumber").GetString().Should().Be("D-1234");
        summary.GetProperty("chamberRegistrationNumber").GetString().Should().Be("ANK-77");

        var tooLong = await http.PutAsJsonAsync("/api/v1/me/professional-identity", new { title = new string('a', 61) });
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Prescription_Detail_Should_Carry_Prescriber_And_Document_Number()
    {
        var ctx = await SeedAsync();
        var http = Client(ctx);
        await SetIdentityAsync(http);

        var create = await http.PostAsJsonAsync("/api/v1/prescriptions", new
        {
            ClinicId = ctx.ClinicId, PetId = ctx.PetId, PrescribedAtUtc = DateTime.UtcNow.AddHours(-1), Title = "Kulak", Content = "Damla",
        });
        create.StatusCode.Should().Be(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        var id = await create.Content.ReadFromJsonAsync<Guid>();

        var detail = await http.GetFromJsonAsync<JsonElement>($"/api/v1/prescriptions/{id:D}");

        detail.GetProperty("documentNumber").GetString().Should().MatchRegex("^R-[0-9]{6}-" + id.ToString("N")[..6].ToUpperInvariant() + "$");
        var by = detail.GetProperty("prescribedBy");
        by.GetProperty("title").GetString().Should().Be("Vet. Hek.");
        by.GetProperty("diplomaNumber").GetString().Should().Be("D-1234");
        by.GetProperty("chamberRegistrationNumber").GetString().Should().Be("ANK-77");
    }

    [Fact]
    public async Task Vaccination_Card_Should_List_Applied_With_Administrator_And_Upcoming()
    {
        var ctx = await SeedAsync();
        var http = Client(ctx);
        await SetIdentityAsync(http);

        var applied = await CreateAsync(http, ctx, new
        {
            clinicId = ctx.ClinicId, petId = ctx.PetId, vaccineDefinitionId = ctx.VaccineDefinitionId,
            status = VaccinationStatus.Applied, appliedAtUtc = DateTime.UtcNow.AddHours(-1),
        });
        var scheduled = await CreateAsync(http, ctx, new
        {
            clinicId = ctx.ClinicId, petId = ctx.PetId, vaccineDefinitionId = ctx.VaccineDefinitionId,
            status = VaccinationStatus.Scheduled, dueAtUtc = DateTime.UtcNow.Date.AddDays(14),
        });

        var card = await http.GetFromJsonAsync<JsonElement>($"/api/v1/pets/{ctx.PetId:D}/vaccination-card");

        card.GetProperty("applied").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Should().Equal(applied);
        card.GetProperty("upcoming").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Should().Equal(scheduled);
        card.GetProperty("signatory").GetProperty("title").GetString().Should().Be("Vet. Hek.");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Vaccinations.AsNoTracking().Where(v => v.Id == scheduled).Select(v => v.AdministeredByUserId).SingleAsync())
            .Should().BeNull("planlı aşıyı yapan yoktur");
    }

    [Fact]
    public async Task Vaccination_Card_Signatory_Should_Be_Empty_For_Legacy_Record()
    {
        var ctx = await SeedAsync();
        var http = Client(ctx);
        var id = await CreateAsync(http, ctx, new
        {
            clinicId = ctx.ClinicId, petId = ctx.PetId, vaccineDefinitionId = ctx.VaccineDefinitionId,
            status = VaccinationStatus.Applied, appliedAtUtc = DateTime.UtcNow.AddHours(-1),
        });
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Vaccinations SET AdministeredByUserId = NULL WHERE Id = {id}");
        }

        var card = await http.GetFromJsonAsync<JsonElement>($"/api/v1/pets/{ctx.PetId:D}/vaccination-card");

        card.GetProperty("signatory").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Print_Header_Should_Return_Clinic_Without_Brand_When_No_Site()
    {
        var ctx = await SeedAsync();
        var http = Client(ctx);

        var header = await http.GetFromJsonAsync<JsonElement>($"/api/v1/clinics/{ctx.ClinicId:D}/print-header");

        header.GetProperty("name").GetString().Should().StartWith("Prt-");
        header.GetProperty("hasLogo").GetBoolean().Should().BeFalse();
        header.GetProperty("accentColor").ValueKind.Should().Be(JsonValueKind.Null);
        (await http.GetAsync($"/api/v1/clinics/{ctx.ClinicId:D}/print-header/logo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await http.GetAsync($"/api/v1/clinics/{Guid.NewGuid():D}/print-header")).IsSuccessStatusCode.Should().BeFalse();
    }

    private static Task<HttpResponseMessage> SetIdentityAsync(HttpClient http)
        => http.PutAsJsonAsync("/api/v1/me/professional-identity", new { title = " Vet. Hek. ", diplomaNumber = "D-1234", chamberRegistrationNumber = "ANK-77" });

    private static async Task<Guid> CreateAsync(HttpClient http, SeedCtx ctx, object body)
    {
        var response = await http.PostAsJsonAsync("/api/v1/vaccinations", body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<Guid>();
    }

    private HttpClient Client(SeedCtx ctx)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ctx.Token);
        return client;
    }

    private async Task<SeedCtx> SeedAsync()
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var tenant = new Tenant($"prt-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var clinic = new Clinic(tenant.Id, $"Prt-{Guid.NewGuid():N}"[..14], "Ankara");
        db.Clinics.Add(clinic);
        var client = new Client(tenant.Id, $"PrtClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110097");
        db.Clients.Add(client);
        var definition = VaccineDefinition.CreateGlobal($"P{Guid.NewGuid():N}"[..8], "Çıktı testi aşısı", DateTime.UtcNow);
        db.VaccineDefinitions.Add(definition);
        await db.SaveChangesAsync();

        var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
        var pet = new Pet(tenant.Id, client.Id, $"PrtPet-{Guid.NewGuid():N}"[..12], speciesId);
        db.Pets.Add(pet);
        await db.SaveChangesAsync();

        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);
        var token = await IntegrationTestAuthHelper.SeedScopedClinicUserAndIssueTokenAsync(
            db, jwt, hasher, tenant.Id, clinic.Id, Permissions, includeClinicClaimInJwt: true);

        return new SeedCtx(clinic.Id, pet.Id, definition.Id, token);
    }

    private sealed record SeedCtx(Guid ClinicId, Guid PetId, Guid VaccineDefinitionId, string Token);
}
