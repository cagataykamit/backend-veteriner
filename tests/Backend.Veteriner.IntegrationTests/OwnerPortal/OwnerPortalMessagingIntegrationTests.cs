using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.OwnerPortal;

/// <summary>
/// Klinik–hasta sahibi mesajlaşması (ADR-060; docs/MESSAGING_API_CONTRACT.md): iki taraf arasında uçtan uca akış, kiracı / klinik / hasta
/// sahibi yalıtımı, istek tekrarı ve eşzamanlılık, kapatma ile yeni mesajın çakışması, kapalı anahtar ve salt okunur abonelik,
/// mesai notu, gönderim sınırı, kişisel verinin denetim kaydına ve e-postaya yazılmaması.
/// </summary>
public sealed partial class OwnerPortalIntegrationTests
{
    private const string MessageSecret = "gizli-mesaj-metni";

    private static readonly string[] MessagingPermissions =
    [
        PermissionCatalog.OwnerPortal.Manage, PermissionCatalog.Messages.Read, PermissionCatalog.Messages.Reply,
        PermissionCatalog.Clinics.Read, PermissionCatalog.Clinics.Update, PermissionCatalog.ClientContactNotes.Create,
        PermissionCatalog.Pets.Read, PermissionCatalog.Pets.Update, PermissionCatalog.Clients.Read, PermissionCatalog.Clients.Update,
        PermissionCatalog.Clients.Delete, PermissionCatalog.Clients.Anonymize,
    ];

    private sealed record MessagingUser(Guid Id, string Token, string Name);

    private sealed record MessagingFixture(
        Guid TenantId, Guid ClinicId, MessagingUser Secretary, MessagingUser Vet, PortalSession Portal, Guid PetId, string PetName);

