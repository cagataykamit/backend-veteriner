using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Devices;

/// <summary>
/// Cihaz entegrasyonu uçtan uca (ADR-059; docs/DEVICE_INTEGRATION_API_CONTRACT.md): köprü ekleme ve anahtar, durum bildirimi, HL7 ORU
/// mesajının cihaz numarasıyla otomatik eşleşmesi, aynı mesajın tekrarı, DICOM'un Eşleşmeyen sonuçlara düşüp elle bağlanması ve
/// önizlemenin görüntüleme kaydına eklenmesi, ayrıştırılamayan ham mesaj, anahtar döndürme/iptal ve şema ayrımı. Veri sentetiktir.
/// </summary>
public sealed class DeviceIntegrationIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Bridges = "/api/v1/device-bridges";
    private const string Results = "/api/v1/device-results";
    private const string Bridge = "/api/v1/bridge";

    private static readonly string[] Permissions =
    [
        PermissionCatalog.DeviceBridges.Manage, PermissionCatalog.DeviceResults.Manage, PermissionCatalog.LabResults.Read,
        PermissionCatalog.LabResults.Create, PermissionCatalog.Imaging.Read,
    ];

    private readonly CustomWebApplicationFactory _factory;

    public DeviceIntegrationIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Hl7_Result_With_Device_Code_Should_Match_Automatically_And_Be_Idempotent()
    {
        var env = await SeedAsync();
        var key = await env.CreateBridgeAsync("Laboratuvar köprüsü");
        var bridge = BridgeClient(key.PlainTextKey);

        var codeResponse = await env.Http.PostAsync($"/api/v1/pets/{env.PetId}/device-code", null);
        codeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var code = (await codeResponse.Content.ReadFromJsonAsync<DeviceMatchCodeDto>())!.Code;
        DeviceMatchCode.TryNormalize(code, out _).Should().BeTrue();
        (await (await env.Http.PostAsync($"/api/v1/pets/{env.PetId}/device-code", null)).Content.ReadFromJsonAsync<DeviceMatchCodeDto>())!
            .Code.Should().Be(code, "hastanın numarası kalıcıdır");

        var heartbeat = await bridge.PostAsJsonAsync($"{Bridge}/heartbeat", new
        {
            bridgeVersion = "0.1.0", machineName = "KLINIK-PC", queueLength = 2, listeners = new[] { new { kind = "hl7-mllp", port = 2575 } },
        });
        heartbeat.StatusCode.Should().Be(HttpStatusCode.OK, await heartbeat.Content.ReadAsStringAsync());
        (await heartbeat.Content.ReadFromJsonAsync<DeviceBridgeHeartbeatResultDto>())!.UploadsAllowed.Should().BeTrue();

        var raw = Hl7Oru(code);
        var body = LabBody(raw, code);
        var first = await bridge.PostAsJsonAsync($"{Bridge}/lab-messages", body);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var uploaded = (await first.Content.ReadFromJsonAsync<DeviceUploadResultDto>())!;
        uploaded.Matched.Should().BeTrue();
        uploaded.Duplicate.Should().BeFalse();

        var again = (await (await bridge.PostAsJsonAsync($"{Bridge}/lab-messages", body)).Content.ReadFromJsonAsync<DeviceUploadResultDto>())!;
        again.Duplicate.Should().BeTrue();
        again.Id.Should().Be(uploaded.Id);

        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var labs = await db.LabResults.Include(l => l.Lines).Where(l => l.PetId == env.PetId).ToListAsync();
            labs.Should().ContainSingle("tekrar eden mesaj ikinci lab sonucu açmaz");
            labs[0].Lines.Select(l => l.ParameterName).Should().Contain(["WBC", "HGB"]);
            labs[0].ResultText.Should().Contain("Morfoloji");
            (await db.DeviceResults.CountAsync(r => r.BridgeId == key.Bridge.Id)).Should().Be(1);
        }

        var petResults = (await env.Http.GetFromJsonAsync<PagedResult<DeviceResultListItemDto>>($"{Results}?petId={env.PetId}"))!;
        petResults.Items.Should().ContainSingle().Which.MatchedAutomatically.Should().BeTrue();

        var list = (await env.Http.GetFromJsonAsync<DeviceBridgeListDto>(Bridges))!;
        var listed = list.Items.Single(b => b.Id == key.Bridge.Id);
        listed.IsOnline.Should().BeTrue();
        listed.QueueLength.Should().Be(2);
        listed.MachineName.Should().Be("KLINIK-PC");
        list.FeatureEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task Unmatched_Dicom_Should_Wait_In_Box_And_Link_By_Hand_With_Preview()
    {
        var env = await SeedAsync();
        var key = await env.CreateBridgeAsync("Röntgen köprüsü");
        var bridge = BridgeClient(key.PlainTextKey);
        var dicom = await SampleDicom.CreateAsync("CIHAZ-7", width: 128, height: 96);

        var uploaded = await UploadDicomAsync(bridge, dicom);
        uploaded.Matched.Should().BeFalse();
        uploaded.Status.Should().Be(DeviceResultStatus.Unmatched);
        (await UploadDicomAsync(bridge, dicom)).Duplicate.Should().BeTrue("aynı SOP Instance UID ikinci kez kaydedilmez");

        var box = (await env.Http.GetFromJsonAsync<PagedResult<DeviceResultListItemDto>>($"{Results}?status=1"))!;
        var item = box.Items.Should().ContainSingle(r => r.Id == uploaded.Id).Subject;
        item.DevicePatientId.Should().Be("CIHAZ-7");
        item.ImagingModality.Should().Be(ImagingModality.XRay);
        item.HasPreview.Should().BeTrue();
        (await env.Http.GetFromJsonAsync<DeviceBridgeListDto>(Bridges))!.UnmatchedResultCount.Should().Be(1);

        var preview = await env.Http.GetAsync($"{Results}/{uploaded.Id}/preview");
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        SampleDicom.ReadPngSize(await preview.Content.ReadAsByteArrayAsync()).Should().Be((128, 96));
        var original = await env.Http.GetByteArrayAsync($"{Results}/{uploaded.Id}/raw");
        original.Should().Equal(dicom);

        var link = await env.Http.PostAsJsonAsync($"{Results}/{uploaded.Id}/link", new { petId = env.PetId });
        link.StatusCode.Should().Be(HttpStatusCode.OK, await link.Content.ReadAsStringAsync());
        var linked = (await link.Content.ReadFromJsonAsync<DeviceResultListItemDto>())!;
        linked.Status.Should().Be(DeviceResultStatus.Matched);
        linked.MatchedAutomatically.Should().BeFalse();

        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var record = await db.ImagingRecords.SingleAsync(r => r.Id == linked.ImagingRecordId);
            record.PetId.Should().Be(env.PetId);
            record.Modality.Should().Be(ImagingModality.XRay);
            var files = await db.StoredFiles.Where(f => f.OwnerType == StoredFileOwnerType.ImagingRecord && f.OwnerId == record.Id).ToListAsync();
            files.Should().ContainSingle().Which.Status.Should().Be(StoredFileStatus.Ready);
        }

        (await env.Http.PostAsJsonAsync($"{Results}/{uploaded.Id}/link", new { petId = env.PetId })).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "sonuç bir kez bağlanır");
    }

    [Fact]
    public async Task Raw_Message_Without_Parser_Should_Be_Stored_But_Not_Linkable()
    {
        var env = await SeedAsync();
        var key = await env.CreateBridgeAsync("Biyokimya köprüsü");
        var raw = Encoding.UTF8.GetBytes("MNCHIP|ham|ornek|ALT=45");

        var response = await BridgeClient(key.PlainTextKey).PostAsJsonAsync($"{Bridge}/lab-messages", new
        {
            deviceName = "MNCHIP Pointcare", protocol = "tcp-raw", receivedAtUtc = DateTime.UtcNow,
            rawBase64 = Convert.ToBase64String(raw), rawContentType = "text/plain",
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var uploaded = (await response.Content.ReadFromJsonAsync<DeviceUploadResultDto>())!;

        var link = await env.Http.PostAsJsonAsync($"{Results}/{uploaded.Id}/link", new { petId = env.PetId });
        link.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(link)).Should().Be("DeviceResults.NotParsed");
        (await env.Http.GetByteArrayAsync($"{Results}/{uploaded.Id}/raw")).Should().Equal(raw);

        var stale = await env.Http.PostAsJsonAsync(
            $"{Results}/{uploaded.Id}/dismiss", new { note = "Eski sürüm", rowVersion = Convert.ToBase64String(new byte[8]) });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, "başkası önce davrandıysa 500 değil 409");
        (await IntegrationTestProblemDetails.ReadCodeAsync(stale)).Should().Be("DeviceResults.ConcurrencyConflict");

        var dismiss = await env.Http.PostAsJsonAsync($"{Results}/{uploaded.Id}/dismiss", new { note = "Kalibrasyon ölçümü" });
        dismiss.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dismiss.Content.ReadFromJsonAsync<DeviceResultListItemDto>())!.Status.Should().Be(DeviceResultStatus.Dismissed);
    }

    [Fact]
    public async Task Keys_Should_Rotate_Revoke_And_Not_Cross_Schemes()
    {
        var env = await SeedAsync();
        var created = await env.CreateBridgeAsync("Anahtar denemesi");
        var oldKey = created.PlainTextKey;
        oldKey.Should().StartWith("vtb_");

        (await BridgeClient(oldKey).GetAsync(Bridges)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "köprü anahtarı panelde geçmez");
        (await env.Http.PostAsJsonAsync($"{Bridge}/heartbeat", new { })).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "panel JWT'si köprü ucunda geçmez");
        (await _factory.CreateClient().PostAsJsonAsync($"{Bridge}/heartbeat", new { })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var rotate = await env.Http.PostAsync($"{Bridges}/{created.Bridge.Id}/rotate-key", null);
        rotate.StatusCode.Should().Be(HttpStatusCode.OK);
        rotate.Headers.CacheControl!.NoStore.Should().BeTrue();
        var newKey = (await rotate.Content.ReadFromJsonAsync<DeviceBridgeKeyDto>())!.PlainTextKey;

        (await BridgeClient(oldKey).PostAsJsonAsync($"{Bridge}/heartbeat", new { })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await BridgeClient(newKey).PostAsJsonAsync($"{Bridge}/heartbeat", new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await env.Http.PostAsync($"{Bridges}/{created.Bridge.Id}/revoke", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var revoked = await BridgeClient(newKey).PostAsJsonAsync($"{Bridge}/heartbeat", new { });
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await IntegrationTestProblemDetails.ReadCodeAsync(revoked)).Should().Be(DeviceBridgeErrors.Revoked.Code);

        var other = await SeedAsync();
        (await other.Http.PostAsync($"{Bridges}/{created.Bridge.Id}/rotate-key", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "başka kiracının köprüsü görünmez");
    }

    private HttpClient BridgeClient(string key)
    {
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Add(DeviceBridgeAuth.HeaderName, key);
        return http;
    }

    private static async Task<DeviceUploadResultDto> UploadDicomAsync(HttpClient bridge, byte[] dicom)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(dicom);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/dicom");
        form.Add(file, "file", "goruntu.dcm");
        form.Add(new StringContent("Regius Σ II"), "deviceName");
        var response = await bridge.PostAsync($"{Bridge}/dicom-instances", form);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<DeviceUploadResultDto>())!;
    }

    /// <summary>Örnek HL7 v2.5 ORU^R01 (sentetik): cihaz numarası PID-3'te.</summary>
    private static byte[] Hl7Oru(string code) => Encoding.UTF8.GetBytes(string.Join('\r',
        "MSH|^~\\&|VH3|HASVET|VETINITY|KLINIK|20261204093000||ORU^R01|MSG0001|P|2.5",
        $"PID|1||{code}||Deneme^Pati",
        "OBR|1||S-1|CBC^Hemogram",
        "OBX|1|NM|WBC^WBC||12.5|10^9/L|6.0-17.0|N|||F",
        "OBX|2|NM|HGB^HGB||15.1|g/dL|12.0-18.0|N|||F",
        "OBX|3|ST|MORF^Morfoloji||Anizositoz +||||||F") + "\r");

    private static object LabBody(byte[] raw, string code) => new
    {
        deviceName = "Hasvet VH3",
        protocol = "hl7-mllp",
        receivedAtUtc = DateTime.UtcNow,
        rawBase64 = Convert.ToBase64String(raw),
        rawContentType = "application/hl7-v2",
        parsed = new
        {
            testName = "Hemogram",
            resultAtUtc = DateTime.UtcNow,
            candidateCodes = new[] { code, "S-1" },
            patientId = code,
            lines = new object[]
            {
                new { name = "WBC", code = "WBC", value = "12.5", unit = "10^9/L", referenceRange = "6.0-17.0", flag = "N" },
                new { name = "HGB", code = "HGB", value = "15.1", unit = "g/dL", referenceRange = "12.0-18.0", flag = "N" },
                new { name = "Morfoloji", code = "MORF", value = "Anizositoz +" },
            },
        },
    };

    [Fact]
    public async Task Lab_Request_Code_Should_Not_Be_Given_For_Unassigned_Clinic()
    {
        var env = await SeedAsync();
        Guid ownRequestId, otherRequestId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pet = await db.Pets.SingleAsync(p => p.Id == env.PetId);
            var ownClinicId = await db.Clinics.Where(c => c.TenantId == pet.TenantId).Select(c => c.Id).SingleAsync();
            var otherClinic = new Clinic(pet.TenantId, $"Dev-{Guid.NewGuid():N}"[..14], "Bursa");
            db.Clinics.Add(otherClinic);
            LabResult Request(Guid clinicId) => new(
                pet.TenantId, clinicId, pet.Id, null, null, null, null, "Hemogram", null, null, null, DateTime.UtcNow);
            var own = Request(ownClinicId);
            var other = Request(otherClinic.Id);
            db.AddRange(own, other);
            await db.SaveChangesAsync();
            (ownRequestId, otherRequestId) = (own.Id, other.Id);
        }

        (await env.Http.PostAsync($"/api/v1/lab-results/{ownRequestId}/device-code", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var denied = await env.Http.PostAsync($"/api/v1/lab-results/{otherRequestId}/device-code", null);
        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await IntegrationTestProblemDetails.ReadCodeAsync(denied)).Should().Be("LabResults.NotFound");
    }

    private async Task<Env> SeedAsync()
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);

        Guid petId, clinicId;
        string email;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = new Tenant($"Dev-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
            db.Tenants.Add(tenant);
            var subscription = TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14);
            subscription.ActivatePaidPlan(SubscriptionPlanCode.Basic, DateTime.UtcNow);
            db.TenantSubscriptions.Add(subscription);
            var clinic = new Clinic(tenant.Id, $"Dev-{Guid.NewGuid():N}"[..14], "Izmir");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            var client = new Client(tenant.Id, "Deneme Sahip", DateTime.UtcNow, $"90555{Random.Shared.Next(1_000_000, 9_999_999)}");
            db.Clients.Add(client);
            var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
            var pet = new Pet(tenant.Id, client.Id, "Deneme Pati", speciesId);
            db.Pets.Add(pet);
            await db.SaveChangesAsync();

            var claim = await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin");
            email = $"dev-user-{Guid.NewGuid():N}@example.com";
            var user = new User(email, hasher.Hash(Guid.NewGuid().ToString("N")), DateTime.UtcNow);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            db.UserTenants.Add(new UserTenant(user.Id, tenant.Id, DateTime.UtcNow));
            db.UserClinics.Add(new UserClinic(user.Id, clinic.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();
            petId = pet.Id;
            clinicId = clinic.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, Permissions, clinicId);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new Env(http, petId);
    }

    private sealed record Env(HttpClient Http, Guid PetId)
    {
        public async Task<DeviceBridgeKeyDto> CreateBridgeAsync(string name)
        {
            var response = await Http.PostAsJsonAsync(Bridges, new { name });
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            return (await response.Content.ReadFromJsonAsync<DeviceBridgeKeyDto>())!;
        }
    }
}
