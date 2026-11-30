using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Hospitalizations;

/// <summary>Süreç denetimi bulgu 41: bakım talimatı hasta sahibine e-postayla gönderilir.</summary>
public sealed partial class CareInstructionIntegrationTests
{
    [Fact]
    public async Task Send_Email_Should_Queue_Instruction_To_Client_Email_And_Record_Trace()
    {
        var (client, clinicId, petId) = await AdminClientAsync();
        var email = $"sahip-{Guid.NewGuid():N}@example.com";
        await SetClientEmailOfPetAsync(petId, email);
        var id = await CreateInstructionAsync(client, new { ClinicId = clinicId, PetId = petId, Text = "Gunde iki kez yara bakimi yapin." });

        var response = await client.PostAsync($"/api/v1/care-instructions/{id}/send-email", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        result.GetProperty("maskedEmail").GetString().Should().StartWith("s***@");
        (await GetAsync(client, id)).GetProperty("lastEmailedAtUtc").ValueKind.Should().Be(JsonValueKind.String);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.OutboxMessages.AsNoTracking()
                .AnyAsync(m => m.Type == OutboxMessageTypes.Email && m.Payload.Contains(email) && m.Payload.Contains("yara bakimi")))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Send_Email_Should_Fail_When_Client_Has_No_Email()
    {
        var (client, clinicId, petId) = await AdminClientAsync();
        await SetClientEmailOfPetAsync(petId, null);
        var id = await CreateInstructionAsync(client, new { ClinicId = clinicId, PetId = petId, Text = "Su verin" });

        var response = await client.PostAsync($"/api/v1/care-instructions/{id}/send-email", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("CareInstructions.ClientEmailMissing");
    }

    private async Task SetClientEmailOfPetAsync(Guid petId, string? email)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pet = await db.Pets.AsNoTracking().SingleAsync(p => p.Id == petId);
        var owner = await db.Clients.SingleAsync(c => c.Id == pet.ClientId);
        owner.UpdateDetails(owner.FullName, email, owner.Phone, owner.Address, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }
}
