using System.Data.Common;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

public sealed record TenantPurgeTableCount(string Database, string Table, TenantPurgeAction Action, long Rows);

/// <summary>Kiracının dosya dizini; <see cref="Directory"/> boşsa dosya deposu yapılandırılmamıştır.</summary>
public sealed record TenantPurgeFiles(string? Directory, int FileCount, long TotalBytes);

public sealed record TenantPurgeReport(
    Guid TenantId,
    string? TenantName,
    IReadOnlyList<TenantPurgeTableCount> Rows,
    IReadOnlyList<TenantPurgeUserDecision> Users,
    TenantPurgeFiles Files)
{
    public long TotalRows => Rows.Sum(r => r.Rows);

    public bool IsEmpty => TotalRows == 0 && Files.FileCount == 0 && !Users.Any();
}

/// <summary>
/// Kiracıyı ve ona bağlı her şeyi kalıcı siler (DbMigrator <c>purge-tenant</c>). Neyin silindiği <see cref="TenantPurgePlan"/>'da,
/// kullanıcı ve portal hesabı kararı <see cref="TenantPurgeRules"/>'tadır. Komut DB tek işlemde silinir (hata olursa hiçbir şey
/// silinmez); ardından kiracının dosya dizini, en son sorgu DB ayrı işlemde. Komut DB'den sonraki adımlar yeniden
/// çalıştırılabilir: kalan okuma modeli satırı ve dosya ikinci çalıştırmada silinir. Çağıran sistem kapsamında olmalıdır.
/// </summary>
public static class TenantPurger
{
    public const string CommandDatabase = "komut";
    public const string QueryDatabase = "sorgu";

    private const string InboxTable = "[ProcessedProjectionEvents]";
    private const int GuidBatchSize = 1000;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Hiçbir şey silmeden silinecekleri sayar.</summary>
    public static async Task<TenantPurgeReport> AnalyzeAsync(
        AppDbContext db, QueryDbContext queryDb, Guid tenantId, string? tenantDirectory, CancellationToken ct = default)
    {
        db.Database.SetCommandTimeout(CommandTimeout);
        queryDb.Database.SetCommandTimeout(CommandTimeout);
        await db.Database.OpenConnectionAsync(ct);
        await queryDb.Database.OpenConnectionAsync(ct);
        try
        {
            var tenantName = await FindTenantNameAsync(db, tenantId, ct);
            var users = await PrepareRootsAsync(db, tenantId, ct);
            var rows = new List<TenantPurgeTableCount>();
            foreach (var step in TenantPurgePlan.For(db).Steps)
                rows.Add(new(CommandDatabase, step.Table, step.Action, await ScalarAsync(db, step.CountSql, tenantId, ct)));

            var eventIds = await ReadOutboxEventIdsAsync(db, tenantId, ct);
            rows.AddRange(await CountQueryAsync(queryDb, tenantId, eventIds, ct));
            return new TenantPurgeReport(tenantId, tenantName, rows, users, InspectFiles(tenantDirectory));
        }
        finally
        {
            await queryDb.Database.CloseConnectionAsync();
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Siler ve gerçekleşen satır sayılarını döner. Onay ve kiracı korumasını çağıran yapar.</summary>
    public static async Task<TenantPurgeReport> PurgeAsync(
        AppDbContext db, QueryDbContext queryDb, Guid tenantId, string? tenantDirectory, ILogger logger, CancellationToken ct = default)
    {
        db.Database.SetCommandTimeout(CommandTimeout);
        queryDb.Database.SetCommandTimeout(CommandTimeout);

        var rows = new List<TenantPurgeTableCount>();
        string? tenantName;
        IReadOnlyList<TenantPurgeUserDecision> users;
        IReadOnlyList<Guid> eventIds;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            tenantName = await FindTenantNameAsync(db, tenantId, ct);
            if (tenantName is not null && TenantPurgeRules.IsProtectedTenant(tenantName))
                throw new InvalidOperationException($"'{tenantName}' kiracısı silinemez.");

            users = await PrepareRootsAsync(db, tenantId, ct);
            eventIds = await ReadOutboxEventIdsAsync(db, tenantId, ct);
            foreach (var step in TenantPurgePlan.For(db).Steps)
            {
                var affected = await ExecuteAsync(db, step.ExecuteSql, tenantId, ct);
                rows.Add(new(CommandDatabase, step.Table, step.Action, affected));
            }

            await tx.CommitAsync(ct);
        }

        logger.LogInformation("Tenant purge: command DB committed. TenantId={TenantId} Rows={Rows}", tenantId, rows.Sum(r => r.Rows));

        var files = InspectFiles(tenantDirectory);
        if (tenantDirectory is not null && Directory.Exists(tenantDirectory))
            Directory.Delete(tenantDirectory, recursive: true);

        await using (var tx = await queryDb.Database.BeginTransactionAsync(ct))
        {
            foreach (var step in TenantPurgePlan.For(queryDb).Steps)
                rows.Add(new(QueryDatabase, step.Table, step.Action, await ExecuteAsync(queryDb, step.ExecuteSql, tenantId, ct)));

            long inbox = 0;
            foreach (var batch in eventIds.Chunk(GuidBatchSize))
                inbox += await ExecuteAsync(queryDb, $"DELETE FROM {InboxTable} WHERE [EventId] IN ({GuidList(batch)})", tenantId, ct);
            rows.Add(new(QueryDatabase, InboxTable, TenantPurgeAction.Delete, inbox));

            await tx.CommitAsync(ct);
        }

        logger.LogInformation("Tenant purge completed. TenantId={TenantId} Rows={Rows} Files={Files}", tenantId, rows.Sum(r => r.Rows), files.FileCount);
        return new TenantPurgeReport(tenantId, tenantName, rows, users, files);
    }

    public static async Task<string?> FindTenantNameAsync(AppDbContext db, Guid tenantId, CancellationToken ct)
        => await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.Name).SingleOrDefaultAsync(ct);

