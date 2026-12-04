namespace Vetinity.Bridge.Queue;

public enum QueueItemKind
{
    LabMessage = 1,
    DicomInstance = 2,
}

/// <summary>Kuyruktaki bir kaydın üst bilgisi; içerik ayrı dosyadadır. <see cref="Parsed"/> ayrıştırıcı yoksa boştur (MNCHIP).</summary>
public sealed record QueueItem(
    QueueItemKind Kind,
    string DeviceName,
    string Protocol,
    DateTime ReceivedAtUtc,
    string ContentType,
    LabUpload? Parsed = null);

/// <summary>Sunucu sözleşmesindeki ayrıştırılmış lab içeriği (docs/DEVICE_INTEGRATION_API_CONTRACT.md §4.2).</summary>
public sealed record LabUpload(
    string? TestName,
    DateTime? ResultAtUtc,
    IReadOnlyList<string> CandidateCodes,
    string? PatientId,
    string? PatientName,
    IReadOnlyList<LabLine> Lines,
    string? Text);

public sealed record LabLine(string? Name, string? Code, string? Value, string? Unit, string? ReferenceRange, string? Flag);

public sealed record QueueEntry(string Id, string MetaPath, string PayloadPath);
