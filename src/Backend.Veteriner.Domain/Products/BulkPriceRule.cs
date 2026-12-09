using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Products;

/// <summary>Toplu fiyat güncellemesinde satış fiyatına uygulanan işlem (PRODUCT_BULK_PRICE_API_CONTRACT.md §2).</summary>
public enum BulkPriceOperation
{
    PercentIncrease = 0,
    PercentDecrease = 1,
    AmountIncrease = 2,
    AmountDecrease = 3
}

/// <summary>Yeni fiyatın yuvarlanacağı TL adımı; sayısal değer adımın kendisidir (<see cref="None"/> = kuruşa yuvarla).</summary>
public enum PriceRounding
{
    None = 0,
    One = 1,
    Five = 5,
    Ten = 10
}

/// <summary>
/// Toplu fiyat kuralı: önizleme ve uygulama aynı hesabı buradan yapar. Tutar ürünün para biriminde yorumlanır (ADR-012: yalnız TRY).
/// Yuvarlama en yakın adıma, ortadaki değer yukarıya; sonuç negatifse fiyat uygulanamaz (<see cref="Apply"/> <c>null</c> döner).
/// </summary>
public sealed record BulkPriceRule
{
    public const string ValidationCode = "Products.BulkPriceValidation";
    public const decimal MaxPercentIncrease = 1000m;
    public const decimal MaxAmount = 1_000_000m;
    public const int ValueDecimals = 2;

    public BulkPriceOperation Operation { get; }
    public decimal Value { get; }
    public PriceRounding Rounding { get; }

    private BulkPriceRule(BulkPriceOperation operation, decimal value, PriceRounding rounding)
    {
        Operation = operation;
        Value = value;
        Rounding = rounding;
    }

    public static Result<BulkPriceRule> Create(BulkPriceOperation operation, decimal value, PriceRounding rounding)
    {
        if (!Enum.IsDefined(operation))
            return Result<BulkPriceRule>.Failure(ValidationCode, "İşlem türü geçersiz.");
        if (!Enum.IsDefined(rounding))
            return Result<BulkPriceRule>.Failure(ValidationCode, "Yuvarlama seçeneği geçersiz.");
        if (value <= 0 || decimal.Round(value, ValueDecimals) != value)
            return Result<BulkPriceRule>.Failure(ValidationCode, "Değer sıfırdan büyük ve en çok 2 ondalıklı olmalıdır.");

        var max = operation switch
        {
            BulkPriceOperation.PercentIncrease => MaxPercentIncrease,
            BulkPriceOperation.PercentDecrease => 100m,
            _ => MaxAmount
        };
        if (value > max)
            return Result<BulkPriceRule>.Failure(ValidationCode, $"Değer en çok {max:0.##} olabilir.");

        return Result<BulkPriceRule>.Success(new BulkPriceRule(operation, value, rounding));
    }

    /// <summary>Yeni satış fiyatı; sonuç sıfırın altına düşüyorsa <c>null</c>.</summary>
    public decimal? Apply(decimal currentPrice)
    {
        var raw = Operation switch
        {
            BulkPriceOperation.PercentIncrease => currentPrice * (100m + Value) / 100m,
            BulkPriceOperation.PercentDecrease => currentPrice * (100m - Value) / 100m,
            BulkPriceOperation.AmountIncrease => currentPrice + Value,
            _ => currentPrice - Value
        };

        if (raw < 0)
            return null;

        var step = (int)Rounding;
        return step == 0
            ? decimal.Round(raw, 2, MidpointRounding.AwayFromZero)
            : decimal.Round(raw / step, 0, MidpointRounding.AwayFromZero) * step;
    }
}
