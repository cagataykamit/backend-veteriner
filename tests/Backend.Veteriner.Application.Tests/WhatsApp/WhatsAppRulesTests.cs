using System.Text;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.WhatsApp;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.WhatsApp;

/// <summary>ADR-057: Meta hata sınıfı (Türkçe mesajın tek yeri), webhook imzası ve gövdesi, alıcı numarası, şablon parametreleri.</summary>
public sealed class WhatsAppRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(400, 131026, WhatsAppErrorKind.RecipientUnreachable)]
    [InlineData(400, 131030, WhatsAppErrorKind.RecipientUnreachable)]
    [InlineData(400, 132001, WhatsAppErrorKind.Template)]
    [InlineData(400, 132000, WhatsAppErrorKind.Template)]
    [InlineData(400, 131042, WhatsAppErrorKind.AccountBlocked)]
    [InlineData(400, 131031, WhatsAppErrorKind.AccountBlocked)]
    [InlineData(429, 130429, WhatsAppErrorKind.RateLimited)]
    [InlineData(400, 131048, WhatsAppErrorKind.RateLimited)]
    [InlineData(400, 131056, WhatsAppErrorKind.RateLimited)]
    [InlineData(401, 190, WhatsAppErrorKind.Authorization)]
    [InlineData(403, 10, WhatsAppErrorKind.Authorization)]
    [InlineData(400, 200, WhatsAppErrorKind.Authorization)]
    [InlineData(500, 131000, WhatsAppErrorKind.Transient)]
    [InlineData(503, null, WhatsAppErrorKind.Transient)]
    [InlineData(400, 100, WhatsAppErrorKind.InvalidRequest)]
    public void Error_Catalog_Classifies_Meta_Codes(int status, int? code, WhatsAppErrorKind expected)
    {
        var error = WhatsAppErrorCatalog.Map(status, code, "Meta metni");

        error.Kind.Should().Be(expected);
        error.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Error_Catalog_Explains_Payment_And_Quality_In_Turkish()
    {
        WhatsAppErrorCatalog.Map(400, 131042, null).Message.Should().Contain("ödeme yöntemi");
        WhatsAppErrorCatalog.Map(400, 131048, null).RetryAfter.Should().Be(TimeSpan.FromHours(1));
        WhatsAppErrorCatalog.Map(400, 999999, "Unknown thing").Message.Should().Contain("Unknown thing");
    }

    [Fact]
    public void Webhook_Signature_Is_Hmac_Sha256_Of_Raw_Body()
    {
        var body = Encoding.UTF8.GetBytes("{\"entry\":[]}");
        var header = WhatsAppWebhookSignature.Compute("gizli", body);

        WhatsAppWebhookSignature.IsValid("gizli", body, header).Should().BeTrue();
        WhatsAppWebhookSignature.IsValid("baska", body, header).Should().BeFalse();
        WhatsAppWebhookSignature.IsValid("gizli", Encoding.UTF8.GetBytes("{\"entry\":[1]}"), header).Should().BeFalse();
        WhatsAppWebhookSignature.IsValid("gizli", body, null).Should().BeFalse();
        WhatsAppWebhookSignature.IsValid("gizli", body, "sha256=zz").Should().BeFalse();
    }

    [Fact]
    public void Webhook_Payload_Yields_Statuses_Of_This_Number_Only()
    {
        var json = """
        {"object":"whatsapp_business_account","entry":[{"id":"WABA","changes":[
          {"field":"messages","value":{"metadata":{"phone_number_id":"111"},"statuses":[
            {"id":"wamid.A","status":"delivered","timestamp":"1764579600","recipient_id":"905321112233"},
            {"id":"wamid.B","status":"failed","timestamp":"1764579600","errors":[{"code":131026,"title":"Message undeliverable"}]},
            {"id":"wamid.C","status":"deleted","timestamp":"1764579600"}]}},
          {"field":"messages","value":{"metadata":{"phone_number_id":"999"},"statuses":[{"id":"wamid.X","status":"read","timestamp":"1764579600"}]}},
          {"field":"messages","value":{"metadata":{"phone_number_id":"111"},"messages":[{"from":"905321112233","type":"text"}]}}
        ]}]}
        """;

        var statuses = WhatsAppWebhookPayload.Statuses(Encoding.UTF8.GetBytes(json), "111", Now);

        statuses.Select(s => s.ProviderMessageId).Should().Equal("wamid.A", "wamid.B");
        statuses[0].Status.Should().Be(WhatsAppMessageStatus.Delivered);
        statuses[0].AtUtc.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1764579600).UtcDateTime);
        statuses[1].ErrorCode.Should().Be(131026);
    }

    [Fact]
    public void Webhook_Payload_Tolerates_Garbage()
        => WhatsAppWebhookPayload.Statuses(Encoding.UTF8.GetBytes("bozuk"), "111", Now).Should().BeEmpty();

    [Theory]
    [InlineData("0532 111 22 33", "905321112233")]
    [InlineData("+90 532 111 22 33", "905321112233")]
    [InlineData("5321112233", "905321112233")]
    [InlineData("+1 555 012 3456", "15550123456")]
    [InlineData("0044 20 7946 0000", "442079460000")]
    [InlineData("0212 111 22 33", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    public void Recipient_Number_Is_Digits_With_Country_Code(string input, string? expected)
        => WhatsAppRecipient.Normalize(input).Should().Be(expected);

    [Fact]
    public void Template_Parameters_Carry_Minimum_Data_And_No_Line_Breaks()
    {
        var parameters = WhatsAppTemplateCatalog.AppointmentParameters("Pamuk\n Tarçın", "02.12.2026 10:30", "  Merkez   Pati  ", "0212 000 00 00");

        parameters.Should().Equal("Pamuk Tarçın", "02.12.2026 10:30", "Merkez Pati", "0212 000 00 00");
        WhatsAppTemplateCatalog.AppointmentParameters("", "x", "y", "z")[0].Should().Be("-", "Meta boş parametreyi reddeder");
        WhatsAppTemplateCatalog.Deserialize(WhatsAppTemplateCatalog.Serialize(parameters)).Should().Equal(parameters);
    }

    [Fact]
    public void Template_Bodies_Use_Four_Parameters_And_Do_Not_Start_Or_End_With_One()
    {
        foreach (var body in new[] { WhatsAppTemplateCatalog.AppointmentBody, WhatsAppTemplateCatalog.VaccinationBody })
        {
            for (var i = 1; i <= 4; i++)
                body.Should().Contain($"{{{{{i}}}}}");
            body.Should().NotContain("{{5}}");
            body.TrimStart().Should().NotStartWith("{{");
            body.TrimEnd().Should().NotEndWith("}}");
            body.Should().NotContain("}}{{").And.NotContain("}} {{");
        }

        WhatsAppTemplateCatalog.AppointmentExample.Should().HaveCount(4);
        WhatsAppTemplateCatalog.VaccinationExample.Should().HaveCount(4);
    }

    [Fact]
    public void Template_Bodies_Give_Clinic_Phone_And_End_With_Opt_Out_Line()
    {
        WhatsAppTemplateCatalog.AppointmentBody.Should().Contain("Değişiklik için kliniği arayın: {{4}}");
        WhatsAppTemplateCatalog.AppointmentBody.Should().EndWith("Almak istemiyorsanız İPTAL yazın.");
        WhatsAppTemplateCatalog.VaccinationBody.Should().EndWith("Almak istemiyorsanız İPTAL yazın.");
        WhatsAppStopWords.IsStopRequest("İPTAL").Should().BeTrue("şablonun söylediği kelime kuralı karşılamalı");
    }

    [Theory]
    [InlineData("İPTAL", true)]
    [InlineData("iptal", true)]
    [InlineData("IPTAL", true)]
    [InlineData("ıptal", true)]
    [InlineData("İptal.", true)]
    [InlineData("  iptal!! ", true)]
    [InlineData("İPTAL", true)]
    [InlineData("DUR", true)]
    [InlineData("Dur 🙏", true)]
    [InlineData("dur.", true)]
    [InlineData("Randevuyu iptal edin", false)]
    [InlineData("durum nedir", false)]
    [InlineData("iptal iptal", false)]
    [InlineData("Tamam", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Stop_Request_Is_The_Whole_Message_Ignoring_Case_Turkish_I_And_Punctuation(string? text, bool expected)
        => WhatsAppStopWords.IsStopRequest(text).Should().Be(expected);

    [Fact]
    public void Webhook_Payload_Yields_Inbound_Messages_With_Text_Of_This_Number_Only()
    {
        const string json = """
            {"object":"whatsapp_business_account","entry":[{"id":"222","changes":[
              {"field":"messages","value":{"metadata":{"phone_number_id":"111"},
                "messages":[
                  {"from":"905321112233","id":"wamid.in1","timestamp":"1764579600","type":"text","text":{"body":"İPTAL"}},
                  {"from":"905321112233","id":"wamid.in2","timestamp":"1764579601","type":"button","button":{"text":"Dur","payload":"x"}},
                  {"from":"905321112233","id":"wamid.in3","timestamp":"1764579602","type":"image","image":{"id":"m1"}},
                  {"id":"wamid.nofrom","type":"text","text":{"body":"İPTAL"}}]}},
              {"field":"messages","value":{"metadata":{"phone_number_id":"999"},
                "messages":[{"from":"905329999999","id":"wamid.other","type":"text","text":{"body":"İPTAL"}}]}}]}]}
            """;

        var content = WhatsAppWebhookPayload.Parse(Encoding.UTF8.GetBytes(json), "111", Now);

        content.Statuses.Should().BeEmpty();
        content.Messages.Select(m => (m.ProviderMessageId, m.Type, m.Text)).Should().Equal(
            ("wamid.in1", "text", "İPTAL"),
            ("wamid.in2", "button", "Dur"),
            ("wamid.in3", "image", (string?)null));
        content.Messages[0].From.Should().Be("905321112233");
        content.Messages[0].AtUtc.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1764579600).UtcDateTime);
    }
}
