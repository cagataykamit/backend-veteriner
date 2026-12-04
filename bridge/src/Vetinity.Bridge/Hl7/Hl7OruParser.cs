using System.Globalization;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Hl7;

/// <summary>
/// HL7 v2 sonuç mesajı (ORU^R01, OUL) → sunucu sözleşmesindeki lab içeriği (ADR-059 K4, K5). Eşleştirme adayları sırasıyla
/// PID-3, PID-2, PID-4, OBR-3, OBR-2, SPM-2; sunucu yalnız geçerli Vetinity numarasını dener. Sonuç mesajı değilse <c>null</c>
/// (ham saklanır, bağlanamaz). Gömülü veri (ED/RP, histogram) satıra alınmaz.
/// </summary>
public static class Hl7OruParser
{
    private static readonly string[] ResultTypes = ["ORU", "OUL"];
    private static readonly string[] SkippedValueTypes = ["ED", "RP"];

    public static LabUpload? Parse(Hl7Message message)
    {
        var msh = message.First("MSH");
        var type = message.Component(msh, 9);
        if (type is null || !ResultTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
            return null;

        var pid = message.First("PID");
        var obr = message.First("OBR");
        var spm = message.First("SPM");

        var candidates = new List<string>();
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !candidates.Contains(value, StringComparer.Ordinal))
                candidates.Add(value);
        }

        foreach (var repetition in message.Repetitions(pid, 3))
            Add(message.ComponentOf(repetition, 1));
        Add(message.Component(pid, 2));
        foreach (var repetition in message.Repetitions(pid, 4))
            Add(message.ComponentOf(repetition, 1));
        Add(message.Component(obr, 3));
        Add(message.Component(obr, 2));
        Add(message.Component(spm, 2));

        var lines = message.Segments("OBX")
            .Where(obx => !SkippedValueTypes.Contains(message.Component(obx, 2) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            .Select(obx => new LabLine(
                message.Component(obx, 3, 2) ?? message.Component(obx, 3),
                message.Component(obx, 3),
                message.Text(obx, 5),
                message.Component(obx, 6) ?? message.Component(obx, 6, 2),
                message.Text(obx, 7),
                message.Text(obx, 8)))
            .Where(l => l.Name is not null || l.Code is not null)
            .ToList();

        var notes = message.Segments("NTE").Select(nte => message.Text(nte, 3)).Where(t => t is not null).ToList();
        var resultAt = ParseTimestamp(message.Component(obr, 7))
                       ?? ParseTimestamp(message.Component(obr, 22))
                       ?? ParseTimestamp(message.Component(message.Segments("OBX").FirstOrDefault(), 14))
                       ?? ParseTimestamp(message.Component(msh, 7));

        var family = message.Component(pid, 5, 1);
        var given = message.Component(pid, 5, 2);
        var patientName = string.Join(' ', new[] { given, family }.Where(p => p is not null));

        return new LabUpload(
            message.Component(obr, 4, 2) ?? message.Component(obr, 4),
            resultAt,
            candidates,
            message.Component(pid, 3) ?? message.Component(pid, 2),
            patientName.Length == 0 ? null : patientName,
            lines,
            notes.Count == 0 ? null : string.Join('\n', notes));
    }

    /// <summary>HL7 TS: yyyyMMdd[HHmm[ss[.ffff]]][±zzzz]. Saat dilimi yoksa köprü bilgisayarının yerel saati kabul edilir.</summary>
    public static DateTime? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 8)
            return null;

        var v = value.Trim();
        TimeSpan? offset = null;
        var sign = v.IndexOfAny(['+', '-'], 8);
        if (sign > 0)
        {
            var zone = v[(sign + 1)..];
            if (zone.Length == 4 && int.TryParse(zone[..2], out var hh) && int.TryParse(zone[2..], out var mm))
                offset = new TimeSpan(hh, mm, 0) * (v[sign] == '-' ? -1 : 1);
            v = v[..sign];
        }

        var dot = v.IndexOf('.');
        if (dot > 0)
            v = v[..dot];

        string[] formats = ["yyyyMMddHHmmss", "yyyyMMddHHmm", "yyyyMMddHH", "yyyyMMdd"];
        if (!DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;

        return offset is { } o
            ? new DateTimeOffset(local, o).UtcDateTime
            : DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
    }
}
