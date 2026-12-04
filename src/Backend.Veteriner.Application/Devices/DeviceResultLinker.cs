using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Application.LabResults.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.Devices;

public sealed class DeviceMatchCodeByCodeSpec : Specification<DeviceMatchCode>, ISingleResultSpecification<DeviceMatchCode>
{
    public DeviceMatchCodeByCodeSpec(Guid tenantId, string code)
        => Query.Where(c => c.TenantId == tenantId && c.Code == code);
}

public sealed class MatchedImagesOfStudySpec : Specification<DeviceResult>
{
    public MatchedImagesOfStudySpec(Guid tenantId, Guid petId, string studyInstanceUid)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId
                         && r.PetId == petId
                         && r.StudyInstanceUid == studyInstanceUid
                         && r.Status == DeviceResultStatus.Matched
                         && r.ImagingRecordId != null)
            .OrderByDescending(r => r.MatchedAtUtc);
    }
}

public sealed class ImagingRecordForDeviceSpec : Specification<ImagingRecord>, ISingleResultSpecification<ImagingRecord>
{
    public ImagingRecordForDeviceSpec(Guid tenantId, Guid id) => Query.Where(r => r.TenantId == tenantId && r.Id == id);
}

/// <summary>
/// Cihaz sonucunu hastaya bağlama — tek yer (ADR-059 K4–K7); otomatik eşleşme ve elle bağlama aynı yoldan geçer.
/// Lab: istem numarasıyla gelen ve hâlâ sonuçsuz istem doldurulur, aksi hâlde yeni sonuçlanmış kayıt açılır. Görüntü: aynı çalışmanın
/// bu hastadaki görüntüleme kaydına (dosya sınırı dolmadıysa) ya da yeni kayda önizleme dosyası eklenir. Kaydetme çağıranındır; yalnız
/// önizleme içeriği depoya burada yazılır (kayıt başarısızsa çağıran <see cref="LinkOutcome.WrittenStorageKeys"/>'i siler).
/// </summary>
public sealed class DeviceResultLinker
{
    private readonly IReadRepository<Pet> _pets;
    private readonly IRepository<LabResult> _labResults;
    private readonly IRepository<ImagingRecord> _imagingRecords;
    private readonly IRepository<StoredFile> _files;
    private readonly IRepository<DeviceResult> _deviceResults;
    private readonly IFileStorage _storage;
    private readonly FileStorageOptions _fileOptions;

    public DeviceResultLinker(
        IReadRepository<Pet> pets,
        IRepository<LabResult> labResults,
        IRepository<ImagingRecord> imagingRecords,
        IRepository<StoredFile> files,
        IRepository<DeviceResult> deviceResults,
        IFileStorage storage,
        IOptions<FileStorageOptions> fileOptions)
    {
        _pets = pets;
        _labResults = labResults;
        _imagingRecords = imagingRecords;
        _files = files;
        _deviceResults = deviceResults;
        _storage = storage;
        _fileOptions = fileOptions.Value;
    }

    public sealed record LinkOutcome(IReadOnlyList<string> WrittenStorageKeys);

    /// <param name="code">Otomatik eşleşmede bulunan numara; elle bağlamada boş.</param>
    /// <param name="actorUserId">Oluşan kayıtların sahibi (elle: bağlayan, otomatik: köprüyü kaydeden).</param>
    /// <param name="manualUserId">Elle bağlamada bağlayan kullanıcı; otomatikte boş.</param>
    public async Task<Result<LinkOutcome>> LinkAsync(
        DeviceResult result,
        Guid petId,
        DeviceMatchCode? code,
        Guid actorUserId,
        Guid? manualUserId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var linkable = result.EnsureLinkable();
        if (!linkable.IsSuccess)
            return Result<LinkOutcome>.Failure(linkable.Error);

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(result.TenantId, petId), ct);
        if (pet is null)
            return Result<LinkOutcome>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");
        var notDeleted = pet.EnsureNotDeleted();
        if (!notDeleted.IsSuccess)
            return Result<LinkOutcome>.Failure(notDeleted.Error);

