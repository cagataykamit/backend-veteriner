using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Backend.Veteriner.Infrastructure.DataExports;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Veteriner.Infrastructure.Persistence.TenantPurge;

/// <summary>Kalıcı silme yedeğinin yeri (ADR-058 K6). <see cref="SqlBackupDirectory"/> SQL Server'ın gördüğü yoldur.</summary>
public sealed class TenantPurgeOptions
{
    public const string SectionName = "TenantPurge";

    /// <summary>Veri paketi, dosya arşivi ve <c>yedek.json</c>; alt klasör <c>&lt;kiracı&gt;/&lt;yyyyMMdd-HHmmss-fff&gt;</c>.</summary>
    public string? BackupDirectory { get; set; }

    /// <summary>DB yedeklerinin yazılacağı klasör; boşsa SQL Server'ın varsayılan yedek klasörü (<c>InstanceDefaultBackupPath</c>).</summary>
    public string? SqlBackupDirectory { get; set; }
}

public sealed record TenantPurgeBackupFile(string Kind, string Path, long? Bytes, string? Sha256);

public sealed record TenantPurgeBackupManifest(
    Guid TenantId, Guid? RequestId, DateTime TakenAtUtc, string Directory, IReadOnlyList<TenantPurgeBackupFile> Files);

/// <summary>
/// Silmeden hemen önce zorunlu yedek (ADR-058 K6): tam veri paketi (panelde kliniğe verilen paketle aynı), komut ve sorgu DB'nin
/// <c>COPY_ONLY, CHECKSUM</c> yedeği ve <c>RESTORE VERIFYONLY</c> doğrulaması, kiracının dosya arşivi, en sonda <c>yedek.json</c>.
/// Herhangi bir adım istisna fırlatır; çağıran silmeye geçmez.
/// </summary>
public sealed class TenantPurgeBackup
{
    public const string DataPackageFileName = "veri.zip";
    public const string FilesArchiveFileName = "dosyalar.zip";
    public const string ManifestFileName = "yedek.json";

    private static readonly TimeSpan SqlTimeout = TimeSpan.FromMinutes(60);

    private readonly IServiceProvider _services;

    public TenantPurgeBackup(IServiceProvider services) => _services = services;

