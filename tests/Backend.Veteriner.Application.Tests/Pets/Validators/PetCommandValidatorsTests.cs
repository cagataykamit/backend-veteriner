using Backend.Veteriner.Application.Pets.Commands.Create;
using Backend.Veteriner.Application.Pets.Commands.Create.Validators;
using Backend.Veteriner.Application.Pets.Commands.Update;
using Backend.Veteriner.Application.Pets.Commands.Update.Validators;
using Backend.Veteriner.Domain.Pets;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Pets.Validators;

public sealed class PetCommandValidatorsTests
{
    private readonly CreatePetCommandValidator _createValidator = new(TimeProvider.System);
    private readonly UpdatePetCommandValidator _updateValidator = new(TimeProvider.System);

    [Fact]
    public void Create_Should_Succeed_When_IdentityFieldsEmpty()
    {
        var cmd = new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat);

        var result = _createValidator.Validate(cmd);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Create_Should_Succeed_When_IdentityFieldsPopulated()
    {
        var cmd = new CreatePetCommand(
            Guid.NewGuid(),
            "Pamuk",
            TestSpeciesIds.Cat,
            Gender: PetGender.Female,
            MicrochipNumber: "982000123456789",
            PassportOrTagNumber: "TR-12345",
            SpecialProtocolNumber: "PROT-001",
            IsNeutered: true);

        var result = _createValidator.Validate(cmd);

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("MicrochipNumber")]
    [InlineData("PassportOrTagNumber")]
    [InlineData("SpecialProtocolNumber")]
    public void Create_Should_Fail_When_IdentityFieldExceedsMaxLength(string fieldName)
    {
        var tooLong = new string('A', 51);
        var cmd = fieldName switch
        {
            "MicrochipNumber" => new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, MicrochipNumber: tooLong),
            "PassportOrTagNumber" => new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, PassportOrTagNumber: tooLong),
            "SpecialProtocolNumber" => new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, SpecialProtocolNumber: tooLong),
            _ => throw new InvalidOperationException()
        };

        var result = _createValidator.Validate(cmd);

        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("MicrochipNumber")]
    [InlineData("PassportOrTagNumber")]
    [InlineData("SpecialProtocolNumber")]
    public void Update_Should_Fail_When_IdentityFieldExceedsMaxLength(string fieldName)
    {
        var tooLong = new string('A', 51);
        var cmd = fieldName switch
        {
            "MicrochipNumber" => new UpdatePetCommand(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, MicrochipNumber: tooLong),
            "PassportOrTagNumber" => new UpdatePetCommand(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, PassportOrTagNumber: tooLong),
            "SpecialProtocolNumber" => new UpdatePetCommand(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, SpecialProtocolNumber: tooLong),
            _ => throw new InvalidOperationException()
        };

        var result = _updateValidator.Validate(cmd);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Create_And_Update_Should_Reject_Birth_Date_Together_With_Approximate_Age()
    {
        var birth = new DateOnly(2024, 1, 1);

        _createValidator.Validate(new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, BirthDate: birth, ApproximateAgeMonths: 12))
            .Errors.Should().Contain(e => e.PropertyName == nameof(CreatePetCommand.ApproximateAgeMonths));
        _updateValidator.Validate(new UpdatePetCommand(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, BirthDate: birth, ApproximateAgeMonths: 12))
            .Errors.Should().Contain(e => e.PropertyName == nameof(UpdatePetCommand.ApproximateAgeMonths));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(Pet.MaxApproximateAgeMonths, true)]
    [InlineData(Pet.MaxApproximateAgeMonths + 1, false)]
    public void Create_Should_Check_Approximate_Age_Range(int months, bool valid)
    {
        _createValidator.Validate(new CreatePetCommand(Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, ApproximateAgeMonths: months))
            .IsValid.Should().Be(valid);
    }
}
