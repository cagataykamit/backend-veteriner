namespace Backend.Veteriner.Application.Clinics.Veterinarians;

public sealed record ClinicVeterinarianDto(Guid UserId, string? Name);

/// <summary>Çıktıların imza alanı: görünen ad ve hekim kimlik bilgileri (unvan, diploma no, oda sicil no; girilmemişse boş).</summary>
public sealed record DocumentSignatoryDto(
    Guid UserId,
    string? Name,
    string? Title,
    string? DiplomaNumber,
    string? ChamberRegistrationNumber);

/// <summary>
/// Klinik hekimleri: kiracıdaki aktif kliniğe atanmış ve "Veteriner" operasyon claim'ine sahip kullanıcılar.
/// Hekim listesi, geliş doğrulaması ve görünen ad çözümü aynı kuralı paylaşır (kural tek yerde).
/// </summary>
public interface IClinicVeterinarianReader
{
    Task<IReadOnlyList<ClinicVeterinarianDto>> ListAsync(Guid tenantId, Guid clinicId, CancellationToken ct);

    /// <summary>Kullanıcı bu kliniğin aktif hekimi mi?</summary>
    Task<bool> IsClinicVeterinarianAsync(Guid userId, Guid tenantId, Guid clinicId, CancellationToken ct);

    /// <summary>Kullanıcı kimliklerinin görünen adları (hekim olup olmadığına bakmaz); bulunamayanlar sözlükte yoktur.</summary>
    Task<IReadOnlyDictionary<Guid, string?>> GetNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);

    /// <summary>Çıktı imzası (hekim olup olmadığına bakmaz); kimlik boşsa ya da kullanıcı yoksa <c>null</c>.</summary>
    Task<DocumentSignatoryDto?> GetSignatoryAsync(Guid? userId, CancellationToken ct);
}

public static class ClinicVeterinarianRules
{
    /// <summary>Hekim sayılan operasyon claim adı.</summary>
    public const string ClaimName = "Veteriner";
}
