using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Devices;

public enum DeviceResultKind
{
    /// <summary>Laboratuvar cihazı mesajı (HL7 ya da ham).</summary>
    LabMessage = 1,

    /// <summary>DICOM görüntü örneği (tek SOP Instance).</summary>
    Image = 2,
}

public enum DeviceResultStatus
{
    /// <summary>Hastaya bağlanmadı; Eşleşmeyen sonuçlar kutusunda.</summary>
    Unmatched = 1,

    /// <summary>Hastaya bağlandı (otomatik ya da elle); lab/görüntüleme kaydı oluştu.</summary>
    Matched = 2,

    /// <summary>Elle yok sayıldı; kayıt silinmez.</summary>
    Dismissed = 3,
}

/// <summary>
/// Köprüden gelen tek sonuç (ADR-059 K5–K7): ham içerik her zaman saklanır (<see cref="RawStorageKey"/>), ayrıştırılmış lab içeriği
/// <see cref="ParsedJson"/>'da, görüntünün önizlemesi <see cref="PreviewStorageKey"/>'de durur. Tekrar gelen içerik
/// <see cref="DedupKey"/> ile tanınır (lab: ham içeriğin SHA-256 özeti, görüntü: SOP Instance UID). Eşleşince oluşan kayıtlar
/// buradan izlenir; bağlanmış sonuç başka hastaya taşınmaz.
/// </summary>
public sealed class DeviceResult : AggregateRoot, ITenantOwned, IClinicScoped
{
    public const int MaxDeviceNameLength = 100;
    public const int MaxProtocolLength = 30;
    public const int MaxDedupKeyLength = 128;
    public const int MaxStorageKeyLength = 200;
    public const int MaxContentTypeLength = 100;
    public const int Sha256HexLength = 64;
    public const int MaxCandidateCodesLength = 400;
    public const int MaxDevicePatientIdLength = 100;
    public const int MaxDevicePatientNameLength = 200;
    public const int MaxTestNameLength = 200;
    public const int MaxUidLength = 64;
    public const int MaxDicomModalityLength = 16;
    public const int MaxNoteLength = 500;

    /// <summary>Saklanan aday numara sayısı (sunucu sırayla dener).</summary>
    public const int MaxCandidateCodes = 12;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid BridgeId { get; private set; }
    public DeviceResultKind Kind { get; private set; }
    public DeviceResultStatus Status { get; private set; }
    public string DeviceName { get; private set; } = default!;
    public string Protocol { get; private set; } = default!;
    public string DedupKey { get; private set; } = default!;

    /// <summary>Köprünün cihazdan aldığı an.</summary>
    public DateTime ReceivedAtUtc { get; private set; }

    /// <summary>Sunucuya ulaştığı an.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    public string RawStorageKey { get; private set; } = default!;
    public string RawContentType { get; private set; } = default!;
    public long RawSizeBytes { get; private set; }
    public string RawSha256 { get; private set; } = default!;

    /// <summary>Ayrıştırılmış içerik var mı; yoksa (ör. MNCHIP, biçim bilinmiyor) hastaya bağlanamaz.</summary>
    public bool IsParsed { get; private set; }

    /// <summary>Cihazdaki aday numaralar, boşlukla ayrılmış, köprünün gönderdiği sırayla.</summary>
    public string? CandidateCodes { get; private set; }

    public string? DevicePatientId { get; private set; }
    public string? DevicePatientName { get; private set; }

    public string? TestName { get; private set; }
    public DateTime? ResultAtUtc { get; private set; }

    /// <summary>Ayrıştırılmış lab içeriği (değer satırları ve metin; biçim sözleşmede). Domain yorumlamaz.</summary>
    public string? ParsedJson { get; private set; }

    public string? StudyInstanceUid { get; private set; }
    public string? SopInstanceUid { get; private set; }
    public string? DicomModality { get; private set; }
    public ImagingModality? ImagingModality { get; private set; }
    public string? PreviewStorageKey { get; private set; }
    public long? PreviewSizeBytes { get; private set; }
    public string? PreviewSha256 { get; private set; }

    public Guid? PetId { get; private set; }
    public Guid? LabResultId { get; private set; }
    public Guid? ImagingRecordId { get; private set; }
    public Guid? PreviewFileId { get; private set; }
    public string? MatchCode { get; private set; }
    public DateTime? MatchedAtUtc { get; private set; }

    /// <summary>Boşsa eşleşme otomatiktir (cihaz numarası).</summary>
    public Guid? MatchedByUserId { get; private set; }

    public DateTime? DismissedAtUtc { get; private set; }
    public Guid? DismissedByUserId { get; private set; }
    public string? DismissNote { get; private set; }

    /// <summary>SQL Server rowversion — iki kişinin aynı sonucu bağlamasını önler.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    public bool HasPreview => PreviewStorageKey is not null;

    private DeviceResult() { }

