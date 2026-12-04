using System.Security.Cryptography;
using System.Text.Json;
using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.Devices;

/// <summary>Köprü yüklemelerinin sınırları (ADR-059 K3); DICOM sınırı sunucunun mevcut dosya tavanıyla aynıdır.</summary>
public static class DeviceUploadLimits
{
    public const int MaxLabRawBytes = 1024 * 1024;
    public const long MaxDicomBytes = 50L * 1024 * 1024;

    /// <summary>JSON gövdesi: base64 ham içerik (4/3) ve ayrıştırılmış içerik payı.</summary>
    public const long MaxLabRequestBytes = 2L * 1024 * 1024;

    public const long MaxDicomRequestBytes = MaxDicomBytes + 1024 * 1024;
}

public sealed record DeviceUploadResultDto(Guid Id, DeviceResultStatus Status, bool Duplicate, bool Matched);

public sealed record DeviceBridgeHeartbeatResultDto(DateTime ServerTimeUtc, bool UploadsAllowed, string? UploadsBlockedReason);

/// <summary>Durum bildirimi paket ve abonelik kapısına girmez: köprü kapalı pakette de görünür kalsın (ADR-059 K10).</summary>
public sealed record ReportDeviceBridgeStatusCommand(
    Guid BridgeId,
    string? BridgeVersion,
    string? MachineName,
    int? QueueLength,
    string? LastError,
    DateTime? LastErrorAtUtc,
    JsonElement? Listeners) : IRequest<Result<DeviceBridgeHeartbeatResultDto>>, IIgnoreTenantWriteSubscriptionGuard;

public sealed record UploadDeviceLabMessageCommand(
    Guid BridgeId,
    string? DeviceName,
    string? Protocol,
    DateTime ReceivedAtUtc,
    byte[] RawContent,
    string? RawContentType,
    DeviceLabUpload? Parsed) : IRequest<Result<DeviceUploadResultDto>>, ITransactionalRequest;

/// <summary>Köprünün ayrıştırdığı lab içeriği (sözleşme §4.2). Ayrıştırıcı yoksa (MNCHIP) tamamı boştur.</summary>
public sealed record DeviceLabUpload(
    string? TestName,
    DateTime? ResultAtUtc,
    IReadOnlyList<string>? CandidateCodes,
    string? PatientId,
    string? PatientName,
    IReadOnlyList<DeviceLabLine>? Lines,
    string? Text);

public sealed record UploadDicomInstanceCommand(
    Guid BridgeId,
    string? DeviceName,
    DateTime ReceivedAtUtc,
    Stream Content,
    long Length) : IRequest<Result<DeviceUploadResultDto>>, ITransactionalRequest;

public sealed class DeviceBridgeForUpdateSpec : Specification<DeviceBridge>, ISingleResultSpecification<DeviceBridge>
{
    public DeviceBridgeForUpdateSpec(Guid tenantId, Guid id) => Query.Where(b => b.TenantId == tenantId && b.Id == id);
}

public sealed class DeviceResultByDedupKeySpec : Specification<DeviceResult>, ISingleResultSpecification<DeviceResult>
{
    public DeviceResultByDedupKeySpec(Guid tenantId, string dedupKey)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId && r.DedupKey == dedupKey);
    }
}

public sealed class ReportDeviceBridgeStatusCommandHandler
    : IRequestHandler<ReportDeviceBridgeStatusCommand, Result<DeviceBridgeHeartbeatResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly DeviceBridgeAccess _access;
    private readonly TimeProvider _timeProvider;

    public ReportDeviceBridgeStatusCommandHandler(
        ITenantContext tenantContext, IRepository<DeviceBridge> bridges, DeviceBridgeAccess access, TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _bridges = bridges;
        _access = access;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceBridgeHeartbeatResultDto>> Handle(ReportDeviceBridgeStatusCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<DeviceBridgeHeartbeatResultDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var bridge = await _bridges.FirstOrDefaultAsync(new DeviceBridgeForUpdateSpec(tenantId, request.BridgeId), ct);
        if (bridge is null || bridge.IsRevoked)
            return Result<DeviceBridgeHeartbeatResultDto>.Failure(DeviceBridgeErrors.Revoked);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var listeners = request.Listeners is { ValueKind: JsonValueKind.Array } array ? array.GetRawText() : null;
        bridge.ReportStatus(
            request.BridgeVersion, request.MachineName, request.QueueLength, request.LastError, request.LastErrorAtUtc, listeners, now);
        await _bridges.UpdateAsync(bridge, ct);
        await _bridges.SaveChangesAsync(ct);

        var allowed = await _access.EnsureUploadAllowedAsync(tenantId, ct);
        return Result<DeviceBridgeHeartbeatResultDto>.Success(
            new DeviceBridgeHeartbeatResultDto(now, allowed.IsSuccess, allowed.IsSuccess ? null : allowed.Error.Message));
    }
}

