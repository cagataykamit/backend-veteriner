using Backend.Veteriner.Domain.WhatsApp;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.WhatsApp;

/// <summary>ADR-057: ileti yaşamı — yeniden deneme, ileri giden teslim durumu, takılan gönderim, anonimleştirme.</summary>
public sealed class WhatsAppMessageTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static WhatsAppMessage New(DateTime? expires = null) => WhatsAppMessage.Create(
        Guid.NewGuid(), Guid.NewGuid(), WhatsAppMessageKind.AppointmentReminder, Guid.NewGuid(), Guid.NewGuid(), "905321112233",
        "vetinity_randevu_hatirlatma", "tr", "[\"Pamuk\"]", $"wa:test:{Guid.NewGuid():N}", expires, null, Now);

    [Fact]
    public void New_Message_Is_Pending_And_Due_Now()
    {
        var m = New();

        m.Status.Should().Be(WhatsAppMessageStatus.Pending);
        m.IsDue(Now).Should().BeTrue();
        m.Attempts.Should().Be(0);
    }

    [Fact]
    public void Retry_Backs_Off_And_Fails_After_Max_Attempts()
    {
        var m = New();
        for (var i = 1; i < WhatsAppMessage.MaxAttempts; i++)
        {
            m.BeginSending(Now).IsSuccess.Should().BeTrue();
            m.MarkRetry("131000", "geçici", Now);
            m.Status.Should().Be(WhatsAppMessageStatus.Pending);
            m.NextAttemptAtUtc.Should().BeAfter(Now);
            m.IsDue(Now).Should().BeFalse();
        }

        m.BeginSending(Now).IsSuccess.Should().BeTrue();
        m.MarkRetry("131000", "geçici", Now);

        m.Status.Should().Be(WhatsAppMessageStatus.Failed);
        m.Attempts.Should().Be(WhatsAppMessage.MaxAttempts);
        m.LastErrorCode.Should().Be("131000");
    }

    [Fact]
    public void Retry_Waits_At_Least_RetryAfter()
    {
        var m = New();
        m.BeginSending(Now);

        m.MarkRetry("131048", "kalite", Now, TimeSpan.FromHours(1));

        m.NextAttemptAtUtc.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public void Begin_Sending_Only_From_Pending()
    {
        var m = New();
        m.BeginSending(Now).IsSuccess.Should().BeTrue();

        m.BeginSending(Now).IsSuccess.Should().BeFalse("gönderiliyor durumundaki ileti ikinci kez gönderilmez");
    }

    [Fact]
    public void Delivery_Status_Moves_Forward_Only()
    {
        var m = New();
        m.BeginSending(Now);
        m.MarkAccepted("wamid.1", Now);

        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Read, Now.AddMinutes(2), null, null, Now).Should().BeTrue();
        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Delivered, Now.AddMinutes(1), null, null, Now).Should().BeFalse("teslim, okundu bilgisini geri almaz");
        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Sent, Now, null, null, Now).Should().BeFalse();

        m.Status.Should().Be(WhatsAppMessageStatus.Read);
        m.ReadAtUtc.Should().Be(Now.AddMinutes(2));
        m.DeliveredAtUtc.Should().Be(Now.AddMinutes(2), "okundu bildirimi teslimi de içerir");
    }

    [Fact]
    public void Failed_Does_Not_Override_Delivered()
    {
        var m = New();
        m.MarkAccepted("wamid.1", Now);
        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Delivered, Now, null, null, Now);

        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Failed, Now, "131026", "ulaşılamadı", Now).Should().BeFalse();

        m.Status.Should().Be(WhatsAppMessageStatus.Delivered);
    }

    [Fact]
    public void Failed_Webhook_Marks_Accepted_Message_Failed_With_Reason()
    {
        var m = New();
        m.MarkAccepted("wamid.1", Now);

        m.ApplyDeliveryStatus(WhatsAppMessageStatus.Failed, Now, "131026", "ulaşılamadı", Now).Should().BeTrue();

        m.Status.Should().Be(WhatsAppMessageStatus.Failed);
        m.LastErrorCode.Should().Be("131026");
        m.LastErrorMessage.Should().Be("ulaşılamadı");
    }

    [Fact]
    public void Defer_Does_Not_Consume_An_Attempt()
    {
        var m = New();

        m.Defer("sınır doldu", Now.AddHours(3), Now);

        m.Attempts.Should().Be(0);
        m.Status.Should().Be(WhatsAppMessageStatus.Pending);
        m.NextAttemptAtUtc.Should().Be(Now.AddHours(3));
    }

    [Fact]
    public void Expiry_Is_The_Reminded_Moment()
    {
        var m = New(expires: Now.AddHours(1));

        m.IsExpired(Now).Should().BeFalse();
        m.IsExpired(Now.AddHours(1)).Should().BeTrue();
    }

    [Fact]
    public void Anonymize_Removes_Number_And_Parameters()
    {
        var m = New();

        m.Anonymize(Now);

        m.RecipientPhone.Should().BeEmpty();
        m.ParametersJson.Should().Be("[]");
    }
}
