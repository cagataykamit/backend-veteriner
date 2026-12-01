using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Clients;

/// <summary>ADR-057 K7: müşteri başına WhatsApp hatırlatma izni (kim, ne zaman, kaynak) ve alıcı kuralı.</summary>
public sealed class ClientWhatsAppConsentTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();

    private static Client NewClient() => new(Guid.NewGuid(), "Ayşe Yılmaz", Now.AddDays(-3), "05321234567");

    private static readonly Func<Client, bool> Accepts = Client.AcceptsWhatsAppReminders.Compile();

    [Fact]
    public void New_Client_Starts_Without_Consent()
    {
        var client = NewClient();

        client.WhatsAppRemindersAllowed.Should().BeFalse();
        client.WhatsAppConsentSource.Should().BeNull();
        Accepts(client).Should().BeFalse();
    }

    [Fact]
    public void Granting_Records_Who_When_And_Source_Once()
    {
        var client = NewClient();

        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, UserId, Now).Should().BeTrue();
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.BulkDeclaration, Guid.NewGuid(), Now.AddHours(1))
            .Should().BeFalse("değer değişmiyorsa iz yazılmaz");

        client.WhatsAppRemindersAllowed.Should().BeTrue();
        client.WhatsAppConsentChangedAtUtc.Should().Be(Now);
        client.WhatsAppConsentChangedByUserId.Should().Be(UserId);
        client.WhatsAppConsentSource.Should().Be(WhatsAppConsentSource.Staff);
        Accepts(client).Should().BeTrue();
    }

    [Fact]
    public void Reply_Revokes_Without_User()
    {
        var client = NewClient();
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Portal, null, Now);

        client.SetWhatsAppConsent(false, WhatsAppConsentSource.Reply, null, Now.AddDays(1)).Should().BeTrue();

        client.WhatsAppRemindersAllowed.Should().BeFalse();
        client.WhatsAppConsentSource.Should().Be(WhatsAppConsentSource.Reply);
        client.WhatsAppConsentChangedByUserId.Should().BeNull();
        Accepts(client).Should().BeFalse();
    }

    [Fact]
    public void Reminders_Opt_Out_Wins_Over_Consent_On_Every_Channel()
    {
        var client = NewClient();
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, UserId, Now);

        client.ApplyContactPreferences(ContactChannel.WhatsApp, remindersOptedOut: true).IsSuccess.Should().BeTrue();

        client.WhatsAppRemindersAllowed.Should().BeTrue("izin kaydı korunur");
        Accepts(client).Should().BeFalse("\"Hatırlatma istemiyor\" her kanalda geçerlidir");
    }

    [Fact]
    public void Walk_In_Client_Cannot_Be_Granted()
        => Client.CreateWalkIn(Guid.NewGuid(), Now).SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, UserId, Now).Should().BeFalse();

    [Fact]
    public void Anonymization_Turns_Consent_Off_And_It_Cannot_Be_Granted_Again()
    {
        var client = NewClient();
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, UserId, Now);

        client.Anonymize(UserId, Now, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();

        client.WhatsAppRemindersAllowed.Should().BeFalse();
        client.SetWhatsAppConsent(true, WhatsAppConsentSource.Portal, null, Now).Should().BeFalse();
        Accepts(client).Should().BeFalse();
    }
}
