using Backend.Veteriner.Application.Auth;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Auth;

/// <summary>M1: gider kaydı, iptali ve gelir-gider raporu yönetici düzeyinde (Admin, Owner, ClinicAdmin); resepsiyon ve hekim görmez.</summary>
public sealed class ExpensesPermissionBindingsTests
{
    [Theory]
    [InlineData(PermissionCatalog.Expenses.Read)]
    [InlineData(PermissionCatalog.Expenses.Create)]
    [InlineData(PermissionCatalog.Expenses.Void)]
    public void Catalog_Should_Define_Expense_Permissions(string code)
        => PermissionCatalog.All.Single(p => p.Code == code).Group.Should().Be("Expenses");

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Owner", true)]
    [InlineData("ClinicAdmin", true)]
    [InlineData("Sekreter", false)]
    [InlineData("Veteriner", false)]
    public void Roles_Should_Record_Expenses_Only_At_Manager_Level(string role, bool granted)
    {
        var map = RolePermissionBindings.Map[role];

        map.Contains(PermissionCatalog.Expenses.Read).Should().Be(granted);
        map.Contains(PermissionCatalog.Expenses.Create).Should().Be(granted);
        map.Contains(PermissionCatalog.Expenses.Void).Should().Be(granted);
    }
}
