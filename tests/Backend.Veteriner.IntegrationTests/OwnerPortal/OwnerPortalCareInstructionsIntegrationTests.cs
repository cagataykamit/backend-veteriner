using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Domain.CareInstructions;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.OwnerPortal;

/// <summary>Süreç denetimi bulgu 41: bakım ve taburcu talimatı portalda hayvan sayfasında görünür.</summary>
public sealed partial class OwnerPortalIntegrationTests
{
    [Fact]
    public async Task Care_Instructions_Should_Be_Listed_For_Own_Pet_Newest_First_Without_Cancelled_Hospitalization()
    {
        var f = await SeedReadFixtureAsync();
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var discharged = new Hospitalization(f.Staff.TenantId, f.Staff.ClinicId, f.ActivePetId, null, now.AddDays(-3), null, "Gözlem", null, now.AddDays(-3));
            discharged.Discharge(now.AddDays(-1), null, now.AddDays(-1)).IsSuccess.Should().BeTrue();
            var cancelled = new Hospitalization(f.Staff.TenantId, f.Staff.ClinicId, f.ActivePetId, null, now.AddDays(-2), null, "Yanlış kayıt", null, now.AddDays(-2));
            cancelled.Cancel(Guid.NewGuid(), "Yanlış hastaya açıldı", now.AddDays(-2)).IsSuccess.Should().BeTrue();
            db.AddRange(discharged, cancelled);
            db.AddRange(
                new CareInstruction(f.Staff.TenantId, f.Staff.ClinicId, f.ActivePetId, null, null, null, Guid.NewGuid(), "Eski talimat", now.AddDays(-5)),
                new CareInstruction(f.Staff.TenantId, f.Staff.ClinicId, f.ActivePetId, discharged.Id, null, null, Guid.NewGuid(), "Taburcu talimatı", now.AddDays(-1)),
                new CareInstruction(f.Staff.TenantId, f.Staff.ClinicId, f.ActivePetId, cancelled.Id, null, null, Guid.NewGuid(), "İptal yatış talimatı", now));
            await db.SaveChangesAsync();
        }

        var (json, _) = await GetOkAsync($"/api/portal/v1/links/{f.Portal.LinkId}/pets/{f.ActivePetId}/care-instructions", f.Portal.AccessToken);

        var items = json.EnumerateArray().ToList();
        items.Select(i => i.GetProperty("text").GetString()).Should().Equal("Taburcu talimatı", "Eski talimat");
        items[0].GetProperty("hospitalizationDischargedAtUtc").ValueKind.Should().Be(System.Text.Json.JsonValueKind.String);
    }
}