    /// <summary>
    /// Kullanıcı ve portal hesabı kararlarını verir, silinecekleri plandaki geçici tablolara yazar (aynı bağlantıda kalır).
    /// Silinecek kullanıcı olmasa da korunan kullanıcılar rapora girer.
    /// </summary>
    private static async Task<IReadOnlyList<TenantPurgeUserDecision>> PrepareRootsAsync(AppDbContext db, Guid tenantId, CancellationToken ct)
    {
        var facts = await db.UserTenants
            .Where(ut => ut.TenantId == tenantId)
            .Select(ut => ut.UserId)
            .Distinct()
            .Select(userId => new TenantPurgeUserFacts(
                userId,
                db.UserTenants.Count(o => o.UserId == userId && o.TenantId != tenantId),
                db.UserOperationClaims.Any(c => c.UserId == userId
                    && db.OperationClaims.Any(oc => oc.Id == c.OperationClaimId && oc.Name == AdminClaimSeeder.PlatformAdminClaimName))))
            .ToListAsync(ct);
        var users = facts.Select(TenantPurgeRules.DecideUser).OrderBy(d => d.UserId).ToList();

        var ownerAccounts = await db.OwnerAccountClientLinks
            .Where(l => l.TenantId == tenantId)
            .Select(l => l.OwnerAccountId)
            .Distinct()
            .Select(id => new { Id = id, HasOtherTenantLink = db.OwnerAccountClientLinks.Any(o => o.OwnerAccountId == id && o.TenantId != tenantId) })
            .ToListAsync(ct);

        await FillTempTableAsync(db, TenantPurgePlan.UsersTempTable, users.Where(u => u.Delete).Select(u => u.UserId), ct);
        await FillTempTableAsync(
            db,
            TenantPurgePlan.OwnerAccountsTempTable,
            ownerAccounts.Where(o => TenantPurgeRules.ShouldDeleteOwnerAccount(o.HasOtherTenantLink)).Select(o => o.Id),
            ct);
        return users;
    }

