using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Messaging;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Auth;

/// <summary>ADR-060: ortak mesaj sırasını klinikteki her hazır rol görür ve yanıtlar; görev adı hasta sahibine rolden gösterilir.</summary>
public sealed class MessagesPermissionBindingsTests
{
    [Theory]
    [InlineData("Admin")]
    [InlineData("Owner")]
    [InlineData("ClinicAdmin")]
    [InlineData("Veteriner")]
    [InlineData("Sekreter")]
    public void Every_Clinic_Role_Should_Read_And_Reply(string role)
        => RolePermissionBindings.Map[role].Should().Contain([PermissionCatalog.Messages.Read, PermissionCatalog.Messages.Reply]);

    [Theory]
    [InlineData(PermissionCatalog.Messages.Read)]
    [InlineData(PermissionCatalog.Messages.Reply)]
    public void Catalog_Should_Define_Message_Permissions(string code)
        => PermissionCatalog.All.Single(p => p.Code == code).Group.Should().Be("Messages");

    [Fact]
    public void Veterinarian_Title_Should_Win_Over_Management_Roles()
    {
        MessagingStaffTitles.Resolve(["Owner", "Veteriner"]).Should().Be("Hekim");
        MessagingStaffTitles.Resolve(["Sekreter"]).Should().Be("Sekreter");
        MessagingStaffTitles.Resolve(["Özel Rol"]).Should().BeNull();
    }
}
