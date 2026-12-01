using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clients.WhatsAppConsent;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.WhatsApp;

/// <summary>
/// ADR-057 K7/K8: müşteri başına WhatsApp izni — kayıt formunda personel, müşteri listesinde beyanla toplu işaretleme (denetim kaydıyla),
/// hasta sahibinin "İPTAL" yanıtıyla kapanma ve gelen ileti sayısı. Bkz. docs/WHATSAPP_API_CONTRACT.md §8–§9.
/// </summary>
public sealed partial class WhatsAppConnectionIntegrationTests
{
    private static readonly string[] ConsentPermissions =
    [
        PermissionCatalog.Clinics.Read,
        PermissionCatalog.Clinics.Update,
        PermissionCatalog.Clients.Read,
        PermissionCatalog.Clients.Create,
        PermissionCatalog.Clients.Update,
    ];

    [Fact]
    public async Task Client_Form_Consent_Is_Recorded_As_Staff_And_Shown_On_Detail()
    {
        var ctx = await SeedAsync(ConsentPermissions);
        var phone = RandomMobile();

        var created = await ctx.Http.PostAsJsonAsync("/api/v1/clients",
            new { fullName = $"Form {Guid.NewGuid():N}"[..20], phone, whatsAppRemindersAllowed = true });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var consent = (await ctx.GetAsync($"/api/v1/clients/{id}")).GetProperty("whatsAppConsent");
        consent.GetProperty("allowed").GetBoolean().Should().BeTrue();
        consent.GetProperty("source").GetString().Should().Be("Staff");
        consent.GetProperty("changedByUserId").GetGuid().Should().Be(ctx.UserId);
        consent.GetProperty("changedAtUtc").ValueKind.Should().Be(JsonValueKind.String);

        var withoutFlag = await ctx.Http.PostAsJsonAsync("/api/v1/clients", new { fullName = $"Form {Guid.NewGuid():N}"[..20], phone = RandomMobile() });
        var otherId = (await withoutFlag.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await ctx.GetAsync($"/api/v1/clients/{otherId}")).GetProperty("whatsAppConsent").GetProperty("allowed").GetBoolean()
            .Should().BeFalse("yeni müşteri işaretlenmedikçe izinsiz");
    }

    [Fact]
    public async Task Bulk_Consent_Needs_Declaration_Skips_Opted_Out_Lists_WhatsApp_Preferred_First_And_Is_Audited()
    {
        var ctx = await SeedAsync(ConsentPermissions);
        var tag = $"Toplu{Guid.NewGuid():N}"[..13];
        Guid preferred, plain, optedOut, already;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = (await db.Tenants.SingleAsync(t => t.Name == DataSeeder.DefaultTenantName)).Id;
            var now = DateTime.UtcNow;
            var a = new Client(tenantId, $"{tag} Zeynep", now, RandomMobile());
            a.ApplyContactPreferences(ContactChannel.WhatsApp, null).IsSuccess.Should().BeTrue();
            var b = new Client(tenantId, $"{tag} Ahmet", now, RandomMobile());
            var c = new Client(tenantId, $"{tag} Burak", now, RandomMobile());
            c.ApplyContactPreferences(null, remindersOptedOut: true).IsSuccess.Should().BeTrue();
            var d = new Client(tenantId, $"{tag} Cem", now, RandomMobile());
            d.SetWhatsAppConsent(true, WhatsAppConsentSource.Staff, null, now);
            db.Clients.AddRange(a, b, c, d);
            await db.SaveChangesAsync();
            (preferred, plain, optedOut, already) = (a.Id, b.Id, c.Id, d.Id);
        }