    private static async Task FillTempTableAsync(AppDbContext db, string table, IEnumerable<Guid> ids, CancellationToken ct)
    {
        await ExecuteAsync(db, $"DROP TABLE IF EXISTS {table}; CREATE TABLE {table} ([Id] uniqueidentifier NOT NULL PRIMARY KEY);", Guid.Empty, ct);
        foreach (var batch in ids.Chunk(GuidBatchSize))
            await ExecuteAsync(db, $"INSERT INTO {table} ([Id]) VALUES {string.Join(", ", batch.Select(id => $"('{id:D}')"))};", Guid.Empty, ct);
    }

    /// <summary>Kiracının outbox olaylarının kimlikleri; sorgu DB'deki işlenmiş olay kayıtları bunlarla silinir.</summary>
    private static async Task<IReadOnlyList<Guid>> ReadOutboxEventIdsAsync(AppDbContext db, Guid tenantId, CancellationToken ct)
    {
        var outbox = TenantPurgePlan.For(db).StepFor(TenantPurgeCatalog.OutboxType)
            ?? throw new InvalidOperationException("Kiracı silme planında outbox adımı yok.");
        var ids = new List<Guid>();
        await using var command = CreateCommand(db,
            $"SELECT DISTINCT TRY_CONVERT(uniqueidentifier, JSON_VALUE([t0].[Payload], '$.eventId')) FROM {outbox.Table} AS [t0] WHERE {outbox.Where}",
            tenantId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0))
                ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static async Task<IReadOnlyList<TenantPurgeTableCount>> CountQueryAsync(
        QueryDbContext queryDb, Guid tenantId, IReadOnlyList<Guid> eventIds, CancellationToken ct)
    {
        var rows = new List<TenantPurgeTableCount>();
        foreach (var step in TenantPurgePlan.For(queryDb).Steps)
            rows.Add(new(QueryDatabase, step.Table, step.Action, await ScalarAsync(queryDb, step.CountSql, tenantId, ct)));

        long inbox = 0;
        foreach (var batch in eventIds.Chunk(GuidBatchSize))
            inbox += await ScalarAsync(queryDb, $"SELECT COUNT_BIG(*) FROM {InboxTable} WHERE [EventId] IN ({GuidList(batch)})", tenantId, ct);
        rows.Add(new(QueryDatabase, InboxTable, TenantPurgeAction.Delete, inbox));
        return rows;
    }

    private static TenantPurgeFiles InspectFiles(string? tenantDirectory)
    {
        if (tenantDirectory is null)
            return new TenantPurgeFiles(null, 0, 0);
        if (!Directory.Exists(tenantDirectory))
            return new TenantPurgeFiles(tenantDirectory, 0, 0);

        var files = new DirectoryInfo(tenantDirectory).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        return new TenantPurgeFiles(tenantDirectory, files.Count, files.Sum(f => f.Length));
    }

    private static string GuidList(IEnumerable<Guid> ids) => string.Join(", ", ids.Select(id => $"'{id:D}'"));

    private static async Task<long> ScalarAsync(DbContext db, string sql, Guid tenantId, CancellationToken ct)
    {
        await using var command = CreateCommand(db, sql, tenantId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<int> ExecuteAsync(DbContext db, string sql, Guid tenantId, CancellationToken ct)
    {
        await using var command = CreateCommand(db, sql, tenantId);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static DbCommand CreateCommand(DbContext db, string sql, Guid tenantId)
    {
        var connection = db.Database.GetDbConnection();
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        // Parametreli komut sp_executesql içinde çalışır ve orada açılan geçici tablo komutla biter; geçici tabloyu kuran
        // komutlar parametresiz gönderilir.
        if (sql.Contains("@tenantIdPattern", StringComparison.Ordinal))
            command.Parameters.Add(new SqlParameter("@tenantIdPattern", $"%{tenantId:D}%"));
        if (sql.Contains("@tenantId", StringComparison.Ordinal))
            command.Parameters.Add(new SqlParameter("@tenantId", tenantId));
        return command;
    }
}
