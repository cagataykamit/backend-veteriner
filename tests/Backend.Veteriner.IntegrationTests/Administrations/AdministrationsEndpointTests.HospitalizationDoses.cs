using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Administrations;

/// <summary>
/// Süreç denetimi bulgu 38: yatış günlük uygulama çizelgesi. Stoklu ürünün dozu mevcut uygulama kaydıyla (stok düşümü aynı kural)
/// yazılır; atlama gerekçe ister; geri alma uygulamayı iptal edip stoğu geri verir.
/// </summary>
public sealed partial class AdministrationsEndpointTests
{
    private static readonly string[] DosePermissions =
    [
        "Administrations.Create", "Administrations.Read", "Administrations.Correct", "Products.Read",
        "Hospitalizations.Read", "Hospitalizations.Update",
    ];

    [Fact]
    public async Task Hospitalization_Dose_Should_Use_Administration_Stock_Rule_And_Void_Should_Return_Stock()
    {
        var ctx = await SeedAsync(stock: 10m);
        var client = await SeedUserClientAsync(ctx, DosePermissions);
        var hospitalizationId = await SeedActiveHospitalizationAsync(ctx);
        var firstDose = DateTime.UtcNow.AddHours(-2);
        firstDose = new DateTime(firstDose.Year, firstDose.Month, firstDose.Day, firstDose.Hour, 0, 0, DateTimeKind.Utc);

        var orderResponse = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders", new
        {
            productId = ctx.ProductId,
            doseQuantity = 2m,
            doseText = "2 adet",
            route = "Oral",
            intervalHours = 12,
            firstDoseAtUtc = firstDose,
        });
        orderResponse.StatusCode.Should().Be(HttpStatusCode.OK, await orderResponse.Content.ReadAsStringAsync());
        var orderId = (await orderResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Planlı olmayan saate doz girilemez; atlama gerekçe ister.
        var wrongTime = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose.AddHours(1), action = "Administered" });
        (await IntegrationTestProblemDetails.ReadCodeAsync(wrongTime)).Should().Be("Hospitalizations.MedicationDoseNotScheduled");

        var given = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose, action = "Administered", administeredAtUtc = firstDose.AddMinutes(5) });
        given.StatusCode.Should().Be(HttpStatusCode.OK, await given.Content.ReadAsStringAsync());
        var slot = await given.Content.ReadFromJsonAsync<JsonElement>();
        slot.GetProperty("state").GetString().Should().Be("Administered");
        var doseId = slot.GetProperty("doseId").GetGuid();
        var administrationId = slot.GetProperty("administrationId").GetGuid();
        (await GetStockAsync(ctx)).Should().Be(8m, "doz uygulama kaydıyla stoktan düşer");
        (await MovementsForAsync(administrationId)).Should().ContainSingle();

        var duplicate = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose, action = "Skipped", skipReason = "tekrar deneme" });
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var chart = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/hospitalizations/{hospitalizationId}/medication-chart?date={Backend.Veteriner.Application.Common.Time.OperationDayBounds.ToLocalDate(firstDose):yyyy-MM-dd}");
        chart.GetProperty("orders").EnumerateArray().Should().ContainSingle();
        chart.GetProperty("slots").EnumerateArray().First(s => s.GetProperty("scheduledAtUtc").GetDateTime() == firstDose)
            .GetProperty("state").GetString().Should().Be("Administered");

        var voided = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-doses/{doseId}/void",
            new { reason = "Yanlış hastaya girildi" });
        voided.StatusCode.Should().Be(HttpStatusCode.NoContent, await voided.Content.ReadAsStringAsync());
        (await GetStockAsync(ctx)).Should().Be(10m, "geri alma stoğu geri verir");

        var skipped = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose, action = "Skipped", skipReason = "Hasta kustu, ağızdan verilemedi" });
        skipped.StatusCode.Should().Be(HttpStatusCode.OK, await skipped.Content.ReadAsStringAsync());
        (await GetStockAsync(ctx)).Should().Be(10m);
    }

    [Fact]
    public async Task Hospitalization_Dose_With_Product_Should_Require_Administration_Permission()
    {
        var ctx = await SeedAsync(stock: 10m);
        var manager = await SeedUserClientAsync(ctx, DosePermissions);
        var nurse = await SeedUserClientAsync(ctx, ["Hospitalizations.Read", "Hospitalizations.Update"]);
        var hospitalizationId = await SeedActiveHospitalizationAsync(ctx);
        var firstDose = DateTime.UtcNow.AddMinutes(-30);

        var order = await manager.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders",
            new { productId = ctx.ProductId, doseQuantity = 1m, intervalHours = 8, firstDoseAtUtc = firstDose });
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var response = await nurse.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose, action = "Administered" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetStockAsync(ctx)).Should().Be(10m);
    }

    [Fact]
    public async Task Hospitalization_Dose_With_Insufficient_Stock_Should_Not_Ask_Confirmation_And_Leave_No_Record()
    {
        var ctx = await SeedAsync(stock: 1m);
        var client = await SeedUserClientAsync(ctx, DosePermissions);
        var hospitalizationId = await SeedActiveHospitalizationAsync(ctx);
        var firstDose = DateTime.UtcNow.AddMinutes(-30);

        var order = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders",
            new { productId = ctx.ProductId, doseQuantity = 2m, intervalHours = 8, firstDoseAtUtc = firstDose });
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var response = await client.PostAsJsonAsync($"/api/v1/hospitalizations/{hospitalizationId}/medication-orders/{orderId}/doses",
            new { scheduledAtUtc = firstDose, action = "Administered" });

        // Çizelge eksik stok onayı sormaz (ADR-056 K6 onayı yalnız uygulama ucunda): aşı kaydı ve şablon uygulamasıyla aynı engel.
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Administrations.InsufficientStock");
        (await GetStockAsync(ctx)).Should().Be(1m);
        (await AdministrationCountAsync(ctx)).Should().Be(0);
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Set<HospitalizationMedicationDose>().IgnoreQueryFilters().CountAsync(d => d.HospitalizationId == hospitalizationId))
            .Should().Be(0);
    }

    private async Task<Guid> SeedActiveHospitalizationAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hospitalization = new Hospitalization(
            ctx.TenantId, ctx.ClinicId, ctx.PetId, null, DateTime.UtcNow.AddHours(-6), null, "Çizelge testi", null, DateTime.UtcNow);
        db.Hospitalizations.Add(hospitalization);
        await db.SaveChangesAsync();
        return hospitalization.Id;
    }
}
