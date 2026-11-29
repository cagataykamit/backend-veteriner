using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Domain.Pets;

namespace Backend.Veteriner.Application.Pets;

/// <summary>
/// Doğum tarihi girdisi: tam tarih ya da yaklaşık yaş (ay); ikisi birden gelemez (doğrulayıcılar). Yaklaşık yaş, İstanbul
/// gününe göre <see cref="Pet.BirthDateFromApproximateAge"/> ile tarihe çevrilir ve yaklaşık işaretlenir.
/// </summary>
public static class PetBirthDateInput
{
    public static (DateOnly? BirthDate, bool? IsApproximate) Resolve(
        DateOnly? birthDate, bool? isApproximate, int? approximateAgeMonths, DateTime utcNow)
        => approximateAgeMonths is { } months
            ? (Pet.BirthDateFromApproximateAge(months, OperationDayBounds.ToLocalDate(utcNow)), true)
            : (birthDate, isApproximate);

    public const string BothGivenMessage = "Doğum tarihi ya da yaklaşık yaştan yalnız biri girilebilir.";

    public static readonly string AgeRangeMessage = $"Yaklaşık yaş 0-{Pet.MaxApproximateAgeMonths} ay olmalıdır.";
}
