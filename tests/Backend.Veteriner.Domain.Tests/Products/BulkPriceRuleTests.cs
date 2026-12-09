using AwesomeAssertions;
using Backend.Veteriner.Domain.Products;

namespace Backend.Veteriner.Domain.Tests.Products;

/// <summary>Toplu fiyat kuralı (PRODUCT_BULK_PRICE_API_CONTRACT.md §2): hesap, yuvarlama, negatif sonuç ve değer sınırları.</summary>
public sealed class BulkPriceRuleTests
{
    private static BulkPriceRule Rule(BulkPriceOperation operation, decimal value, PriceRounding rounding = PriceRounding.None)
        => BulkPriceRule.Create(operation, value, rounding).Value!;

    [Theory]
    [InlineData(BulkPriceOperation.PercentIncrease, 10, 100, 110)]
    [InlineData(BulkPriceOperation.PercentDecrease, 25, 100, 75)]
    [InlineData(BulkPriceOperation.AmountIncrease, 15.5, 100, 115.5)]
    [InlineData(BulkPriceOperation.AmountDecrease, 40, 100, 60)]
    [InlineData(BulkPriceOperation.PercentDecrease, 100, 250, 0)]
    public void Apply_Should_Calculate_New_Price(BulkPriceOperation operation, double value, double current, double expected)
        => Rule(operation, (decimal)value).Apply((decimal)current).Should().Be((decimal)expected);

    [Fact]
    public void Apply_Without_Rounding_Should_Round_To_Kurus()
        => Rule(BulkPriceOperation.PercentIncrease, 7).Apply(33.33m).Should().Be(35.66m);

    [Theory]
    [InlineData(PriceRounding.One, 112.49, 112)]
    [InlineData(PriceRounding.One, 112.5, 113)]
    [InlineData(PriceRounding.Five, 112.49, 110)]
    [InlineData(PriceRounding.Five, 112.5, 115)]
    [InlineData(PriceRounding.Ten, 114.99, 110)]
    [InlineData(PriceRounding.Ten, 115, 120)]
    public void Apply_Should_Round_To_Nearest_Step_With_Midpoint_Up(PriceRounding rounding, double priceAfterIncrease, double expected)
        => Rule(BulkPriceOperation.AmountIncrease, 0.01m, rounding).Apply((decimal)priceAfterIncrease - 0.01m).Should().Be((decimal)expected);

    [Fact]
    public void Apply_Should_Return_Null_When_Result_Is_Negative()
        => Rule(BulkPriceOperation.AmountDecrease, 50).Apply(30m).Should().BeNull();

    [Fact]
    public void Apply_Rounding_Down_To_Zero_Should_Not_Be_Negative()
        => Rule(BulkPriceOperation.AmountDecrease, 8, PriceRounding.Ten).Apply(10m).Should().Be(0m);

    [Theory]
    [InlineData(BulkPriceOperation.PercentIncrease, 0)]
    [InlineData(BulkPriceOperation.PercentIncrease, -5)]
    [InlineData(BulkPriceOperation.PercentIncrease, 1000.01)]
    [InlineData(BulkPriceOperation.PercentDecrease, 100.01)]
    [InlineData(BulkPriceOperation.AmountIncrease, 1000000.01)]
    [InlineData(BulkPriceOperation.AmountDecrease, 1.005)]
    public void Create_Should_Reject_Invalid_Value(BulkPriceOperation operation, double value)
    {
        var result = BulkPriceRule.Create(operation, (decimal)value, PriceRounding.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be(BulkPriceRule.ValidationCode);
    }

    [Fact]
    public void Create_Should_Reject_Undefined_Enums()
    {
        BulkPriceRule.Create((BulkPriceOperation)9, 10m, PriceRounding.None).IsSuccess.Should().BeFalse();
        BulkPriceRule.Create(BulkPriceOperation.PercentIncrease, 10m, (PriceRounding)3).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void ChangeUnitPrice_Should_Change_Only_Sale_Price()
    {
        var product = new Product(Guid.NewGuid(), "Deneme", "Adet", 100m, "TRY", DateTime.UtcNow, purchasePrice: 60m);
        var now = DateTime.UtcNow;

        product.ChangeUnitPrice(120m, now);

        product.UnitPrice.Should().Be(120m);
        product.PurchasePrice.Should().Be(60m);
        product.UpdatedAtUtc.Should().Be(now);
        product.Invoking(x => x.ChangeUnitPrice(-1m, now)).Should().Throw<ArgumentOutOfRangeException>();
    }
}