        return result.Kind == DeviceResultKind.LabMessage
            ? await LinkLabAsync(result, petId, code, actorUserId, manualUserId, nowUtc, ct)
            : await LinkImageAsync(result, petId, code, actorUserId, manualUserId, nowUtc, ct);
    }

    private async Task<Result<LinkOutcome>> LinkLabAsync(
        DeviceResult result, Guid petId, DeviceMatchCode? code, Guid actorUserId, Guid? manualUserId, DateTime nowUtc, CancellationToken ct)
    {
        var content = DeviceLabContent.ToLabResult(DeviceLabContent.Deserialize(result.ParsedJson));
        if (content.Lines.Count == 0 && content.ResultText is null)
            return Result<LinkOutcome>.Failure("DeviceResults.Empty", "Cihaz sonucunda değer yok; hastaya bağlanamaz.");

        var resultAt = result.ResultAtUtc ?? result.ReceivedAtUtc;
        if (resultAt > nowUtc)
            resultAt = nowUtc;

        // İstem numarası: istem hâlâ sonuçsuzsa o istem sonuçlanır (test adı ve bağları istemde kalır).
        if (code?.LabResultId is { } requestId)
        {
            var request = await _labResults.FirstOrDefaultAsync(new LabResultForUpdateByIdSpec(result.TenantId, requestId), ct);
            if (request is { Status: LabResultStatus.Requested } && request.PetId == petId)
            {
                var updated = request.UpdateDetails(
                    request.ClinicId, request.PetId, request.ExaminationId, request.VisitId, resultAt, request.TestName,
                    content.ResultText, null, AppendSource(request.Notes, result.DeviceName), nowUtc, content.Lines);
                if (!updated.IsSuccess)
                    return Result<LinkOutcome>.Failure(updated.Error);

                await _labResults.UpdateAsync(request, ct);
                return Matched(result, petId, request.Id, null, null, code, manualUserId, nowUtc, []);
            }
        }

        LabResult lab;
        try
        {
            lab = new LabResult(
                result.TenantId, result.ClinicId, petId, null, null, actorUserId, resultAt,
                result.TestName ?? result.DeviceName, content.ResultText, null, AppendSource(null, result.DeviceName), nowUtc,
                content.Lines);
        }
        catch (ArgumentException ex)
        {
            return Result<LinkOutcome>.Failure("DeviceResults.Invalid", ex.Message);
        }

        await _labResults.AddAsync(lab, ct);
        return Matched(result, petId, lab.Id, null, null, code, manualUserId, nowUtc, []);
    }

    private async Task<Result<LinkOutcome>> LinkImageAsync(
        DeviceResult result, Guid petId, DeviceMatchCode? code, Guid actorUserId, Guid? manualUserId, DateTime nowUtc, CancellationToken ct)
    {
        var record = await FindStudyRecordAsync(result, petId, ct);
        if (record is null)
        {
            var performedAt = result.ResultAtUtc is { } at && at <= nowUtc ? at : result.ReceivedAtUtc;
            var created = ImagingRecord.Create(
                result.TenantId, result.ClinicId, petId, null, false, performedAt,
                result.ImagingModality ?? ImagingModality.Other,
                Clip($"{result.DeviceName} — cihazdan aktarıldı", ImagingRecord.DescriptionMaxLength), null, actorUserId, nowUtc);
            if (!created.IsSuccess)
                return Result<LinkOutcome>.Failure(created.Error);
            record = created.Value!;
            await _imagingRecords.AddAsync(record, ct);
        }

        Guid? previewFileId = null;
        var written = new List<string>();
        if (result.PreviewStorageKey is { } previewKey)
        {
            var file = new StoredFile(
                result.TenantId, result.ClinicId, StoredFileOwnerType.ImagingRecord, record.Id,
                $"{result.DeviceName}-{OperationDayBounds.ToLocal(result.ReceivedAtUtc):yyyyMMdd-HHmmss}.png",
                StoredFileType.Png, actorUserId, nowUtc);

            await using (var source = await _storage.OpenReadAsync(previewKey, ct)
                                      ?? throw new FileStorageUnavailableException("Önizleme içeriği bulunamadı."))
            {
                await using var hashing = new HashingLimitedReadStream(source, _fileOptions.EffectiveMaxFileBytes);
                await _storage.WriteAsync(file.StorageKey, hashing, ct);
                written.Add(file.StorageKey);
                var ready = file.MarkReady(hashing.BytesRead, hashing.HashHex, nowUtc);
                if (!ready.IsSuccess)
                    return Result<LinkOutcome>.Failure(ready.Error);
            }

            await _files.AddAsync(file, ct);
            previewFileId = file.Id;
        }

        return Matched(result, petId, null, record.Id, previewFileId, code, manualUserId, nowUtc, written);
    }

    /// <summary>Aynı çalışmanın bu hastadaki etkin görüntüleme kaydı; dosya sınırı dolduysa yok sayılır (yeni kayıt açılır).</summary>
    private async Task<ImagingRecord?> FindStudyRecordAsync(DeviceResult result, Guid petId, CancellationToken ct)
    {
        if (result.StudyInstanceUid is not { } study)
            return null;

        var previous = await _deviceResults.ListAsync(new MatchedImagesOfStudySpec(result.TenantId, petId, study), ct);
        foreach (var recordId in previous.Select(p => p.ImagingRecordId!.Value).Distinct())
        {
            var record = await _imagingRecords.FirstOrDefaultAsync(new ImagingRecordForDeviceSpec(result.TenantId, recordId), ct);
            // Muayeneye bağlanmış kayıt kesinleşme kilidine girebilir (ADR-013); ona dosya eklenmez, yeni kayıt açılır.
            if (record is null || record.ExaminationId is not null || !record.EnsureAcceptsFiles().IsSuccess)
                continue;

            var open = await _files.CountAsync(
                new StoredFilesOpenByOwnerSpec(result.TenantId, StoredFileOwnerType.ImagingRecord, record.Id), ct);
            if (open < _fileOptions.MaxFilesPerOwner)
                return record;
        }

        return null;
    }

    private static Result<LinkOutcome> Matched(
        DeviceResult result,
        Guid petId,
        Guid? labResultId,
        Guid? imagingRecordId,
        Guid? previewFileId,
        DeviceMatchCode? code,
        Guid? manualUserId,
        DateTime nowUtc,
        IReadOnlyList<string> written)
    {
        var marked = result.MarkMatched(petId, labResultId, imagingRecordId, previewFileId, code?.Code, manualUserId, nowUtc);
        return marked.IsSuccess
            ? Result<LinkOutcome>.Success(new LinkOutcome(written))
            : Result<LinkOutcome>.Failure(marked.Error);
    }

    private static string AppendSource(string? notes, string deviceName)
    {
        var source = $"Cihazdan aktarıldı: {deviceName}";
        return string.IsNullOrWhiteSpace(notes) ? source : $"{notes.Trim()}\n{source}";
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}
