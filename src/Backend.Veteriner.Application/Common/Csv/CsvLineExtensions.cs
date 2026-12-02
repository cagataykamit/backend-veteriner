using System.Text;
using Backend.Veteriner.Application.Imports;

namespace Backend.Veteriner.Application.Common.Csv;

/// <summary>
/// CSV satır sonu her ortamda CRLF'dir (RFC 4180). <see cref="StringBuilder.AppendLine()"/> işletim sisteminin satır sonunu
/// yazar (Linux'ta LF); CSV yazıcıları onun yerine bu uzantıyı kullanır, böylece dosya sunucunun işletim sistemine bağlı olmaz.
/// </summary>
internal static class CsvLineExtensions
{
    public const string LineEnding = "\r\n";

    public static StringBuilder AppendCsvLine(this StringBuilder sb) => sb.Append(LineEnding);

    public static StringBuilder AppendCsvLine(this StringBuilder sb, string value) => sb.Append(value).Append(LineEnding);

    /// <summary>
    /// Bir CSV satırı: her hücre formül enjeksiyonuna karşı korunur (<see cref="ImportCellSafety.ForExport"/>); ayırıcı, tırnak ya da
    /// satır sonu içeren hücre tırnaklanır.
    /// </summary>
    public static StringBuilder AppendCsvRow(this StringBuilder sb, IReadOnlyList<string> fields, char delimiter)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0)
                sb.Append(delimiter);

            var value = ImportCellSafety.ForExport(fields[i]);
            var needsQuote = value.Contains(delimiter) || value.Contains('"') || value.Contains('\r') || value.Contains('\n');
            sb.Append(needsQuote ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value);
        }

        return sb.AppendCsvLine();
    }
}
