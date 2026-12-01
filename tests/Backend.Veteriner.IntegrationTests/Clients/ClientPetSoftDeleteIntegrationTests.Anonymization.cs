using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Domain.WhatsApp;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Clients;

/// <summary>Süreç denetimi bulgu 53 (silme ön kontrolü) ve 54 (KVKK anonimleştirme, ADR-055).</summary>
public sealed partial class ClientPetSoftDeleteIntegrationTests
{
    // Özellik: kısmi sınıfta statik alan başlatma sırası dosya sırasına bağlıdır.
    private static string[] AnonymizerPermissions =>
        [.. ManagerPermissions, PermissionCatalog.Clients.Anonymize, PermissionCatalog.OwnerPortal.Manage];

    [Fact]
    public async Task Deletion_Check_Should_Show_Debt_Next_Appointment_And_Block_Anonymization_The_Same_Way()
    {
        var ctx = await SeedAsync();
        var petId = await ctx.CreatePetAsync("KontrolPet");
        await ctx.SeedChargeAsync(300m, petId);
        var appointmentId = await ctx.SeedFutureAppointmentAsync(petId);
        var http = await ctx.NewHttpAsync(AnonymizerPermissions);

        var check = await http.GetFromJsonAsync<JsonElement>($"/api/v1/clients/{ctx.ClientId}/deletion-check");

        check.GetProperty("canDelete").GetBoolean().Should().BeFalse();
        check.GetProperty("reasons").EnumerateArray().Select(r => r.GetString())
            .Should().Equal(RecordDeletionBlockers.OpenAccount, RecordDeletionBlockers.FutureAppointments);
        check.GetProperty("outstandingAmount").GetDecimal().Should().Be(300m);
        check.GetProperty("nextAppointmentAtUtc").ValueKind.Should().Be(JsonValueKind.String);
        check.GetProperty("openErasureRequestId").ValueKind.Should().Be(JsonValueKind.Null);

        var preview = await http.GetFromJsonAsync<JsonElement>($"/api/v1/clients/{ctx.ClientId}/anonymization-preview");
        preview.GetProperty("canAnonymize").GetBoolean().Should().BeFalse();
        var response = await http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/anonymize", new
        {
            confirmationName = ctx.ClientName,
            rowVersion = preview.GetProperty("rowVersion").GetString(),
        });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Clients.AnonymizeBlocked");
        appointmentId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Anonymize_Should_Clear_Personal_Data_Keep_History_Close_Link_And_Answer_Request()
    {
        var ctx = await SeedAsync();
        var petId = await ctx.CreatePetAsync("AnonPamuk");
        var chargeId = await ctx.SeedChargeAsync(250m, petId);
        (await ctx.PayAsync(250m, chargeId)).StatusCode.Should().Be(HttpStatusCode.Created);
        await ctx.SeedAppliedVaccinationAsync(petId);
        var (linkId, requestId, ownerEmail) = await ctx.SeedErasureRequestAsync();
        var http = await ctx.NewHttpAsync(AnonymizerPermissions);
        Guid whatsAppMessageId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            // ADR-057: WhatsApp gönderim geçmişindeki numara ve parametreler de silinir.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = (await db.Clients.AsNoTracking().SingleAsync(c => c.Id == ctx.ClientId)).TenantId;
            var message = WhatsAppMessage.Create(
                tenantId, ctx.ClinicId, WhatsAppMessageKind.AppointmentReminder, Guid.NewGuid(), ctx.ClientId, "905321119988",
                "randevu", "tr", "[\"AnonPamuk\",\"02.12.2026 10:30\",\"Klinik\",\"0212\"]", $"wa:anon:{Guid.NewGuid():N}", null, null, DateTime.UtcNow);
            db.WhatsAppMessages.Add(message);
            await db.SaveChangesAsync();
            whatsAppMessageId = message.Id;
        }

        var check =await http.GetFromJsonAsync<JsonElement>($"/api/v1/clients/{ctx.ClientId}/deletion-check");
        check.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        check.GetProperty("openErasureRequestId").GetGuid().Should().Be(requestId);

        var preview = await http.GetFromJsonAsync<JsonElement>($"/api/v1/clients/{ctx.ClientId}/anonymization-preview");
        preview.GetProperty("canAnonymize").GetBoolean().Should().BeTrue();
        preview.GetProperty("petCount").GetInt32().Should().Be(1);
        preview.GetProperty("clinicalRecordCount").GetInt32().Should().Be(1);
        preview.GetProperty("financialRecordCount").GetInt32().Should().Be(2);
        preview.GetProperty("activePortalLinkCount").GetInt32().Should().Be(1);
        preview.GetProperty("openDataRequests").EnumerateArray().Single().GetProperty("id").GetGuid().Should().Be(requestId);
        var rowVersion = preview.GetProperty("rowVersion").GetString();

