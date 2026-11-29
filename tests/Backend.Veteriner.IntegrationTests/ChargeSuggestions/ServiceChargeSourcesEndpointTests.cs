using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.ChargeSuggestions;

/// <summary>
/// ADR-056 K3/K4 (süreç denetimi 16, 29) gerçek veritabanında: hizmet seçilen tedavi ve muayene ücreti "ücret bekliyor" kalemi doğurur; tedavi iptali
/// bekleyen kalemi düşürür; muayene ücreti klinik kuralından (randevu nedeni, yoksa varsayılan) gelir, değiştirilebilir, çevrildikten sonra değişmez;
/// muayene özeti yazılmış ücret sayısını verir.
/// </summary>
[Collection("products-api")]
public sealed class ServiceChargeSourcesEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] Permissions =
    {
        "Treatments.Create", "Treatments.Read", "Treatments.Update",
        "Examinations.Create", "Examinations.Read", "Examinations.Update",
        "Charges.Read", "Charges.Create", "Clinics.Update", "Clinics.Read", "Products.Read",
    };

    private readonly CustomWebApplicationFactory _factory;

    public ServiceChargeSourcesEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Treatment_With_Priced_Service_Should_Create_Pending_Item_And_Cancel_Should_Drop_It()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);

        var created = await http.PostAsJsonAsync("/api/v1/treatments", new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.PetId,
            treatmentDateUtc = DateTime.UtcNow.AddMinutes(-5),
            serviceProductId = ctx.GeneralServiceId,
            serviceQuantity = 2m,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var treatmentId = await created.Content.ReadFromJsonAsync<Guid>();

        var detail = await (await http.GetAsync($"/api/v1/treatments/{treatmentId}")).Content.ReadFromJsonAsync<JsonElement>();
        detail.GetProperty("title").GetString().Should().Be("Genel muayene", "başlık boşsa hizmetin adı olur");
        detail.GetProperty("serviceProductId").GetGuid().Should().Be(ctx.GeneralServiceId);

        var item = (await SuggestionsAsync(ctx)).Should().ContainSingle().Subject;
        item.SourceType.Should().Be(ChargeSuggestion.TreatmentSource);
        item.Quantity.Should().Be(2m);
        item.SuggestedUnitPrice.Should().Be(500m);

        var cancel = await http.PostAsJsonAsync($"/api/v1/treatments/{treatmentId}/cancel", new
        {
            reason = "Yanlış hizmet seçildi",
            rowVersion = detail.GetProperty("rowVersion").GetString(),
        });
        cancel.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SuggestionsAsync(ctx)).Single().Status.Should().Be(ChargeSuggestionStatus.Cancelled);
    }

    [Fact]
    public async Task Examination_Fee_Should_Follow_Reason_Rule_Then_Default_And_Be_Changeable_Until_Converted()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);

        (await http.PutAsJsonAsync($"/api/v1/clinics/{ctx.ClinicId}/charge-settings", new
        {
            defaultExaminationFeeProductId = ctx.GeneralServiceId,
            reasonFees = new[] { new { appointmentReasonId = ctx.ControlReasonId, productId = ctx.ControlServiceId } },
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Randevusuz muayene: klinik varsayılanı (Genel muayene 500).
        var walkIn = await CreateExaminationAsync(http, ctx, appointmentId: null, fee: null);
        (await FeeAsync(http, walkIn)).GetProperty("fee").GetProperty("unitPrice").GetDecimal().Should().Be(500m);

        // "Kontrol" nedenli randevu: nedenin ücreti (Kontrol muayenesi 200); öneri ucu da aynı kuralı söyler.
        var appointmentId = await AddAppointmentAsync(ctx);
        var suggested = await (await http.GetAsync($"/api/v1/examinations/fee-default?clinicId={ctx.ClinicId}&appointmentId={appointmentId}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        suggested.GetProperty("productId").GetGuid().Should().Be(ctx.ControlServiceId);
        var withReason = await CreateExaminationAsync(http, ctx, appointmentId, fee: null);
        var state = await FeeAsync(http, withReason);
        state.GetProperty("status").GetString().Should().Be("Pending");
        state.GetProperty("fee").GetProperty("unitPrice").GetDecimal().Should().Be(200m);

        // Açık "ücret yok" seçimi kalem doğurmaz.
        var noFee = await CreateExaminationAsync(http, ctx, appointmentId: null, fee: new { productId = (Guid?)null });
        (await FeeAsync(http, noFee)).GetProperty("status").GetString().Should().Be("None");

        // Değişiklik: bekleyen kalem yenisiyle değişir; çevrildikten sonra değişmez.
        var changed = await http.PutAsJsonAsync($"/api/v1/examinations/{withReason}/fee", new { productId = ctx.GeneralServiceId });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("fee").GetProperty("unitPrice").GetDecimal().Should().Be(500m);
        var pending = (await SuggestionsAsync(ctx)).Where(s => s.ExaminationId == withReason).ToList();
        pending.Count(s => s.Status == ChargeSuggestionStatus.Pending).Should().Be(1);
        pending.Count(s => s.Status == ChargeSuggestionStatus.Cancelled).Should().Be(1);

        var pendingId = pending.Single(s => s.Status == ChargeSuggestionStatus.Pending).Id;
        (await http.PostAsJsonAsync($"/api/v1/charge-suggestions/{pendingId}/convert", new { requestId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var locked = await http.PutAsJsonAsync($"/api/v1/examinations/{withReason}/fee", new { productId = ctx.ControlServiceId });
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(locked)).Should().Be("Examinations.FeeAlreadyDecided");

        // Kesinleştirme kontrolünün girdisi: yazılmış ücret ve bekleyen kalem sayısı.
        var summary = await (await http.GetAsync($"/api/v1/examinations/{withReason}/related-summary")).Content.ReadFromJsonAsync<JsonElement>();
        summary.GetProperty("chargeCount").GetInt32().Should().Be(1);
        summary.GetProperty("pendingChargeCount").GetInt32().Should().Be(0);
        var empty = await (await http.GetAsync($"/api/v1/examinations/{noFee}/related-summary")).Content.ReadFromJsonAsync<JsonElement>();
        (empty.GetProperty("chargeCount").GetInt32() + empty.GetProperty("pendingChargeCount").GetInt32()).Should().Be(0);
    }

    [Fact]
    public async Task Charge_Settings_Should_Reject_Stock_Product_As_Fee()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);

        var response = await http.PutAsJsonAsync($"/api/v1/clinics/{ctx.ClinicId}/charge-settings", new
        {
            defaultExaminationFeeProductId = ctx.StockProductId,
            reasonFees = Array.Empty<object>(),
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Examinations.FeeServiceInvalid");
    }

    [Fact]
    public async Task Product_List_Should_Filter_By_Kind_For_Service_Pickers()
    {
        var ctx = await SeedAsync();
        var http = await ClientAsync(ctx);

        var response = await http.GetAsync("/api/v1/products?kind=Service&isActive=true&pageSize=200");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        items.Should().BeEquivalentTo([ctx.GeneralServiceId, ctx.ControlServiceId], "stoklu ürün hizmet seçicisinde yer almaz");
    }

    private static async Task<Guid> CreateExaminationAsync(HttpClient http, SeedCtx ctx, Guid? appointmentId, object? fee)
    {
        var response = await http.PostAsJsonAsync("/api/v1/examinations", new
        {
            clinicId = ctx.ClinicId,
            petId = appointmentId is null ? ctx.PetId : (Guid?)null,
            appointmentId,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-1),
            visitReason = "Kontrol",
            findings = "Bulgu yok",
            examinationFee = fee,
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> FeeAsync(HttpClient http, Guid examinationId)
    {
        var response = await http.GetAsync($"/api/v1/examinations/{examinationId}/fee");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<ChargeSuggestion>> SuggestionsAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ChargeSuggestions.AsNoTracking().IgnoreQueryFilters().Where(s => s.TenantId == ctx.TenantId).ToListAsync();
    }

    private async Task<Guid> AddAppointmentAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Hasta başka aktif gelişte olmasın diye ayrı hayvan.
        var pet = new Pet(ctx.TenantId, ctx.ClientId, $"ScPet-{Guid.NewGuid():N}"[..12], ctx.SpeciesId);
        db.Pets.Add(pet);
        var appointment = new Appointment(ctx.TenantId, ctx.ClinicId, pet.Id, DateTime.UtcNow.AddMinutes(-10), reasonId: ctx.ControlReasonId);
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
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

        var tenant = new Tenant($"sc-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var clinic = new Clinic(tenant.Id, $"Sc-{Guid.NewGuid():N}"[..14], "Istanbul");
        db.Clinics.Add(clinic);
        var general = new Product(tenant.Id, "Genel muayene", "Adet", 500m, "TRY", DateTime.UtcNow, sku: $"SCG-{Guid.NewGuid():N}"[..14], kind: ProductKind.Service);
        var control = new Product(tenant.Id, "Kontrol muayenesi", "Adet", 200m, "TRY", DateTime.UtcNow, sku: $"SCK-{Guid.NewGuid():N}"[..14], kind: ProductKind.Service);
        var stock = new Product(tenant.Id, "Serum", "Adet", 75m, "TRY", DateTime.UtcNow, sku: $"SCS-{Guid.NewGuid():N}"[..14]);
        db.Products.AddRange(general, control, stock);
        var owner = new Client(tenant.Id, $"ScClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110091");
        db.Clients.Add(owner);
        await db.SaveChangesAsync();

        var reason = AppointmentReason.Create(tenant.Id, clinic.Id, "Kontrol", 30, false, 0, [], DateTime.UtcNow);
        db.AppointmentReasons.Add(reason);
        var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
        var pet = new Pet(tenant.Id, owner.Id, $"ScPet-{Guid.NewGuid():N}"[..12], speciesId);
        db.Pets.Add(pet);
        await db.SaveChangesAsync();

        return new SeedCtx(tenant.Id, clinic.Id, owner.Id, pet.Id, speciesId, general.Id, control.Id, stock.Id, reason.Id);
    }

    private sealed record SeedCtx(
        Guid TenantId, Guid ClinicId, Guid ClientId, Guid PetId, Guid SpeciesId, Guid GeneralServiceId, Guid ControlServiceId, Guid StockProductId, Guid ControlReasonId);
}