        var list = await ctx.GetAsync($"/api/v1/clients/whatsapp-consent?search={tag}&pageSize=50");
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())
            .Should().Equal([preferred, plain, optedOut, already], "tercihi WhatsApp olan önce, sonra ada göre");
        list.GetProperty("items")[0].GetProperty("hasMobilePhone").GetBoolean().Should().BeTrue();
        (await ctx.GetAsync($"/api/v1/clients/whatsapp-consent?search={tag}&allowed=false")).GetProperty("totalItems").GetInt32().Should().Be(3);
        (await ctx.GetAsync($"/api/v1/clients/whatsapp-consent?search={tag}&preferredWhatsAppOnly=true")).GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(preferred);

        var ids = new[] { preferred, plain, optedOut, already };
        var undeclared = await ctx.Http.PostAsJsonAsync("/api/v1/clients/whatsapp-consent/bulk", new { clientIds = ids, declarationAccepted = false });
        undeclared.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(undeclared)).Should().Be(ClientWhatsAppConsentDeclaration.RequiredCode);

        var bulk = await ctx.Http.PostAsJsonAsync("/api/v1/clients/whatsapp-consent/bulk", new { clientIds = ids, declarationAccepted = true });
        bulk.StatusCode.Should().Be(HttpStatusCode.OK, await bulk.Content.ReadAsStringAsync());
        var result = await bulk.Content.ReadFromJsonAsync<JsonElement>();
        result.GetProperty("requested").GetInt32().Should().Be(4);
        result.GetProperty("changed").GetInt32().Should().Be(2);
        result.GetProperty("skipped").GetInt32().Should().Be(2, "\"Hatırlatma istemiyor\" ve zaten izinli müşteri atlanır");

        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var clients = await db.Clients.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
            clients[preferred].WhatsAppConsentSource.Should().Be(WhatsAppConsentSource.BulkDeclaration);
            clients[preferred].WhatsAppConsentChangedByUserId.Should().Be(ctx.UserId);
            clients[plain].WhatsAppRemindersAllowed.Should().BeTrue();
            clients[optedOut].WhatsAppRemindersAllowed.Should().BeFalse();
            clients[already].WhatsAppConsentSource.Should().Be(WhatsAppConsentSource.Staff, "zaten izinli kayıt yeniden yazılmaz");

            var audit = await db.AuditLogs.AsNoTracking()
                .Where(l => l.Action == GrantClientWhatsAppConsentBulkCommandHandler.AuditAction && l.ActorUserId == ctx.UserId)
                .SingleAsync();
            audit.TargetId.Should().Be("Count=2");
            var payload = JsonDocument.Parse(audit.RequestPayload!).RootElement;
            payload.GetProperty("declaration").GetString().Should().Be(ClientWhatsAppConsentDeclaration.Text);
            payload.GetProperty("clientIds").EnumerateArray().Select(x => x.GetGuid()).Should().BeEquivalentTo([preferred, plain]);
        }
    }

    [Fact]
    public async Task Stop_Reply_Revokes_Consent_Of_That_Number_Counts_Inbound_And_Is_Audited()
    {
        var ctx = await SeedAsync(ConsentPermissions);
        var url = $"/api/v1/clinics/{ctx.ClinicId}/whatsapp-connection";
        var dto = JsonDocument.Parse(await (await ctx.Http.PostAsJsonAsync($"{url}/credentials", Body(FakeWhatsAppCloudApi.ValidToken)))
            .Content.ReadAsStringAsync()).RootElement;
        var webhookPath = new Uri(dto.GetProperty("webhookUrl").GetString()!).AbsolutePath;
        var anonymous = _factory.CreateClient();
        var phone = RandomMobile();

        var created = await ctx.Http.PostAsJsonAsync("/api/v1/clients",
            new { fullName = $"Yanıt {Guid.NewGuid():N}"[..20], phone, whatsAppRemindersAllowed = true });
        var clientId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var request = InboundPayload(phone, "Randevuyu iptal edin lütfen");
        (await PostWebhookAsync(anonymous, webhookPath, request, WhatsAppWebhookSignature.Compute(AppSecret, request))).EnsureSuccessStatusCode();
        (await ConsentAsync(clientId)).WhatsAppRemindersAllowed.Should().BeTrue("yalnız iletinin tamamı İPTAL/DUR ise kapanır");

        var unsignedStop = InboundPayload(phone, "İPTAL");
        (await PostWebhookAsync(anonymous, webhookPath, unsignedStop, "sha256=" + new string('0', 64))).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
        (await ConsentAsync(clientId)).WhatsAppRemindersAllowed.Should().BeTrue("imzasız ileti işlenmez");

        var stop = InboundPayload(phone, "  iptal. ");
        (await PostWebhookAsync(anonymous, webhookPath, stop, WhatsAppWebhookSignature.Compute(AppSecret, stop))).EnsureSuccessStatusCode();

        var client = await ConsentAsync(clientId);
        client.WhatsAppRemindersAllowed.Should().BeFalse();
        client.WhatsAppConsentSource.Should().Be(WhatsAppConsentSource.Reply);
        client.WhatsAppConsentChangedByUserId.Should().BeNull();
        client.RemindersOptedOut.Should().BeFalse("yalnız WhatsApp izni kapanır; diğer kanallar ayrı");

        var connection = await ctx.GetAsync(url);
        connection.GetProperty("inboundMessageCount").GetInt32().Should().Be(2, "imzasız ileti sayılmaz");
        connection.GetProperty("lastInboundAtUtc").ValueKind.Should().Be(JsonValueKind.String);

        await using var scope = _factory.Services.CreateSystemScope();
        var audit = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .SingleAsync(l => l.Action == WhatsAppStopWordConsentHandler.AuditAction && l.TargetId == $"ClientId={clientId}");
        audit.ActorUserId.Should().BeNull();
        audit.RequestPayload.Should().NotContain(phone, "numara denetim kaydına yazılmaz");
    }

    private async Task<Client> ConsentAsync(Guid clientId)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Clients.AsNoTracking().SingleAsync(c => c.Id == clientId);
    }

    private static string RandomMobile() => "905" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    private static byte[] InboundPayload(string from, string text)
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            @object = "whatsapp_business_account",
            entry = new[]
            {
                new
                {
                    id = FakeWhatsAppCloudApi.BusinessAccountId,
                    changes = new[]
                    {
                        new
                        {
                            field = "messages",
                            value = new
                            {
                                metadata = new { phone_number_id = FakeWhatsAppCloudApi.PhoneNumberId },
                                messages = new[]
                                {
                                    new
                                    {
                                        from,
                                        id = $"wamid.{Guid.NewGuid():N}",
                                        timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                                        type = "text",
                                        text = new { body = text },
                                    },
                                },
                            },
                        },
                    },
                },
            },
        }));
}
