using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.Access;
using AwesomeAssertions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Reports.Access;

/// <summary>Süreç denetimi bulgu 64: para raporları kasa ve ödeme yetkisiyle hizalı.</summary>
public sealed class FinanceReportAccessTests
{
    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Owner", true)]
    [InlineData("ClinicAdmin", true)]
    [InlineData("Sekreter", true)]
    [InlineData("Veteriner", false)]
    public void Default_Roles_Should_Match_Cash_And_Payment_Permissions(string role, bool allowed)
    {
        var granted = RolePermissionBindings.Map[role];
        var checker = new Mock<ICurrentUserPermissionChecker>();
        checker.Setup(c => c.HasPermission(It.IsAny<string>())).Returns<string>(granted.Contains);

        FinanceReportAccess.IsAllowed(checker.Object).Should().Be(allowed);
        granted.Contains(PermissionCatalog.Payments.Read).Should().BeTrue("hekim Bugün ve hasta kartında ücret/ödeme özetini görmeye devam eder");
    }
}
