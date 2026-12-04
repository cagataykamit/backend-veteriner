using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Devices;

/// <summary>
/// DICOM dosyasından eşleştirme ve kayıt için gereken alanlar (ADR-059 K4, K6). Tarih/saat dosyadaki yerel (klinik) değerdir.
/// <see cref="PreviewPng"/> boşsa önizleme üretilemedi (ör. sıkıştırılmış aktarım sözdizimi); orijinal yine saklanır.
/// </summary>
public sealed record DicomInstanceInfo(
    string SopInstanceUid,
    string StudyInstanceUid,
    string? Modality,
    DateTime? StudyAtLocal,
    string? PatientId,
    string? PatientName,
    string? AccessionNumber,
    IReadOnlyList<string> OtherPatientIds,
    byte[]? PreviewPng);

/// <summary>DICOM okuma ve önizleme üretimi (Infrastructure, fo-dicom). Bozuk ya da DICOM olmayan içerik <c>DeviceResults.InvalidDicom</c>.</summary>
public interface IDicomInstanceReader
{
    /// <summary>En uzun kenarı bu değeri geçmeyecek şekilde küçültülmüş 8 bit gri önizleme.</summary>
    public const int PreviewMaxEdge = 1600;

    Task<Result<DicomInstanceInfo>> ReadAsync(Stream content, CancellationToken ct);
}
