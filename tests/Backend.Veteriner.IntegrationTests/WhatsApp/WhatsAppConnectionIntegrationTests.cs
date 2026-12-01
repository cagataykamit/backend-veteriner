using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.WhatsApp;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Backend.IntegrationTests.WhatsApp;

/// <summary>
/// ADR-057 uçtan uca (HTTP + LocalDB, sahte Meta): bağlantı (belirteç ve gizli anahtar yanıtta ve denetimde yok, şifreli), gönderim
/// ayarı, şablonların onaya gönderilmesi, deneme iletisi ve geçmiş, webhook doğrulaması ve imzalı teslim durumları, yetki, koparma.
/// Bkz. docs/WHATSAPP_API_CONTRACT.md.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class WhatsAppConnectionIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string AppSecret = "uygulama-gizli-anahtari-5678";

    private static readonly string[] Permissions = [PermissionCatalog.Clinics.Read, PermissionCatalog.Clinics.Update];

    private readonly FakeWhatsAppCloudApi _api = new();
    private readonly WebApplicationFactory<global::Program> _factory;

    public WhatsAppConnectionIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWhatsAppCloudApi>();
            services.AddSingleton<IWhatsAppCloudApi>(_api);
        }));
    }

    [Fact]
    public async Task Connect_Should_Verify_Number_Store_Secrets_Encrypted_And_Never_Return_Them()
    {
        var ctx = await SeedAsync(Permissions);
        var url = $"/api/v1/clinics/{ctx.ClinicId}/whatsapp-connection";

        var empty = await ctx.GetAsync(url);
        empty.GetProperty("status").GetString().Should().Be("NotConnected");
        empty.GetProperty("appointmentTemplateName").GetString().Should().Be(WhatsAppTemplateCatalog.DefaultAppointmentTemplateName);
        empty.GetProperty("webhookUrl").ValueKind.Should().Be(JsonValueKind.Null, "anahtar ilk bağlantıda üretilir; önceden gösterilen değer sonra değişmez");
        empty.GetProperty("webhookVerifyToken").ValueKind.Should().Be(JsonValueKind.Null);

        var wrongToken = await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body("yanlis-belirtec-0000"));
        wrongToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await wrongToken.Content.ReadAsStringAsync()).Should().Contain("belirteci").And.NotContain("yanlis-belirtec");

        var wrongNumber = await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken, phoneNumberId: "1"));
        wrongNumber.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noSecret = await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken, appSecret: ""));
        noSecret.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var connected = await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body($"  {FakeWhatsAppCloudApi.ValidToken}  "));
        var text = await connected.Content.ReadAsStringAsync();
        connected.StatusCode.Should().Be(HttpStatusCode.OK, text);
        text.Should().NotContain(FakeWhatsAppCloudApi.ValidToken).And.NotContain(AppSecret);
        var dto = JsonDocument.Parse(text).RootElement;
        dto.GetProperty("status").GetString().Should().Be("Connected");
        dto.GetProperty("accessTokenMasked").GetString().Should().Be("••••1234");
        dto.GetProperty("hasAppSecret").GetBoolean().Should().BeTrue();
        dto.GetProperty("displayPhoneNumber").GetString().Should().Be("+90 212 000 00 00");
        dto.GetProperty("dailyRecipientLimit").GetInt32().Should().Be(250);
        dto.GetProperty("sendingEnabled").GetBoolean().Should().BeFalse();
        dto.GetProperty("webhookUrl").GetString().Should().StartWith("https://localhost/api/whatsapp/webhooks/");
        dto.GetProperty("webhookVerifyToken").GetString().Should().NotBeNullOrEmpty();
        dto.GetProperty("clinicPhoneMissing").GetBoolean().Should().BeFalse();

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.WhatsAppConnections.AsNoTracking().SingleAsync(c => c.ClinicId == ctx.ClinicId);
        stored.ProtectedAccessToken.Should().NotBeNullOrEmpty().And.NotContain(FakeWhatsAppCloudApi.ValidToken);
        stored.ProtectedAppSecret.Should().NotBeNullOrEmpty().And.NotContain(AppSecret);
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        protector.Unprotect(ClinicOwnedTokenCredentialSource.AccessTokenPurpose, stored.ProtectedAccessToken!).Should().Be(FakeWhatsAppCloudApi.ValidToken);
        protector.Unprotect(ClinicOwnedTokenCredentialSource.AppSecretPurpose, stored.ProtectedAppSecret!).Should().Be(AppSecret);
        var payloads = await db.AuditLogs.AsNoTracking()
            .Where(a => a.ActorUserId == ctx.UserId && a.Action == "Clinic.WhatsAppConnection.Connect")
            .Select(a => a.RequestPayload)
            .ToListAsync();
        payloads.Should().NotBeEmpty().And.AllSatisfy(p => p.Should().NotContain(FakeWhatsAppCloudApi.ValidToken).And.NotContain(AppSecret));
    }

    [Fact]
    public async Task Settings_Templates_And_Test_Message_Should_Work_Through_The_Connection()
    {
        var ctx = await SeedAsync(Permissions);
        var url = $"/api/v1/clinics/{ctx.ClinicId}/whatsapp-connection";

        var beforeConnect = await ctx.Http.PutAsJsonAsync($"{url}/settings", new { sendingEnabled = true });
        (await IntegrationTestProblemDetails.ReadCodeAsync(beforeConnect)).Should().Be("WhatsApp.NotConnected");

        (await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken))).EnsureSuccessStatusCode();

        var badName = await ctx.Http.PutAsJsonAsync($"{url}/settings", new { sendingEnabled = true, appointmentTemplateName = "Randevu Şablonu" });
        badName.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noDeclaration = await ctx.Http.PutAsJsonAsync($"{url}/settings", new { sendingEnabled = true });
        noDeclaration.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(noDeclaration)).Should().Be(WhatsAppConnection.OptInDeclarationRequiredCode);

        var settings = await ctx.Http.PutAsJsonAsync($"{url}/settings", new { sendingEnabled = true, optInDeclarationAccepted = true, templateLanguage = "tr" });
        var settingsBody = await settings.Content.ReadAsStringAsync();
        settings.StatusCode.Should().Be(HttpStatusCode.OK, settingsBody);
        var settingsDto = JsonDocument.Parse(settingsBody).RootElement;
        settingsDto.GetProperty("canSendReminders").GetBoolean().Should().BeTrue();
        settingsDto.GetProperty("optInDeclarationCurrent").GetBoolean().Should().BeTrue();
        settingsDto.GetProperty("optInDeclarationText").GetString().Should().Contain("onayı alıyoruz");

        var templates = await ctx.GetAsync($"{url}/templates");
        templates.EnumerateArray().Select(t => t.GetProperty("status").GetString()).Should().Equal("NOT_FOUND", "NOT_FOUND");
        templates[0].GetProperty("bodyText").GetString().Should().Contain("{{4}}");

        var submitted = await ctx.Http.PostAsync($"{url}/templates/submit", null);
        var submittedBody = await submitted.Content.ReadAsStringAsync();
        submitted.StatusCode.Should().Be(HttpStatusCode.OK, submittedBody);
        JsonDocument.Parse(submittedBody).RootElement.EnumerateArray().Select(t => t.GetProperty("status").GetString()).Should().Equal("PENDING", "PENDING");
        _api.Created.Select(c => c.Name).Should().Contain(WhatsAppTemplateCatalog.DefaultAppointmentTemplateName);
        _api.Created.Should().AllSatisfy(c => c.ExampleParameters.Should().HaveCount(4));
        var createdBefore = _api.Created.Count;
        (await ctx.Http.PostAsync($"{url}/templates/submit", null)).EnsureSuccessStatusCode();
        _api.Created.Count.Should().Be(createdBefore, "Meta'da olan şablon yeniden gönderilmez");

        var invalidPhone = await ctx.Http.PostAsJsonAsync($"{url}/test-message", new { recipientPhone = "0212 111 22 33" });
        invalidPhone.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var test = await ctx.Http.PostAsJsonAsync($"{url}/test-message", new { recipientPhone = "0532 111 22 33", template = "AppointmentReminder" });
        var testBody = await test.Content.ReadAsStringAsync();
        test.StatusCode.Should().Be(HttpStatusCode.OK, testBody);
        var message = JsonDocument.Parse(testBody).RootElement;
        message.GetProperty("status").GetString().Should().Be("Accepted");
        message.GetProperty("kind").GetString().Should().Be("Test");
        var sent = _api.Sent.Last();
        sent.RecipientPhone.Should().Be("905321112233");
        sent.TemplateName.Should().Be(WhatsAppTemplateCatalog.DefaultAppointmentTemplateName);
        sent.BodyParameters.Should().HaveCount(4).And.Contain("0212 999 88 77");

        _api.NextSendError = WhatsAppErrorCatalog.Map(400, 131030, null);
        var rejected = await ctx.Http.PostAsJsonAsync($"{url}/test-message", new { recipientPhone = "+90 533 111 22 33" });
        rejected.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await rejected.Content.ReadAsStringAsync()).Should().Contain("izinli listesinde");

        var history = await ctx.GetAsync($"{url}/messages?pageSize=10");
        history.GetProperty("totalCount").GetInt32().Should().Be(2);
        history.GetProperty("items")[0].GetProperty("status").GetString().Should().Be("Failed");
        var failedOnly = await ctx.GetAsync($"{url}/messages?status=Failed");
        failedOnly.GetProperty("totalCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Webhook_Should_Verify_Subscription_And_Apply_Only_Signed_Status_Updates()
    {
        var ctx = await SeedAsync(Permissions);
        var url = $"/api/v1/clinics/{ctx.ClinicId}/whatsapp-connection";
        var dto = JsonDocument.Parse(await (await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken)))
            .Content.ReadAsStringAsync()).RootElement;
        var webhookPath = new Uri(dto.GetProperty("webhookUrl").GetString()!).AbsolutePath;
        var verifyToken = dto.GetProperty("webhookVerifyToken").GetString()!;
        var anonymous = _factory.CreateClient();

        var wrong = await anonymous.GetAsync($"{webhookPath}?hub.mode=subscribe&hub.verify_token=yanlis&hub.challenge=42");
        wrong.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await anonymous.GetAsync($"/api/whatsapp/webhooks/yok?hub.mode=subscribe&hub.verify_token=x&hub.challenge=1")).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        var ok = await anonymous.GetAsync($"{webhookPath}?hub.mode=subscribe&hub.verify_token={verifyToken}&hub.challenge=987654");
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ok.Content.ReadAsStringAsync()).Should().Be("987654");

        var test = JsonDocument.Parse(await (await ctx.Http.PostAsJsonAsync($"{url}/test-message", new { recipientPhone = "05321112233" }))
            .Content.ReadAsStringAsync()).RootElement;
        var messageId = test.GetProperty("id").GetGuid();
        string providerId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            providerId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsAppMessages.AsNoTracking()
                .SingleAsync(m => m.Id == messageId)).ProviderMessageId!;
        }

        var delivered = Payload(providerId, "delivered");
        var unsigned = await PostWebhookAsync(anonymous, webhookPath, delivered, "sha256=" + new string('0', 64));
        unsigned.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await MessageAsync(messageId)).Status.Should().Be(WhatsAppMessageStatus.Accepted, "imzasız bildirim yazılmaz");

        (await PostWebhookAsync(anonymous, webhookPath, delivered, WhatsAppWebhookSignature.Compute(AppSecret, delivered))).StatusCode
            .Should().Be(HttpStatusCode.OK);
        var read = Payload(providerId, "read");
        (await PostWebhookAsync(anonymous, webhookPath, read, WhatsAppWebhookSignature.Compute(AppSecret, read))).EnsureSuccessStatusCode();
        var afterRead = await MessageAsync(messageId);
        afterRead.Status.Should().Be(WhatsAppMessageStatus.Read);
        afterRead.DeliveredAtUtc.Should().NotBeNull();

        // Hesap düzeyinde teslim hatası (ödeme) otomatik gönderimi durdurur.
        var second = JsonDocument.Parse(await (await ctx.Http.PostAsJsonAsync($"{url}/test-message", new { recipientPhone = "05331112233" }))
            .Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        string secondProvider;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            secondProvider = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsAppMessages.AsNoTracking()
                .SingleAsync(m => m.Id == second)).ProviderMessageId!;
        }

        var failed = Payload(secondProvider, "failed", errorCode: 131042);
        (await PostWebhookAsync(anonymous, webhookPath, failed, WhatsAppWebhookSignature.Compute(AppSecret, failed))).EnsureSuccessStatusCode();
        (await MessageAsync(second)).Status.Should().Be(WhatsAppMessageStatus.Failed);
        var connection = await ctx.GetAsync(url);
        connection.GetProperty("sendingBlockedReason").GetString().Should().Contain("ödeme yöntemi");
        connection.GetProperty("lastWebhookAtUtc").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public async Task Read_Only_User_Cannot_Connect_And_Disconnect_Removes_Secrets()
    {
        var reader = await SeedAsync([PermissionCatalog.Clinics.Read]);
        var forbidden = await reader.Http.PostAsJsonAsync(
            $"/api/v1/clinics/{reader.ClinicId}/whatsapp-connection/credentials", Body(FakeWhatsAppCloudApi.ValidToken));
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var ctx = await SeedAsync(Permissions);
        var url = $"/api/v1/clinics/{ctx.ClinicId}/whatsapp-connection";
        (await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken))).EnsureSuccessStatusCode();

        (await ctx.Http.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var after = await ctx.GetAsync(url);
        after.GetProperty("status").GetString().Should().Be("NotConnected");
        after.GetProperty("accessTokenMasked").ValueKind.Should().Be(JsonValueKind.Null);
        await using var scope = _factory.Services.CreateSystemScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsAppConnections.AsNoTracking()
            .SingleAsync(c => c.ClinicId == ctx.ClinicId);
        stored.ProtectedAccessToken.Should().BeNull();
        stored.ProtectedAppSecret.Should().BeNull();
    }

    private static object Body(string token, string phoneNumberId = FakeWhatsAppCloudApi.PhoneNumberId, string? appSecret = AppSecret)
        => new { phoneNumberId, businessAccountId = FakeWhatsAppCloudApi.BusinessAccountId, accessToken = token, appSecret };

    private static byte[] Payload(string providerId, string status, int? errorCode = null)
    {
        var errors = errorCode is { } code ? $",\"errors\":[{{\"code\":{code},\"title\":\"x\"}}]" : string.Empty;
        return Encoding.UTF8.GetBytes(
            "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"" + FakeWhatsAppCloudApi.BusinessAccountId
            + "\",\"changes\":[{\"field\":\"messages\",\"value\":{\"metadata\":{\"phone_number_id\":\"" + FakeWhatsAppCloudApi.PhoneNumberId
            + "\"},\"statuses\":[{\"id\":\"" + providerId + "\",\"status\":\"" + status + "\",\"timestamp\":\""
            + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\"" + errors + "}]}}]}]}");
    }

    private static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient http, string path, byte[] body, string signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Hub-Signature-256", signature);
        return await http.SendAsync(request);
    }

    private async Task<WhatsAppMessage> MessageAsync(Guid id)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsAppMessages.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    private async Task<TestContext> SeedAsync(string[] permissions)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);

        Guid clinicId;
        Guid userId;
        string email;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = await db.Tenants.SingleAsync(t => t.Name == DataSeeder.DefaultTenantName);
            var clinic = new Clinic(tenant.Id, $"Wa-{Guid.NewGuid():N}"[..14], "Istanbul", phone: "0212 999 88 77");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            var claim = await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin");
            email = $"wa-user-{Guid.NewGuid():N}@example.com";
            var user = new User(email, hasher.Hash("123456"), DateTime.UtcNow);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            db.UserTenants.Add(new UserTenant(user.Id, tenant.Id, DateTime.UtcNow));
            db.UserClinics.Add(new UserClinic(user.Id, clinic.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();

            clinicId = clinic.Id;
            userId = user.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, permissions);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new TestContext(http, clinicId, userId);
    }

    private sealed record TestContext(HttpClient Http, Guid ClinicId, Guid UserId)
    {
        public async Task<JsonElement> GetAsync(string url)
        {
            var response = await Http.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonDocument.Parse(body).RootElement;
        }
    }
}
