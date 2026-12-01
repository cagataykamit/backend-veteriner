namespace Backend.Veteriner.Application.Imports.Reading;

/// <summary>
/// Dosya okuma tavanları (IMPORT_API_CONTRACT.md §4.1). Tavanlar dosya belleğe açılmadan önce ve okuma sırasında
/// denetlenir; <c>Imports:Limits</c> yapılandırmasıyla değiştirilebilir. Yalnız teknik güvenlik tavanıdır: deneme ve ücretli kiracıda
/// aynıdır (kullanıcı kararı 2026-11-30: deneme kiracısında içe aktarma satır sınırı yok; önceki 500 satır sınırı kalktı).
/// </summary>
public sealed class ImportFileLimits
{
    public const string SectionName = "Imports:Limits";

    /// <summary>Yedi dosyalı CSV yüklemesi (tablo başına ≤ 10 MB) için istek gövdesi üst sınırı (taşıma katmanında 413).</summary>
    public const long MaxRequestBytes = 72L * 1024 * 1024;

    public int MaxFileBytes { get; set; } = 10 * 1024 * 1024;
    public int MaxRowsPerTable { get; set; } = 50_000;
    public int MaxTotalRows { get; set; } = 100_000;
    public int MaxColumns { get; set; } = 60;
    public int MaxCellChars { get; set; } = 10_000;
    public int MaxSheets { get; set; } = 20;

    /// <summary>XLSX zip girişi sayısı üst sınırı.</summary>
    public int MaxZipEntries { get; set; } = 1_000;

    /// <summary>XLSX içindeki tüm parçaların <b>gerçek</b> açılmış boyut toplamı (zip bombası).</summary>
    public long MaxUncompressedBytes { get; set; } = 100L * 1024 * 1024;
}