    public sealed record RawContent(string StorageKey, string ContentType, long SizeBytes, string Sha256Hex);

    public sealed record LabContent(string? TestName, DateTime? ResultAtUtc, string ParsedJson);

    public sealed record ImageContent(
        string StudyInstanceUid,
        string SopInstanceUid,
        string? DicomModality,
        ImagingModality ImagingModality,
        DateTime? StudyAtUtc,
        RawContent? Preview);

    public static Result<DeviceResult> CreateLab(
        DeviceBridge bridge,
        string? deviceName,
        string? protocol,
        string dedupKey,
        DateTime receivedAtUtc,
        RawContent raw,
        LabContent? parsed,
        IReadOnlyList<string>? candidateCodes,
        string? devicePatientId,
        string? devicePatientName,
        DateTime nowUtc)
    {
        var result = CreateCommon(
            bridge, DeviceResultKind.LabMessage, deviceName, protocol, dedupKey, receivedAtUtc, raw, candidateCodes,
            devicePatientId, devicePatientName, nowUtc);
        if (!result.IsSuccess || parsed is null)
            return result;

        if (string.IsNullOrWhiteSpace(parsed.ParsedJson))
            return Invalid("Ayrıştırılmış içerik boş olamaz.");

        var entity = result.Value!;
        entity.IsParsed = true;
        entity.TestName = Clip(parsed.TestName, MaxTestNameLength);
        entity.ResultAtUtc = parsed.ResultAtUtc is { } at ? NormalizeUtc(at) : null;
        entity.ParsedJson = parsed.ParsedJson;
        return result;
    }

    public static Result<DeviceResult> CreateImage(
        DeviceBridge bridge,
        string? deviceName,
        DateTime receivedAtUtc,
        RawContent raw,
        ImageContent image,
        IReadOnlyList<string>? candidateCodes,
        string? devicePatientId,
        string? devicePatientName,
        DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(image.SopInstanceUid) || image.SopInstanceUid.Length > MaxUidLength
            || string.IsNullOrWhiteSpace(image.StudyInstanceUid) || image.StudyInstanceUid.Length > MaxUidLength)
        {
            return Invalid("DICOM dosyasında geçerli SOP Instance UID ve Study Instance UID olmalıdır.");
        }

        var result = CreateCommon(
            bridge, DeviceResultKind.Image, deviceName, "dicom", image.SopInstanceUid, receivedAtUtc, raw, candidateCodes,
            devicePatientId, devicePatientName, nowUtc);
        if (!result.IsSuccess)
            return result;

        var entity = result.Value!;
        entity.IsParsed = true;
        entity.StudyInstanceUid = image.StudyInstanceUid;
        entity.SopInstanceUid = image.SopInstanceUid;
        entity.DicomModality = Clip(image.DicomModality, MaxDicomModalityLength);
        entity.ImagingModality = image.ImagingModality;
        entity.ResultAtUtc = image.StudyAtUtc is { } at ? NormalizeUtc(at) : null;
        if (image.Preview is { } preview)
        {
            entity.PreviewStorageKey = preview.StorageKey;
            entity.PreviewSizeBytes = preview.SizeBytes;
            entity.PreviewSha256 = preview.Sha256Hex.ToLowerInvariant();
        }

