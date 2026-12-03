using System.Net;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.OwnerPortal;

/// <summary>
/// Portalda lab sonucu ve görüntüleme kaydı (ADR-031 AK-8 eki, PORTAL-012; docs/PORTAL_API_CONTRACT.md §15): hekim panelden paylaşır,
/// yalnız tamamlanmış sonuç paylaşılır, paylaşım geri alınır; portal yalnız paylaşılmış ve hâlâ geçerli sonucu, hekim yorumu ve iç not
/// olmadan gösterir; dosya yalnız o sonucun dosyasıdır; başka hesap / kapalı bağ / başka müşteri ve kiracı / paylaşılmamış sonuç 404;
/// okuma ve paylaşım denetime yazılır, bildirim yalnız ilk paylaşımda ve portal bağı varsa gider.
/// </summary>
public sealed partial class OwnerPortalIntegrationTests
{
    private const string OwnerNoteText = "Hemoglobin biraz yüksek, iki hafta sonra kontrole gelin.";
    private static readonly byte[] ResultPdf = "%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF"u8.ToArray();
    private static readonly byte[] ResultJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF"u8.ToArray(), 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01];

    private static readonly string[] ResultStaffPermissions =
    [
        PermissionCatalog.OwnerPortal.Manage,
        PermissionCatalog.LabResults.Read, PermissionCatalog.LabResults.Update,
        PermissionCatalog.Imaging.Read, PermissionCatalog.Imaging.Update,
    ];

    private sealed record ResultsFixture(
        StaffContext Staff,
        PortalSession Portal,
        Guid PetId,
        string PetName,
        Guid LabId,
        Guid LabFileId,
        Guid RequestedLabId,
        Guid RequestedLabFileId,
        Guid ImagingId,
        Guid ImagingFileId,
        Guid OtherClientPetId,
        Guid OtherClientLabId,
        Guid ForeignTenantPetId);

    private async Task<ResultsFixture> SeedResultsFixtureAsync()
    {
        var staff = await SeedStaffAsync(ResultStaffPermissions);
        var portal = await InviteAndAcceptAsync(staff);
        var now = DateTime.UtcNow;
        var userId = Guid.NewGuid();

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();

        var petName = $"Pamuk-{Guid.NewGuid():N}"[..12];
        var pet = new Pet(staff.TenantId, portal.ClientId, petName, speciesId);
        var otherClient = new Client(staff.TenantId, "Başka Sahip", now, email: $"other-{Guid.NewGuid():N}@example.com");
        var otherPet = new Pet(staff.TenantId, otherClient.Id, "Yabancı", speciesId);
        var foreignTenant = new Tenant($"PortalR-{Guid.NewGuid():N}"[..20], now);
        var foreignClient = new Client(foreignTenant.Id, "Yabancı Kiracı", now, email: $"fr-{Guid.NewGuid():N}@example.com");
        var foreignPet = new Pet(foreignTenant.Id, foreignClient.Id, "Uzak", speciesId);
        db.AddRange(pet, otherClient, otherPet, foreignTenant, foreignClient, foreignPet);

        LabResult Lab(Guid petId, bool resulted) => new(
            staff.TenantId, staff.ClinicId, petId, null, null, userId, resulted ? now.AddHours(-2) : null, "Hemogram",
            resulted ? "Hafif yükseklik." : null, resulted ? $"{Secret} hekim yorumu" : null, $"{Secret} iç not", now,
            resulted
                ? [new LabResultLineDraft("Hemoglobin", 18.4m, "g/dL", 12m, 17m), new LabResultLineDraft("Glukoz", 90m, "mg/dL", 70m, 110m)]
                : null);

        var lab = Lab(pet.Id, resulted: true);
        var requested = Lab(pet.Id, resulted: false);
        var otherLab = Lab(otherPet.Id, resulted: true);
        var imaging = ImagingRecord.Create(staff.TenantId, staff.ClinicId, pet.Id, null, false, now.AddHours(-1), ImagingModality.XRay,
            $"{Secret} açıklama", $"{Secret} klinik not", userId, now).Value!;
        db.AddRange(lab, requested, otherLab, imaging);

        async Task<StoredFile> FileAsync(StoredFileOwnerType ownerType, Guid ownerId, string name, StoredFileType type, byte[] content)
        {
            var file = new StoredFile(staff.TenantId, staff.ClinicId, ownerType, ownerId, name, type, userId, now);
            await storage.WriteAsync(file.StorageKey, new MemoryStream(content), CancellationToken.None);
            file.MarkReady(content.Length, new string('a', 64), now).IsSuccess.Should().BeTrue();
            db.StoredFiles.Add(file);
            return file;
        }

        var labFile = await FileAsync(StoredFileOwnerType.LabResult, lab.Id, "hemogram.pdf", StoredFileType.Pdf, ResultPdf);
        var requestedFile = await FileAsync(StoredFileOwnerType.LabResult, requested.Id, "istem.pdf", StoredFileType.Pdf, ResultPdf);
        var imagingFile = await FileAsync(StoredFileOwnerType.ImagingRecord, imaging.Id, "toraks.jpg", StoredFileType.Jpeg, ResultJpeg);
        await db.SaveChangesAsync();

        return new ResultsFixture(
            staff, portal, pet.Id, petName, lab.Id, labFile.Id, requested.Id, requestedFile.Id, imaging.Id, imagingFile.Id,
            otherPet.Id, otherLab.Id, foreignPet.Id);
    }

