using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Constants;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.TenantPurge;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Tenants;

/// <summary>
/// Kiracı kapatma ve kalıcı silme önlemleri (ADR-058; TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md): HTTP + gerçek SQL Server. Her test
/// kendi kiracısını kurar. Son test onaylı talebi DbMigrator yürütücüsüyle uçtan uca siler (yedek, silme, silme izi, denetim kaydı).
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class TenantClosureEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Reason = "Sözleşme feshi, test kaydı";
    private readonly WebApplicationFactory<global::Program> _factory;

    public TenantClosureEndpointTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Clinic_Roles_Get_403()
    {
        var http = await ClientAsync(platformAdmin: false);

        var response = await http.GetAsync("/api/v1/admin/tenants");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Close_Requires_Exact_Name_Revokes_Sessions_And_Reopen_Restores()
    {
        var seed = await SeedTenantAsync(closedDaysAgo: null, withSession: true);
        var admin = await ClientAsync(platformAdmin: true);
        var url = $"/api/v1/admin/tenants/{seed.TenantId}";

        var detail = await JsonAsync(await admin.GetAsync(url), HttpStatusCode.OK);
        detail.GetProperty("status").GetString().Should().Be("Active");
        detail.GetProperty("memberCount").GetInt32().Should().Be(1);
        detail.GetProperty("lastActivityAtUtc").ValueKind.Should().NotBe(JsonValueKind.Null, "oturum belirteci etkinliktir");
        Blockers(detail).Should().Contain(["NotClosed", "RecentActivity"]);

        await ProblemAsync(
            await admin.PostAsJsonAsync($"{url}/close", new { confirmName = seed.Name.ToUpperInvariant(), reason = Reason }),
            HttpStatusCode.BadRequest, "Tenants.ConfirmationMismatch");

        var closed = await JsonAsync(await admin.PostAsJsonAsync($"{url}/close", new { confirmName = seed.Name, reason = Reason }), HttpStatusCode.OK);
        closed.GetProperty("status").GetString().Should().Be("Closed");
        closed.GetProperty("closure").GetProperty("reason").GetString().Should().Be(Reason);
        Blockers(closed).Should().Contain("ClosedTooRecently");
        closed.GetProperty("deletionEligibility").GetProperty("earliestRequestAtUtc").ValueKind.Should().Be(JsonValueKind.String);

        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var token = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.UserId == seed.MemberId);
            token.RevokedAtUtc.Should().NotBeNull("kapatma açık oturumları bitirir");
            token.RevokeReason.Should().Be("tenant_closed");
        }

        await ProblemAsync(
            await admin.PostAsJsonAsync($"{url}/close", new { confirmName = seed.Name, reason = Reason }),
            HttpStatusCode.Conflict, "Tenants.AlreadyClosed");
        var blocked = await JsonAsync(
            await admin.PostAsJsonAsync($"{url}/deletion-requests", new { confirmName = seed.Name, reason = Reason }), HttpStatusCode.Conflict);
        blocked.GetProperty("code").GetString().Should().Be("Tenants.DeletionBlocked");
        blocked.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()).Should().Contain("ClosedTooRecently");

        var reopened = await JsonAsync(await admin.PostAsJsonAsync($"{url}/reopen", new { reason = "Klinik vazgeçti, devam ediyor" }), HttpStatusCode.OK);
        reopened.GetProperty("status").GetString().Should().Be("Active");
        reopened.GetProperty("closure").ValueKind.Should().Be(JsonValueKind.Null);
        await ProblemAsync(
            await admin.PostAsJsonAsync($"{url}/reopen", new { reason = "Klinik vazgeçti, devam ediyor" }),
            HttpStatusCode.Conflict, "Tenants.NotClosed");
    }

    [Fact]
    public async Task Deletion_Request_Needs_Second_Admin_And_Can_Be_Cancelled_By_Reopen()
    {
        var seed = await SeedTenantAsync(closedDaysAgo: 40, withSession: false);
        var requester = await ClientAsync(platformAdmin: true);
        var second = await ClientAsync(platformAdmin: true);
        var url = $"/api/v1/admin/tenants/{seed.TenantId}";

        var eligible = await JsonAsync(await requester.GetAsync(url), HttpStatusCode.OK);
        eligible.GetProperty("deletionEligibility").GetProperty("canRequest").GetBoolean().Should().BeTrue();

        var requested = await JsonAsync(
            await requester.PostAsJsonAsync($"{url}/deletion-requests", new { confirmName = seed.Name, reason = Reason }), HttpStatusCode.OK);
        var open = requested.GetProperty("openRequest");
        open.GetProperty("status").GetString().Should().Be("PendingApproval");
        var requestId = open.GetProperty("id").GetGuid();
        Blockers(requested).Should().Equal("RequestAlreadyOpen");

        var again = await JsonAsync(
            await requester.PostAsJsonAsync($"{url}/deletion-requests", new { confirmName = seed.Name, reason = Reason }), HttpStatusCode.Conflict);
        again.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()).Should().Equal("RequestAlreadyOpen");

        // Talep eden kendi talebini hemen onaylayamaz: ikinci yönetici varsa o onaylar, yoksa 7 gün beklenir.
        var self = await JsonAsync(
            await requester.PostAsJsonAsync($"{url}/deletion-requests/{requestId}/approve", new { confirmName = seed.Name }), HttpStatusCode.Conflict);
        self.GetProperty("code").GetString().Should().BeOneOf("Tenants.DeletionSecondApproverRequired", "Tenants.DeletionApprovalTooEarly");

        await ProblemAsync(
            await second.PostAsJsonAsync($"{url}/deletion-requests/{requestId}/approve", new { confirmName = "yanlış ad" }),
            HttpStatusCode.BadRequest, "Tenants.ConfirmationMismatch");
        var approved = await JsonAsync(
            await second.PostAsJsonAsync($"{url}/deletion-requests/{requestId}/approve", new { confirmName = seed.Name }), HttpStatusCode.OK);
        var approval = approved.GetProperty("openRequest");
        approval.GetProperty("status").GetString().Should().Be("Approved");
        approval.GetProperty("approval").GetProperty("mode").GetString().Should().Be("SecondAdmin");
        approval.GetProperty("executeCommand").GetString().Should().StartWith($"purge-tenant --request {requestId} --confirm \"{seed.Name}\"");

        var reopened = await JsonAsync(await requester.PostAsJsonAsync($"{url}/reopen", new { reason = "Klinik geri döndü, devam" }), HttpStatusCode.OK);
        reopened.GetProperty("openRequest").ValueKind.Should().Be(JsonValueKind.Null);
        var history = reopened.GetProperty("history").EnumerateArray().Single();
        history.GetProperty("status").GetString().Should().Be("Cancelled");
        history.GetProperty("cancellation").GetProperty("reason").GetString().Should().StartWith("Hesap yeniden açıldı");
        await ProblemAsync(
            await requester.PostAsJsonAsync($"{url}/deletion-requests/{requestId}/cancel", new { reason = Reason }),
            HttpStatusCode.Conflict, "Tenants.DeletionRequestClosed");
    }

    [Fact]
    public async Task Executor_Refuses_Without_Approval_Then_Backs_Up_Deletes_And_Keeps_Trace()
    {
        var seed = await SeedTenantAsync(closedDaysAgo: 45, withSession: false);
        var requester = await ClientAsync(platformAdmin: true);
        var second = await ClientAsync(platformAdmin: true);
        var url = $"/api/v1/admin/tenants/{seed.TenantId}";
        var requested = await JsonAsync(
            await requester.PostAsJsonAsync($"{url}/deletion-requests", new { confirmName = seed.Name, reason = Reason }), HttpStatusCode.OK);
        var requestId = requested.GetProperty("openRequest").GetProperty("id").GetGuid();
        var adminEmail = await SeedPlatformAdminUserAsync();
        var backupRoot = Path.Combine(Path.GetTempPath(), "kiraci-silme-" + Guid.NewGuid().ToString("N"));
        // LocalDB varsayılan yedek klasörü vermez; SQL yedeği de bu sürecin yazabildiği klasöre alınır.
        var sqlDirectory = Path.Combine(backupRoot, "sql");
        var options = new TenantPurgeOptions { BackupDirectory = Path.Combine(backupRoot, "dosya"), SqlBackupDirectory = sqlDirectory };

        try
        {
            var pending = await ExecuteAsync(requestId, seed.Name, adminEmail, options);
            pending.Succeeded.Should().BeFalse();
            pending.Failure.Should().Contain("onaylı değil");

            await JsonAsync(
                await second.PostAsJsonAsync($"{url}/deletion-requests/{requestId}/approve", new { confirmName = seed.Name }), HttpStatusCode.OK);

            (await ExecuteAsync(requestId, "Başka Ad", adminEmail, options)).Failure.Should().Contain("Onay gerekli");
            (await ExecuteAsync(requestId, seed.Name, "yok@example.com", options)).Failure.Should().Contain("platform yöneticisi");

            // Yedek alınamazsa (SQL yedek klasörü yok) hiçbir şey silinmez ve yarım yedek bırakılmaz.
            var noBackup = await ExecuteAsync(requestId, seed.Name, adminEmail, options);
            noBackup.Failure.Should().StartWith("Yedek alınamadı");
            await using (var check = _factory.Services.CreateSystemScope())
                (await check.ServiceProvider.GetRequiredService<AppDbContext>().Tenants.AnyAsync(t => t.Id == seed.TenantId)).Should().BeTrue();
            Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories).Should().BeEmpty();
            Directory.CreateDirectory(sqlDirectory);

            var done = await ExecuteAsync(requestId, seed.Name, adminEmail, options);

            done.Failure.Should().BeNull();
            done.Succeeded.Should().BeTrue();
            done.Backup!.Files.Select(f => f.Kind).Should().Equal("veri", "komut", "sorgu");
            File.Exists(Path.Combine(done.Backup.Directory, TenantPurgeBackup.DataPackageFileName)).Should().BeTrue();
            File.Exists(Path.Combine(done.Backup.Directory, TenantPurgeBackup.ManifestFileName)).Should().BeTrue();
            done.Report!.TotalRows.Should().BeGreaterThan(0);

            await using var scope = _factory.Services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Tenants.AnyAsync(t => t.Id == seed.TenantId)).Should().BeFalse();
            (await db.Users.AnyAsync(u => u.Id == seed.MemberId)).Should().BeFalse();
            var trace = await db.TenantDeletionRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
            trace.Status.Should().Be(TenantDeletionRequestStatus.Completed);
            trace.BackupDirectory.Should().Be(done.Backup.Directory);
            trace.TenantName.Should().Be(seed.Name);
            (await db.AuditLogs.AnyAsync(a => a.Action == TenantDeletionExecutor.AuditAction && a.TargetId!.Contains(requestId.ToString())))
                .Should().BeTrue();

            var deleted = await JsonAsync(await requester.GetAsync("/api/v1/admin/tenants/deleted?pageSize=200"), HttpStatusCode.OK);
            deleted.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("id").GetGuid() == requestId);
            (await requester.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ExecuteAsync(requestId, seed.Name, adminEmail, options)).Failure.Should().Contain("zaten tamamlandı");

            foreach (var file in done.Backup.Files.Where(f => f.Kind is "komut" or "sorgu"))
                TryDelete(file.Path);
        }
        finally
        {
            if (Directory.Exists(backupRoot))
                Directory.Delete(backupRoot, recursive: true);
        }
    }

    private async Task<TenantDeletionExecution> ExecuteAsync(Guid requestId, string confirm, string byEmail, TenantPurgeOptions options)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var backup = ActivatorUtilities.CreateInstance<TenantPurgeBackup>(scope.ServiceProvider);
        var executor = ActivatorUtilities.CreateInstance<TenantDeletionExecutor>(scope.ServiceProvider, backup);
        return await executor.ExecuteAsync(requestId, confirm, byEmail, tenantDirectory: null, options, CancellationToken.None);
    }

    private static IEnumerable<string?> Blockers(JsonElement detail)
        => detail.GetProperty("deletionEligibility").GetProperty("blockers").EnumerateArray().Select(b => b.GetString()).ToList();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record Seed(Guid TenantId, string Name, Guid MemberId);

    private async Task<Seed> SeedTenantAsync(int? closedDaysAgo, bool withSession)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var name = $"Kapanış Kliniği {Guid.NewGuid():N}"[..28];
        var tenant = new Tenant(name, now.AddYears(-1));
        if (closedDaysAgo is { } days)
            tenant.Close(null, Reason, now.AddDays(-days));
        db.Tenants.Add(tenant);
        db.Clinics.Add(new Clinic(tenant.Id, "Merkez", "Izmir"));
        var member = new User($"kapanis-{Guid.NewGuid():N}@example.com", hasher.Hash("123456"), now.AddYears(-1));
        db.Users.Add(member);
        db.UserTenants.Add(new UserTenant(member.Id, tenant.Id, now.AddYears(-1)));
        if (withSession)
            db.RefreshTokens.Add(new RefreshToken(member.Id, Guid.NewGuid().ToString("N"), now.AddDays(7), null, null, now, tenant.Id));
        await db.SaveChangesAsync();
        return new Seed(tenant.Id, name, member.Id);
    }

    /// <summary>Yürütücü <c>--by</c> için DB'de kayıtlı platform yöneticisi ister (JWT yetmez).</summary>
    private async Task<string> SeedPlatformAdminUserAsync()
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var claim = await db.OperationClaims.SingleOrDefaultAsync(c => c.Name == "PlatformAdmin");
        if (claim is null)
        {
            claim = new Backend.Veteriner.Domain.Auth.OperationClaim("PlatformAdmin");
            db.OperationClaims.Add(claim);
        }

        var email = $"platform-{Guid.NewGuid():N}@example.com";
        var user = new User(email, hasher.Hash("123456"), DateTime.UtcNow);
        db.Users.Add(user);
        db.UserOperationClaims.Add(new Backend.Veteriner.Domain.Auth.UserOperationClaim(user.Id, claim.Id));
        await db.SaveChangesAsync();
        return email;
    }

    private async Task<HttpClient> ClientAsync(bool platformAdmin)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var (token, _, _) = jwt.Create(
            Guid.NewGuid(),
            $"kiraci-{Guid.NewGuid():N}@example.com",
            Array.Empty<string>(),
            platformAdmin ? [new Claim(VeterinerClaims.PlatformAdmin, bool.TrueString)] : []);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task ProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
        => (await JsonAsync(response, expected)).GetProperty("code").GetString().Should().Be(code);
}
