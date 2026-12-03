using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.OwnerPortal;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.OwnerPortal;

/// <summary>ADR-031 K3/K4: davet tek kullanımlık/süreli, uygunluk kuralı (KVKK Ret; hatırlatma istememek engellemez), bağ kapatma.</summary>
public sealed class OwnerPortalInviteTests
{
    private static readonly DateTime Now = new(2026, 10, 16, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid TenantId = Guid.NewGuid();

    private static OwnerPortalInvite NewInvite(DateTime? expires = null) => OwnerPortalInvite.CreatePending(
        TenantId, Guid.NewGuid(), Guid.NewGuid(), " Ayse@Example.com ", new string('h', 64), Guid.NewGuid(),
        expires ?? Now.AddDays(7), Now);

    [Fact]
    public void CreatePending_Should_Normalize_Email_And_Reject_Past_Expiry()
    {
        NewInvite().Email.Should().Be("ayse@example.com");

        var act = () => NewInvite(Now);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Accept_Should_Be_Single_Use()
    {
        var invite = NewInvite();
        var accountId = Guid.NewGuid();

        invite.Accept(accountId, Now.AddHours(1)).IsSuccess.Should().BeTrue();
        invite.Status.Should().Be(OwnerPortalInviteStatus.Accepted);
        invite.AcceptedOwnerAccountId.Should().Be(accountId);

        var second = invite.Accept(Guid.NewGuid(), Now.AddHours(2));
        second.IsSuccess.Should().BeFalse();
        second.Error.Code.Should().Be("Portal.Invites.NotFound");
    }

    [Fact]
    public void Expired_Invite_Should_Not_Be_Accepted()
    {
        var invite = NewInvite();

        invite.IsUsable(Now.AddDays(7)).Should().BeFalse();
        invite.Accept(Guid.NewGuid(), Now.AddDays(7)).Error.Code.Should().Be("Portal.Invites.NotFound");
    }

    [Fact]
    public void Revoke_Should_Only_Apply_To_Pending()
    {
        var invite = NewInvite();
        var userId = Guid.NewGuid();

        invite.Revoke(userId, Now).IsSuccess.Should().BeTrue();
        invite.RevokedByUserId.Should().Be(userId);
        invite.Revoke(userId, Now).Error.Code.Should().Be("OwnerPortal.InviteNotPending");
        invite.Accept(Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("iptal edilmiş davet kullanılamaz");
    }

    [Fact]
    public void Policy_Should_Allow_Client_With_Email_And_No_OptOut()
        => OwnerPortalInvitePolicy.CanInvite(new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com")).IsSuccess.Should().BeTrue();

    [Fact]
    public void Policy_Should_Reject_Client_Without_Email()
        => OwnerPortalInvitePolicy.CanInvite(new Client(TenantId, "Ayşe Yılmaz", Now)).Error.Code
            .Should().Be("OwnerPortal.ClientEmailMissing");

    [Fact]
    public void Policy_Should_Reject_Kvkk_Declined_Client()
    {
        var client = new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com");
        client.RecordKvkkConsent(KvkkConsentStatus.Declined, null, DateOnly.FromDateTime(Now), Guid.NewGuid(), null, null, Now);

        OwnerPortalInvitePolicy.CanInvite(client).Error.Code.Should().Be("OwnerPortal.ClientOptedOut");
    }

    [Fact]
    public void Policy_Should_Allow_Client_With_Reminders_Opted_Out()
    {
        // ADR-031 K4 eki (2026-11-01): davet işlemsel e-postadır; hatırlatma istememek daveti engellemez.
        var client = new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com");
        client.ApplyContactPreferences(null, remindersOptedOut: true);

        OwnerPortalInvitePolicy.CanInvite(client).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Policy_Should_Reject_WalkIn_Client()
        => OwnerPortalInvitePolicy.CanInvite(Client.CreateWalkIn(TenantId, Now)).Error.Code
            .Should().Be("OwnerPortal.ClientNotInvitable");

    /// <summary>Kullanıcı kuralı (2026-12-03): personelin gönderdiği davet yalnız bağlı müşteride kapanır.</summary>
    [Theory]
    [InlineData(true, "OwnerPortal.AlreadyLinked")]
    [InlineData(false, null)]
    public void Staff_Invite_Policy_Should_Only_Block_Linked_Client(bool hasActiveLink, string? expectedCode)
    {
        var result = OwnerPortalInvitePolicy.CanSendInvite(new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com"), hasActiveLink);

        if (expectedCode is null)
            result.IsSuccess.Should().BeTrue();
        else
            result.Error.Code.Should().Be(expectedCode);
    }

    /// <summary>Kullanıcı kuralı (2026-12-03): toplu davet yalnız hiç davet almamış, hiç bağlanmamış müşteriye gider.</summary>
    [Theory]
    [InlineData(true, "OwnerPortal.PreviouslyInvited")]
    [InlineData(false, null)]
    public void Bulk_Invite_Policy_Should_Skip_Client_With_Invite_Or_Link_History(bool hasHistory, string? expectedCode)
    {
        var result = OwnerPortalInvitePolicy.CanSendBulkInvite(new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com"), hasHistory);

        if (expectedCode is null)
            result.IsSuccess.Should().BeTrue();
        else
            result.Error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void Invite_Policies_Should_Apply_Client_Rule_First()
    {
        var client = new Client(TenantId, "Ayşe Yılmaz", Now, email: "a@b.com");
        client.RecordKvkkConsent(KvkkConsentStatus.Declined, null, DateOnly.FromDateTime(Now), Guid.NewGuid(), null, null, Now);

        OwnerPortalInvitePolicy.CanSendInvite(client, hasActiveLink: true).Error.Code.Should().Be("OwnerPortal.ClientOptedOut");
        OwnerPortalInvitePolicy.CanSendBulkInvite(client, hasInviteOrLinkHistory: true).Error.Code.Should().Be("OwnerPortal.ClientOptedOut");
    }

    [Fact]
    public void Link_Close_Should_Be_Once_And_Acknowledge_Should_Keep_First_Time()
    {
        var link = OwnerAccountClientLink.Create(Guid.NewGuid(), TenantId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);

        link.AcknowledgeDisclosure(Now.AddMinutes(1));
        link.AcknowledgeDisclosure(Now.AddMinutes(5));
        link.DisclosureAcknowledgedAtUtc.Should().Be(Now.AddMinutes(1));

        link.Close(Guid.NewGuid(), Now.AddHours(1)).IsSuccess.Should().BeTrue();
        link.IsActive.Should().BeFalse();
        link.Close(Guid.NewGuid(), Now.AddHours(2)).Error.Code.Should().Be("OwnerPortal.LinkAlreadyClosed");
    }
}