    private static string ResultsUrl(Guid linkId, Guid petId) => $"/api/portal/v1/links/{linkId}/pets/{petId}/results";

    private async Task<JsonElement> ShareAsync(string token, string resource, Guid id, object? body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await SendAsync(HttpMethod.Put, $"/api/v1/{resource}/{id}/owner-share", token, body ?? new { });
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, raw);
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    /// <summary>Outbox yükü JSON'dur (Türkçe harfler kaçışlı); e-posta, ASCII hayvan adıyla sayılır.</summary>
    private async Task<int> ResultSharedEmailCountAsync(string email, string petName)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.OutboxMessages.CountAsync(m =>
            m.Type == OutboxMessageTypes.Email && m.Payload.Contains(email) && m.Payload.Contains(petName));
    }

    private async Task<string?> CodeOfAsync(HttpMethod method, string url, string token, HttpStatusCode expected)
    {
        var response = await SendAsync(method, url, token);
        response.StatusCode.Should().Be(expected, url);
        return await IntegrationTestProblemDetails.ReadCodeAsync(response);
    }

    [Fact]
    public async Task Results_Should_Appear_Only_After_Share_Without_Internal_Fields_And_Disappear_After_Unshare()
    {
        var f = await SeedResultsFixtureAsync();
        var token = f.Staff.Token;
        var portalToken = f.Portal.AccessToken;
        var link = f.Portal.LinkId;

        // Paylaşılmadan önce: panel durumu kapalı, portal boş, detay 404
        var (before, _) = await GetOkAsync($"/api/v1/lab-results/{f.LabId}/owner-share", token);
        before.GetProperty("isShared").GetBoolean().Should().BeFalse();
        before.GetProperty("canShare").GetBoolean().Should().BeTrue();
        before.GetProperty("ownerPortalLinked").GetBoolean().Should().BeTrue();
        (await GetOkAsync(ResultsUrl(link, f.PetId), portalToken)).Json.GetArrayLength().Should().Be(0);
        (await CodeOfAsync(HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/lab/{f.LabId}", portalToken, HttpStatusCode.NotFound))
            .Should().Be("Portal.Results.NotFound");

        // İstenmiş (sonuçsuz) kayıt paylaşılamaz
        var (requestedState, _) = await GetOkAsync($"/api/v1/lab-results/{f.RequestedLabId}/owner-share", token);
        requestedState.GetProperty("canShare").GetBoolean().Should().BeFalse();
        requestedState.GetProperty("shareBlockedCode").GetString().Should().Be("OwnerResultShares.NotFinal");
        var notFinal = await SendAsync(HttpMethod.Put, $"/api/v1/lab-results/{f.RequestedLabId}/owner-share", token, new { ownerNote = "x" });
        notFinal.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(notFinal)).Should().Be("OwnerResultShares.NotFinal");

        // Paylaş: hekim notu, tek bildirim (içerik yok), not güncellemesi yeniden bildirmez
        var emailsBefore = await ResultSharedEmailCountAsync(f.Portal.Email, f.PetName);
        var shared = await ShareAsync(token, "lab-results", f.LabId, new { ownerNote = $"  {OwnerNoteText}  " });
        shared.GetProperty("isShared").GetBoolean().Should().BeTrue();
        shared.GetProperty("ownerNote").GetString().Should().Be(OwnerNoteText);
        shared.GetProperty("sharedAtUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(5));
        (await ResultSharedEmailCountAsync(f.Portal.Email, f.PetName)).Should().Be(emailsBefore + 1);
        (await LastEmailFieldToAsync(f.Portal.Email, "subject")).Should().EndWith($"{f.PetName} için yeni sonuç paylaşıldı");
        var body = await LastEmailBodyToAsync(f.Portal.Email);
        body.Should().Contain(f.PetName).And.Contain($"/pets/{f.PetId}");
        body.Should().NotContain("Hemogram").And.NotContain("Hemoglobin").And.NotContain(OwnerNoteText);

        await ShareAsync(token, "lab-results", f.LabId, new { ownerNote = OwnerNoteText + " Aç gelin." });
        (await ResultSharedEmailCountAsync(f.Portal.Email, f.PetName)).Should().Be(emailsBefore + 1, "not güncellemesi yeniden bildirmez");

        var imagingShared = await ShareAsync(token, "imaging-records", f.ImagingId, null);
        imagingShared.GetProperty("ownerNote").ValueKind.Should().Be(JsonValueKind.Null);
        (await ResultSharedEmailCountAsync(f.Portal.Email, f.PetName)).Should().Be(emailsBefore + 2);

        // Portal listesi: en yeni önce (görüntüleme 1 saat önce, lab 2 saat önce)
        var (list, _) = await GetOkAsync(ResultsUrl(link, f.PetId), portalToken);
        list.GetArrayLength().Should().Be(2);
        var imagingItem = list[0];
        imagingItem.GetProperty("resultId").GetGuid().Should().Be(f.ImagingId);
        imagingItem.GetProperty("kind").GetString().Should().Be("Imaging");
        imagingItem.GetProperty("modality").GetString().Should().Be("XRay");
        imagingItem.GetProperty("fileCount").GetInt32().Should().Be(1);
        imagingItem.GetProperty("hasOwnerNote").GetBoolean().Should().BeFalse();
        var labItem = list[1];
        labItem.GetProperty("resultId").GetGuid().Should().Be(f.LabId);
        labItem.GetProperty("kind").GetString().Should().Be("Lab");
        labItem.GetProperty("title").GetString().Should().Be("Hemogram");
        labItem.GetProperty("outOfRangeCount").GetInt32().Should().Be(1);
        labItem.GetProperty("fileCount").GetInt32().Should().Be(1);
        labItem.GetProperty("hasOwnerNote").GetBoolean().Should().BeTrue();

        // Lab detayı: değerler, referans ve işaret; hekim notu; yorum ve iç not yok
        var (labDetail, labRaw) = await GetOkAsync($"{ResultsUrl(link, f.PetId)}/lab/{f.LabId}", portalToken);
        labRaw.Should().NotContain("interpretation");
        labDetail.GetProperty("testName").GetString().Should().Be("Hemogram");
        labDetail.GetProperty("resultText").GetString().Should().Be("Hafif yükseklik.");
        labDetail.GetProperty("ownerNote").GetString().Should().StartWith(OwnerNoteText);
        labDetail.GetProperty("clinicName").GetString().Should().NotBeNullOrWhiteSpace();
        var lines = labDetail.GetProperty("lines");
        lines.EnumerateArray().Select(l => (l.GetProperty("parameterName").GetString(), l.GetProperty("flag").GetString()))
            .Should().BeEquivalentTo([("Hemoglobin", "High"), ("Glukoz", "Normal")]);
        lines[0].GetProperty("referenceHigh").GetDecimal().Should().Be(17m);
        var labFile = labDetail.GetProperty("files").EnumerateArray().Single();
        labFile.GetProperty("fileId").GetGuid().Should().Be(f.LabFileId);
        labFile.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["fileId", "fileName", "contentType", "kind", "sizeBytes"]);

        // Görüntüleme detayı: açıklama ve klinik not yok
        var (imagingDetail, _) = await GetOkAsync($"{ResultsUrl(link, f.PetId)}/imaging/{f.ImagingId}", portalToken);
        imagingDetail.GetProperty("modality").GetString().Should().Be("XRay");
        imagingDetail.TryGetProperty("clinicalNote", out _).Should().BeFalse();
        imagingDetail.GetProperty("files").EnumerateArray().Single().GetProperty("fileId").GetGuid().Should().Be(f.ImagingFileId);

        // Dosyalar: görüntüle (inline) ve indir (attachment)
        var inline = await SendAsync(HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/lab/{f.LabId}/files/{f.LabFileId}/content", portalToken);
        inline.StatusCode.Should().Be(HttpStatusCode.OK);
        inline.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await inline.Content.ReadAsByteArrayAsync()).Should().Equal(ResultPdf);
        var download = await SendAsync(
            HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/imaging/{f.ImagingId}/files/{f.ImagingFileId}/content?download=true", portalToken);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(ResultJpeg);

        // Denetim: portal okumaları ve paylaşım; hekim notu ve sonuç içeriği yazılmaz
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = await db.OwnerAccounts.AsNoTracking().SingleAsync(a => a.Email == f.Portal.Email);
            var reads = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action.StartsWith("Portal.Read.") && a.TargetId!.StartsWith($"OwnerAccountId={account.Id}"))
                .ToListAsync();
            reads.Select(a => a.Action).Distinct().Should().Contain([
                "Portal.Read.Results", "Portal.Read.LabResult", "Portal.Read.ImagingResult", "Portal.Read.ResultFile",
            ]);
            reads.Should().Contain(a => a.Action == "Portal.Read.ResultFile" && a.TargetId!.EndsWith($"FileId={f.LabFileId}"));

            var shares = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == "OwnerResultShare.Share" && a.TargetId!.Contains(f.LabId.ToString()))
                .ToListAsync();
            shares.Should().HaveCount(2);
            shares.Should().OnlyContain(a => a.Success && (a.RequestPayload == null || !a.RequestPayload.Contains("Hemoglobin biraz")));
        }

        // Paylaşımı kaldır: portalda anında kaybolur, dosya da kapanır; tekrar kaldırmak idempotent
        var unshare = await SendAsync(HttpMethod.Delete, $"/api/v1/lab-results/{f.LabId}/owner-share", token);
        unshare.StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Delete, $"/api/v1/lab-results/{f.LabId}/owner-share", token)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (afterUnshare, _) = await GetOkAsync(ResultsUrl(link, f.PetId), portalToken);
        afterUnshare.EnumerateArray().Select(i => i.GetProperty("resultId").GetGuid()).Should().Equal(f.ImagingId);
        (await CodeOfAsync(HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/lab/{f.LabId}", portalToken, HttpStatusCode.NotFound))
            .Should().Be("Portal.Results.NotFound");
        (await CodeOfAsync(HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/lab/{f.LabId}/files/{f.LabFileId}/content", portalToken, HttpStatusCode.NotFound))
            .Should().Be("Portal.Results.NotFound");

        // Paylaşıldıktan sonra iptal edilen kayıt portalda görünmez
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var record = await db.ImagingRecords.SingleAsync(r => r.Id == f.ImagingId);
            record.Cancel(Guid.NewGuid(), "Yanlış hastaya girildi", DateTime.UtcNow).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
        }

        (await GetOkAsync(ResultsUrl(link, f.PetId), portalToken)).Json.GetArrayLength().Should().Be(0);
        (await CodeOfAsync(HttpMethod.Get, $"{ResultsUrl(link, f.PetId)}/imaging/{f.ImagingId}", portalToken, HttpStatusCode.NotFound))
            .Should().Be("Portal.Results.NotFound");
        var (cancelledState, _) = await GetOkAsync($"/api/v1/imaging-records/{f.ImagingId}/owner-share", token);
        cancelledState.GetProperty("canShare").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Results_Should_Deny_Foreign_Account_Foreign_Pets_Wrong_Result_Or_File_Other_Clinic_And_Closed_Link()
    {
        var f = await SeedResultsFixtureAsync();
        var token = f.Staff.Token;
        var link = f.Portal.LinkId;
        await ShareAsync(token, "lab-results", f.LabId, new { ownerNote = OwnerNoteText });
        await ShareAsync(token, "imaging-records", f.ImagingId, null);

        // Başka müşterinin hayvanının sonucu da paylaşılmış olsun
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var other = await db.LabResults.AsNoTracking().SingleAsync(l => l.Id == f.OtherClientLabId);
            var share = OwnerResultShare.Create(
                f.Staff.TenantId, f.Staff.ClinicId, other.PetId, OwnerResultKind.LabResult, other.Id, DateTime.UtcNow);
            share.Share(null, Guid.NewGuid(), DateTime.UtcNow).IsSuccess.Should().BeTrue();
            db.OwnerResultShares.Add(share);
            await db.SaveChangesAsync();
        }

        var baseUrl = ResultsUrl(link, f.PetId);
        string[] endpoints =
        [
            baseUrl,
            $"{baseUrl}/lab/{f.LabId}",
            $"{baseUrl}/imaging/{f.ImagingId}",
            $"{baseUrl}/lab/{f.LabId}/files/{f.LabFileId}/content",
        ];

        // Başka hesabın bağı: 404 Portal.Links.NotFound; personel token'ı: 401
        var second = await InviteAndAcceptAsync(f.Staff);
        foreach (var url in endpoints)
        {
            (await CodeOfAsync(HttpMethod.Get, url, second.AccessToken, HttpStatusCode.NotFound)).Should().Be("Portal.Links.NotFound", url);
            (await SendAsync(HttpMethod.Get, url, token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, url);
        }

        // Başka müşterinin / başka kiracının / olmayan hayvanı: 404 Portal.Pets.NotFound
        foreach (var petId in new[] { f.OtherClientPetId, f.ForeignTenantPetId, Guid.NewGuid() })
        {
            foreach (var url in new[] { ResultsUrl(link, petId), $"{ResultsUrl(link, petId)}/lab/{f.OtherClientLabId}" })
                (await CodeOfAsync(HttpMethod.Get, url, f.Portal.AccessToken, HttpStatusCode.NotFound)).Should().Be("Portal.Pets.NotFound", url);
        }

        // Kendi hayvanının yolundan başka hayvanın sonucu, paylaşılmamış sonuç, yanlış tür, bilinmeyen tür: 404 Portal.Results.NotFound
        foreach (var url in new[]
                 {
                     $"{baseUrl}/lab/{f.OtherClientLabId}",
                     $"{baseUrl}/lab/{f.RequestedLabId}",
                     $"{baseUrl}/imaging/{f.LabId}",
                     $"{baseUrl}/lab/{f.ImagingId}",
                     $"{baseUrl}/lab/{Guid.NewGuid()}",
                     $"{baseUrl}/xray/{f.LabId}/files/{f.LabFileId}/content",
                     $"{baseUrl}/lab/{f.RequestedLabId}/files/{f.RequestedLabFileId}/content",
                 })
        {
            (await CodeOfAsync(HttpMethod.Get, url, f.Portal.AccessToken, HttpStatusCode.NotFound)).Should().Be("Portal.Results.NotFound", url);
        }

        // Paylaşılmış sonucun yolundan başka sonucun dosyası: 404 Files.NotFound
        foreach (var url in new[]
                 {
                     $"{baseUrl}/lab/{f.LabId}/files/{f.RequestedLabFileId}/content",
                     $"{baseUrl}/lab/{f.LabId}/files/{f.ImagingFileId}/content",
                     $"{baseUrl}/imaging/{f.ImagingId}/files/{f.LabFileId}/content",
                 })
        {
            (await CodeOfAsync(HttpMethod.Get, url, f.Portal.AccessToken, HttpStatusCode.NotFound)).Should().Be("Files.NotFound", url);
        }

        // Başka kliniğin personeli paylaşamaz ve durumu göremez; güncelleme izni olmayan paylaşamaz
        var otherClinicStaff = await SeedStaffAsync(ResultStaffPermissions);
        (await CodeOfAsync(HttpMethod.Get, $"/api/v1/lab-results/{f.LabId}/owner-share", otherClinicStaff.Token, HttpStatusCode.NotFound))
            .Should().Be("LabResults.NotFound");
        (await CodeOfAsync(HttpMethod.Delete, $"/api/v1/imaging-records/{f.ImagingId}/owner-share", otherClinicStaff.Token, HttpStatusCode.NotFound))
            .Should().Be("ImagingRecords.NotFound");
        var readOnly = await SeedStaffAsync([PermissionCatalog.LabResults.Read]);
        (await SendAsync(HttpMethod.Put, $"/api/v1/lab-results/{f.LabId}/owner-share", readOnly.Token, new { }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Not sınırı
        var tooLong = await SendAsync(HttpMethod.Put, $"/api/v1/lab-results/{f.LabId}/owner-share", token, new { ownerNote = new string('a', 1001) });
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Kapatılan bağ: anında 404
        (await SendAsync(HttpMethod.Post, $"/api/v1/clients/{f.Portal.ClientId}/portal-links/{link}/close", token))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        foreach (var url in endpoints)
            (await CodeOfAsync(HttpMethod.Get, url, f.Portal.AccessToken, HttpStatusCode.NotFound)).Should().Be("Portal.Links.NotFound", url);
    }

    [Fact]
    public async Task Share_Without_Portal_Link_Should_Be_Saved_Without_Notification()
    {
        var staff = await SeedStaffAsync(ResultStaffPermissions);
        var client = await SeedClientAsync(staff.TenantId);
        var petName = $"Sahipsiz-{Guid.NewGuid():N}"[..14];
        Guid labId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
            var pet = new Pet(staff.TenantId, client.Id, petName, speciesId);
            var lab = new LabResult(staff.TenantId, staff.ClinicId, pet.Id, null, null, Guid.NewGuid(), DateTime.UtcNow, "Biyokimya",
                "Normal", null, null, DateTime.UtcNow);
            db.AddRange(pet, lab);
            await db.SaveChangesAsync();
            labId = lab.Id;
        }

        var shared = await ShareAsync(staff.Token, "lab-results", labId, null);

        shared.GetProperty("isShared").GetBoolean().Should().BeTrue();
        shared.GetProperty("ownerPortalLinked").GetBoolean().Should().BeFalse();
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.OwnerResultShares.AsNoTracking().SingleAsync(s => s.ResultId == labId)).IsShared.Should().BeTrue();
            (await db.OutboxMessages.AnyAsync(m => m.Payload.Contains(petName))).Should().BeFalse();
        }
    }
}