        // İkinci adım: ad uymazsa hiçbir şey değişmez.
        var mismatch = await http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/anonymize", new { confirmationName = "Başka Biri", rowVersion });
        mismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(mismatch)).Should().Be("Clients.AnonymizeConfirmationMismatch");

        var response = await http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/anonymize", new
        {
            confirmationName = $"  {ctx.ClientName.ToUpperInvariant()} ",
            rowVersion,
            dataRequestId = requestId,
            responseNote = "Kişisel verileriniz anonimleştirildi; yasal saklama gereken klinik ve mali kayıtlar korunmuştur.",
        });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());

        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var client = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == ctx.ClientId);
            client.FullName.Should().Be(AnonymizedValues.ClientFullName);
            client.Email.Should().BeNull();
            client.Phone.Should().BeNull();
            client.AnonymizedByUserId.Should().NotBeNull();
            client.IsDeleted.Should().BeTrue();
            var pet = await db.Pets.AsNoTracking().SingleAsync(p => p.Id == petId);
            pet.Name.Should().Be(AnonymizedValues.PetName);
            pet.AnonymizedAtUtc.Should().NotBeNull();
            (await db.Charges.AsNoTracking().CountAsync(c => c.ClientId == ctx.ClientId)).Should().Be(1, "mali kayıt saklanır");
            (await db.Vaccinations.AsNoTracking().CountAsync(v => v.PetId == petId)).Should().Be(1, "klinik kayıt saklanır");
            var link = await db.OwnerAccountClientLinks.AsNoTracking().SingleAsync(l => l.Id == linkId);
            link.CloseReason.Should().Be(OwnerAccountClientLinkCloseReason.ClientAnonymized);
            var request = await db.OwnerDataRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
            request.Status.Should().Be(OwnerDataRequestStatus.Completed);
            var whatsApp = await db.WhatsAppMessages.AsNoTracking().SingleAsync(m => m.Id == whatsAppMessageId);
            whatsApp.RecipientPhone.Should().BeEmpty();
            whatsApp.ParametersJson.Should().Be("[]");
            (await db.OutboxMessages.AsNoTracking().AnyAsync(m => m.Type == OutboxMessageTypes.Email && m.Payload.Contains(ownerEmail)))
                .Should().BeTrue("talep yanıtı portal hesabının adresine gider");
        }

        // Geçmiş listelerde ad anonim görünür; geri yükleme yok; tekrar istek işlem yapmadan başarılı.
        var payments = await GetJsonAsync(ctx.Http, $"/api/v1/payments?clinicId={ctx.ClinicId}&clientId={ctx.ClientId}&pageSize=10");
        payments.GetProperty("items").EnumerateArray().Single().GetProperty("clientName").GetString().Should().Be(AnonymizedValues.ClientFullName);
        var card = await http.GetFromJsonAsync<JsonElement>($"/api/v1/clients/{ctx.ClientId}");
        card.GetProperty("anonymizedAtUtc").ValueKind.Should().Be(JsonValueKind.String);
        await ExpectConflictAsync(http.PostAsync($"/api/v1/clients/{ctx.ClientId}/restore", null), "Clients.Anonymized");
        (await http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/anonymize", new { confirmationName = "x", rowVersion }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Anonymization_Endpoints_Should_Require_Anonymize_Permission()
    {
        var ctx = await SeedAsync();

        (await ctx.Http.GetAsync($"/api/v1/clients/{ctx.ClientId}/anonymization-preview")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ctx.Http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/anonymize", new { confirmationName = ctx.ClientName, rowVersion = "AAAAAAAAAAE=" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private sealed partial class DeletionTestContext
    {
        public async Task<(Guid LinkId, Guid RequestId, string OwnerEmail)> SeedErasureRequestAsync()
        {
            var ownerEmail = $"portal-{Guid.NewGuid():N}@example.com";
            await using var scope = Services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = OwnerAccount.Create(ownerEmail, "Portal Sahibi", DateTime.UtcNow);
            var link = OwnerAccountClientLink.Create(account.Id, TenantId, ClinicId, ClientId, UserId, DateTime.UtcNow);
            var request = OwnerDataRequest.Create(link, OwnerDataRequestType.Erasure, "Verilerimin silinmesini istiyorum.", DateTime.UtcNow).Value!;
            db.AddRange(account, link, request);
            await db.SaveChangesAsync();
            return (link.Id, request.Id, ownerEmail);
        }
    }
}