    private async Task<MessagingUser> SeedMessagingUserAsync(Guid tenantId, Guid clinicId, string role, string name)
    {
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);
        var email = $"mesaj-{Guid.NewGuid():N}@example.com";
        Guid userId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var user = new User(email, scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password), now);
            user.SetDisplayName(name, now);
            var claim = await db.OperationClaims.SingleAsync(c => c.Name == role);
            db.AddRange(user, new UserTenant(user.Id, tenantId, now), new UserClinic(user.Id, clinicId, now), new UserOperationClaim(user.Id, claim.Id));
            await db.SaveChangesAsync();
            userId = user.Id;
        }

        return new MessagingUser(
            userId, await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, MessagingPermissions, clinicId), name);
    }

    private async Task<MessagingFixture> SeedMessagingAsync(bool enabled = true)
    {
        var admin = await SeedPlanTenantAsync(SubscriptionPlanCode.Basic);
        var portal = await InviteAndAcceptAsync(admin);
        var secretary = await SeedMessagingUserAsync(admin.TenantId, admin.ClinicId, "Sekreter", "Elif Kaya");
        var vet = await SeedMessagingUserAsync(admin.TenantId, admin.ClinicId, "Veteriner", "Ece Tuna");
        var petName = $"Pamuk{Guid.NewGuid():N}"[..12];
        var petId = await SeedMessagingPetAsync(admin.TenantId, portal.ClientId, petName);
        if (enabled)
            await SetMessagingAsync(secretary.Token, admin.ClinicId, true);
        return new MessagingFixture(admin.TenantId, admin.ClinicId, secretary, vet, portal, petId, petName);
    }

    private async Task<Guid> SeedMessagingPetAsync(Guid tenantId, Guid clientId, string name)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
        var pet = new Pet(tenantId, clientId, name, speciesId);
        db.Pets.Add(pet);
        await db.SaveChangesAsync();
        return pet.Id;
    }

    private async Task SetMessagingAsync(string token, Guid clinicId, bool enabled)
        => await JsonOkAsync(await SendAsync(
            HttpMethod.Put, $"/api/v1/clinics/{clinicId}/messaging-settings", token, new { isEnabled = enabled, afterHoursNoticeEnabled = true }));

    private static async Task<JsonElement> JsonOkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, raw);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static async Task ShouldFailAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be(code);
    }

    private async Task<HttpResponseMessage> PostFormAsync(
        string url, string token, string? text, Guid? requestId = null, (string Name, byte[] Content)[]? files = null, params (string Key, Guid Value)[] fields)
    {
        using var form = new MultipartFormDataContent { { new StringContent((requestId ?? Guid.NewGuid()).ToString()), "requestId" } };
        if (text is not null)
            form.Add(new StringContent(text), "text");
        foreach (var (key, value) in fields)
            form.Add(new StringContent(value.ToString()), key);
        foreach (var (name, content) in files ?? [])
            form.Add(new ByteArrayContent(content), "files", name);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    private static string PortalUrl(PortalSession portal, string path) => $"/api/portal/v1/links/{portal.LinkId}/{path}";

    private Task<HttpResponseMessage> OwnerWritesAsync(
        MessagingFixture f, string? text, Guid? requestId = null, (string, byte[])[]? files = null, params (string Key, Guid Value)[] fields)
        => PostFormAsync(PortalUrl(f.Portal, "messages"), f.Portal.AccessToken, text, requestId, files, fields.Length == 0 ? [("petId", f.PetId)] : fields);

    private async Task<Guid> OwnerStartsAsync(MessagingFixture f, string text = "Merhaba")
        => (await JsonOkAsync(await OwnerWritesAsync(f, text), HttpStatusCode.Created)).GetProperty("conversation").GetProperty("id").GetGuid();

    private static string StaffUrl(Guid conversationId, string? path = null)
        => $"/api/v1/messaging/conversations/{conversationId}{(path is null ? "" : "/" + path)}";

    private Task<HttpResponseMessage> StaffRepliesAsync(MessagingUser user, Guid conversationId, string text, Guid? requestId = null)
        => PostFormAsync(StaffUrl(conversationId, "messages"), user.Token, text, requestId);

    private async Task<JsonElement> StaffReadsAsync(MessagingUser user, Guid conversationId)
        => await JsonOkAsync(await SendAsync(HttpMethod.Get, StaffUrl(conversationId), user.Token));

    private static string[] Kinds(JsonElement detail)
        => detail.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("kind").GetString()!).ToArray();

    private async Task<T> QueryDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<int> MessageEmailCountAsync(MessagingFixture f)
        => QueryDbAsync(db => db.OutboxMessages.CountAsync(m =>
            m.Type == OutboxMessageTypes.Email && m.Payload.Contains(f.Portal.Email) && m.Payload.Contains(f.PetName)));

    [Fact]
    public async Task Messaging_Owner_Writes_Clinic_Replies_Owner_Reads_End_To_End()
    {
        var f = await SeedMessagingAsync();

        // Hasta sahibi fotoğrafla yazar
        var sent = await JsonOkAsync(
            await OwnerWritesAsync(f, $"{MessageSecret} dikiş yeri kızardı", files: [("dikis.jpg", ResultJpeg)]), HttpStatusCode.Created);
        var id = sent.GetProperty("conversation").GetProperty("id").GetGuid();
        sent.GetProperty("conversation").GetProperty("petName").GetString().Should().Be(f.PetName);
        Kinds(sent).Should().Equal("OwnerMessage");

        // Klinik: sayı, liste, zil bildirimi (metinsiz)
        var summary = await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/summary", f.Secretary.Token));
        summary.GetProperty("isEnabled").GetBoolean().Should().BeTrue();
        summary.GetProperty("awaitingClinicCount").GetInt32().Should().Be(1);
        summary.GetProperty("oldestAwaitingSinceUtc").ValueKind.Should().Be(JsonValueKind.String);
        var list = await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/conversations", f.Secretary.Token));
        var item = list.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("turn").GetString().Should().Be("Clinic");
        item.GetProperty("lastMessageText").GetString().Should().Contain(MessageSecret);
        item.GetProperty("lastMessageAttachmentCount").GetInt32().Should().Be(1);
        var bells = await QueryDbAsync(db => db.UserNotifications.AsNoTracking().Where(n => n.TargetId == id).ToListAsync());
        bells.Should().Contain(n => n.UserId == f.Secretary.Id && n.Type == UserNotificationType.OwnerMessageReceived && n.ReadAtUtc == null)
            .And.Contain(n => n.UserId == f.Vet.Id);
        bells.Should().OnlyContain(n => !(n.Title + n.Body).Contains(MessageSecret));

        // Sekreter hekime sorar, hekim yanıtlar
        var asked = await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "assign"), f.Secretary.Token, new { userId = f.Vet.Id }));
        asked.GetProperty("conversation").GetProperty("assignedIsVeterinarian").GetBoolean().Should().BeTrue();
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/summary", f.Vet.Token))).GetProperty("mineCount").GetInt32().Should().Be(1);
        (await QueryDbAsync(db => db.UserNotifications.CountAsync(n => n.TargetId == id && n.ReadAtUtc == null))).Should().Be(1, "devirde yalnız alıcının bildirimi kalır");

        var emails = await MessageEmailCountAsync(f);
        var replied = await JsonOkAsync(await StaffRepliesAsync(f.Vet, id, $"{MessageSecret} normaldir, ıslatmayın"), HttpStatusCode.Created);
        Kinds(replied).Should().Equal("OwnerMessage", "Assigned", "ClinicMessage");
        replied.GetProperty("conversation").GetProperty("turn").GetString().Should().Be("Owner");
        (await MessageEmailCountAsync(f)).Should().Be(emails + 1);
        var email = await LastEmailBodyToAsync(f.Portal.Email);
        email.Should().Contain(f.PetName).And.Contain($"/messages/{id}").And.NotContain(MessageSecret);
        await JsonOkAsync(await StaffRepliesAsync(f.Vet, id, "Bir de fotoğraf atın"), HttpStatusCode.Created);
        (await MessageEmailCountAsync(f)).Should().Be(emails + 1, "okunmamış mesaj varken yeniden e-posta gitmez");

        // Hasta sahibi görür: ad ve görev var, klinik içi olay yok
        var messaging = await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "messaging"), f.Portal.AccessToken));
        messaging.GetProperty("canWrite").GetBoolean().Should().BeTrue();
        messaging.GetProperty("hasConversations").GetBoolean().Should().BeTrue();
        messaging.GetProperty("unreadConversationCount").GetInt32().Should().Be(1);
        messaging.GetProperty("isClinicOpen").ValueKind.Should().Be(JsonValueKind.Null, "çalışma saati girilmemiş");
        var portalView = await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, $"conversations/{id}"), f.Portal.AccessToken));
        Kinds(portalView).Should().Equal("OwnerMessage", "ClinicMessage", "ClinicMessage");
        var reply = portalView.GetProperty("entries")[1];
        reply.GetProperty("authorName").GetString().Should().Be("Ece Tuna");
        reply.GetProperty("authorTitle").GetString().Should().Be("Hekim");
        var last = portalView.GetProperty("lastSequence").GetInt32();
        (await SendAsync(HttpMethod.Post, PortalUrl(f.Portal, $"conversations/{id}/read"), f.Portal.AccessToken, new { sequence = last }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "messaging"), f.Portal.AccessToken)))
            .GetProperty("unreadConversationCount").GetInt32().Should().Be(0);
        (await StaffReadsAsync(f.Vet, id)).GetProperty("ownerLastReadSequence").GetInt32().Should().Be(last);

        // Dosya iki tarafta da açılır, karta kaydedilir
        var fileId = portalView.GetProperty("entries")[0].GetProperty("files")[0].GetProperty("id").GetGuid();
        (await (await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, $"conversations/{id}/files/{fileId}/content"), f.Portal.AccessToken))
            .Content.ReadAsByteArrayAsync()).Should().Equal(ResultJpeg);
        (await (await SendAsync(HttpMethod.Get, StaffUrl(id, $"files/{fileId}/content"), f.Vet.Token)).Content.ReadAsByteArrayAsync())
            .Should().Equal(ResultJpeg);
        (await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, $"files/{fileId}/access-url"), f.Vet.Token)))
            .GetProperty("url").GetString().Should().NotBeNullOrEmpty();
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, $"files/{fileId}/save-to-card"), f.Vet.Token));
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/pets/{f.PetId}/documents", f.Vet.Token))).GetArrayLength().Should().Be(1);

        // Görüşme defteri satırı
        var book = (await JsonOkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/clients/{f.Portal.ClientId}/conversations", f.Vet.Token)))
            .GetProperty("items").EnumerateArray().Single();
        book.GetProperty("replierNames").EnumerateArray().Select(n => n.GetString()).Should().Equal("Ece Tuna");
        book.GetProperty("recentMessages").GetArrayLength().Should().Be(2);

        // Metin denetim kaydına yazılmaz
        var audits = await QueryDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action.StartsWith("Messaging.")).ToListAsync());
        audits.Select(a => a.Action).Should().Contain(["Messaging.Portal.Send", "Messaging.Clinic.Send", "Messaging.Conversation.Assign"]);
        audits.Should().OnlyContain(a => a.RequestPayload == null || !a.RequestPayload.Contains(MessageSecret));
    }

    [Fact]
    public async Task Messaging_Should_Isolate_Tenant_Clinic_And_Owner()
    {
        var f = await SeedMessagingAsync();
        var id = (await JsonOkAsync(await OwnerWritesAsync(f, "Merhaba", files: [("a.pdf", ResultPdf)]), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();
        var fileId = (await StaffReadsAsync(f.Vet, id)).GetProperty("entries")[0].GetProperty("files")[0].GetProperty("id").GetGuid();

        // Aynı kiracının başka kliniği ve başka kiracı: her uç 404
        var otherClinicId = await QueryDbAsync(async db =>
        {
            var clinic = new Clinic(f.TenantId, "Şube", "İzmir");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();
            return clinic.Id;
        });
        var otherClinicUser = await SeedMessagingUserAsync(f.TenantId, otherClinicId, "Veteriner", "Şube Hekimi");
        await SetMessagingAsync(otherClinicUser.Token, otherClinicId, true);
        var foreign = await SeedMessagingAsync();
        foreach (var user in new[] { otherClinicUser, foreign.Vet })
        {
            (await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/conversations", user.Token))).GetProperty("items").GetArrayLength().Should().Be(0);
            await ShouldFailAsync(await SendAsync(HttpMethod.Get, StaffUrl(id), user.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Get, StaffUrl(id, "entries"), user.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await StaffRepliesAsync(user, id, "x"), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), user.Token, new { lastSequence = 9 }), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "assign"), user.Token, new { userId = user.Id }), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "pet"), user.Token, new { petId = f.PetId }), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Get, StaffUrl(id, $"files/{fileId}/content"), user.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, $"files/{fileId}/access-url"), user.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
            await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, $"files/{fileId}/save-to-card"), user.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
        }

        await ShouldFailAsync(
            await PostFormAsync("/api/v1/messaging/conversations", otherClinicUser.Token, "x", null, null, ("clientId", f.Portal.ClientId)),
            HttpStatusCode.Conflict, "Messaging.ClientNotOnPortal");
        (await SendAsync(HttpMethod.Get, $"/api/v1/clinics/{f.ClinicId}/messaging-settings", foreign.Vet.Token)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Kliniğe erişimi olmayan kullanıcıya devredilemez
        await ShouldFailAsync(
            await SendAsync(HttpMethod.Post, StaffUrl(id, "assign"), f.Vet.Token, new { userId = foreign.Vet.Id }), HttpStatusCode.BadRequest, "Messaging.Validation");

        // Aynı kliniğin başka hasta sahibi
        var neighbour = await InviteAndAcceptAsync(new StaffContext(f.Vet.Token, f.TenantId, f.ClinicId));
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(neighbour, "conversations"), neighbour.AccessToken))).GetProperty("items").GetArrayLength().Should().Be(0);
        await ShouldFailAsync(await SendAsync(HttpMethod.Get, PortalUrl(neighbour, $"conversations/{id}"), neighbour.AccessToken), HttpStatusCode.NotFound, "Messaging.NotFound");
        await ShouldFailAsync(await SendAsync(HttpMethod.Get, PortalUrl(neighbour, $"conversations/{id}/files/{fileId}/content"), neighbour.AccessToken), HttpStatusCode.NotFound, "Messaging.NotFound");
        await ShouldFailAsync(await SendAsync(HttpMethod.Post, PortalUrl(neighbour, $"conversations/{id}/read"), neighbour.AccessToken, new { sequence = 1 }), HttpStatusCode.NotFound, "Messaging.NotFound");
        await ShouldFailAsync(await PostFormAsync(PortalUrl(neighbour, "messages"), neighbour.AccessToken, "x", null, null, ("conversationId", id)), HttpStatusCode.NotFound, "Messaging.NotFound");
        await ShouldFailAsync(await PostFormAsync(PortalUrl(neighbour, "messages"), neighbour.AccessToken, "x", null, null, ("petId", f.PetId)), HttpStatusCode.BadRequest, "Messaging.Validation");
        await ShouldFailAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "conversations"), neighbour.AccessToken), HttpStatusCode.NotFound, "Portal.Links.NotFound");

        // Bir konuşmanın dosyası başka konuşmanın yolundan açılmaz; genel dosya ucu mesaja dosya eklemez
        var second = (await JsonOkAsync(await PostFormAsync(PortalUrl(neighbour, "messages"), neighbour.AccessToken, "Genel soru"), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();
        await ShouldFailAsync(await SendAsync(HttpMethod.Get, StaffUrl(second, $"files/{fileId}/content"), f.Vet.Token), HttpStatusCode.NotFound, "Messaging.NotFound");
        await ShouldFailAsync(await SendAsync(HttpMethod.Get, PortalUrl(neighbour, $"conversations/{second}/files/{fileId}/content"), neighbour.AccessToken), HttpStatusCode.NotFound, "Messaging.NotFound");

        // Token yüzeyleri ve izin
        (await SendAsync(HttpMethod.Get, StaffUrl(id), f.Portal.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "conversations"), f.Vet.Token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Messaging_Retry_Should_Not_Duplicate_And_Foreign_RequestId_Should_Conflict()
    {
        var f = await SeedMessagingAsync();
        var requestId = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => OwnerWritesAsync(f, "Tek mesaj", requestId, [("a.jpg", ResultJpeg)])));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created);
        var id = await QueryDbAsync(db => db.Conversations.Where(c => c.ClientId == f.Portal.ClientId).Select(c => c.Id).SingleAsync());
        var messageId = await QueryDbAsync(db => db.ConversationEntries.Where(e => e.ConversationId == id).Select(e => e.Id).SingleAsync());
        (await QueryDbAsync(db => db.StoredFiles.IgnoreQueryFilters().Where(x => x.TenantId == f.TenantId && x.Status == StoredFileStatus.Ready).ToListAsync()))
            .Should().ContainSingle().Which.OwnerId.Should().Be(messageId, "tekrarın ekleri geri silinir");

        // Klinik aynı kimliği kullanırsa başka mesaja denk gelir
        await ShouldFailAsync(await StaffRepliesAsync(f.Vet, id, "x", requestId), HttpStatusCode.Conflict, "Messaging.RequestIdConflict");
        var replyId = Guid.NewGuid();
        await JsonOkAsync(await StaffRepliesAsync(f.Vet, id, "Yanıt", replyId), HttpStatusCode.Created);
        await JsonOkAsync(await StaffRepliesAsync(f.Vet, id, "Yanıt", replyId), HttpStatusCode.Created);
        await ShouldFailAsync(await StaffRepliesAsync(f.Secretary, id, "Yanıt", replyId), HttpStatusCode.Conflict, "Messaging.RequestIdConflict");
        (await StaffReadsAsync(f.Vet, id)).GetProperty("conversation").GetProperty("messageCount").GetInt32().Should().Be(2);
        (await PostFormAsync(PortalUrl(f.Portal, "messages"), f.Portal.AccessToken, "x", Guid.Empty)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Messaging_Concurrent_First_Messages_Should_Share_One_Open_Conversation()
    {
        var f = await SeedMessagingAsync();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(i => OwnerWritesAsync(f, $"Mesaj {i}"))
                .Append(PostFormAsync("/api/v1/messaging/conversations", f.Vet.Token, "Klinikten", null, null, ("clientId", f.Portal.ClientId), ("petId", f.PetId))));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created);
        var conversation = await QueryDbAsync(db => db.Conversations.AsNoTracking().SingleAsync(c => c.ClientId == f.Portal.ClientId));
        conversation.MessageCount.Should().Be(5);
        var sequences = await QueryDbAsync(db => db.ConversationEntries.Where(e => e.ConversationId == conversation.Id).OrderBy(e => e.Sequence).Select(e => e.Sequence).ToListAsync());
        sequences.Should().Equal(Enumerable.Range(1, conversation.LastSequence));
    }

    [Fact]
    public async Task Messaging_Close_Should_Not_Hide_New_Message_And_Should_Be_Undoable()
    {
        var f = await SeedMessagingAsync();
        var id = await OwnerStartsAsync(f);
        var seen = (await StaffReadsAsync(f.Vet, id)).GetProperty("lastSequence").GetInt32();
        await OwnerStartsAsync(f, "Bir şey daha");

        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = seen }), HttpStatusCode.Conflict, "Messaging.NewMessageArrived");
        var current = (await StaffReadsAsync(f.Vet, id)).GetProperty("lastSequence").GetInt32();
        var closed = await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = current }));
        closed.GetProperty("canWrite").GetBoolean().Should().BeFalse();
        closed.GetProperty("writeBlockedReason").GetString().Should().Be("Closed");
        await ShouldFailAsync(await StaffRepliesAsync(f.Secretary, id, "Geç kalan yanıt"), HttpStatusCode.Conflict, "Messaging.ConversationClosed");
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/summary", f.Vet.Token))).GetProperty("closedTodayCount").GetInt32().Should().Be(1);

        // Geri al: sıra ve bekleme kaldığı yerden
        var reopened = await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "reopen"), f.Vet.Token));
        reopened.GetProperty("conversation").GetProperty("status").GetString().Should().Be("Open");
        reopened.GetProperty("conversation").GetProperty("turn").GetString().Should().Be("Clinic");

        // Kapalıyken hasta sahibi yazarsa aynı konuşma açılır; portal kapatma olayını görmez
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = reopened.GetProperty("lastSequence").GetInt32() }));
        (await OwnerStartsAsync(f, "Yeniden merhaba")).Should().Be(id);
        var portalView = await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, $"conversations/{id}"), f.Portal.AccessToken));
        Kinds(portalView).Should().OnlyContain(k => k == "OwnerMessage");

        // 7 günü geçen kapalı konuşma açılmaz, yenisi başlar; eski konuşmadan yazmak da yenisine gider
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = 100 }));
        await QueryDbAsync(db => db.Conversations.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.ClosedAtUtc, DateTime.UtcNow.AddDays(-8))));
        var next = (await JsonOkAsync(await OwnerWritesAsync(f, "Yeni konu", fields: ("conversationId", id)), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();
        next.Should().NotBe(id);
        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "reopen"), f.Vet.Token), HttpStatusCode.Conflict, "Messaging.AnotherConversationOpen");
    }

    [Fact]
    public async Task Messaging_Racing_Close_And_Owner_Message_Should_Never_Lose_The_Message()
    {
        var f = await SeedMessagingAsync();
        for (var round = 0; round < 4; round++)
        {
            var id = await OwnerStartsAsync(f, $"Tur {round}");
            var seen = (await StaffReadsAsync(f.Vet, id)).GetProperty("lastSequence").GetInt32();

            var close = SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = seen });
            var write = OwnerWritesAsync(f, $"Yarış {round}");
            await Task.WhenAll(close, write);

            (await write).StatusCode.Should().Be(HttpStatusCode.Created);
            (await close).StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
            var detail = (await StaffReadsAsync(f.Vet, id)).GetProperty("conversation");
            detail.GetProperty("status").GetString().Should().Be("Open", "yeni mesaj kapalı konuşmada kaybolmaz");
            detail.GetProperty("turn").GetString().Should().Be("Clinic");
        }
    }

    [Fact]
    public async Task Messaging_Disabled_Clinic_Should_Block_Writing_But_Keep_History_Readable()
    {
        var f = await SeedMessagingAsync(enabled: false);

        // Kapalı gelir
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/clinics/{f.ClinicId}/messaging-settings", f.Vet.Token))).GetProperty("isEnabled").GetBoolean().Should().BeFalse();
        (await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/summary", f.Vet.Token))).GetProperty("isEnabled").GetBoolean().Should().BeFalse();
        await ShouldFailAsync(await OwnerWritesAsync(f, "x"), HttpStatusCode.Conflict, "Messaging.Disabled");
        await ShouldFailAsync(await OwnerWritesAsync(f, "x", files: [("a.jpg", ResultJpeg)]), HttpStatusCode.Conflict, "Messaging.Disabled");
        (await QueryDbAsync(db => db.StoredFiles.AnyAsync(x => x.TenantId == f.TenantId))).Should().BeFalse("kapalıyken dosya hiç yazılmaz");
        await ShouldFailAsync(
            await PostFormAsync("/api/v1/messaging/conversations", f.Vet.Token, "x", null, null, ("clientId", f.Portal.ClientId)), HttpStatusCode.Conflict, "Messaging.Disabled");

        await SetMessagingAsync(f.Vet.Token, f.ClinicId, true);
        var id = await OwnerStartsAsync(f, "Eski yazışma");
        await SetMessagingAsync(f.Vet.Token, f.ClinicId, false);

        (await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "messaging"), f.Portal.AccessToken))).GetProperty("canWrite").GetBoolean().Should().BeFalse();
        Kinds(await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, $"conversations/{id}"), f.Portal.AccessToken))).Should().Equal("OwnerMessage");
        await ShouldFailAsync(await OwnerWritesAsync(f, "x"), HttpStatusCode.Conflict, "Messaging.Disabled");
        var detail = await StaffReadsAsync(f.Vet, id);
        detail.GetProperty("writeBlockedReason").GetString().Should().Be("Disabled");
        await ShouldFailAsync(await StaffRepliesAsync(f.Vet, id, "x"), HttpStatusCode.Conflict, "Messaging.Disabled");
        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "close"), f.Vet.Token, new { lastSequence = 1 }), HttpStatusCode.Conflict, "Messaging.Disabled");
    }

    [Fact]
    public async Task Messaging_ReadOnly_Subscription_Should_Block_Both_Sides()
    {
        var f = await SeedMessagingAsync();
        var id = await OwnerStartsAsync(f);
        await QueryDbAsync(async db =>
        {
            db.TenantSubscriptions.Remove(await db.TenantSubscriptions.SingleAsync(s => s.TenantId == f.TenantId));
            await db.SaveChangesAsync();
            db.TenantSubscriptions.Add(TenantSubscription.StartTrial(f.TenantId, SubscriptionPlanCode.Basic, DateTime.UtcNow.AddDays(-60), 14));
            return await db.SaveChangesAsync();
        });

        await ShouldFailAsync(await StaffRepliesAsync(f.Vet, id, "x"), HttpStatusCode.Forbidden, "Subscriptions.TenantReadOnly");
        await ShouldFailAsync(await OwnerWritesAsync(f, "x"), HttpStatusCode.Conflict, "Messaging.Disabled");
        (await StaffReadsAsync(f.Vet, id)).GetProperty("entries").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Messaging_After_Hours_Notice_Should_Be_Shown_Once_With_Next_Opening()
    {
        var f = await SeedMessagingAsync();
        await QueryDbAsync(async db =>
        {
            // Her gün 00:00-00:01 açık: test anında klinik kapalıdır, sıradaki açılış gece yarısıdır.
            db.AddRange(Enum.GetValues<DayOfWeek>().Select(d =>
                ClinicWorkingHour.Create(f.TenantId, f.ClinicId, d, false, new TimeOnly(0, 0), new TimeOnly(0, 1), null, null, DateTime.UtcNow)));
            return await db.SaveChangesAsync();
        });

        var first = await JsonOkAsync(await OwnerWritesAsync(f, "Gece sorusu"), HttpStatusCode.Created);
        var second = await JsonOkAsync(await OwnerWritesAsync(f, "Bir soru daha"), HttpStatusCode.Created);

        Kinds(first).Should().Equal("OwnerMessage", "AfterHoursNotice");
        first.GetProperty("entries")[1].GetProperty("eventAtUtc").GetDateTime().Should().BeAfter(DateTime.UtcNow);
        Kinds(second).Should().Equal("OwnerMessage", "AfterHoursNotice", "OwnerMessage");
        var messaging = await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, "messaging"), f.Portal.AccessToken));
        messaging.GetProperty("isClinicOpen").GetBoolean().Should().BeFalse();
        messaging.GetProperty("opensAtUtc").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public async Task Messaging_Owner_Should_Be_Limited_In_Ten_Minutes_And_Content_Validated()
    {
        var f = await SeedMessagingAsync();
        await ShouldFailAsync(await OwnerWritesAsync(f, "   "), HttpStatusCode.BadRequest, "Messaging.Validation");
        await ShouldFailAsync(await OwnerWritesAsync(f, new string('a', 4001)), HttpStatusCode.BadRequest, "Messaging.Validation");
        await ShouldFailAsync(
            await OwnerWritesAsync(f, null, files: Enumerable.Range(0, 6).Select(i => ($"{i}.jpg", ResultJpeg)).ToArray()), HttpStatusCode.BadRequest, "Messaging.Validation");
        await ShouldFailAsync(
            await OwnerWritesAsync(f, "ek", files: [("iyi.jpg", ResultJpeg), ("sahte.jpg", "MZ kötü"u8.ToArray())]), HttpStatusCode.UnsupportedMediaType, "Files.UnsupportedType");
        (await QueryDbAsync(db => db.StoredFiles.CountAsync(x => x.TenantId == f.TenantId && x.Status == StoredFileStatus.Ready)))
            .Should().Be(0, "reddedilen mesajın önceki ekleri geri silinir");

        for (var i = 0; i < 20; i++)
            (await OwnerWritesAsync(f, $"{i}")).StatusCode.Should().Be(HttpStatusCode.Created);
        await ShouldFailAsync(await OwnerWritesAsync(f, "21"), HttpStatusCode.TooManyRequests, "Messaging.TooManyMessages");
    }

    [Fact]
    public async Task Messaging_List_Should_Search_Filter_And_Order_By_Longest_Waiting()
    {
        var f = await SeedMessagingAsync();
        var first = await OwnerStartsAsync(f, "Karnesini kaybettim");
        var staff = new StaffContext(f.Vet.Token, f.TenantId, f.ClinicId);
        var other = await InviteAndAcceptAsync(staff);
        var second = (await JsonOkAsync(await PostFormAsync(PortalUrl(other, "messages"), other.AccessToken, "Fiyat %50 mi"), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(second, "assign"), f.Secretary.Token, new { userId = f.Vet.Id }));

        async Task<Guid[]> IdsAsync(string query) =>
            (await JsonOkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/messaging/conversations?{query}", f.Secretary.Token)))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToArray();

        (await IdsAsync("")).Should().Equal(first, second);
        (await IdsAsync("filter=WithoutPet")).Should().Equal(second);
        (await IdsAsync("filter=Veterinarian")).Should().Equal(second);
        (await IdsAsync("filter=Mine")).Should().BeEmpty();
        (await IdsAsync($"search={f.PetName}")).Should().Equal(first);
        (await IdsAsync("search=karnesi")).Should().Equal(first);
        (await IdsAsync("search=" + Uri.EscapeDataString("%50"))).Should().Equal(second);
        (await IdsAsync("search=" + Uri.EscapeDataString("%"))).Should().HaveCount(2, "tek karakter arama yapmaz");
        (await IdsAsync("status=Closed")).Should().BeEmpty();
        (await SendAsync(HttpMethod.Get, "/api/v1/messaging/conversations?pageSize=101", f.Vet.Token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var assignees = await JsonOkAsync(await SendAsync(HttpMethod.Get, "/api/v1/messaging/assignees", f.Vet.Token));
        assignees.EnumerateArray().Should().Contain(a => a.GetProperty("name").GetString() == "Ece Tuna" && a.GetProperty("isVeterinarian").GetBoolean())
            .And.Contain(a => a.GetProperty("title").GetString() == "Sekreter");
    }

    [Fact]
    public async Task Messaging_Pet_Link_Appointment_And_Follow_Up_Should_Be_Recorded_Within_The_Client()
    {
        var f = await SeedMessagingAsync();
        var id = (await JsonOkAsync(await PostFormAsync(PortalUrl(f.Portal, "messages"), f.Portal.AccessToken, "Genel soru"), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();
        var otherClient = await SeedClientAsync(f.TenantId);
        var otherPet = await SeedMessagingPetAsync(f.TenantId, otherClient.Id, "Yabancı");
        var (own, foreign) = await QueryDbAsync(async db =>
        {
            var mine = new Appointment(f.TenantId, f.ClinicId, f.PetId, DateTime.UtcNow.AddDays(2));
            var theirs = new Appointment(f.TenantId, f.ClinicId, otherPet, DateTime.UtcNow.AddDays(2));
            db.AddRange(mine, theirs);
            await db.SaveChangesAsync();
            return (mine.Id, theirs.Id);
        });

        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "pet"), f.Vet.Token, new { petId = otherPet }), HttpStatusCode.BadRequest, "Messaging.Validation");
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "pet"), f.Vet.Token, new { petId = f.PetId }));
        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "pet"), f.Vet.Token, new { petId = f.PetId }), HttpStatusCode.Conflict, "Messaging.PetAlreadyLinked");

        await ShouldFailAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "appointments"), f.Vet.Token, new { appointmentId = foreign }), HttpStatusCode.BadRequest, "Messaging.Validation");
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "appointments"), f.Vet.Token, new { appointmentId = own }));
        await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "appointments"), f.Vet.Token, new { appointmentId = own }));
        var followUp = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3));
        var detail = await JsonOkAsync(await SendAsync(HttpMethod.Post, StaffUrl(id, "follow-up"), f.Vet.Token, new { followUpOn = followUp }));

        Kinds(detail).Should().Equal("OwnerMessage", "PetLinked", "AppointmentCreated", "FollowUpCreated");
        var note = await QueryDbAsync(db => db.ClientContactNotes.AsNoTracking().SingleAsync(n => n.ClientId == f.Portal.ClientId));
        note.FollowUpOn.Should().Be(followUp);
        note.PetId.Should().Be(f.PetId);
        Kinds(await JsonOkAsync(await SendAsync(HttpMethod.Get, PortalUrl(f.Portal, $"conversations/{id}"), f.Portal.AccessToken)))
            .Should().Equal("OwnerMessage", "AppointmentCreated");
    }

    [Fact]
    public async Task Messaging_Anonymize_Should_Clear_Text_Close_Files_And_Delete_Should_Close_Conversation()
    {
        var f = await SeedMessagingAsync();
        var id = (await JsonOkAsync(await OwnerWritesAsync(f, MessageSecret, files: [("a.jpg", ResultJpeg)]), HttpStatusCode.Created))
            .GetProperty("conversation").GetProperty("id").GetGuid();

        var name = await QueryDbAsync(db => db.Clients.Where(c => c.Id == f.Portal.ClientId).Select(c => c.FullName).SingleAsync());
        var preview = await JsonOkAsync(await SendAsync(HttpMethod.Get, $"/api/v1/clients/{f.Portal.ClientId}/anonymization-preview", f.Vet.Token));
        var response = await SendAsync(HttpMethod.Post, $"/api/v1/clients/{f.Portal.ClientId}/anonymize", f.Vet.Token,
            new { confirmationName = name, rowVersion = preview.GetProperty("rowVersion").GetString() });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        var conversation = await QueryDbAsync(db => db.Conversations.AsNoTracking().SingleAsync(c => c.Id == id));
        conversation.IsOpen.Should().BeFalse();
        var entries = await QueryDbAsync(db => db.ConversationEntries.AsNoTracking().Where(e => e.ConversationId == id).ToListAsync());
        entries.Should().NotContain(e => e.Text != null && e.Text.Contains(MessageSecret));
        (await QueryDbAsync(db => db.StoredFiles.CountAsync(x => x.TenantId == f.TenantId && x.Status == StoredFileStatus.Ready))).Should().Be(0);
        (await QueryDbAsync(db => db.UserNotifications.CountAsync(n => n.TargetId == id))).Should().Be(0);

        // Silinen müşterinin açık konuşması sırada kalmaz
        var other = await SeedMessagingAsync();
        var otherId = await OwnerStartsAsync(other);
        (await SendAsync(HttpMethod.Delete, $"/api/v1/clients/{other.Portal.ClientId}", other.Vet.Token)).IsSuccessStatusCode.Should().BeTrue();
        (await QueryDbAsync(db => db.Conversations.AsNoTracking().SingleAsync(c => c.Id == otherId))).Status.Should().Be(ConversationStatus.Closed);
    }
}