        return result;
    }

    public IReadOnlyList<string> CandidateCodeList
        => CandidateCodes?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Hastaya bağlanabilir mi: eşleşmemiş ve ayrıştırılmış olmalı (tek kural; otomatik ve elle bağlama).</summary>
    public Result EnsureLinkable()
    {
        if (Status != DeviceResultStatus.Unmatched)
            return Result.Failure("DeviceResults.NotUnmatched", "Sonuç zaten bağlanmış ya da yok sayılmış.");
        if (!IsParsed)
        {
            return Result.Failure(
                "DeviceResults.NotParsed", "Bu cihazın mesaj biçimi henüz çözülemiyor; ham veri saklandı, hastaya bağlanamaz.");
        }

        return Result.Success();
    }

    /// <param name="matchedByUserId">Boşsa otomatik eşleşme (cihaz numarası).</param>
    public Result MarkMatched(
        Guid petId,
        Guid? labResultId,
        Guid? imagingRecordId,
        Guid? previewFileId,
        string? matchCode,
        Guid? matchedByUserId,
        DateTime nowUtc)
    {
        var linkable = EnsureLinkable();
        if (!linkable.IsSuccess)
            return linkable;
        if (petId == Guid.Empty)
            return Result.Failure("DeviceResults.Validation", "Hasta zorunludur.");
        if (Kind == DeviceResultKind.LabMessage && labResultId is null)
            return Result.Failure("DeviceResults.Validation", "Lab sonucu kaydı zorunludur.");
        if (Kind == DeviceResultKind.Image && imagingRecordId is null)
            return Result.Failure("DeviceResults.Validation", "Görüntüleme kaydı zorunludur.");

        Status = DeviceResultStatus.Matched;
        PetId = petId;
        LabResultId = labResultId;
        ImagingRecordId = imagingRecordId;
        PreviewFileId = previewFileId;
        MatchCode = matchCode;
        MatchedByUserId = matchedByUserId;
        MatchedAtUtc = NormalizeUtc(nowUtc);
        return Result.Success();
    }

    public Result Dismiss(Guid dismissedByUserId, string? note, DateTime nowUtc)
    {
        if (Status != DeviceResultStatus.Unmatched)
            return Result.Failure("DeviceResults.NotUnmatched", "Sonuç zaten bağlanmış ya da yok sayılmış.");
        if (dismissedByUserId == Guid.Empty)
            return Result.Failure("DeviceResults.Validation", "Kullanıcı geçersiz.");
        if (note?.Trim().Length > MaxNoteLength)
            return Result.Failure("DeviceResults.Validation", $"Not en çok {MaxNoteLength} karakter olabilir.");

        Status = DeviceResultStatus.Dismissed;
        DismissedAtUtc = NormalizeUtc(nowUtc);
        DismissedByUserId = dismissedByUserId;
        DismissNote = Clip(note, MaxNoteLength);
        return Result.Success();
    }

    public void SetExpectedRowVersion(byte[] expectedRowVersion)
    {
        if (expectedRowVersion is null || expectedRowVersion.Length == 0)
            throw new ArgumentException("RowVersion geçersiz.", nameof(expectedRowVersion));

        RowVersion = expectedRowVersion;
    }

    private static Result<DeviceResult> CreateCommon(
        DeviceBridge bridge,
        DeviceResultKind kind,
        string? deviceName,
        string? protocol,
        string dedupKey,
        DateTime receivedAtUtc,
        RawContent raw,
        IReadOnlyList<string>? candidateCodes,
        string? devicePatientId,
        string? devicePatientName,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(raw);
        if (bridge.IsRevoked)
            return Result<DeviceResult>.Failure("DeviceBridges.Revoked", "Köprü iptal edilmiş.");
        if (string.IsNullOrWhiteSpace(dedupKey) || dedupKey.Length > MaxDedupKeyLength)
            return Invalid("Tekrar anahtarı geçersiz.");
        if (string.IsNullOrWhiteSpace(raw.StorageKey) || raw.SizeBytes <= 0 || raw.Sha256Hex?.Length != Sha256HexLength)
            return Invalid("Ham içerik bilgisi geçersiz.");

        var name = Clip(deviceName, MaxDeviceNameLength);
        if (name is null)
            return Invalid("Cihaz adı zorunludur.");
        var proto = Clip(protocol, MaxProtocolLength);
        if (proto is null)
            return Invalid("Protokol zorunludur.");

        var now = NormalizeUtc(nowUtc);
        var received = receivedAtUtc == default ? now : NormalizeUtc(receivedAtUtc);
        if (received > now.AddDays(1))
            received = now;

        return Result<DeviceResult>.Success(new DeviceResult
        {
            TenantId = bridge.TenantId,
            ClinicId = bridge.ClinicId,
            BridgeId = bridge.Id,
            Kind = kind,
            Status = DeviceResultStatus.Unmatched,
            DeviceName = name,
            Protocol = proto,
            DedupKey = dedupKey.Trim(),
            ReceivedAtUtc = received,
            CreatedAtUtc = now,
            RawStorageKey = raw.StorageKey,
            RawContentType = Clip(raw.ContentType, MaxContentTypeLength) ?? "application/octet-stream",
            RawSizeBytes = raw.SizeBytes,
            RawSha256 = raw.Sha256Hex.ToLowerInvariant(),
            CandidateCodes = JoinCodes(candidateCodes),
            DevicePatientId = Clip(devicePatientId, MaxDevicePatientIdLength),
            DevicePatientName = Clip(devicePatientName, MaxDevicePatientNameLength),
        });
    }

    /// <summary>Boşluk içermeyen, tekrarsız adaylar; sınırı aşan kısım atılır.</summary>
    private static string? JoinCodes(IReadOnlyList<string>? codes)
    {
        if (codes is null)
            return null;

        var kept = new List<string>();
        var length = 0;
        foreach (var raw in codes)
        {
            var code = raw?.Trim();
            if (string.IsNullOrEmpty(code) || code.Any(char.IsWhiteSpace) || code.Length > MaxDevicePatientIdLength
                || kept.Contains(code, StringComparer.Ordinal))
                continue;
            if (kept.Count == MaxCandidateCodes || length + code.Length + 1 > MaxCandidateCodesLength)
                break;
            kept.Add(code);
            length += code.Length + 1;
        }

        return kept.Count == 0 ? null : string.Join(' ', kept);
    }

    private static Result<DeviceResult> Invalid(string message)
        => Result<DeviceResult>.Failure("DeviceResults.Validation", message);

    private static string? Clip(string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
