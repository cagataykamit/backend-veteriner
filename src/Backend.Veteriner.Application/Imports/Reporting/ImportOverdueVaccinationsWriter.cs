using System.Globalization;
using System.Text;
using Backend.Veteriner.Application.Common.Csv;
using ClosedXML.Excel;

namespace Backend.Veteriner.Application.Imports.Reporting;

/// <summary>Eski programdan gelen gecikmiş aşı satırı; <see cref="Scheduled"/> planlı aşı, değilse uygulanmış aşının sonraki dozu.</summary>
public sealed record ImportOverdueVaccinationRow(
    string? ClientName, string? Phone, string PetName, string VaccineName, DateOnly DueOn, int DaysOverdue, bool Scheduled);

/// <summary>
/// "Eski programdan gelen gecikmiş aşılar" dosyası (IMPORT_API_CONTRACT.md §7.16): müşteri, telefon, hasta, aşı, vade, gecikme günü.
/// Dışarı yazılan her metin hücresi <see cref="ImportCellSafety.ForExport"/>'tan geçer (formül enjeksiyonu).
/// </summary>
public static class ImportOverdueVaccinationsWriter
{
    public const string XlsxFileName = "vetinity-eski-programdan-gecikmis-asilar.xlsx";
    public const string CsvFileName = "vetinity-eski-programdan-gecikmis-asilar.csv";
    public const string SheetName = "GecikmisAsilar";

    private static readonly string[] Headers = ["Müşteri", "Telefon", "Hasta", "Aşı", "Vade", "Gecikme (gün)", "Kayıt"];

    public static byte[] BuildXlsx(IReadOnlyList<ImportOverdueVaccinationRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName);
        for (var c = 0; c < Headers.Length; c++)
        {
            var cell = sheet.Cell(1, c + 1);
            cell.Value = Headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.LightGray;
        }

        if (rows.Count == 0)
            sheet.Cell(2, 1).Value = "Bu aktarmadan gelen gecikmiş aşı yok.";

        var line = 2;
        foreach (var row in rows)
        {
            var cells = Cells(row);
            for (var c = 0; c < cells.Length; c++)
                sheet.Cell(line, c + 1).Value = ImportCellSafety.ForExport(cells[c]);
            sheet.Cell(line, 6).Value = row.DaysOverdue;
            line++;
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>UTF-8 BOM'lu, <c>;</c> ayırıcılı (Türkçe Excel doğrudan açar).</summary>
    public static byte[] BuildCsv(IReadOnlyList<ImportOverdueVaccinationRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendCsvLine(string.Join(';', Headers));
        foreach (var row in rows)
            sb.AppendCsvLine(string.Join(';', Cells(row).Select(c => CsvCell(ImportCellSafety.ForExport(c)))));

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string[] Cells(ImportOverdueVaccinationRow row) =>
    [
        row.ClientName ?? string.Empty,
        row.Phone ?? string.Empty,
        row.PetName,
        row.VaccineName,
        row.DueOn.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        row.DaysOverdue.ToString(CultureInfo.InvariantCulture),
        row.Scheduled ? "Planlı aşı (eski programda yapılmamış)" : "Sonraki doz",
    ];

    private static string CsvCell(string value)
        => value.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
