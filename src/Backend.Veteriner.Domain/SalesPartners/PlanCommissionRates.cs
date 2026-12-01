using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Domain.SalesPartners;

/// <summary>
/// Satış ortağına paket başına komisyon yüzdeleri (ADR-037 2026-12-01 ikinci eki). Varsayılan Temel %20, Profesyonel %15,
/// Kurumsal %10; kod başına değiştirilebilir. Bir tahsilatın oranı tahsilatın paketinden seçilir (<see cref="For"/>).
/// </summary>
public sealed record PlanCommissionRates(decimal Basic, decimal Pro, decimal Premium)
{
    public const decimal MaxPercent = 100m;

    public static PlanCommissionRates Default { get; } = new(20m, 15m, 10m);

    public decimal For(SubscriptionPlanCode plan) => plan switch
    {
        SubscriptionPlanCode.Basic => Basic,
        SubscriptionPlanCode.Pro => Pro,
        SubscriptionPlanCode.Premium => Premium,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Bilinmeyen paket."),
    };

    internal Result Validate()
        => IsValid(Basic) && IsValid(Pro) && IsValid(Premium)
            ? Result.Success()
            : Result.Failure("DiscountCodes.Validation", "Komisyon yüzdeleri 0 ile 100 arasında, en çok 2 ondalık olmalı.");

    private static bool IsValid(decimal percent) => percent >= 0 && percent <= MaxPercent && decimal.Round(percent, 2) == percent;
}
