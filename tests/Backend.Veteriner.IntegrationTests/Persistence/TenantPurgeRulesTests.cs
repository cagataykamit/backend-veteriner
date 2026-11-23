using System.Text;
using AwesomeAssertions;
using Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

namespace Backend.IntegrationTests.Persistence;

/// <summary>Kiracı kalıcı silme kararları (<see cref="TenantPurgeRules"/>); veritabanı gerekmez.</summary>
public sealed class TenantPurgeRulesTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public void DecideUser_OnlyThisTenant_Deletes()
    {
        var decision = TenantPurgeRules.DecideUser(new TenantPurgeUserFacts(UserId, 0, false));

        decision.Delete.Should().BeTrue();
        decision.KeepReason.Should().BeNull();
    }

    [Fact]
    public void DecideUser_OtherTenantMember_Keeps()
    {
        var decision = TenantPurgeRules.DecideUser(new TenantPurgeUserFacts(UserId, 1, false));

        decision.Delete.Should().BeFalse();
        decision.KeepReason.Should().Be(TenantPurgeRules.KeepReasonOtherTenant);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DecideUser_PlatformAdmin_Keeps(int otherTenants)
    {
        var decision = TenantPurgeRules.DecideUser(new TenantPurgeUserFacts(UserId, otherTenants, true));

        decision.Delete.Should().BeFalse();
        decision.KeepReason.Should().Be(TenantPurgeRules.KeepReasonPlatformAdmin);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ShouldDeleteOwnerAccount_OnlyWithoutOtherTenantLink(bool hasOtherTenantLink, bool expected)
        => TenantPurgeRules.ShouldDeleteOwnerAccount(hasOtherTenantLink).Should().Be(expected);

    [Theory]
    [InlineData("Platform", true)]
    [InlineData(" platform ", true)]
    [InlineData("Platform Klinik", false)]
    [InlineData("E-vet Test Klinigi 2", false)]
    public void IsProtectedTenant_RejectsOnlyPlatform(string name, bool expected)
        => TenantPurgeRules.IsProtectedTenant(name).Should().Be(expected);

    [Theory]
    [InlineData("Yağmur Veteriner Kliniği", "Yağmur Veteriner Kliniği", true)]
    [InlineData("Yağmur Veteriner Kliniği", "  Yağmur Veteriner Kliniği ", true)]
    [InlineData("Yağmur Veteriner Kliniği", "Yagmur Veteriner Klinigi", false)]
    [InlineData("Yağmur Veteriner Kliniği", "yağmur veteriner kliniği", false)]
    [InlineData("İzmir Pati", "Izmir Pati", false)]
    [InlineData("Yağmur Veteriner Kliniği", "Yağmur Veteriner", false)]
    [InlineData("Yağmur Veteriner Kliniği", "", false)]
    [InlineData("Yağmur Veteriner Kliniği", null, false)]
    public void ConfirmationMatches_RequiresExactName(string tenantName, string? confirmation, bool expected)
        => TenantPurgeRules.ConfirmationMatches(tenantName, Guid.NewGuid(), confirmation).Should().Be(expected);

    [Fact]
    public void ConfirmationMatches_IgnoresUnicodeNormalizationForm()
    {
        const string name = "Örnek Kliniği";

        TenantPurgeRules.ConfirmationMatches(name, Guid.NewGuid(), name.Normalize(NormalizationForm.FormD)).Should().BeTrue();
    }

    [Fact]
    public void ConfirmationMatches_TenantRowGone_RequiresTenantId()
    {
        var tenantId = Guid.NewGuid();

        TenantPurgeRules.ConfirmationMatches(null, tenantId, tenantId.ToString().ToUpperInvariant()).Should().BeTrue();
        TenantPurgeRules.ConfirmationMatches(null, tenantId, Guid.NewGuid().ToString()).Should().BeFalse();
        TenantPurgeRules.ConfirmationMatches(null, tenantId, "Eski Klinik").Should().BeFalse();
    }
}
