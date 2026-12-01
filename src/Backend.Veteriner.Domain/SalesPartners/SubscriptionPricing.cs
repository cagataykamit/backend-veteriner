namespace Backend.Veteriner.Domain.SalesPartners;

/// <summary>
/// Abonelik tahsilat tutarının dökümü (kuruş, KDV hariç). <see cref="AmountBeforeCodeMinor"/> kod indirimi öncesi ("brüt"),
/// <see cref="NetAmountMinor"/> tüm indirimler sonrası çekilen tutar ve komisyon tabanıdır.
/// </summary>
public sealed record SubscriptionPriceBreakdown(long ListAmountMinor, long PeriodDiscountMinor, long CodeDiscountMinor)
{
    public long AmountBeforeCodeMinor => ListAmountMinor - PeriodDiscountMinor;
    public long NetAmountMinor => AmountBeforeCodeMinor - CodeDiscountMinor;
}

/// <summary>
/// Abonelik fiyatı hesabının tek yeri (ADR-035, ADR-037; kullanıcı kararı 2026-10-22 "B"). Sıra:
/// plan fiyatı → yıllık indirim (dönem yıllıksa: 12 ay yerine <see cref="YearlyBilledMonths"/> ay) → satış ortağı kodu
/// indirimi (yüzde, kalan tutara; <see cref="DiscountRedemption"/> uygunluk kuralıyla) → net.
/// Faturalandırma altyapısı bugün yalnız aylık dönem üretir; yıllık hesap hazırdır.
/// </summary>
public static class SubscriptionPricing
{
    public const int MonthsPerYear = 12;

    /// <summary>Yıllık ödemede ücretlendirilen ay sayısı ("2 ay hediye").</summary>
    public const int YearlyBilledMonths = 10;

    /// <summary>Plan aylık fiyatından dönem tutarı ve indirimleri hesaplar.</summary>
    public static SubscriptionPriceBreakdown Calculate(
        long monthlyPriceMinor,
        BillingPeriodKind period,
        DiscountRedemption? redemption,
        DateTime periodStartUtc)
    {
        if (monthlyPriceMinor <= 0)
            throw new ArgumentOutOfRangeException(nameof(monthlyPriceMinor), "Aylık fiyat pozitif olmalı.");

        var (list, periodDiscount) = period switch
        {
            BillingPeriodKind.Monthly => (monthlyPriceMinor, 0L),
            BillingPeriodKind.Yearly => (monthlyPriceMinor * MonthsPerYear, monthlyPriceMinor * (MonthsPerYear - YearlyBilledMonths)),
            _ => throw new ArgumentOutOfRangeException(nameof(period)),
        };

        var beforeCode = list - periodDiscount;
        var codeDiscount = redemption?.CalculateDiscountMinor(beforeCode, ChargeSpan.For(periodStartUtc, period)) ?? 0;
        return new SubscriptionPriceBreakdown(list, periodDiscount, codeDiscount);
    }

    /// <summary>Kod indirimi öncesi dönem fiyatı: aylıkta aylık fiyat, yıllıkta <see cref="YearlyBilledMonths"/> aylık fiyat.</summary>
    public static long PeriodPriceMinor(long monthlyPriceMinor, BillingPeriodKind period)
        => Calculate(monthlyPriceMinor, period, redemption: null, DateTime.UnixEpoch).AmountBeforeCodeMinor;

    /// <summary>
    /// Hesaplanmış tutar (dönem fiyatı, yükseltme farkı): dönem indirimi yok, yalnız kod indirimi; indirim payı tutarın karşılık
    /// geldiği süreden (<paramref name="span"/>).
    /// </summary>
    public static SubscriptionPriceBreakdown ForAmount(
        long amountMinor,
        DiscountRedemption? redemption,
        ChargeSpan span)
    {
        if (amountMinor <= 0)
            throw new ArgumentOutOfRangeException(nameof(amountMinor), "Tutar pozitif olmalı.");

        var codeDiscount = redemption?.CalculateDiscountMinor(amountMinor, span) ?? 0;
        return new SubscriptionPriceBreakdown(amountMinor, 0, codeDiscount);
    }
}
