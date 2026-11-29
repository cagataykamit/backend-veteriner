using Backend.Veteriner.Domain.Pets;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Pets;

/// <summary>Süreç denetimi bulgu 2: kısırlaştırma üç durumlu, yaklaşık yaştan doğum tarihi.</summary>
public sealed class PetNeuteredAndBirthDateTests
{
    private static Pet CreatePet(DateOnly? birthDate = null, bool? isNeutered = null, bool approximate = false)
        => new(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", Guid.NewGuid(), birthDate: birthDate, isNeutered: isNeutered,
            birthDateIsApproximate: approximate);

    [Fact]
    public void New_Pet_Without_Neutered_Value_Should_Be_Unknown()
    {
        CreatePet().IsNeutered.Should().BeNull();
        CreatePet(isNeutered: false).IsNeutered.Should().BeFalse();
        CreatePet(isNeutered: true).IsNeutered.Should().BeTrue();
    }

    [Fact]
    public void Approximate_Flag_Should_Require_Birth_Date()
    {
        CreatePet(approximate: true).BirthDateIsApproximate.Should().BeFalse();
        CreatePet(new DateOnly(2024, 1, 1), approximate: true).BirthDateIsApproximate.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 2026, 11)]
    [InlineData(18, 2025, 5)]
    [InlineData(24, 2024, 11)]
    public void BirthDateFromApproximateAge_Should_Go_Back_Months_To_First_Day(int months, int year, int month)
    {
        Pet.BirthDateFromApproximateAge(months, new DateOnly(2026, 11, 29)).Should().Be(new DateOnly(year, month, 1));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Pet.MaxApproximateAgeMonths + 1)]
    public void BirthDateFromApproximateAge_Should_Reject_Out_Of_Range(int months)
    {
        var act = () => Pet.BirthDateFromApproximateAge(months, new DateOnly(2026, 11, 29));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Update_Without_Approximate_Value_Should_Keep_Flag_While_Date_Unchanged()
    {
        var date = new DateOnly(2024, 5, 1);
        var pet = CreatePet(date, approximate: true);

        pet.UpdateDetails("Pamuk", pet.SpeciesId, null, date);
        pet.BirthDateIsApproximate.Should().BeTrue();

        pet.UpdateDetails("Pamuk", pet.SpeciesId, null, new DateOnly(2024, 5, 12));
        pet.BirthDateIsApproximate.Should().BeFalse();
    }

    [Fact]
    public void Update_Should_Apply_Explicit_Approximate_And_Neutered_Values()
    {
        var pet = CreatePet(new DateOnly(2024, 5, 1), isNeutered: true);

        pet.UpdateDetails("Pamuk", pet.SpeciesId, null, new DateOnly(2023, 1, 1), isNeutered: null, birthDateIsApproximate: true);

        pet.BirthDateIsApproximate.Should().BeTrue();
        pet.IsNeutered.Should().BeNull();
    }
}
