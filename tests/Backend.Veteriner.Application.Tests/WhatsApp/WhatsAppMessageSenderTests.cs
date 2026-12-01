using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.WhatsApp;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Backend.Veteriner.Application.Tests.WhatsApp;

/// <summary>ADR-057 K5–K6: tek iletinin gönderimi ve Meta hatasının iletiye / bağlantıya yazılması.</summary>
public sealed class WhatsAppMessageSenderTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly Mock<IWhatsAppCloudApi> _api = new();
    private readonly Mock<IReadRepository<WhatsAppMessage>> _messages = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly StubSource _source = new();
    private readonly List<string> _recentRecipients = [];

    public WhatsAppMessageSenderTests()
    {
        _messages.Setup(m => m.ListAsync(It.IsAny<ISpecification<WhatsAppMessage, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _recentRecipients.ToList());
        _messages.Setup(m => m.FirstOrDefaultAsync(It.IsAny<ISpecification<WhatsAppMessage, DateTime?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Now.AddHours(-20));
    }

    private WhatsAppMessageSender Sender() => new(
        _api.Object, new WhatsAppCredentials([_source]), _messages.Object, _uow.Object, new FakeTimeProvider(new DateTimeOffset(Now)));

    private static WhatsAppConnection Connection(int? limit = null)
    {
        var c = WhatsAppConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "randevu_x", "asi_x", Now);
        c.Connect(WhatsAppConnectionMethod.ClinicOwnedToken, "111", "222", "korunmus", "abcd", "gizli", Guid.NewGuid(), Now);
        c.RecordVerification(true, "ok", null, null, null, limit, Now);
        c.UpdateSettings(true, true, "randevu_x", "asi_x", "tr", Guid.NewGuid(), Now);
        return c;
    }

    private static WhatsAppMessage Message(string phone = "905321112233", DateTime? expires = null) => WhatsAppMessage.Create(
        Guid.NewGuid(), Guid.NewGuid(), WhatsAppMessageKind.AppointmentReminder, Guid.NewGuid(), Guid.NewGuid(), phone,
        "randevu_x", "tr", "[\"Pamuk\",\"02.12.2026 10:30\",\"Klinik\",\"0212\"]", $"wa:{Guid.NewGuid():N}", expires ?? Now.AddDays(1), null, Now);

    private void ApiReturns(WhatsAppApiResult<string> result)
        => _api.Setup(a => a.SendTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<WhatsAppTemplateMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void ApiFails(int status, int code) => ApiReturns(WhatsAppApiResult<string>.Failure(WhatsAppErrorCatalog.Map(status, code, null)));

    [Fact]
    public async Task Success_Marks_Accepted_And_Saves_Sending_State_Before_The_Request()
    {
        var saves = 0;
        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).Callback(() => saves++).ReturnsAsync(1);
        WhatsAppTemplateMessage? sent = null;
        _api.Setup(a => a.SendTemplateAsync("belirtec", "111", It.IsAny<WhatsAppTemplateMessage>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, WhatsAppTemplateMessage, CancellationToken>((_, _, m, _) => sent = m)
            .ReturnsAsync(() => { saves.Should().Be(1, "gönderiliyor durumu istekten önce kaydedilir"); return WhatsAppApiResult<string>.Success("wamid.1"); });
        var message = Message();

        await Sender().SendAsync(Connection(), message, CancellationToken.None);

        message.Status.Should().Be(WhatsAppMessageStatus.Accepted);
        message.ProviderMessageId.Should().Be("wamid.1");
        sent!.RecipientPhone.Should().Be("905321112233");
        sent.BodyParameters.Should().Equal("Pamuk", "02.12.2026 10:30", "Klinik", "0212");
    }

    [Fact]
    public async Task Transient_Error_Queues_Retry()
    {
        ApiFails(500, 131000);
        var message = Message();

        await Sender().SendAsync(Connection(), message, CancellationToken.None);

        message.Status.Should().Be(WhatsAppMessageStatus.Pending);
        message.NextAttemptAtUtc.Should().BeAfter(Now);
        message.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Authorization_Error_Requires_Reconnection()
    {
        ApiFails(401, 190);
        var connection = Connection();
        var message = Message();

        await Sender().SendAsync(connection, message, CancellationToken.None);

        connection.Status.Should().Be(WhatsAppConnectionStatus.ReauthorizationRequired);
        connection.CanSendReminders.Should().BeFalse();
        message.Status.Should().Be(WhatsAppMessageStatus.Pending, "bağlantı düzelince süresi geçmediyse gider");
    }

    [Fact]
    public async Task Payment_Problem_Blocks_Sending_For_The_Clinic()
    {
        ApiFails(400, 131042);
        var connection = Connection();

        await Sender().SendAsync(connection, Message(), CancellationToken.None);

        connection.SendingBlockedReason.Should().Contain("ödeme yöntemi");
        connection.CanSendReminders.Should().BeFalse();
    }

    [Theory]
    [InlineData(131026)]
    [InlineData(132001)]
    [InlineData(100)]
    public async Task Recipient_Template_Or_Invalid_Request_Fails_Only_The_Message(int code)
    {
        ApiFails(400, code);
        var connection = Connection();
        var message = Message();

        await Sender().SendAsync(connection, message, CancellationToken.None);

        message.Status.Should().Be(WhatsAppMessageStatus.Failed);
        message.LastErrorCode.Should().Be(code.ToString(System.Globalization.CultureInfo.InvariantCulture));
        connection.CanSendReminders.Should().BeTrue();
    }

    [Fact]
    public async Task Expired_Message_Is_Skipped_Without_Request()
    {
        var message = Message(expires: Now.AddMinutes(-1));

        await Sender().SendAsync(Connection(), message, CancellationToken.None);

        message.Status.Should().Be(WhatsAppMessageStatus.Skipped);
        _api.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Message_Without_Number_Is_Skipped_Without_Request()
    {
        var message = Message(phone: string.Empty);

        await Sender().SendAsync(Connection(), message, CancellationToken.None);

        message.Status.Should().Be(WhatsAppMessageStatus.Skipped);
        _api.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Daily_Recipient_Limit_Defers_New_Recipient_But_Not_Known_One()
    {
        _recentRecipients.Add("905000000001");
        ApiReturns(WhatsAppApiResult<string>.Success("wamid.2"));
        var connection = Connection(limit: 1);

        var newcomer = Message();
        await Sender().SendAsync(connection, newcomer, CancellationToken.None);
        newcomer.Status.Should().Be(WhatsAppMessageStatus.Pending);
        newcomer.NextAttemptAtUtc.Should().Be(Now.AddHours(4), "en eski kabulün 24 saat sonrası");
        newcomer.Attempts.Should().Be(0);
        newcomer.LastErrorMessage.Should().Contain("24 saatlik sınırı");

        var known = Message(phone: "905000000001");
        await Sender().SendAsync(connection, known, CancellationToken.None);
        known.Status.Should().Be(WhatsAppMessageStatus.Accepted, "son 24 saatte ulaşılan kişi sınırı artırmaz");
    }

    [Fact]
    public async Task Unreadable_Token_Requires_Reconnection_Without_Request()
    {
        _source.Token = null;
        var connection = Connection();

        await Sender().SendAsync(connection, Message(), CancellationToken.None);

        connection.Status.Should().Be(WhatsAppConnectionStatus.ReauthorizationRequired);
        _api.VerifyNoOtherCalls();
    }

    private sealed class StubSource : IWhatsAppCredentialSource
    {
        public string? Token { get; set; } = "belirtec";

        public WhatsAppConnectionMethod Method => WhatsAppConnectionMethod.ClinicOwnedToken;

        public string? AccessToken(WhatsAppConnection connection) => Token;

        public string? WebhookSecret(WhatsAppConnection connection) => "gizli";
    }
}
