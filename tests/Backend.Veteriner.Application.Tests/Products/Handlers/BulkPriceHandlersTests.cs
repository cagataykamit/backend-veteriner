using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.ProductCategories.Specs;
using Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice;
using Backend.Veteriner.Application.Products.Commands.ApplyBulkPrice.Validators;
using Backend.Veteriner.Application.Products.Queries.PreviewBulkPrice;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.Products;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Products.Handlers;

/// <summary>
/// Toplu fiyat (PRODUCT_BULK_PRICE_API_CONTRACT.md): önizleme yazmaz; uygulama önizlemedeki eski fiyat tutmazsa hiçbir ürünü
/// değiştirmez, negatif sonuçta durur ve tek kayıtla yazar.
/// </summary>
public sealed class BulkPriceHandlersTests
{
    private readonly Mock<ITenantContext> _tenantContext = new();
    private readonly Mock<IReadRepository<Product>> _productsRead = new();
    private readonly Mock<IRepository<Product>> _productsWrite = new();
    private readonly Mock<IReadRepository<ProductCategory>> _categoriesRead = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    public BulkPriceHandlersTests()
    {
        _tenantContext.SetupGet(x => x.TenantId).Returns(_tenantId);
        _categoriesRead.Setup(x => x.ListAsync(It.IsAny<ProductCategoriesByIdsSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    private Product NewProduct(string name, decimal price) => new(_tenantId, name, "Adet", price, "TRY", DateTime.UtcNow);

    private PreviewBulkPriceQueryHandler PreviewHandler(params Product[] rows)
    {
        _productsRead.Setup(x => x.ListAsync(It.IsAny<ProductsForBulkPriceSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows.ToList());
        return new PreviewBulkPriceQueryHandler(_tenantContext.Object, _productsRead.Object, _categoriesRead.Object);
    }

    private ApplyBulkPriceCommandHandler ApplyHandler(params Product[] rows)
    {
        _productsWrite.Setup(x => x.ListAsync(It.IsAny<ProductsByIdsTrackedSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows.ToList());
        return new ApplyBulkPriceCommandHandler(_tenantContext.Object, _productsWrite.Object, TimeProvider.System);
    }

    private static ApplyBulkPriceCommand Apply(BulkPriceOperation operation, decimal value, params Product[] products)
        => new(operation, value, PriceRounding.None, products.Select(p => new ApplyBulkPriceItem(p.Id, p.UnitPrice)).ToList());

    [Fact]
    public async Task Preview_Should_Return_Old_And_New_Prices_And_Mark_Negative_Rows()
    {
        var cheap = NewProduct("Ucuz", 30m);
        var normal = NewProduct("Normal", 100m);

        var result = await PreviewHandler(cheap, normal).Handle(
            new PreviewBulkPriceQuery(BulkPriceOperation.AmountDecrease, 50m, PriceRounding.None),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TotalCount.Should().Be(2);
        result.Value.ApplicableCount.Should().Be(1);
        result.Value.Items.Single(x => x.ProductId == cheap.Id).NewUnitPrice.Should().BeNull();
        var row = result.Value.Items.Single(x => x.ProductId == normal.Id);
        row.CurrentUnitPrice.Should().Be(100m);
        row.NewUnitPrice.Should().Be(50m);
        normal.UnitPrice.Should().Be(100m);
    }

    [Fact]
    public async Task Preview_Should_Reject_When_Filter_Exceeds_Limit()
    {
        var rows = Enumerable.Range(0, PreviewBulkPriceQuery.MaxProducts + 1).Select(i => NewProduct($"Ürün {i}", 10m)).ToArray();

        var result = await PreviewHandler(rows).Handle(
            new PreviewBulkPriceQuery(BulkPriceOperation.PercentIncrease, 10m, PriceRounding.None),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Products.BulkPriceTooManyProducts");
    }

    [Fact]
    public async Task Preview_Should_Reject_Invalid_Rule()
    {
        var result = await PreviewHandler().Handle(
            new PreviewBulkPriceQuery(BulkPriceOperation.PercentDecrease, 150m, PriceRounding.None),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(BulkPriceRule.ValidationCode);
    }

    [Fact]
    public async Task Apply_Should_Update_Selected_Products_In_One_Save()
    {
        var a = NewProduct("A", 100m);
        var b = NewProduct("B", 45m);

        var result = await ApplyHandler(a, b).Handle(Apply(BulkPriceOperation.PercentIncrease, 10m, a, b), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.UpdatedCount.Should().Be(2);
        a.UnitPrice.Should().Be(110m);
        b.UnitPrice.Should().Be(49.5m);
        _productsWrite.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Apply_Should_Fail_Without_Changes_When_Price_Changed_After_Preview()
    {
        var a = NewProduct("A", 100m);
        var b = NewProduct("B", 50m);
        var command = Apply(BulkPriceOperation.PercentIncrease, 10m, a, b) with
        {
            Items = [new ApplyBulkPriceItem(a.Id, 100m), new ApplyBulkPriceItem(b.Id, 40m)]
        };

        var result = await ApplyHandler(a, b).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Products.BulkPriceConcurrencyConflict");
        a.UnitPrice.Should().Be(100m);
        _productsWrite.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Apply_Should_Fail_When_Product_Is_Missing_Or_Belongs_To_Another_Tenant()
    {
        var a = NewProduct("A", 100m);
        var command = Apply(BulkPriceOperation.PercentIncrease, 10m, a) with
        {
            Items = [new ApplyBulkPriceItem(a.Id, 100m), new ApplyBulkPriceItem(Guid.NewGuid(), 10m)]
        };

        var result = await ApplyHandler(a).Handle(command, CancellationToken.None);

        result.Error.Code.Should().Be("Products.BulkPriceConcurrencyConflict");
        a.UnitPrice.Should().Be(100m);
    }

    [Fact]
    public async Task Apply_Should_Fail_Without_Changes_When_Any_Result_Is_Negative()
    {
        var a = NewProduct("A", 100m);
        var cheap = NewProduct("Ucuz", 20m);

        var result = await ApplyHandler(a, cheap).Handle(Apply(BulkPriceOperation.AmountDecrease, 30m, a, cheap), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(BulkPriceRule.ValidationCode);
        a.UnitPrice.Should().Be(100m);
        _productsWrite.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Apply_Should_Not_Count_Unchanged_Prices()
    {
        var a = NewProduct("A", 100m);
        var b = NewProduct("B", 101m);
        var command = new ApplyBulkPriceCommand(
            BulkPriceOperation.AmountIncrease, 1m, PriceRounding.Ten,
            [new ApplyBulkPriceItem(a.Id, 100m), new ApplyBulkPriceItem(b.Id, 101m)]);

        var result = await ApplyHandler(a, b).Handle(command, CancellationToken.None);

        result.Value!.UpdatedCount.Should().Be(1);
        a.UnitPrice.Should().Be(100m);
        b.UnitPrice.Should().Be(100m);
    }

    [Fact]
    public void Validator_Should_Reject_Empty_And_Duplicate_Items()
    {
        var validator = new ApplyBulkPriceCommandValidator();
        var id = Guid.NewGuid();

        validator.Validate(new ApplyBulkPriceCommand(BulkPriceOperation.PercentIncrease, 5m, PriceRounding.None, []))
            .IsValid.Should().BeFalse();
        validator.Validate(new ApplyBulkPriceCommand(
                BulkPriceOperation.PercentIncrease, 5m, PriceRounding.None,
                [new ApplyBulkPriceItem(id, 10m), new ApplyBulkPriceItem(id, 10m)]))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void Apply_Command_Should_Be_Audited()
    {
        var command = new ApplyBulkPriceCommand(
            BulkPriceOperation.PercentIncrease, 5m, PriceRounding.None, [new ApplyBulkPriceItem(Guid.NewGuid(), 10m)]);

        command.Should().BeAssignableTo<IAuditableRequest>();
        command.AuditAction.Should().Be("Product.BulkPriceUpdate");
        command.AuditTarget.Should().Be("ProductCount=1");
    }
}
