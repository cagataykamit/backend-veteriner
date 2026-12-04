using System.Globalization;
using System.Text;
using System.Text.Json;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Devices;

/// <summary>Köprünün ayrıştırdığı tek değer (docs/DEVICE_INTEGRATION_API_CONTRACT.md §4.2). Değer metindir; sayıya çevirme sunucudadır.</summary>
public sealed record DeviceLabLine(
    string? Name,
    string? Code,
    string? Value,
    string? Unit,
    string? ReferenceRange,
    string? Flag);

/// <summary><c>DeviceResult.ParsedJson</c> içeriği: değer satırları ve serbest metin.</summary>
public sealed record DeviceLabParsed(IReadOnlyList<DeviceLabLine> Lines, string? Text);

/// <summary>Lab sonucuna yazılacak hâl: değer satırları (sayısal) ve sonuç metni (sayısal olmayanlar ve köprünün metni).</summary>
public sealed record DeviceLabResultContent(IReadOnlyList<LabResultLineDraft> Lines, string? ResultText);

/// <summary>
/// Cihaz değerlerinin lab sonucuna çevrilmesi — tek yer (ADR-059 K5). Sayısal değer, mevcut değer satırı kurallarına uyuyorsa satır olur;
/// sayısal olmayan, kuralı aşan ya da 60 satırdan sonra kalan değerler sonuç metnine "Ad: değer birim (aralık)" olarak yazılır.
/// Hiçbir değer düşürülmez.
/// </summary>
public static class DeviceLabContent
{
    public const int MaxLines = 200;
    public const int MaxResultTextLength = 4000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Satır doğrulamasında tarih yalnız "sonuç var" koşulu için verilir; değeri önemsizdir.</summary>
    private static readonly DateTime ValidationDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string Serialize(DeviceLabParsed parsed) => JsonSerializer.Serialize(parsed, Json);

    public static DeviceLabParsed Deserialize(string? json)
        => string.IsNullOrWhiteSpace(json)
            ? new DeviceLabParsed([], null)
            : JsonSerializer.Deserialize<DeviceLabParsed>(json, Json) ?? new DeviceLabParsed([], null);

    public static DeviceLabResultContent ToLabResult(DeviceLabParsed parsed)
    {
        var drafts = new List<LabResultLineDraft>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var text = new StringBuilder();

        foreach (var line in parsed.Lines)
        {
            var name = DisplayName(line);
            if (name is null)
                continue;

            if (drafts.Count < LabResultLine.MaxPerResult && TryDraft(line, name, out var draft)
                && keys.Add(TurkishTextKey.Normalize(draft.ParameterName)))
            {
                drafts.Add(draft);
                continue;
            }

            AppendText(text, line, name);
        }

        if (!string.IsNullOrWhiteSpace(parsed.Text))
        {
            if (text.Length > 0)
                text.AppendLine();
            text.Append(parsed.Text.Trim());
        }

        var resultText = text.Length == 0 ? null : text.ToString();
        if (resultText is { Length: > MaxResultTextLength })
            resultText = resultText[..(MaxResultTextLength - 1)] + "…";
        return new DeviceLabResultContent(drafts, resultText);
    }

    /// <summary>"4.0-10.0", "4,0 - 10,0", "<5", ">2" biçimleri; çözülemezse iki sınır da boş.</summary>
    public static (decimal? Low, decimal? High) ParseRange(string? range)
    {
        var r = range?.Trim();
        if (string.IsNullOrEmpty(r))
            return (null, null);
        if (r.StartsWith('<'))
            return (null, ParseNumber(r.TrimStart('<', '=')));
        if (r.StartsWith('>'))
            return (ParseNumber(r.TrimStart('>', '=')), null);

        // Eksi işaretli alt sınırı bozmamak için ayırıcı, ilk karakterden sonraki ilk '-' ya da '^'.
        var separator = r.IndexOfAny(['-', '^', '~'], 1);
        if (separator < 0)
            return (null, null);
        var low = ParseNumber(r[..separator]);
        var high = ParseNumber(r[(separator + 1)..]);
        return low is null || high is null || low > high ? (null, null) : (low, high);
    }

    public static decimal? ParseNumber(string? value)
    {
        var v = value?.Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(v))
            return null;
        return decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
            ? d
            : null;
    }

    private static string? DisplayName(DeviceLabLine line)
    {
        var name = string.IsNullOrWhiteSpace(line.Name) ? line.Code?.Trim() : line.Name.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static bool TryDraft(DeviceLabLine line, string name, out LabResultLineDraft draft)
    {
        draft = default!;
        if (ParseNumber(line.Value) is not { } value)
            return false;

        var unit = string.IsNullOrWhiteSpace(line.Unit) ? null : line.Unit.Trim();
        var (low, high) = ParseRange(line.ReferenceRange);
        var candidate = new LabResultLineDraft(name, value, unit, low, high);

        // Satır kuralı (uzunluk, ondalık, sınır) domain'dedir; tek satırlık bir sonuç olarak denetlenir.
        if (!LabResult.ValidateResult(ValidationDate, null, null, [candidate]).IsSuccess)
            return false;

        draft = candidate;
        return true;
    }

    private static void AppendText(StringBuilder text, DeviceLabLine line, string name)
    {
        if (text.Length > 0)
            text.AppendLine();
        text.Append(name).Append(": ").Append(line.Value?.Trim());
        if (!string.IsNullOrWhiteSpace(line.Unit))
            text.Append(' ').Append(line.Unit.Trim());
        if (!string.IsNullOrWhiteSpace(line.ReferenceRange))
            text.Append(" (").Append(line.ReferenceRange.Trim()).Append(')');
    }
}
