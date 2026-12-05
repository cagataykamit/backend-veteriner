using Backend.Veteriner.Domain.Users;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Users;

/// <summary>Hekim kimlik bilgileri (unvan, diploma no, oda sicil no): çıktıların imza alanı.</summary>
public sealed class UserProfessionalIdentityTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private static User NewUser() => new("hekim@example.com", "hash", Now);

    [Fact]
    public void Set_trims_and_stores_all_three()
    {
        var user = NewUser();

        var result = user.SetProfessionalIdentity("  Vet. Hek. ", " 12345 ", " ANK-0456 ", Now);

        result.IsSuccess.Should().BeTrue();
        user.ProfessionalTitle.Should().Be("Vet. Hek.");
        user.DiplomaNumber.Should().Be("12345");
        user.ChamberRegistrationNumber.Should().Be("ANK-0456");
        user.UpdatedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Blank_values_clear_fields()
    {
        var user = NewUser();
        user.SetProfessionalIdentity("Vet. Hek.", "12345", "ANK-0456", Now);

        user.SetProfessionalIdentity(" ", null, "", Now).IsSuccess.Should().BeTrue();

        user.ProfessionalTitle.Should().BeNull();
        user.DiplomaNumber.Should().BeNull();
        user.ChamberRegistrationNumber.Should().BeNull();
    }

    [Theory]
    [InlineData(User.MaxProfessionalTitleLength + 1, 1, 1)]
    [InlineData(1, User.MaxProfessionalNumberLength + 1, 1)]
    [InlineData(1, 1, User.MaxProfessionalNumberLength + 1)]
    public void Too_long_value_fails_and_keeps_previous(int titleLength, int diplomaLength, int chamberLength)
    {
        var user = NewUser();
        user.SetProfessionalIdentity("Vet. Hek.", "12345", "ANK-0456", Now);

        var result = user.SetProfessionalIdentity(
            new string('a', titleLength), new string('1', diplomaLength), new string('2', chamberLength), Now);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Users.Validation");
        user.ProfessionalTitle.Should().Be("Vet. Hek.");
        user.DiplomaNumber.Should().Be("12345");
        user.ChamberRegistrationNumber.Should().Be("ANK-0456");
    }
}
