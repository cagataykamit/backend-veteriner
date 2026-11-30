using Backend.Veteriner.Application.Tenants;

namespace Backend.Veteriner.Application.Imports.Reading;

/// <summary>
/// Dosya okuma tavanları (IMPORT_API_CONTRACT.md §4.1). Tavanlar dosya belleğe açılmadan önce ve okuma sırasında
/// denetlenir; <c>Imports:Limits</c> yapılandırmasıyla değiştirilebilir. Deneme kiracısı için <see cref="ForTrial"/>.
/// </summary>
public sealed class ImportFileLimits
{
    /// <summary>Deneme kiracısı tavanları (TRIAL-004): yalnız <see cref="MaxRowsPerTable"/> düşer, aşımda <c>Trial.ImportLimitExceeded</c>.</summary>
    public ImportFileLimits ForTrial() => new()
    {
        MaxFileBytes = MaxFileBytes,
        MaxRowsPerTable = Math.Min(MaxRowsPerTable, TrialLimits.ImportMaxRowsPerTable),
        MaxTotalRows = MaxTotalRows,
        MaxColumns = MaxColumns,
        MaxCellChars = MaxCellChars,
        MaxSheets = MaxSheets,
        MaxZipEntries = MaxZipEntries,
        MaxUncompressedBytes = MaxUncompressedBytes,
        IsTrial = true,
        UntrialRowsPerTable = MaxRowsPerTable,
    };

    /// <summary>
    /// Dosya dönüştürücülerinin (E-vet, Kolayvet) ham sayfa tavanı: deneme sınırı ham satıra değil, dönüştürmeden çıkan aktarılacak
    /// tablolara uygulanır (Kolayvet Aşı Takvimi'nin yapılmamış satırları da aynı sayfadadır; ham satır kayıt sayısından fazladır).
    /// </summary>
    public ImportFileLimits ForSourceSheets() => !IsTrial ? this : new()
    {
        MaxFileBytes = MaxFileBytes,
        MaxRowsPerTable = UntrialRowsPerTable,
        MaxTotalRows = MaxTotalRows,
        MaxColumns = MaxColumns,
        MaxCellChars = MaxCellChars,
        MaxSheets = MaxSheets,
        MaxZipEntries = MaxZipEntries,
        MaxUncompressedBytes = MaxUncompressedBytes,
    };

    /// <summary>Tablo satır tavanı deneme sınırından geliyor mu (yapılandırmadan bağlanmaz).</summary>
    public bool IsTrial { get; private init; }

    private int UntrialRowsPerTable { get; init; }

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
