using System.Text;

namespace Vetinity.Bridge.Hl7;

/// <summary>
/// HL7 v2 mesajının en küçük okuyucusu (ADR-059 K12: nHapi yerine kendi ayrıştırıcımız). Ayırıcılar MSH'den okunur; alan, tekrar ve
/// bileşen erişimi 1 tabanlıdır (HL7 numaralandırması). MSH'de alan 1 ayırıcının kendisidir.
/// </summary>
public sealed class Hl7Message
{
    private readonly List<string[]> _segments;

    private Hl7Message(List<string[]> segments, char field, char component, char repetition, char escape, char subcomponent)
    {
        _segments = segments;
        FieldSeparator = field;
        ComponentSeparator = component;
        RepetitionSeparator = repetition;
        EscapeCharacter = escape;
        SubcomponentSeparator = subcomponent;
    }

    public char FieldSeparator { get; }
    public char ComponentSeparator { get; }
    public char RepetitionSeparator { get; }
    public char EscapeCharacter { get; }
    public char SubcomponentSeparator { get; }

    public static bool TryParse(string? text, out Hl7Message message)
    {
        message = null!;
        if (string.IsNullOrEmpty(text))
            return false;

        var start = text.IndexOf("MSH", StringComparison.Ordinal);
        if (start < 0 || text.Length < start + 8)
            return false;

        var body = text[start..];
        var field = body[3];
        var encoding = body[4..Math.Min(body.Length, 8)];
        if (encoding.Length < 4 || encoding.Contains(field))
            return false;

        var segments = body
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim('\u000b', '\u001c'))
            .Where(s => s.Length >= 3)
            .Select(s => s.Split(field))
            .ToList();
        if (segments.Count == 0 || segments[0][0] != "MSH")
            return false;

        message = new Hl7Message(segments, field, encoding[0], encoding[1], encoding[2], encoding[3]);
        return true;
    }

    /// <summary>Metni UTF-8 olarak çözer; geçersiz UTF-8 ise Latin-1 (cihazların çoğu ASCII/Latin-1 gönderir).</summary>
    public static string Decode(byte[] raw)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(raw);
        }
    }

    public IEnumerable<string[]> Segments(string name) => _segments.Where(s => s[0] == name);

    public string[]? First(string name) => _segments.FirstOrDefault(s => s[0] == name);

    public IReadOnlyList<string[]> AllSegments => _segments;

    /// <summary>Ham alan değeri (tekrarlar ayrılmamış).</summary>
    public string? Field(string[]? segment, int field)
    {
        if (segment is null)
            return null;
        // MSH'de dizi indeksi bir kaydırılmıştır: MSH-1 ayırıcı, MSH-2 kodlama karakterleri dizide [1].
        var index = segment[0] == "MSH" ? field - 1 : field;
        if (segment[0] == "MSH" && field == 1)
            return FieldSeparator.ToString();
        return index >= 1 && index < segment.Length ? segment[index] : null;
    }

    public IReadOnlyList<string> Repetitions(string[]? segment, int field)
    {
        var value = Field(segment, field);
        return string.IsNullOrEmpty(value) ? [] : value.Split(RepetitionSeparator);
    }

    /// <summary>Bileşen (ilk tekrar), kaçış dizileri çözülmüş ve kırpılmış; boşsa <c>null</c>.</summary>
    public string? Component(string[]? segment, int field, int component = 1)
        => ComponentOf(Repetitions(segment, field).FirstOrDefault(), component);

    public string? ComponentOf(string? repetition, int component)
    {
        if (string.IsNullOrEmpty(repetition))
            return null;
        var parts = repetition.Split(ComponentSeparator);
        if (component < 1 || component > parts.Length)
            return null;
        var value = Unescape(parts[component - 1].Split(SubcomponentSeparator)[0]).Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>Bileşenleri çözülmüş tam alan (ör. referans aralığı "4.0-10.0" ya da OBX-5 metni).</summary>
    public string? Text(string[]? segment, int field)
    {
        var value = Repetitions(segment, field).FirstOrDefault();
        if (string.IsNullOrEmpty(value))
            return null;
        var text = Unescape(value).Trim();
        return text.Length == 0 ? null : text;
    }

    public string Unescape(string value)
    {
        if (value.IndexOf(EscapeCharacter) < 0)
            return value;

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != EscapeCharacter)
            {
                sb.Append(value[i]);
                continue;
            }

            var end = value.IndexOf(EscapeCharacter, i + 1);
            if (end < 0)
            {
                sb.Append(value[i..]);
                break;
            }

            var code = value[(i + 1)..end];
            sb.Append(code switch
            {
                "F" => FieldSeparator.ToString(),
                "S" => ComponentSeparator.ToString(),
                "R" => RepetitionSeparator.ToString(),
                "T" => SubcomponentSeparator.ToString(),
                "E" => EscapeCharacter.ToString(),
                ".br" => "\n",
                _ => string.Empty,
            });
            i = end;
        }

        return sb.ToString();
    }
}
