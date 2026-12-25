using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.Files;

/// <summary>Yazılacak dosyanın sahibi. <paramref name="UploadedById"/>: personel kullanıcısı ya da portal hesabı.</summary>
public sealed record StoredFileTarget(Guid TenantId, Guid ClinicId, StoredFileOwnerType OwnerType, Guid OwnerId, Guid UploadedById);

/// <summary>
/// Yetkisi çağıranda denetlenmiş tek dosyanın yazımı (ASAMA6 R4): boyut → deneme kotası → içerikten tür (magic bytes) → virüs taraması
/// → meta <c>Uploading</c> kaydı → içerik yazımı (özet ve sınır akışta) → <c>Ready</c>. Taramadan geçmeyen içerik hiçbir yere yazılmaz.
/// Yazma başarısızsa içerik silinir, meta <c>Deleted</c> olur; süreç ortasında kalan kaydı bakım işi temizler. Panel yüklemeleri
/// (<c>UploadStoredFileCommand</c>) ve mesaj ekleri aynı hattı kullanır.
/// </summary>
public sealed class StoredFileWriter
{
    private readonly IRepository<StoredFile> _files;
    private readonly IFileStorage _storage;
    private readonly UploadMalwareGuard _malwareGuard;
    private readonly FileStorageOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StoredFileWriter> _logger;
    private readonly ITrialQuotaGuard _trialQuota;

    public StoredFileWriter(
        IRepository<StoredFile> files,
        IFileStorage storage,
        UploadMalwareGuard malwareGuard,
        IOptions<FileStorageOptions> options,
        TimeProvider timeProvider,
        ILogger<StoredFileWriter> logger,
        ITrialQuotaGuard trialQuota)
    {
        _files = files;
        _storage = storage;
        _malwareGuard = malwareGuard;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _trialQuota = trialQuota;
    }

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<Result<StoredFile>> WriteAsync<TRequest>(
        StoredFileTarget target, string? fileName, long length, Stream content, TRequest request, CancellationToken ct)
        where TRequest : IAuditableRequest
    {
        var maxBytes = _options.EffectiveMaxFileBytes;
        if (length <= 0)
            return Fail("Files.Validation", "Dosya boş olamaz.");
        if (length > maxBytes)
            return TooLarge(maxBytes);

        // Deneme kullanım kotası (TRIAL-006): kiracının toplam depolaması.
        var quota = await _trialQuota.EnsureCanStoreAsync(target.TenantId, length, ct);
        if (!quota.IsSuccess)
            return Result<StoredFile>.Failure(quota.Error);

        var type = await DetectTypeAsync(content, ct);
        if (type is null)
        {
            return Fail(
                "Files.UnsupportedType",
                "Yalnız JPEG, PNG, WebP görüntü ve PDF dosyası yüklenebilir.");
        }

        var scan = await _malwareGuard.EnsureCleanAsync(content, request, ct);
        if (!scan.IsSuccess)
            return Result<StoredFile>.Failure(scan.Error);

        var file = new StoredFile(
            target.TenantId, target.ClinicId, target.OwnerType, target.OwnerId, fileName, type, target.UploadedById, Now);
        await _files.AddAsync(file, ct);
        await _files.SaveChangesAsync(ct);

        await using var hashing = new HashingLimitedReadStream(content, maxBytes);
        try
        {
            await _storage.WriteAsync(file.StorageKey, hashing, ct);
        }
        catch (FileTooLargeException)
        {
            await DiscardAsync(file, target.UploadedById);
            return TooLarge(maxBytes);
        }
        catch (Exception ex) when (ex is FileStorageUnavailableException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError("File write failed. FileId={FileId} Exception={ExceptionType}", file.Id, ex.GetType().FullName);
            await DiscardAsync(file, target.UploadedById);
            return StorageUnavailable();
        }
        catch (OperationCanceledException)
        {
            await DiscardAsync(file, target.UploadedById);
            throw;
        }

        var ready = file.MarkReady(hashing.BytesRead, hashing.HashHex, Now);
        if (!ready.IsSuccess)
        {
            await DiscardAsync(file, target.UploadedById);
            return Result<StoredFile>.Failure(ready.Error);
        }

        await _files.UpdateAsync(file, ct);
        await _files.SaveChangesAsync(ct);
        return Result<StoredFile>.Success(file);
    }

    /// <summary>Kullanılmayacak dosyanın içeriğini siler ve kaydını kapatır; burada da hata olursa bakım işi temizler.</summary>
    public async Task DiscardAsync(StoredFile file, Guid deletedById)
    {
        try
        {
            await _storage.DeleteAsync(file.StorageKey, CancellationToken.None);
            file.MarkDeleted(deletedById, Now);
            await _files.UpdateAsync(file, CancellationToken.None);
            await _files.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Failed upload cleanup deferred to maintenance. FileId={FileId} Exception={ExceptionType}",
                file.Id,
                ex.GetType().FullName);
        }
    }

    /// <summary>İlk baytlardan tür; akış başa sarılır (yazma tüm içeriği okur).</summary>
    private static async Task<StoredFileType?> DetectTypeAsync(Stream content, CancellationToken ct)
    {
        if (!content.CanSeek)
            throw new InvalidOperationException("Yükleme akışı konumlanabilir olmalıdır.");

        var header = new byte[StoredFileType.SignatureLength];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        content.Seek(0, SeekOrigin.Begin);
        return StoredFileType.Detect(header.AsSpan(0, read));
    }

    private static Result<StoredFile> TooLarge(long maxBytes)
        => Fail("Files.TooLarge", $"Dosya en çok {maxBytes / (1024 * 1024)} MB olabilir.");

    private static Result<StoredFile> StorageUnavailable()
        => Fail("Files.StorageUnavailable", "Dosya deposu şu anda kullanılamıyor; daha sonra tekrar deneyin.");

    private static Result<StoredFile> Fail(string code, string message) => Result<StoredFile>.Failure(code, message);
}
