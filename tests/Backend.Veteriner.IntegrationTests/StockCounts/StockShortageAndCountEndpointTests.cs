using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.StockCounts;

/// <summary>
/// ADR-056 K6/K7 (süreç denetimi 26, 45) gerçek veritabanında: stoktan fazla uygulama onayla kaydedilir, stok eksiye iner ve ürün
/// "sayım gerekli" olur; lot takipli üründe engel kalır. Sayım oturumu farkı o anki bakiyeye düzeltme hareketiyle uygular (sayım
/// sırasındaki uygulama kaybolmaz), bulunan partiyi girer ve işareti kaldırır; klinikte tek açık sayım olur.
/// </summary>
[Collection("products-api")]
public sealed class StockShortageAndCountEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] Permissions =
    {
        "Administrations.Create", "Administrations.Read", "Products.Read", "StockMovements.Read", "StockMovements.Create",
    };

    private readonly CustomWebApplicationFactory _factory;

    public StockShortageAndCountEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Administration_Beyond_Stock_Should_Ask_Then_Record_Shortage_And_Flag_Count()
    {
        var ctx = await SeedAsync(stock: 4m);
        var http = await ClientAsync(ctx);

        var first = await AdministerAsync(http, ctx, ctx.ProductId, 6m, accept: false);
        first.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await first.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("Administrations.StockShortageConfirmationRequired");
        var detail = problem.GetProperty("detail").GetString();
        detail.Should().Contain("kullanılabilir 4").And.Contain("sayım gerekli");
        detail.Should().NotContain("süresi geçmiş 0", "süresi geçmiş parti yokken söylenmez");
        detail.Should().NotContain("parti", "partisiz üründe parti dili kullanılmaz");

        var accepted = await AdministerAsync(http, ctx, ctx.ProductId, 6m, accept: true);
        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());
        var stock = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stock");
        stock.GetProperty("quantityOnHand").GetDecimal().Should().Be(-2m);
        stock.GetProperty("countRequired").GetBoolean().Should().BeTrue();

        var movement = (await MovementsAsync(ctx)).Single(m => m.MovementType == StockMovementType.Out);
        movement.Quantity.Should().Be(6m);
        movement.ShortageQuantity.Should().Be(2m);
        movement.BatchId.Should().BeNull();

        var list = await (await http.GetAsync($"/api/v1/product-stocks?clinicId={ctx.ClinicId}&countRequired=true")).Content.ReadFromJsonAsync<JsonElement>();
        var row = list.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("productId").GetGuid().Should().Be(ctx.ProductId);
        row.GetProperty("countRequired").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Lot_Tracked_Product_Should_Stay_Blocked_Beyond_Stock()
    {
        var ctx = await SeedAsync(stock: 1m);
        var http = await ClientAsync(ctx);

        var response = await AdministerAsync(http, ctx, ctx.VaccineId, 2m, accept: true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("Administrations.InsufficientStock");
        problem.GetProperty("detail").GetString().Should().Contain("mal kabul");
        (await MovementsAsync(ctx)).Should().BeEmpty();
    }

    [Fact]
    public async Task Count_Should_Apply_Difference_To_Current_Balance_And_Clear_Flag()
    {
        var ctx = await SeedAsync(stock: 0m);
        var http = await ClientAsync(ctx);
        // Partili giriş 5 (lot A), sonra onaylı eksik stokla 7 uygulama: partisiz bakiye −7, toplam −2, sayım gerekli.
        (await InAsync(http, ctx, 5m, "LOT-A")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await AdministerAsync(http, ctx, ctx.ProductId, 7m, accept: true)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await StockAsync(ctx)).QuantityOnHand.Should().Be(-2m);

        var started = await StartAsync(http, ctx, new { clinicId = ctx.ClinicId, productIds = new[] { ctx.ProductId } });
        var lines = started.GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(2);
        var batchLine = lines.Single(l => !l.GetProperty("isUnbatched").GetBoolean());
        var unbatchedLine = lines.Single(l => l.GetProperty("isUnbatched").GetBoolean());
        batchLine.GetProperty("expectedQuantity").GetDecimal().Should().Be(5m);
        unbatchedLine.GetProperty("expectedQuantity").GetDecimal().Should().Be(-7m);
        batchLine.GetProperty("countRequired").GetBoolean().Should().BeTrue();

        // İkinci açık sayım reddedilir.
        (await http.PostAsJsonAsync("/api/v1/stock-counts", new { clinicId = ctx.ClinicId })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var countId = started.GetProperty("summary").GetProperty("id").GetGuid();
        var recorded = await http.PutAsJsonAsync($"/api/v1/stock-counts/{countId}/lines", new
        {
            rowVersion = started.GetProperty("rowVersion").GetString(),
            lines = new object[]
            {
                new { lineId = batchLine.GetProperty("id").GetGuid(), countedQuantity = 3m },
                new { lineId = unbatchedLine.GetProperty("id").GetGuid(), countedQuantity = 0m },
            },
        });
        recorded.StatusCode.Should().Be(HttpStatusCode.OK, await recorded.Content.ReadAsStringAsync());
        var afterRecord = await recorded.Content.ReadFromJsonAsync<JsonElement>();

        // Bayat sürümle yazma 409.
        var stale = await http.PutAsJsonAsync($"/api/v1/stock-counts/{countId}/lines", new
        {
            rowVersion = started.GetProperty("rowVersion").GetString(),
            lines = new[] { new { lineId = batchLine.GetProperty("id").GetGuid(), countedQuantity = (decimal?)4m } },
        });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Sayım sürerken lot A'dan 1 uygulama: kaybolmamalı.
        (await AdministerAsync(http, ctx, ctx.ProductId, 1m, accept: false)).StatusCode.Should().Be(HttpStatusCode.Created);

        var completed = await http.PostAsJsonAsync($"/api/v1/stock-counts/{countId}/complete", new
        {
            rowVersion = afterRecord.GetProperty("rowVersion").GetString(),
            requestId = Guid.NewGuid(),
        });
        completed.StatusCode.Should().Be(HttpStatusCode.OK, await completed.Content.ReadAsStringAsync());
        var done = await completed.Content.ReadFromJsonAsync<JsonElement>();
        done.GetProperty("summary").GetProperty("status").GetString().Should().Be("Completed");

        // Lot A: 5 → 4 (sayım sırasında uygulama) → +(3−5) = 2. Partisiz: −7 → +(0−(−7)) = 0. Toplam 2.
        var stock = await StockAsync(ctx);
        stock.QuantityOnHand.Should().Be(2m);
        stock.CountRequired.Should().BeFalse();
        (await BatchAsync(ctx, "LOT-A")).RemainingQuantity.Should().Be(2m);

        var adjustments = (await MovementsAsync(ctx)).Where(m => m.MovementType == StockMovementType.Adjustment).ToList();
        adjustments.Should().HaveCount(2);
        adjustments.Should().OnlyContain(m => m.ReferenceType == "StockCountLine");

        // Tamamlanan sayım değişmez; yeni sayım açılabilir.
        (await http.PostAsJsonAsync($"/api/v1/stock-counts/{countId}/cancel", new { reason = "Deneme" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StartAsync(http, ctx, new { clinicId = ctx.ClinicId })).GetProperty("summary").GetProperty("status").GetString().Should().Be("Draft");
    }

    [Fact]
    public async Task Found_Batch_Should_Be_Received_On_Completion_And_Cancel_Should_Not_Touch_Stock()
    {
        var ctx = await SeedAsync(stock: 2m);
        var http = await ClientAsync(ctx);

        var started = await StartAsync(http, ctx, new { clinicId = ctx.ClinicId });
        var countId = started.GetProperty("summary").GetProperty("id").GetGuid();
        var added = await http.PostAsJsonAsync($"/api/v1/stock-counts/{countId}/found-batches", new
        {
            productId = ctx.ProductId,
            lotNumber = "BULUNAN-1",
            expiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1)),
            countedQuantity = 3m,
            rowVersion = started.GetProperty("rowVersion").GetString(),
        });
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        var afterAdd = await added.Content.ReadFromJsonAsync<JsonElement>();
        afterAdd.GetProperty("lines").EnumerateArray().Should().Contain(l => l.GetProperty("isFoundBatch").GetBoolean());

        var completed = await http.PostAsJsonAsync($"/api/v1/stock-counts/{countId}/complete", new
        {
            rowVersion = afterAdd.GetProperty("rowVersion").GetString(),
            requestId = Guid.NewGuid(),
        });
        completed.StatusCode.Should().Be(HttpStatusCode.OK, await completed.Content.ReadAsStringAsync());
        (await StockAsync(ctx)).QuantityOnHand.Should().Be(5m, "sayılmayan partisiz satır değişmez, bulunan parti eklenir");
        (await BatchAsync(ctx, "BULUNAN-1")).RemainingQuantity.Should().Be(3m);

        var second = await StartAsync(http, ctx, new { clinicId = ctx.ClinicId });
        var cancel = await http.PostAsJsonAsync($"/api/v1/stock-counts/{second.GetProperty("summary").GetProperty("id").GetGuid()}/cancel", new { reason = "Yanlış başlatıldı" });
        cancel.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StockAsync(ctx)).QuantityOnHand.Should().Be(5m);

        var list = await (await http.GetAsync($"/api/v1/stock-counts?clinicId={ctx.ClinicId}")).Content.ReadFromJsonAsync<JsonElement>();
        list.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    private static Task<HttpResponseMessage> AdministerAsync(HttpClient http, SeedCtx ctx, Guid productId, decimal quantity, bool accept)
        => http.PostAsJsonAsync("/api/v1/administrations", new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.PetId,
            productId,
            quantity,
            requestId = Guid.NewGuid(),
            acceptStockShortage = accept,
        });

    private static Task<HttpResponseMessage> InAsync(HttpClient http, SeedCtx ctx, decimal quantity, string lot)
        => http.PostAsJsonAsync("/api/v1/stock-movements", new
        {
            clinicId = ctx.ClinicId,
            productId = ctx.ProductId,
            movementType = 1,
            quantity,
            batch = new { lotNumber = lot, expiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1)) },
        });

    private static async Task<JsonElement> StartAsync(HttpClient http, SeedCtx ctx, object body)
    {
        var response = await http.PostAsJsonAsync("/api/v1/stock-counts", body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<ProductStock> StockAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ProductStocks.AsNoTracking().IgnoreQueryFilters().SingleAsync(s => s.ClinicId == ctx.ClinicId && s.ProductId == ctx.ProductId);
    }

    private async Task<StockBatch> BatchAsync(SeedCtx ctx, string lot)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.StockBatches.AsNoTracking().IgnoreQueryFilters().SingleAsync(b => b.ClinicId == ctx.ClinicId && b.LotNumber == lot);
    }

    private async Task<List<StockMovement>> MovementsAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.StockMovements.AsNoTracking().IgnoreQueryFilters().Where(m => m.ClinicId == ctx.ClinicId).ToListAsync();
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

    private async Task<SeedCtx> SeedAsync(decimal stock)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var tenant = new Tenant($"sk-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var clinic = new Clinic(tenant.Id, $"Sk-{Guid.NewGuid():N}"[..14], "Istanbul");
        db.Clinics.Add(clinic);
        var product = new Product(tenant.Id, $"Serum-{Guid.NewGuid():N}"[..14], "Adet", 20m, "TRY", DateTime.UtcNow, sku: $"SKP-{Guid.NewGuid():N}"[..14]);
        var vaccine = new Product(tenant.Id, $"Asi-{Guid.NewGuid():N}"[..14], "Doz", 300m, "TRY", DateTime.UtcNow, sku: $"SKV-{Guid.NewGuid():N}"[..14], kind: ProductKind.Vaccine);
        db.Products.AddRange(product, vaccine);
        var owner = new Client(tenant.Id, $"SkClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110093");
        db.Clients.Add(owner);
        await db.SaveChangesAsync();

        var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
        var pet = new Pet(tenant.Id, owner.Id, $"SkPet-{Guid.NewGuid():N}"[..12], speciesId);
        db.Pets.Add(pet);
        db.ProductStocks.Add(new ProductStock(tenant.Id, clinic.Id, product.Id, stock, 0, DateTime.UtcNow));
        db.ProductStocks.Add(new ProductStock(tenant.Id, clinic.Id, vaccine.Id, 0, 0, DateTime.UtcNow));
        await db.SaveChangesAsync();

        return new SeedCtx(tenant.Id, clinic.Id, product.Id, vaccine.Id, pet.Id);
    }

    private sealed record SeedCtx(Guid TenantId, Guid ClinicId, Guid ProductId, Guid VaccineId, Guid PetId);
}
