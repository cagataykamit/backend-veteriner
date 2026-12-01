using AwesomeAssertions;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Entities;
using Backend.Veteriner.Infrastructure.Persistence.Query.Models;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Backend.Veteriner.Infrastructure.Persistence.TenantPurge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backend.IntegrationTests.Persistence;

[CollectionDefinition("tenant-purge", DisableParallelization = true)]
public sealed class TenantPurgeCollection;

/// <summary>
/// Kiracı kalıcı silme (DbMigrator <c>purge-tenant</c>) uçtan uca: iki kiracı doldurulur, biri silinir; silinen kiracıdan hiçbir
/// satır ve dosya kalmaz, öteki kiracı ve korunan kullanıcı/portal hesabı durur. Ayrı LocalDB veritabanları kullanılır.
/// </summary>
[Collection("tenant-purge")]
public sealed class TenantPurgerTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 11, 23, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _fileRoot = Path.Combine(Path.GetTempPath(), "tenant-purge-" + Guid.NewGuid().ToString("N"));
    private AppDbContext _db = default!;
    private QueryDbContext _queryDb = default!;
    private Seed _seed = default!;

    public async ValueTask InitializeAsync()
    {
        _db = IntegrationTestDbContexts.CreateSystem(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(IntegrationTestDatabaseNames.ConnectionString(IntegrationTestDatabaseNames.Command("TenantPurge")))
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning).Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options);
        _queryDb = IntegrationTestDbContexts.CreateSystemQuery(new DbContextOptionsBuilder<QueryDbContext>()
            .UseSqlServer(IntegrationTestDatabaseNames.ConnectionString(IntegrationTestDatabaseNames.Query("TenantPurge")))
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning).Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options);
        await IntegrationTestDatabaseReset.ResetAndMigrateAsync(_db);
        await IntegrationTestDatabaseReset.ResetAndMigrateAsync(_queryDb);
        _seed = await SeedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _queryDb.DisposeAsync();
        if (Directory.Exists(_fileRoot))
            Directory.Delete(_fileRoot, recursive: true);
    }

    private string TenantDirectory(Guid tenantId) => Path.Combine(_fileRoot, tenantId.ToString("N"));

    [Fact]
    public async Task Analyze_CountsWithoutDeleting()
    {
        var report = await TenantPurger.AnalyzeAsync(_db, _queryDb, _seed.Target, TenantDirectory(_seed.Target));

        report.TenantName.Should().Be("Silinecek Kliniği");
        report.Users.Should().HaveCount(2);
        report.Users.Should().ContainSingle(u => u.Delete && u.UserId == _seed.OnlyTargetUser);
        report.Users.Should().ContainSingle(u => !u.Delete && u.UserId == _seed.PlatformAdmin
            && u.KeepReason == TenantPurgeRules.KeepReasonPlatformAdmin);
        Count(report, "[Clients]").Should().Be(2);
        Count(report, "[ImportBatchRows]").Should().Be(2);
        Count(report, "[OutboxMessages]").Should().Be(1);
        Count(report, "[OwnerAccounts]").Should().Be(1);
        Count(report, "[ClientReadModels]").Should().Be(1);
        Count(report, "[ProcessedProjectionEvents]").Should().Be(1);
        report.Files.FileCount.Should().Be(2);

        (await _db.Clients.CountAsync(c => c.TenantId == _seed.Target)).Should().Be(2);
        Directory.Exists(TenantDirectory(_seed.Target)).Should().BeTrue();
    }

    [Fact]
    public async Task Purge_RemovesTenantCompletely_AndKeepsOtherTenantAndProtectedAccounts()
    {
        var otherBefore = await OtherTenantCountsAsync();

        await TenantPurger.PurgeAsync(_db, _queryDb, _seed.Target, TenantDirectory(_seed.Target), NullLogger.Instance);
        _db.ChangeTracker.Clear();
        _queryDb.ChangeTracker.Clear();

        (await RemainingTenantRowsAsync(_db)).Should().Be(0);
        (await RemainingTenantRowsAsync(_queryDb)).Should().Be(0);
        (await _db.Tenants.AnyAsync(t => t.Id == _seed.Target)).Should().BeFalse();
        (await OtherTenantCountsAsync()).Should().BeEquivalentTo(otherBefore);

        (await _db.Users.AnyAsync(u => u.Id == _seed.OnlyTargetUser)).Should().BeFalse();
        (await _db.Users.AnyAsync(u => u.Email == "silinen@ornek.test")).Should().BeFalse("aynı e-postayla yeniden kayıt açılabilmeli");
        (await _db.TrialSignupIdentities.AnyAsync()).Should().BeFalse();
        (await _db.UserOperationClaims.AnyAsync(c => c.UserId == _seed.OnlyTargetUser)).Should().BeFalse();

        (await _db.Users.AnyAsync(u => u.Id == _seed.PlatformAdmin)).Should().BeTrue();
        (await _db.UserOperationClaims.AnyAsync(c => c.UserId == _seed.PlatformAdmin)).Should().BeTrue();
        (await _db.Users.AnyAsync(u => u.Id == _seed.OtherTenantUser)).Should().BeTrue();
        (await _db.UserClinics.AnyAsync(uc => uc.UserId == _seed.OtherTenantUser)).Should().BeFalse("silinen kliniğe ataması gider");

        (await _db.OwnerAccounts.AnyAsync(o => o.Id == _seed.OwnerOnlyTarget)).Should().BeFalse();
        (await _db.OwnerAccounts.AnyAsync(o => o.Id == _seed.OwnerBoth)).Should().BeTrue();
        (await _db.OwnerAccountClientLinks.CountAsync(l => l.OwnerAccountId == _seed.OwnerBoth)).Should().Be(1);

        (await _db.ImportBatchRows.AnyAsync()).Should().BeFalse();
        (await _db.OutboxMessages.Select(m => m.Id).ToListAsync()).Should().Equal(_seed.OtherOutboxMessage);
        (await _queryDb.ProcessedProjectionEvents.Select(e => e.EventId).ToListAsync()).Should().Equal(_seed.OtherEventId);

        Directory.Exists(TenantDirectory(_seed.Target)).Should().BeFalse();
        Directory.EnumerateFiles(TenantDirectory(_seed.Other), "*", SearchOption.AllDirectories).Should().HaveCount(1);

        var again = await TenantPurger.AnalyzeAsync(_db, _queryDb, _seed.Target, TenantDirectory(_seed.Target));
        again.IsEmpty.Should().BeTrue("ikinci çalıştırmada silinecek bir şey kalmaz");
        again.TenantName.Should().BeNull();
    }

    [Fact]
    public async Task Purge_CommandFailure_DeletesNothing()
    {
        // Başka kiracının satırı silinecek kiracının müşterisini gösterir: yabancı anahtar silmeyi durdurur, işlem geri alınır.
        var foreignLink = OwnerAccountClientLink.Create(_seed.OwnerBoth, _seed.Other, _seed.OtherClinic, _seed.TargetClient, Guid.NewGuid(), Now);
        _db.OwnerAccountClientLinks.Add(foreignLink);
        await _db.SaveChangesAsync();
        var before = await _db.Clients.CountAsync(c => c.TenantId == _seed.Target);

        var act = () => TenantPurger.PurgeAsync(_db, _queryDb, _seed.Target, TenantDirectory(_seed.Target), NullLogger.Instance);

        await act.Should().ThrowAsync<Microsoft.Data.SqlClient.SqlException>();
        _db.ChangeTracker.Clear();
        (await _db.Tenants.AnyAsync(t => t.Id == _seed.Target)).Should().BeTrue();
        (await _db.Clients.CountAsync(c => c.TenantId == _seed.Target)).Should().Be(before);
        (await _db.Users.AnyAsync(u => u.Id == _seed.OnlyTargetUser)).Should().BeTrue();
        (await _queryDb.ClientReadModels.AnyAsync(c => c.TenantId == _seed.Target)).Should().BeTrue();
        Directory.Exists(TenantDirectory(_seed.Target)).Should().BeTrue();
    }

    private static long Count(TenantPurgeReport report, string table) => report.Rows.Where(r => r.Table == table).Sum(r => r.Rows);

    /// <summary>Veritabanındaki her <c>TenantId</c> kolonunda silinen kiracının kalan satırı (modelden bağımsız, katalogdan).</summary>
    private async Task<long> RemainingTenantRowsAsync(DbContext db)
    {
        var tables = await db.Database.SqlQueryRaw<string>(
            "SELECT t.name AS [Value] FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id AND c.name = 'TenantId'").ToListAsync();
        long total = 0;
        foreach (var table in tables)
        {
            total += await db.Database
                .SqlQueryRaw<long>($"SELECT COUNT_BIG(*) AS [Value] FROM [{table}] WHERE [TenantId] = {{0}}", _seed.Target)
                .SingleAsync();
        }

        return total;
    }

    private async Task<Dictionary<string, int>> OtherTenantCountsAsync() => new()
    {
        ["tenant"] = await _db.Tenants.CountAsync(t => t.Id == _seed.Other),
        ["clinics"] = await _db.Clinics.CountAsync(c => c.TenantId == _seed.Other),
        ["clients"] = await _db.Clients.CountAsync(c => c.TenantId == _seed.Other),
        ["userTenants"] = await _db.UserTenants.CountAsync(u => u.TenantId == _seed.Other),
        ["links"] = await _db.OwnerAccountClientLinks.CountAsync(l => l.TenantId == _seed.Other),
        ["readModels"] = await _queryDb.ClientReadModels.CountAsync(c => c.TenantId == _seed.Other),
    };

    private sealed record Seed(
        Guid Target,
        Guid Other,
        Guid OtherClinic,
        Guid TargetClient,
        Guid OnlyTargetUser,
        Guid PlatformAdmin,
        Guid OtherTenantUser,
        Guid OwnerOnlyTarget,
        Guid OwnerBoth,
        Guid OtherOutboxMessage,
        Guid OtherEventId);

    private async Task<Seed> SeedAsync()
    {
        var target = new Tenant("Silinecek Kliniği", Now);
        var other = new Tenant("Kalan Klinik", Now);
        _db.Tenants.AddRange(target, other);
        var targetClinic = new Clinic(target.Id, "Merkez", "Ankara");
        var otherClinic = new Clinic(other.Id, "Şube", "İzmir");
        _db.Clinics.AddRange(targetClinic, otherClinic);
        var targetClient = new Client(target.Id, "Ayşe Yılmaz", Now);
        var targetClient2 = new Client(target.Id, "Can Öztürk", Now);
        var otherClient = new Client(other.Id, "Mehmet Demir", Now);
        _db.Clients.AddRange(targetClient, targetClient2, otherClient);

        var platformClaim = await _db.OperationClaims.FirstOrDefaultAsync(c => c.Name == AdminClaimSeeder.PlatformAdminClaimName)
            ?? _db.OperationClaims.Add(new OperationClaim(AdminClaimSeeder.PlatformAdminClaimName)).Entity;

        var onlyTarget = new User("silinen@ornek.test", "hash", Now);
        var platformAdmin = new User("platform@ornek.test", "hash", Now);
        var otherUser = new User("kalan@ornek.test", "hash", Now);
        _db.Users.AddRange(onlyTarget, platformAdmin, otherUser);
        _db.UserTenants.AddRange(
            new UserTenant(onlyTarget.Id, target.Id, Now),
            new UserTenant(platformAdmin.Id, target.Id, Now),
            new UserTenant(otherUser.Id, other.Id, Now));
        _db.UserClinics.AddRange(new UserClinic(onlyTarget.Id, targetClinic.Id, Now), new UserClinic(otherUser.Id, targetClinic.Id, Now));
        _db.UserOperationClaims.Add(new UserOperationClaim(platformAdmin.Id, platformClaim.Id));
        _db.TrialSignupIdentities.Add(TrialSignupIdentity.Create(target.Id, "silinen@ornek.test", null, Now));

        var ownerOnlyTarget = OwnerAccount.Create("sahip1@ornek.test", "Sahip Bir", Now);
        var ownerBoth = OwnerAccount.Create("sahip2@ornek.test", "Sahip İki", Now);
        _db.OwnerAccounts.AddRange(ownerOnlyTarget, ownerBoth);
        _db.OwnerAccountClientLinks.AddRange(
            OwnerAccountClientLink.Create(ownerOnlyTarget.Id, target.Id, targetClinic.Id, targetClient.Id, onlyTarget.Id, Now),
            OwnerAccountClientLink.Create(ownerBoth.Id, target.Id, targetClinic.Id, targetClient2.Id, onlyTarget.Id, Now),
            OwnerAccountClientLink.Create(ownerBoth.Id, other.Id, otherClinic.Id, otherClient.Id, otherUser.Id, Now));

        var batch = ImportBatch.Create(target.Id, targetClinic.Id, Guid.NewGuid(), "E-vet", onlyTarget.Id, Now).Value!;
        _db.ImportBatches.Add(batch);
        _db.ImportBatchRows.AddRange(
            ImportBatchRow.Create(batch.Id, ImportTable.Customers, 1, "{}", null),
            ImportBatchRow.Create(batch.Id, ImportTable.Customers, 2, "{}", null));

        var targetEventId = Guid.NewGuid();
        var otherEventId = Guid.NewGuid();
        var otherMessage = new OutboxMessage { Type = "client.created.v1", Payload = $$"""{"eventId":"{{otherEventId}}","tenantId":"{{other.Id}}"}""" };
        _db.OutboxMessages.AddRange(
            new OutboxMessage { Type = "client.created.v1", Payload = $$"""{"eventId":"{{targetEventId}}","tenantId":"{{target.Id}}"}""" },
            otherMessage);
        await _db.SaveChangesAsync();

        _queryDb.ClientReadModels.AddRange(ReadModel(targetClient.Id, target.Id), ReadModel(otherClient.Id, other.Id));
        _queryDb.ProcessedProjectionEvents.AddRange(
            new ProcessedProjectionEvent { EventId = targetEventId, ConsumerName = "test", ProcessedAtUtc = Now },
            new ProcessedProjectionEvent { EventId = otherEventId, ConsumerName = "test", ProcessedAtUtc = Now });
        await _queryDb.SaveChangesAsync();

        WriteFile(target.Id, "a");
        WriteFile(target.Id, "b");
        WriteFile(other.Id, "c");
        _db.ChangeTracker.Clear();
        _queryDb.ChangeTracker.Clear();

        return new Seed(target.Id, other.Id, otherClinic.Id, targetClient.Id, onlyTarget.Id, platformAdmin.Id, otherUser.Id,
            ownerOnlyTarget.Id, ownerBoth.Id, otherMessage.Id, otherEventId);
    }

    private static ClientReadModel ReadModel(Guid clientId, Guid tenantId) => new()
    {
        ClientId = clientId,
        TenantId = tenantId,
        FullName = "Ad Soyad",
        FullNameNormalized = "ad soyad",
        CreatedAtUtc = Now,
        LastEventId = Guid.NewGuid(),
        LastProjectedAtUtc = Now,
        LastEventOccurredAtUtc = Now,
    };

    private void WriteFile(Guid tenantId, string name)
    {
        var directory = Path.Combine(TenantDirectory(tenantId), Guid.NewGuid().ToString("N"), "2026", "11");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), "içerik");
    }
}