/// <summary>
/// Yükleme sırası (ADR-059 K5, K6, K9): köprü ve paket → tekrar denetimi (aynı içerik ilk kaydı döner) → ham içerik depoya →
/// sonuç kaydı → cihaz numarasıyla otomatik eşleşme → kayıt. Kayıt başarısızsa bu istekte yazılan içerikler silinir.
/// </summary>
public sealed class DeviceUploadPipeline
{
    private readonly ITenantContext _tenantContext;
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly IRepository<DeviceResult> _results;
    private readonly IReadRepository<DeviceMatchCode> _codes;
    private readonly DeviceResultLinker _linker;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly IFileStorage _storage;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DeviceUploadPipeline> _logger;

    public DeviceUploadPipeline(
        ITenantContext tenantContext,
        IRepository<DeviceBridge> bridges,
        IRepository<DeviceResult> results,
        IReadRepository<DeviceMatchCode> codes,
        DeviceResultLinker linker,
        TenantPlanFeatureEvaluator planFeatures,
        IFileStorage storage,
        TimeProvider timeProvider,
        ILogger<DeviceUploadPipeline> logger)
    {
        _tenantContext = tenantContext;
        _bridges = bridges;
        _results = results;
        _codes = codes;
        _linker = linker;
        _planFeatures = planFeatures;
        _storage = storage;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    public sealed record Context(Guid TenantId, DeviceBridge Bridge);

    public async Task<Result<Context>> BeginAsync(Guid bridgeId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<Context>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var bridge = await _bridges.FirstOrDefaultAsync(new DeviceBridgeForUpdateSpec(tenantId, bridgeId), ct);
        if (bridge is null || bridge.IsRevoked)
            return Result<Context>.Failure(DeviceBridgeErrors.Revoked);

        var plan = await _planFeatures.EnsureAllowedAsync(tenantId, PlanFeature.DeviceIntegration, ct);
        if (!plan.IsSuccess)
            return Result<Context>.Failure(plan.Error);

        if (bridge.MarkSeen(Now))
            await _bridges.UpdateAsync(bridge, ct);
        return Result<Context>.Success(new Context(tenantId, bridge));
    }

    public async Task<DeviceUploadResultDto?> FindDuplicateAsync(Guid tenantId, string dedupKey, CancellationToken ct)
    {
        var existing = await _results.FirstOrDefaultAsync(new DeviceResultByDedupKeySpec(tenantId, dedupKey), ct);
        return existing is null
            ? null
            : new DeviceUploadResultDto(existing.Id, existing.Status, true, existing.Status == DeviceResultStatus.Matched);
    }

    /// <summary>Yeni içerik yazar; anahtar dosya deposunun kiracı/klinik/yıl/ay desenindedir.</summary>
    public async Task<DeviceResult.RawContent> WriteBlobAsync(
        Context context, Stream content, string contentType, List<string> written, CancellationToken ct)
    {
        var key = StoredFile.BuildStorageKey(context.TenantId, context.Bridge.ClinicId, Now, Guid.NewGuid());
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var counting = new HashingCopyStream(content, sha);
        await _storage.WriteAsync(key, counting, ct);
        written.Add(key);
        return new DeviceResult.RawContent(key, contentType, counting.BytesRead, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>Aday numaralar sırayla denenir; ilk kayıtlı numaranın hastasına bağlanır. Bağlanamazsa sonuç kutuda kalır.</summary>
    public async Task<Result<DeviceUploadResultDto>> CompleteAsync(
        Context context, DeviceResult result, List<string> written, CancellationToken ct)
    {
        await _results.AddAsync(result, ct);

        foreach (var candidate in result.CandidateCodeList)
        {
            if (!DeviceMatchCode.TryNormalize(candidate, out var normalized))
                continue;

            var code = await _codes.FirstOrDefaultAsync(new DeviceMatchCodeByCodeSpec(context.TenantId, normalized), ct);
            if (code is null)
                continue;

            var linked = await _linker.LinkAsync(result, code.PetId, code, context.Bridge.CreatedByUserId, null, Now, ct);
            if (linked.IsSuccess)
            {
                written.AddRange(linked.Value!.WrittenStorageKeys);
                break;
            }

            _logger.LogInformation(
                "Device result auto-match skipped. ResultId={ResultId} Code={Code} Error={ErrorCode}",
                result.Id,
                normalized,
                linked.Error.Code);
            break;
        }

        await _results.SaveChangesAsync(ct);
        return Result<DeviceUploadResultDto>.Success(
            new DeviceUploadResultDto(result.Id, result.Status, false, result.Status == DeviceResultStatus.Matched));
    }

    /// <summary>Kayıt başarısız olduysa bu istekte yazılan içerikleri siler; hata olursa bakım işine bırakır.</summary>
    public async Task DiscardAsync(IEnumerable<string> written)
    {
        foreach (var key in written)
        {
            try
            {
                await _storage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Device upload cleanup failed. Key={Key} Exception={ExceptionType}", key, ex.GetType().FullName);
            }
        }
    }

    /// <summary>Akışı okurken özet ve bayt sayısı tutar (yazma tek geçiştir).</summary>
    private sealed class HashingCopyStream(Stream inner, IncrementalHash hash) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Track(buffer.AsSpan(offset, inner.Read(buffer, offset, count)));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            return Track(buffer.Span[..read]);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Track(ReadOnlySpan<byte> read)
        {
            hash.AppendData(read);
            BytesRead += read.Length;
            return read.Length;
        }
    }
}

public sealed class UploadDeviceLabMessageCommandHandler
    : IRequestHandler<UploadDeviceLabMessageCommand, Result<DeviceUploadResultDto>>
{
    private readonly DeviceUploadPipeline _pipeline;

    public UploadDeviceLabMessageCommandHandler(DeviceUploadPipeline pipeline) => _pipeline = pipeline;

    public async ValueTask<Result<DeviceUploadResultDto>> Handle(UploadDeviceLabMessageCommand request, CancellationToken ct)
    {
        if (request.RawContent is not { Length: > 0 })
            return Fail("Ham içerik boş olamaz.");
        if (request.RawContent.Length > DeviceUploadLimits.MaxLabRawBytes)
            return Fail($"Ham içerik en çok {DeviceUploadLimits.MaxLabRawBytes / 1024} KB olabilir.");
        if (request.Parsed?.Lines?.Count > DeviceLabContent.MaxLines)
            return Fail($"Bir mesajda en çok {DeviceLabContent.MaxLines} değer olabilir.");

        var begin = await _pipeline.BeginAsync(request.BridgeId, ct);
        if (!begin.IsSuccess)
            return Result<DeviceUploadResultDto>.Failure(begin.Error);
        var context = begin.Value!;

        // Tekrar anahtarı ham içeriğin özetidir; köprü ne gönderirse göndersin sunucu hesaplar.
        var dedupKey = Convert.ToHexString(SHA256.HashData(request.RawContent)).ToLowerInvariant();
        if (await _pipeline.FindDuplicateAsync(context.TenantId, dedupKey, ct) is { } duplicate)
            return Result<DeviceUploadResultDto>.Success(duplicate);

        var written = new List<string>();
        try
        {
            using var rawStream = new MemoryStream(request.RawContent, writable: false);
            var raw = await _pipeline.WriteBlobAsync(context, rawStream, request.RawContentType ?? "application/octet-stream", written, ct);

            var parsed = request.Parsed;
            var hasParsed = parsed is not null && (parsed.Lines is { Count: > 0 } || !string.IsNullOrWhiteSpace(parsed.Text));
            var created = DeviceResult.CreateLab(
                context.Bridge,
                request.DeviceName,
                request.Protocol,
                dedupKey,
                request.ReceivedAtUtc,
                raw,
                hasParsed
                    ? new DeviceResult.LabContent(
                        parsed!.TestName, parsed.ResultAtUtc, DeviceLabContent.Serialize(new DeviceLabParsed(parsed.Lines ?? [], parsed.Text)))
                    : null,
                parsed?.CandidateCodes,
                parsed?.PatientId,
                parsed?.PatientName,
                _pipeline.Now);
            if (!created.IsSuccess)
            {
                await _pipeline.DiscardAsync(written);
                return Result<DeviceUploadResultDto>.Failure(created.Error);
            }

            return await _pipeline.CompleteAsync(context, created.Value!, written, ct);
        }
        catch
        {
            await _pipeline.DiscardAsync(written);
            throw;
        }
    }

    private static Result<DeviceUploadResultDto> Fail(string message)
        => Result<DeviceUploadResultDto>.Failure("DeviceResults.Validation", message);
}

public sealed class UploadDicomInstanceCommandHandler : IRequestHandler<UploadDicomInstanceCommand, Result<DeviceUploadResultDto>>
{
    private const string DicomContentType = "application/dicom";
    private const string PreviewContentType = "image/png";

    private readonly DeviceUploadPipeline _pipeline;
    private readonly IDicomInstanceReader _reader;

    public UploadDicomInstanceCommandHandler(DeviceUploadPipeline pipeline, IDicomInstanceReader reader)
    {
        _pipeline = pipeline;
        _reader = reader;
    }

    public async ValueTask<Result<DeviceUploadResultDto>> Handle(UploadDicomInstanceCommand request, CancellationToken ct)
    {
        if (request.Length <= 0)
            return Result<DeviceUploadResultDto>.Failure("DeviceResults.Validation", "Dosya boş olamaz.");
        if (request.Length > DeviceUploadLimits.MaxDicomBytes)
        {
            return Result<DeviceUploadResultDto>.Failure(
                "DeviceResults.TooLarge", $"DICOM dosyası en çok {DeviceUploadLimits.MaxDicomBytes / (1024 * 1024)} MB olabilir.");
        }

        if (!request.Content.CanSeek)
            throw new InvalidOperationException("DICOM akışı konumlanabilir olmalıdır.");

        var begin = await _pipeline.BeginAsync(request.BridgeId, ct);
        if (!begin.IsSuccess)
            return Result<DeviceUploadResultDto>.Failure(begin.Error);
        var context = begin.Value!;

        var read = await _reader.ReadAsync(request.Content, ct);
        if (!read.IsSuccess)
            return Result<DeviceUploadResultDto>.Failure(read.Error);
        var info = read.Value!;
        request.Content.Seek(0, SeekOrigin.Begin);

        if (await _pipeline.FindDuplicateAsync(context.TenantId, info.SopInstanceUid, ct) is { } duplicate)
            return Result<DeviceUploadResultDto>.Success(duplicate);

        var written = new List<string>();
        try
        {
            var raw = await _pipeline.WriteBlobAsync(context, request.Content, DicomContentType, written, ct);
            DeviceResult.RawContent? preview = null;
            if (info.PreviewPng is { Length: > 0 } png)
            {
                using var pngStream = new MemoryStream(png, writable: false);
                preview = await _pipeline.WriteBlobAsync(context, pngStream, PreviewContentType, written, ct);
            }

            var candidates = new List<string>();
            if (info.AccessionNumber is { } accession)
                candidates.Add(accession);
            if (info.PatientId is { } patientId)
                candidates.Add(patientId);
            candidates.AddRange(info.OtherPatientIds);

            var created = DeviceResult.CreateImage(
                context.Bridge,
                request.DeviceName,
                request.ReceivedAtUtc,
                raw,
                new DeviceResult.ImageContent(
                    info.StudyInstanceUid,
                    info.SopInstanceUid,
                    info.Modality,
                    DicomModalityMap.ToImaging(info.Modality),
                    info.StudyAtLocal is { } local ? OperationDayBounds.FromLocal(local) : null,
                    preview),
                candidates,
                info.PatientId,
                info.PatientName,
                _pipeline.Now);
            if (!created.IsSuccess)
            {
                await _pipeline.DiscardAsync(written);
                return Result<DeviceUploadResultDto>.Failure(created.Error);
            }

            return await _pipeline.CompleteAsync(context, created.Value!, written, ct);
        }
        catch
        {
            await _pipeline.DiscardAsync(written);
            throw;
        }
    }
}

/// <summary>DICOM Modality (0008,0060) → görüntüleme türü (ADR-059 K6), tek yer.</summary>
public static class DicomModalityMap
{
    public static ImagingModality ToImaging(string? modality) => modality?.Trim().ToUpperInvariant() switch
    {
        "CR" or "DX" or "DR" or "RF" or "RG" or "IO" or "PX" or "MG" => ImagingModality.XRay,
        "US" => ImagingModality.Ultrasound,
        "CT" => ImagingModality.CT,
        "MR" => ImagingModality.MRI,
        "ES" or "EN" => ImagingModality.Endoscopy,
        "XC" or "VL" or "GM" or "SM" => ImagingModality.ClinicalPhoto,
        _ => ImagingModality.Other,
    };
}
