using AwesomeAssertions;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Domain.Tests.Tenants;

public sealed class TenantClosureAndDeletionTests
{
    private const string Reason = "Sözleşme feshi, e-posta ile bildirildi";
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Close_Should_Deactivate_And_RecordWhoWhenWhy()
    {
        var tenant = new Tenant("Pati Klinik", Now.AddYears(-1));
        var admin = Guid.NewGuid();

        var result = tenant.Close(admin, $"  {Reason}  ", Now);

        result.IsSuccess.Should().BeTrue();
        tenant.IsActive.Should().BeFalse();
        tenant.ClosedAtUtc.Should().Be(Now);
        tenant.ClosedByUserId.Should().Be(admin);
        tenant.ClosedReason.Should().Be(Reason);
    }

    [Fact]
    public void Close_Should_Reject_AlreadyClosed_And_PlatformTenant()
    {
        var tenant = new Tenant("Pati Klinik", Now);
        tenant.Close(null, Reason, Now);

        tenant.Close(null, Reason, Now).Error.Code.Should().Be("Tenants.AlreadyClosed");
        new Tenant(Tenant.PlatformTenantName, Now).Close(null, Reason, Now).Error.Code.Should().Be("Tenants.Protected");
    }

    [Fact]
    public void Close_Should_Accept_LegacyInactiveTenantWithoutClosureTime()
    {
        var tenant = new Tenant("Pati Klinik", Now);
        tenant.Deactivate();

        tenant.Close(null, Reason, Now).IsSuccess.Should().BeTrue();
        tenant.ClosedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Reopen_Should_Activate_And_ClearClosure()
    {
        var tenant = new Tenant("Pati Klinik", Now);
        tenant.Close(Guid.NewGuid(), Reason, Now);

        tenant.Reopen().IsSuccess.Should().BeTrue();

        tenant.IsActive.Should().BeTrue();
        tenant.ClosedAtUtc.Should().BeNull();
        tenant.ClosedByUserId.Should().BeNull();
        tenant.ClosedReason.Should().BeNull();
        tenant.Reopen().Error.Code.Should().Be("Tenants.NotClosed");
    }

    [Theory]
    [InlineData("Pati Klinik", "  Pati Klinik ", true)]
    [InlineData("Pati Klinik", "pati klinik", false)]
    [InlineData("Işık Veteriner", "Isik Veteriner", false)]
    [InlineData("Işık Veteriner", "Işık Veteriner", true)]
    [InlineData("Pati Klinik", "", false)]
    public void NameConfirmed_Should_RequireExactName(string name, string typed, bool expected)
        => TenantDeletionPolicy.NameConfirmed(name, typed).Should().Be(expected);

    [Fact]
    public void NameConfirmed_Should_IgnoreUnicodeComposition()
    {
        var composed = "Şükrü Klinik".Normalize(System.Text.NormalizationForm.FormC);
        var decomposed = composed.Normalize(System.Text.NormalizationForm.FormD);

        TenantDeletionPolicy.NameConfirmed(composed, decomposed).Should().BeTrue();
    }

    [Fact]
    public void Evaluate_Should_ListAllBlockers_ForOpenTenantWithActivity()
    {
        var result = TenantDeletionPolicy.Evaluate(
            new TenantDeletionFacts("Pati Klinik", ClosedAtUtc: null, LastActivityAtUtc: Now.AddDays(-2), HasOpenRequest: true), Now);

        result.IsEligible.Should().BeFalse();
        result.Blockers.Should().BeEquivalentTo(
        [
            TenantDeletionBlocker.NotClosed, TenantDeletionBlocker.RecentActivity, TenantDeletionBlocker.RequestAlreadyOpen,
        ]);
    }

    [Fact]
    public void Evaluate_Should_Block_Until30DaysAfterClosure_AndReportEarliestTime()
    {
        var closedAt = Now.AddDays(-29);

        var result = TenantDeletionPolicy.Evaluate(new TenantDeletionFacts("Pati Klinik", closedAt, null, false), Now);

        result.Blockers.Should().Equal(TenantDeletionBlocker.ClosedTooRecently);
        result.EarliestRequestAtUtc.Should().Be(closedAt.AddDays(30));
    }

    [Fact]
    public void Evaluate_Should_Allow_AfterClosureWindow_WithoutRecentActivity()
    {
        var facts = new TenantDeletionFacts("Pati Klinik", Now.AddDays(-30), LastActivityAtUtc: Now.AddDays(-31), HasOpenRequest: false);

        TenantDeletionPolicy.Evaluate(facts, Now).IsEligible.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_Should_Block_ActivityInsideLast30Days()
    {
        var facts = new TenantDeletionFacts("Pati Klinik", Now.AddDays(-60), LastActivityAtUtc: Now.AddDays(-29), HasOpenRequest: false);

        TenantDeletionPolicy.Evaluate(facts, Now).Blockers.Should().Equal(TenantDeletionBlocker.RecentActivity);
    }

    [Fact]
    public void Evaluate_Should_Protect_PlatformTenant()
        => TenantDeletionPolicy.Evaluate(new TenantDeletionFacts("Platform", Now.AddDays(-90), null, false), Now)
            .Blockers.Should().Equal(TenantDeletionBlocker.Protected);

    [Fact]
    public void DecideApproval_Should_Allow_SecondAdmin_Immediately()
    {
        var decision = TenantDeletionPolicy.DecideApproval(Guid.NewGuid(), Now, Guid.NewGuid(), activePlatformAdminCount: 2, Now);

        decision.CanApprove.Should().BeTrue();
        decision.Mode.Should().Be(TenantDeletionApprovalMode.SecondAdmin);
    }

    [Fact]
    public void DecideApproval_Should_Require_SecondAdmin_WhenOneExists()
    {
        var requester = Guid.NewGuid();

        var decision = TenantDeletionPolicy.DecideApproval(requester, Now.AddDays(-30), requester, activePlatformAdminCount: 2, Now);

        decision.CanApprove.Should().BeFalse();
        decision.Blocker.Should().Be(TenantDeletionApprovalBlocker.SecondApproverRequired);
    }

    [Fact]
    public void DecideApproval_Should_Let_SoleAdmin_ApproveOnlyAfterWait()
    {
        var requester = Guid.NewGuid();

        var early = TenantDeletionPolicy.DecideApproval(requester, Now.AddDays(-6), requester, activePlatformAdminCount: 1, Now);
        var late = TenantDeletionPolicy.DecideApproval(requester, Now.AddDays(-7), requester, activePlatformAdminCount: 1, Now);

        early.CanApprove.Should().BeFalse();
        early.Blocker.Should().Be(TenantDeletionApprovalBlocker.ApprovalTooEarly);
        early.EarliestAtUtc.Should().Be(Now.AddDays(1));
        late.CanApprove.Should().BeTrue();
        late.Mode.Should().Be(TenantDeletionApprovalMode.SoleAdminAfterWait);
    }

    [Fact]
    public void Request_Should_FollowApproveBackupComplete_AndExpireApproval()
    {
        var request = NewRequest();
        request.IsOpenAt(Now).Should().BeTrue();

        request.Complete(Guid.NewGuid(), "Yönetici", 10, Now).Error.Code.Should().Be("Tenants.DeletionRequestNotApproved");
        request.Approve(Guid.NewGuid(), "İkinci Yönetici", TenantDeletionApprovalMode.SecondAdmin, Now).IsSuccess.Should().BeTrue();
        request.Approve(Guid.NewGuid(), "Yine", TenantDeletionApprovalMode.SecondAdmin, Now).Error.Code
            .Should().Be("Tenants.DeletionRequestNotPending");

        request.ApprovalExpiresAtUtc.Should().Be(Now.AddDays(30));
        request.IsOpenAt(Now.AddDays(29)).Should().BeTrue();
        request.IsOpenAt(Now.AddDays(30)).Should().BeFalse();

        request.Complete(Guid.NewGuid(), "Yönetici", 10, Now).Error.Code.Should().Be("Tenants.DeletionRequestNotApproved");
        request.RecordBackup("/var/backups/x", Now).IsSuccess.Should().BeTrue();
        request.Complete(Guid.NewGuid(), "Yönetici", 10, Now).IsSuccess.Should().BeTrue();

        request.Status.Should().Be(TenantDeletionRequestStatus.Completed);
        request.DeletedRowCount.Should().Be(10);
        request.IsOpenAt(Now).Should().BeFalse();
        request.Cancel(null, "Yönetici", Reason, Now).Error.Code.Should().Be("Tenants.DeletionRequestClosed");
    }

    [Fact]
    public void Cancel_Should_ClosePendingOrApprovedRequest()
    {
        var pending = NewRequest();
        var approved = NewRequest();
        approved.Approve(Guid.NewGuid(), "İkinci", TenantDeletionApprovalMode.SecondAdmin, Now);

        pending.Cancel(Guid.NewGuid(), "Yönetici", Reason, Now).IsSuccess.Should().BeTrue();
        approved.Cancel(Guid.NewGuid(), "Yönetici", Reason, Now).IsSuccess.Should().BeTrue();

        pending.Status.Should().Be(TenantDeletionRequestStatus.Cancelled);
        approved.Status.Should().Be(TenantDeletionRequestStatus.Cancelled);
        approved.CancelReason.Should().Be(Reason);
        pending.Cancel(null, "Yönetici", Reason, Now).Error.Code.Should().Be("Tenants.DeletionRequestClosed");
    }

    [Fact]
    public void Request_Should_Reject_ShortReason()
    {
        var act = () => new TenantDeletionRequest(Guid.NewGuid(), "Pati", Now, "kısa", Guid.NewGuid(), "Yönetici", Now);

        act.Should().Throw<ArgumentException>();
    }

    private static TenantDeletionRequest NewRequest()
        => new(Guid.NewGuid(), "Pati Klinik", Now.AddDays(-40), Reason, Guid.NewGuid(), "Kurucu Yönetici", Now);
}
