using Backend.Veteriner.Domain.WhatsApp;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.WhatsApp;

/// <summary>ADR-057: bağlantı — bağlanma, gönderim anahtarı, yetki kaybı, hesap engeli ve koparma.</summary>
public sealed class WhatsAppConnectionTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();

    private static WhatsAppConnection New() => WhatsAppConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "randevu_x", "asi_x", Now);

    private static WhatsAppConnection Connected(string phoneNumberId = "111")
    {
        var c = New();
        c.Connect(WhatsAppConnectionMethod.ClinicOwnedToken, phoneNumberId, "222", "korunmus-belirtec", "abcd", "korunmus-gizli", UserId, Now);
        return c;
    }

    [Fact]
    public void New_Connection_Has_Random_Webhook_Key_And_Token_And_Is_Not_Usable()
    {
        var a = New();
        var b = New();

        a.WebhookKey.Should().NotBe(b.WebhookKey);
        a.WebhookVerifyToken.Should().NotBe(a.WebhookKey);
        a.IsUsable.Should().BeFalse();
        a.CanSendReminders.Should().BeFalse();
    }

    [Fact]
    public void Connect_Starts_With_Sending_Off()
    {
        var c = Connected();

        c.Status.Should().Be(WhatsAppConnectionStatus.Connected);
        c.IsUsable.Should().BeTrue();
        c.SendingEnabled.Should().BeFalse("klinik şablonlar onaylanınca açar");
        c.AccessTokenLast4.Should().Be("abcd");
    }

    [Fact]
    public void Sending_Can_Be_Enabled_Only_When_Connected()
    {
        New().UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now).Error.Code.Should().Be("WhatsApp.NotConnected");

        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now).IsSuccess.Should().BeTrue();
        c.CanSendReminders.Should().BeTrue();
    }

    [Fact]
    public void Enabling_Sending_Requires_Current_OptIn_Declaration_Once()
    {
        var c = Connected();

        c.UpdateSettings(true, false, "randevu_x", "asi_x", "tr", UserId, Now).Error.Code
            .Should().Be(WhatsAppConnection.OptInDeclarationRequiredCode);
        c.SendingEnabled.Should().BeFalse();

        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now).IsSuccess.Should().BeTrue();
        c.OptInDeclaredByUserId.Should().Be(UserId);
        c.OptInDeclarationVersion.Should().Be(WhatsAppConnection.CurrentOptInDeclarationVersion);

        c.UpdateSettings(false, false, "randevu_x", "asi_x", "tr", UserId, Now).IsSuccess.Should().BeTrue();
        c.UpdateSettings(true, false, "randevu_x", "asi_x", "tr", UserId, Now).IsSuccess.Should().BeTrue("geçerli sürümdeki beyan yeniden istenmez");
        c.CanSendReminders.Should().BeTrue();
    }

    [Theory]
    [InlineData("Randevu")]
    [InlineData("randevu-hatirlatma")]
    [InlineData("randevu hatirlatma")]
    [InlineData("")]
    public void Template_Name_Must_Follow_Meta_Rule(string name)
        => Connected().UpdateSettings(false, true, name, "asi_x", "tr", UserId, Now).Error.Code.Should().Be("WhatsApp.Validation");

    [Fact]
    public void Changing_Number_Turns_Sending_Off_And_Resets_Webhook()
    {
        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now);
        c.MarkWebhookVerified(Now);

        c.Connect(WhatsAppConnectionMethod.ClinicOwnedToken, "999", "222", "yeni", "wxyz", null, UserId, Now);

        c.SendingEnabled.Should().BeFalse();
        c.WebhookVerifiedAtUtc.Should().BeNull();
        c.ProtectedAppSecret.Should().Be("korunmus-gizli", "gizli anahtar boş geçilince eskisi kalır");
    }

    [Fact]
    public void Same_Number_Keeps_Sending_On_When_Token_Is_Renewed()
    {
        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now);

        c.Connect(WhatsAppConnectionMethod.ClinicOwnedToken, "111", "222", "yeni", "wxyz", null, UserId, Now);

        c.SendingEnabled.Should().BeTrue();
        c.AccessTokenLast4.Should().Be("wxyz");
    }

    [Fact]
    public void Reauthorization_Removes_Token_And_Stops_Sending()
    {
        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now);

        c.RequireReauthorization("belirteç geçersiz", Now);

        c.Status.Should().Be(WhatsAppConnectionStatus.ReauthorizationRequired);
        c.ProtectedAccessToken.Should().BeNull();
        c.CanSendReminders.Should().BeFalse();
        c.SendingBlockedReason.Should().Be("belirteç geçersiz");
    }

    [Fact]
    public void Account_Block_Stops_Sending_Until_Successful_Verification()
    {
        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now);

        c.BlockSending("ödeme yöntemi", Now);
        c.CanSendReminders.Should().BeFalse();

        c.RecordVerification(true, "Bağlantı çalışıyor.", "+90 212", "Klinik", "GREEN", 250, Now);
        c.CanSendReminders.Should().BeTrue();
        c.DailyRecipientLimit.Should().Be(250);
    }

    [Fact]
    public void Disconnect_Removes_Secrets_And_Turns_Sending_Off()
    {
        var c = Connected();
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", UserId, Now);

        c.Disconnect(Now);

        c.Status.Should().Be(WhatsAppConnectionStatus.NotConnected);
        c.ProtectedAccessToken.Should().BeNull();
        c.ProtectedAppSecret.Should().BeNull();
        c.SendingEnabled.Should().BeFalse();
    }
}
