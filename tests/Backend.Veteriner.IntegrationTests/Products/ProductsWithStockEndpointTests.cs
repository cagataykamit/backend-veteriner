using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Products;

/// <summary>
/// Satış ekranından yeni ürün (gerçek SQL Server/LocalDB): ürün kartı ve açılış stoğu tek işlemdedir; biri başarısızsa hiçbiri kalmaz,
/// requestId ile tekrar ikinci ürün açmaz, stok girişi ayrıca stok hareketi yetkisi ister.
/// </summary>
[Collection("products-api")]
public sealed class ProductsWithStockEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] Permissions = { "Products.Create", "Products.Read", "StockMovements.Create" };

    private readonly CustomWebApplicationFactory _factory;

    public ProductsWithStockEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Should_Create_Product_And_Opening_Stock_Together()
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);
        var barcode = NewBarcode();

        var response = await PostAsync(client, ctx, Guid.NewGuid(), quantity: 7m, barcode: barcode);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("created").GetBoolean().Should().BeTrue();
        var product = json.GetProperty("product");
        product.GetProperty("name").GetString().Should().Be("Mama 1 kg");
        product.GetProperty("barcode").GetString().Should().Be(barcode);
        product.GetProperty("unitPrice").GetDecimal().Should().Be(150m);
        product.GetProperty("kind").GetString().Should().Be("Other");
        var movement = json.GetProperty("movement");
        movement.GetProperty("movementType").GetInt32().Should().Be((int)StockMovementType.Initial);
        movement.GetProperty("quantity").GetDecimal().Should().Be(7m);

        var productId = product.GetProperty("id").GetGuid();
        (await StockAsync(productId)).Should().Be(7m);
        (await ProductCountAsync(ctx)).Should().Be(1);
    }

    [Fact]
    public async Task Same_RequestId_Should_Return_First_Product_Without_Second_Product_Or_Stock()
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);
        var requestId = Guid.NewGuid();

        var first = await PostAsync(client, ctx, requestId, quantity: 5m);
        var second = await PostAsync(client, ctx, requestId, quantity: 5m);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("product").GetProperty("id").GetGuid();
        var secondJson = await second.Content.ReadFromJsonAsync<JsonElement>();
        secondJson.GetProperty("created").GetBoolean().Should().BeFalse();
        secondJson.GetProperty("product").GetProperty("id").GetGuid().Should().Be(firstId);
        (await ProductCountAsync(ctx)).Should().Be(1);
        (await StockAsync(firstId)).Should().Be(5m);
    }

    [Fact]
    public async Task Failing_Stock_Entry_Should_Leave_No_Product()
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);

        // Ürün alanları geçerli; miktar stok girişi kuralına takılır (ürün yazıldıktan sonra).
        var zero = await PostAsync(client, ctx, Guid.NewGuid(), quantity: 0m);
        var tooMuch = await PostAsync(client, ctx, Guid.NewGuid(), quantity: StockMovement.MaxQuantity + 1);

        zero.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        tooMuch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProductCountAsync(ctx)).Should().Be(0);
        (await MovementCountAsync(ctx)).Should().Be(0);
    }

    [Fact]
    public async Task Duplicate_Barcode_Should_Write_Nothing()
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);
        var barcode = NewBarcode();
        (await PostAsync(client, ctx, Guid.NewGuid(), quantity: 1m, barcode: barcode)).StatusCode.Should().Be(HttpStatusCode.Created);

        var duplicate = await PostAsync(client, ctx, Guid.NewGuid(), quantity: 3m, barcode: barcode);

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadCodeAsync(duplicate)).Should().Be("Products.DuplicateBarcode");
        (await ProductCountAsync(ctx)).Should().Be(1);
        (await MovementCountAsync(ctx)).Should().Be(1);
    }

    [Theory]
    [InlineData("Vaccine")]
    [InlineData("Service")]
    public async Task Non_Sellable_Kind_Should_Be_Rejected(string kind)
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);

        var response = await PostAsync(client, ctx, Guid.NewGuid(), quantity: 2m, kind: kind);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProductCountAsync(ctx)).Should().Be(0);
    }

    [Fact]
    public async Task Medicine_Should_Be_Accepted()
    {
        var ctx = await SeedAsync();
        var client = await ClientAsync(ctx, Permissions);

        var response = await PostAsync(client, ctx, Guid.NewGuid(), quantity: 2m, kind: "Medicine");

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("product").GetProperty("kind").GetString().Should().Be("Medicine");
    }

    [Fact]
    public async Task Should_Require_Stock_Entry_Permission_Besides_Product_Create()
    {
        var ctx = await SeedAsync();
        var productOnly = await ClientAsync(ctx, new[] { "Products.Create", "Products.Read" });
        var stockOnly = await ClientAsync(ctx, new[] { "StockMovements.Create", "Products.Read" });

        var withoutStock = await PostAsync(productOnly, ctx, Guid.NewGuid(), quantity: 1m);
        var withoutProduct = await PostAsync(stockOnly, ctx, Guid.NewGuid(), quantity: 1m);

        withoutStock.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadCodeAsync(withoutStock)).Should().Be("Products.StockEntryForbidden");
        withoutProduct.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ProductCountAsync(ctx)).Should().Be(0);
        (await MovementCountAsync(ctx)).Should().Be(0);
    }

    // ---------------------------------------------------------------- Yardımcılar

    private static string NewBarcode() => $"86{Random.Shared.NextInt64(10_000_000_000, 99_999_999_999)}";

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client, SeedCtx ctx, Guid requestId, decimal quantity, string? barcode = null, string? kind = null)
        => client.PostAsJsonAsync("/api/v1/products/with-stock", new
        {
            clinicId = ctx.ClinicId,
            requestId,
            name = "Mama 1 kg",
            barcode,
            unit = "Adet",
            unitPrice = 150m,
            currency = "TRY",
            quantity,
            kind,
        });

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<HttpClient> ClientAsync(SeedCtx ctx, string[] permissions)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);
        var token = await IntegrationTestAuthHelper.SeedScopedClinicUserAndIssueTokenAsync(
            db, jwt, hasher, ctx.TenantId, ctx.ClinicId, permissions, includeClinicClaimInJwt: true);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<decimal> StockAsync(Guid productId)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ProductStocks.AsNoTracking()
            .Where(s => s.ProductId == productId).Select(s => s.QuantityOnHand).SingleOrDefaultAsync();
    }

    private async Task<int> ProductCountAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Products.AsNoTracking().CountAsync(p => p.TenantId == ctx.TenantId);
    }

    private async Task<int> MovementCountAsync(SeedCtx ctx)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.StockMovements.AsNoTracking().CountAsync(m => m.TenantId == ctx.TenantId);
    }

    private async Task<SeedCtx> SeedAsync()
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var tenant = new Tenant($"pws-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.Tenants.Add(tenant);
        db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
        var clinic = new Clinic(tenant.Id, $"Pws-{Guid.NewGuid():N}"[..14], "Istanbul");
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync();

        return new SeedCtx(tenant.Id, clinic.Id);
    }

    private sealed record SeedCtx(Guid TenantId, Guid ClinicId);
}
