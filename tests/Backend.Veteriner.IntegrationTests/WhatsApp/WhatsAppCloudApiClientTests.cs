using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Infrastructure.WhatsApp;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.IntegrationTests.WhatsApp;

/// <summary>
/// Graph API istemcisi sahte HTTP sunucusuna karşı (ADR-057): Bearer belirteç, sürümlü adres, şablon iletisi gövdesi, numara ve hesap
/// eşleşmesi, kademe sınırı, şablon listesi sayfalaması, şablon oluşturma ve Meta hata gövdesinin sınıflanması.
/// </summary>
public sealed class WhatsAppCloudApiClientTests
{
    private const string Token = "EAAG-test";
    private readonly FakeGraph _server = new();

    private WhatsAppCloudApiClient Client() => new(
        new StubHttpClientFactory(_server),
        Options.Create(new WhatsAppOptions { GraphBaseUrl = "https://graph.test", GraphApiVersion = "v23.0" }),
        NullLogger<WhatsAppCloudApiClient>.Instance);

    [Fact]
    public async Task Send_Template_Posts_Body_Parameters_With_Bearer_Token()
    {
        _server.On("POST", "/v23.0/111/messages", HttpStatusCode.OK, """{"messaging_product":"whatsapp","messages":[{"id":"wamid.ABC"}]}""");

        var result = await Client().SendTemplateAsync(Token, "111",
            new WhatsAppTemplateMessage("905321112233", "vetinity_randevu_hatirlatma", "tr", ["Pamuk", "02.12.2026 10:30", "Klinik", "0212"]),
            CancellationToken.None);

        result.Value.Should().Be("wamid.ABC");
        var request = _server.Requests.Single();
        request.Authorization.Should().Be($"Bearer {Token}");
        var body = JsonNode.Parse(request.Body)!;
        body["messaging_product"]!.GetValue<string>().Should().Be("whatsapp");
        body["to"]!.GetValue<string>().Should().Be("905321112233");
        body["type"]!.GetValue<string>().Should().Be("template");
        body["template"]!["name"]!.GetValue<string>().Should().Be("vetinity_randevu_hatirlatma");
        body["template"]!["language"]!["code"]!.GetValue<string>().Should().Be("tr");
        var parameters = body["template"]!["components"]![0]!["parameters"]!.AsArray();
        parameters.Select(p => p!["text"]!.GetValue<string>()).Should().Equal("Pamuk", "02.12.2026 10:30", "Klinik", "0212");
        parameters.Should().AllSatisfy(p => p!["type"]!.GetValue<string>().Should().Be("text"));
    }

    [Fact]
    public async Task Hello_World_Has_No_Components()
    {
        _server.On("POST", "/v23.0/111/messages", HttpStatusCode.OK, """{"messages":[{"id":"wamid.X"}]}""");

        await Client().SendTemplateAsync(Token, "111", new WhatsAppTemplateMessage("905321112233", "hello_world", "en_US", []), CancellationToken.None);

        JsonNode.Parse(_server.Requests.Single().Body)!["template"]!["components"].Should().BeNull();
    }

    [Fact]
    public async Task Meta_Error_Body_Is_Classified()
    {
        _server.On("POST", "/v23.0/111/messages", HttpStatusCode.BadRequest,
            """{"error":{"message":"(#131042) Business eligibility payment issue","type":"OAuthException","code":131042,"fbtrace_id":"x"}}""");

        var result = await Client().SendTemplateAsync(Token, "111", new WhatsAppTemplateMessage("905321112233", "x", "tr", []), CancellationToken.None);

        result.Error!.Kind.Should().Be(WhatsAppErrorKind.AccountBlocked);
        result.Error.Code.Should().Be("131042");
        result.Error.Message.Should().Contain("ödeme yöntemi");
    }

    [Fact]
    public async Task Expired_Token_Is_Authorization()
    {
        _server.On("GET", "/v23.0/222/phone_numbers", HttpStatusCode.Unauthorized,
            """{"error":{"message":"Error validating access token","type":"OAuthException","code":190,"error_subcode":463}}""");

        var result = await Client().GetPhoneNumberAsync(Token, "222", "111", CancellationToken.None);

        result.Error!.Kind.Should().Be(WhatsAppErrorKind.Authorization);
    }

