using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.LabResults;

/// <summary>
/// ADR-055 K5 (süreç denetimi 22) gerçek veritabanında: Hemogram ve Biyokimya hazır gelir; şablon hayvanın türüne göre referans aralığı verir;
/// sistem şablonu değişmez (409), kopyalanıp düzenlenir; ücret hizmetine bağlı tanımla açılan istem "ücret bekliyor" kalemi doğurur,
/// test adı boşsa tanımın adı yazılır; istem iptali bekleyen kalemi düşürür.
/// </summary>
[Collection("products-api")]
public sealed class LabTestCatalogEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid Dog = Guid.Parse("2C1C8F3A-6B0B-4D1E-9F2A-111111010002");
    private static readonly Guid Cat = Guid.Parse("2C1C8F3A-6B0B-4D1E-9F2A-111111010001");

    private static readonly string[] Permissions =
    {
        "LabResults.Read", "LabResults.Create", "LabResults.Update", "Clinics.Update", "Clinics.Read", "Products.Read", "Charges.Read",
    };

    private readonly CustomWebApplicationFactory _factory;

    public LabTestCatalogEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task System_Templates_Should_Be_Listed_And_Template_Should_Use_Species_Range()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);

        var hemogram = await SystemDefinitionAsync(http, "Hemogram (tam kan sayımı)");
        hemogram.GetProperty("parameters").GetArrayLength().Should().Be(13);
        (await SystemDefinitionAsync(http, "Biyokimya paneli")).GetProperty("parameters").GetArrayLength().Should().Be(14);

        var id = hemogram.GetProperty("id").GetGuid();
        var dog = await TemplateAsync(http, id, ctx.DogPetId);
        var cat = await TemplateAsync(http, id, ctx.CatPetId);

        dog.GetProperty("testName").GetString().Should().Be("Hemogram (tam kan sayımı)");
        var dogWbc = dog.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("name").GetString() == "Lökosit (WBC)");
        var catWbc = cat.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("name").GetString() == "Lökosit (WBC)");
        dogWbc.GetProperty("referenceLow").GetDecimal().Should().Be(5.05m);
        catWbc.GetProperty("referenceLow").GetDecimal().Should().Be(2.87m, "kedi aralığı köpekten farklıdır");
        dogWbc.GetProperty("unit").GetString().Should().Be("10⁹/L");
    }

    [Fact]
    public async Task System_Template_Should_Be_Locked_And_Copy_Should_Be_Editable()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);
        var hemogram = await SystemDefinitionAsync(http, "Hemogram (tam kan sayımı)");
        var systemId = hemogram.GetProperty("id").GetGuid();

        var locked = await http.PutAsJsonAsync($"/api/v1/lab-test-definitions/{systemId}", new
        {
            name = "Değişmiş",
            parameters = new[] { new { code = "WBC", name = "Lökosit", unit = "10⁹/L" } },
            isActive = true,
        });
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var copy = await CopyAsync(http, systemId);
        copy.GetProperty("isSystem").GetBoolean().Should().BeFalse();
        copy.GetProperty("parameters").GetArrayLength().Should().Be(13);

        var updated = await http.PutAsJsonAsync($"/api/v1/lab-test-definitions/{copy.GetProperty("id").GetGuid()}", new
        {
            name = "Hemogram (klinik cihazı)",
            category = "Hematoloji",
            parameters = new[]
            {
                new { code = "WBC", name = "Lökosit (WBC)", unit = "10⁹/L", referenceLow = (decimal?)6m, referenceHigh = (decimal?)17m, speciesRanges = Array.Empty<object>() },
            },
            isActive = true,
        });
        updated.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await updated.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("name").GetString().Should().Be("Hemogram (klinik cihazı)");
        body.GetProperty("parameters").GetArrayLength().Should().Be(1);

        // Sistem şablonu kopyadan etkilenmez.
        (await SystemDefinitionAsync(http, "Hemogram (tam kan sayımı)")).GetProperty("parameters").GetArrayLength().Should().Be(13);
    }

    [Fact]
    public async Task Request_From_Priced_Definition_Should_Create_Pending_Item_And_Cancel_Should_Drop_It()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);
        var systemId = (await SystemDefinitionAsync(http, "Biyokimya paneli")).GetProperty("id").GetGuid();
        var copy = await CopyAsync(http, systemId);
        var copyId = copy.GetProperty("id").GetGuid();

        var withService = await http.PutAsJsonAsync($"/api/v1/lab-test-definitions/{copyId}", new
        {
            name = copy.GetProperty("name").GetString(),
            category = copy.GetProperty("category").GetString(),
            serviceProductId = ctx.LabServiceId,
            parameters = copy.GetProperty("parameters"),
            isActive = true,
        });
        withService.StatusCode.Should().Be(HttpStatusCode.OK);
        (await withService.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("serviceProductId").GetGuid().Should().Be(ctx.LabServiceId);

        var created = await http.PostAsJsonAsync("/api/v1/lab-results", new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.DogPetId,
            labTestDefinitionId = copyId,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var labId = await created.Content.ReadFromJsonAsync<Guid>();

        var detail = await (await http.GetAsync($"/api/v1/lab-results/{labId}")).Content.ReadFromJsonAsync<JsonElement>();
        detail.GetProperty("testName").GetString().Should().Be("Biyokimya paneli", "test adı boşsa tanımın adı olur");
        detail.GetProperty("labTestDefinitionId").GetGuid().Should().Be(copyId, "sonuç girilirken şablon bu tanımdan gelir");

        var item = (await SuggestionsAsync(ctx)).Should().ContainSingle().Subject;
        item.SourceType.Should().Be(ChargeSuggestion.LabResultSource);
        item.SourceId.Should().Be(labId);
        item.SuggestedUnitPrice.Should().Be(850m);
        item.Status.Should().Be(ChargeSuggestionStatus.Pending);

        var cancel = await http.PostAsJsonAsync($"/api/v1/lab-results/{labId}/cancel", new
        {
            reason = "Yanlış test istendi",
            rowVersion = detail.GetProperty("rowVersion").GetString(),
        });
        cancel.IsSuccessStatusCode.Should().BeTrue(await cancel.Content.ReadAsStringAsync());
        (await SuggestionsAsync(ctx)).Single().Status.Should().Be(ChargeSuggestionStatus.Cancelled);
    }

    [Fact]
    public async Task Request_From_Unpriced_System_Template_Should_Not_Create_Item()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);
        var systemId = (await SystemDefinitionAsync(http, "Hemogram (tam kan sayımı)")).GetProperty("id").GetGuid();

        var created = await http.PostAsJsonAsync("/api/v1/lab-results", new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.CatPetId,
            testName = "",
            labTestDefinitionId = systemId,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        (await SuggestionsAsync(ctx)).Should().BeEmpty();
    }

    [Fact]
    public async Task Seeder_Should_Be_Idempotent()
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await LabTestDefinitionSeeder.SeedAsync(db);
        var before = await db.LabTestDefinitions.IgnoreQueryFilters().CountAsync(d => d.TenantId == null);

        await LabTestDefinitionSeeder.SeedAsync(db);

        (await db.LabTestDefinitions.IgnoreQueryFilters().CountAsync(d => d.TenantId == null)).Should().Be(before);
        before.Should().BeGreaterThanOrEqualTo(LabTestDefinitionSeeder.Catalog.Length);
    }

    private static async Task<JsonElement> SystemDefinitionAsync(HttpClient http, string name)
    {
        var response = await http.GetAsync("/api/v1/lab-test-definitions");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await response.Content.ReadFromJsonAsync<JsonElement>();
        return list.EnumerateArray().Single(d => d.GetProperty("isSystem").GetBoolean() && d.GetProperty("name").GetString() == name);
    }

    private static async Task<JsonElement> TemplateAsync(HttpClient http, Guid definitionId, Guid petId)
    {
        var response = await http.GetAsync($"/api/v1/lab-test-definitions/{definitionId}/template?petId={petId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> CopyAsync(HttpClient http, Guid definitionId)
    {
        var response = await http.PostAsync($"/api/v1/lab-test-definitions/{definitionId}/copy", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<ChargeSuggestion>> SuggestionsAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ChargeSuggestions.AsNoTracking().IgnoreQueryFilters().Where(s => s.TenantId == ctx.TenantId).ToListAsync();
    }

    private async Task<HttpClient> ClientAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);
        var token = await IntegrationTestAuthHelper.SeedScopedClinicUserAndIssueTokenAsync(db, jwt, hasher, ctx.TenantId, ctx.ClinicId, Permissions);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<SeedCtx> SeedAsync()
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await LabTestDefinitionSeeder.SeedAsync(db);

        var tenant = new Tenant($"lt-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var clinic = new Clinic(tenant.Id, $"Lt-{Guid.NewGuid():N}"[..14], "Istanbul");
        db.Clinics.Add(clinic);
        var labService = new Product(tenant.Id, "Biyokimya testi", "Adet", 850m, "TRY", DateTime.UtcNow, sku: $"LTB-{Guid.NewGuid():N}"[..14], kind: ProductKind.Service);
        db.Products.Add(labService);
        var owner = new Client(tenant.Id, $"LtClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110092");
        db.Clients.Add(owner);
        await db.SaveChangesAsync();

        var dogPet = new Pet(tenant.Id, owner.Id, $"LtDog-{Guid.NewGuid():N}"[..12], Dog);
        var catPet = new Pet(tenant.Id, owner.Id, $"LtCat-{Guid.NewGuid():N}"[..12], Cat);
        db.Pets.AddRange(dogPet, catPet);
        await db.SaveChangesAsync();

        return new SeedCtx(tenant.Id, clinic.Id, dogPet.Id, catPet.Id, labService.Id);
    }

    private sealed record SeedCtx(Guid TenantId, Guid ClinicId, Guid DogPetId, Guid CatPetId, Guid LabServiceId);
}