    public async Task<TenantPurgeBackupManifest> TakeAsync(
        Guid tenantId, Guid? requestId, string? tenantDirectory, TenantPurgeOptions options, DateTime nowUtc, CancellationToken ct)
    {
        var directory = CreateDirectory(options, tenantId, nowUtc);
        try
        {
            var files = new List<TenantPurgeBackupFile>
            {
                await WriteDataPackageAsync(tenantId, Path.Combine(directory, DataPackageFileName), nowUtc, ct),
            };

            await using (var scope = _services.CreateSystemScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var queryDb = scope.ServiceProvider.GetRequiredService<QueryDbContext>();
                var sqlDirectory = string.IsNullOrWhiteSpace(options.SqlBackupDirectory)
                    ? await DefaultSqlBackupDirectoryAsync(db, ct)
                    : options.SqlBackupDirectory!;
                var stamp = $"{tenantId:N}-{nowUtc:yyyyMMdd-HHmmss-fff}";
                files.Add(await BackupDatabaseAsync(db, "komut", JoinSqlPath(sqlDirectory, $"vetinity-silme-{stamp}-komut.bak"), ct));
                files.Add(await BackupDatabaseAsync(queryDb, "sorgu", JoinSqlPath(sqlDirectory, $"vetinity-silme-{stamp}-sorgu.bak"), ct));
            }

            if (tenantDirectory is not null)
                files.Add(ArchiveFiles(tenantDirectory, Path.Combine(directory, FilesArchiveFileName)));

            var manifest = new TenantPurgeBackupManifest(tenantId, requestId, nowUtc, directory, files);
            await File.WriteAllTextAsync(
                Path.Combine(directory, ManifestFileName),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
                ct);
            return manifest;
        }
        catch
        {
            // Yarım yedek (kişisel veri içeren paket) klasörde bırakılmaz; silme zaten yapılmaz.
            TryDeleteDirectory(directory);
            throw;
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Yalnız tam veri paketi (<c>export-tenant</c>): kapalı kiracının veri talebi için.</summary>
    public async Task<TenantPurgeBackupFile> WriteDataPackageAsync(Guid tenantId, string path, DateTime nowUtc, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        await using (var scope = _services.CreateTenantScope(tenantId))
        {
            var writer = scope.ServiceProvider.GetRequiredService<DataExportPackageWriter>();
            await writer.WriteAsync(tenantId, nowUtc, file, _ => Task.CompletedTask, ct);
        }

        // Paket açılıp her tablo ve okuma dosyası okunabiliyor mu: bozuk ZIP ile silmeye geçilmez.
        using (var zip = ZipFile.OpenRead(path))
        {
            var expected = DataExportTables.All.Count + 1;
            if (zip.Entries.Count != expected)
                throw new InvalidOperationException($"Veri paketinde {zip.Entries.Count} dosya var, {expected} bekleniyordu.");
        }

        return Describe("veri", path);
    }

    private static string CreateDirectory(TenantPurgeOptions options, Guid tenantId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(options.BackupDirectory))
            throw new InvalidOperationException("TenantPurge:BackupDirectory yapılandırılmamış (TenantPurge__BackupDirectory).");

        var directory = Path.Combine(Path.GetFullPath(options.BackupDirectory), tenantId.ToString("N"), nowUtc.ToString("yyyyMMdd-HHmmss-fff"));
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException($"Yedek klasörü boş değil: {directory}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<string> DefaultSqlBackupDirectoryAsync(DbContext db, CancellationToken ct)
    {
        var path = await db.Database.SqlQueryRaw<string>("SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000)) AS [Value]")
            .SingleAsync(ct);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("SQL Server varsayılan yedek klasörü okunamadı; TenantPurge:SqlBackupDirectory verin.");
        return path;
    }

    /// <summary>SQL Server yolu sunucunun işletim sistemine göredir (Linux'ta <c>/</c>); ayırıcı yoldaki ilk ayırıcıdan seçilir.</summary>
    private static string JoinSqlPath(string directory, string fileName)
    {
        var separator = directory.Contains('/') && !directory.Contains('\\') ? '/' : '\\';
        return directory.TrimEnd('/', '\\') + separator + fileName;
    }

    private static async Task<TenantPurgeBackupFile> BackupDatabaseAsync(DbContext db, string kind, string path, CancellationToken ct)
    {
        var name = db.Database.GetDbConnection().Database;
        var quoted = "[" + name.Replace("]", "]]") + "]";
        var previousTimeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(SqlTimeout);
        try
        {
            var target = new SqlParameter("@path", path);
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    $"BACKUP DATABASE {quoted} TO DISK = @path WITH COPY_ONLY, CHECKSUM, INIT, COMPRESSION", [target], ct);
            }
            catch (SqlException ex) when (ex.Number == 1844)
            {
                // Sıkıştırmayı desteklemeyen sürüm (Express): sıkıştırmasız alınır.
                await db.Database.ExecuteSqlRawAsync(
                    $"BACKUP DATABASE {quoted} TO DISK = @path WITH COPY_ONLY, CHECKSUM, INIT", [new SqlParameter("@path", path)], ct);
            }

            await db.Database.ExecuteSqlRawAsync(
                "RESTORE VERIFYONLY FROM DISK = @path WITH CHECKSUM", [new SqlParameter("@path", path)], ct);
        }
        finally
        {
            db.Database.SetCommandTimeout(previousTimeout);
        }

        // .bak dosyası SQL Server'ın klasöründedir; bu süreç okuyamayabilir. Doğrulama VERIFYONLY ile yapıldı.
        return new TenantPurgeBackupFile(kind, path, null, null);
    }

    private static TenantPurgeBackupFile ArchiveFiles(string tenantDirectory, string archivePath)
    {
        var sourceCount = Directory.Exists(tenantDirectory)
            ? Directory.EnumerateFiles(tenantDirectory, "*", SearchOption.AllDirectories).Count()
            : 0;
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            if (sourceCount > 0)
            {
                foreach (var file in Directory.EnumerateFiles(tenantDirectory, "*", SearchOption.AllDirectories))
                    zip.CreateEntryFromFile(file, Path.GetRelativePath(tenantDirectory, file).Replace('\\', '/'), CompressionLevel.Optimal);
            }
        }

        using (var check = ZipFile.OpenRead(archivePath))
        {
            if (check.Entries.Count != sourceCount)
                throw new InvalidOperationException($"Dosya arşivinde {check.Entries.Count} dosya var, {sourceCount} bekleniyordu.");
        }

        return Describe("dosyalar", archivePath);
    }

    private static TenantPurgeBackupFile Describe(string kind, string path)
    {
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return new TenantPurgeBackupFile(kind, path, new FileInfo(path).Length, hash);
    }
}