    [Fact]
    public async Task Phone_Number_Must_Belong_To_The_Account_And_Tier_Is_Parsed()
    {
        _server.On("GET", "/v23.0/222/phone_numbers", HttpStatusCode.OK,
            """{"data":[{"id":"111","display_phone_number":"+90 212 000 00 00","verified_name":"Klinik","quality_rating":"GREEN","messaging_limit_tier":"TIER_1K"}]}""");

        var ok = await Client().GetPhoneNumberAsync(Token, "222", "111", CancellationToken.None);
        ok.Value!.DailyRecipientLimit.Should().Be(1000);
        ok.Value.VerifiedName.Should().Be("Klinik");
        _server.Requests.Single().PathAndQuery.Should().Contain("fields=").And.Contain("messaging_limit_tier");

        var other = await Client().GetPhoneNumberAsync(Token, "222", "999", CancellationToken.None);
        other.Error!.Kind.Should().Be(WhatsAppErrorKind.InvalidRequest);
        other.Error.Message.Should().Contain("bulunamadı");
    }

    [Theory]
    [InlineData("TIER_250", 250)]
    [InlineData("TIER_10K", 10000)]
    [InlineData("TIER_100K", 100000)]
    [InlineData("TIER_UNLIMITED", null)]
    [InlineData(null, null)]
    public void Tier_Parsing(string? tier, int? expected) => WhatsAppCloudApiClient.ParseTier(tier).Should().Be(expected);

    [Fact]
    public async Task Templates_Are_Listed_Across_Pages_And_Created_As_Utility()
    {
        _server.On("GET", "/v23.0/222/message_templates", HttpStatusCode.OK,
            """{"data":[{"name":"a","language":"tr","status":"APPROVED","category":"UTILITY"}],"paging":{"cursors":{"after":"C1"},"next":"https://graph.test/next"}}""",
            query: "after=C1", otherwise: """{"data":[{"name":"vetinity_asi_hatirlatma","language":"tr","status":"REJECTED","category":"UTILITY","rejected_reason":"INVALID_FORMAT"}]}""");
        _server.On("POST", "/v23.0/222/message_templates", HttpStatusCode.OK, """{"id":"9","status":"PENDING","category":"UTILITY"}""");

        var listed = await Client().ListTemplatesAsync(Token, "222", CancellationToken.None);
        listed.Value!.Select(t => t.Name).Should().Equal("a", "vetinity_asi_hatirlatma");
        listed.Value[1].RejectedReason.Should().Be("INVALID_FORMAT");

        var created = await Client().CreateTemplateAsync(Token, "222",
            new WhatsAppTemplateDefinition("vetinity_randevu_hatirlatma", "tr", WhatsAppTemplateCatalog.AppointmentBody, WhatsAppTemplateCatalog.AppointmentExample),
            CancellationToken.None);
        created.Value!.Status.Should().Be("PENDING");
        var body = JsonNode.Parse(_server.Requests.Last().Body)!;
        body["category"]!.GetValue<string>().Should().Be("UTILITY");
        body["components"]![0]!["type"]!.GetValue<string>().Should().Be("BODY");
        body["components"]![0]!["example"]!["body_text"]![0]!.AsArray().Should().HaveCount(4);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed record Captured(string Method, string PathAndQuery, string? Authorization, string Body);

    /// <summary>Yol eşleşen ilk kural; <c>query</c> verilirse sorguda geçtiğinde ilk yanıt, geçmediğinde <c>otherwise</c>.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        private readonly List<(string Method, string Path, HttpStatusCode Status, string Body, string? Query, string? Otherwise)> _routes = [];

        public List<Captured> Requests { get; } = [];

        public void On(string method, string path, HttpStatusCode status, string body, string? query = null, string? otherwise = null)
            => _routes.Add((method, path, status, body, query, otherwise));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Captured(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
            var route = _routes.First(r => r.Method == request.Method.Method && request.RequestUri.AbsolutePath == r.Path);
            var text = route.Query is not null && request.RequestUri.Query.Contains(route.Query, StringComparison.Ordinal) ? route.Otherwise! : route.Body;
            return new HttpResponseMessage(route.Status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }
}
