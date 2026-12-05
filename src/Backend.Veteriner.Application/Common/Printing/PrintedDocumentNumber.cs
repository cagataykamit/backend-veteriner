using System.Globalization;
using Backend.Veteriner.Application.Common.Time;

namespace Backend.Veteriner.Application.Common.Printing;

/// <summary>
/// Çıktıların okunur belge numarası (tek kural): önek, kaydın oluşturulduğu İstanbul günü (<c>yyMMdd</c>) ve kimliğin ilk 6 hanesi,
/// ör. <c>R-261206-3F9A2C</c>. Saklanmaz, kayıttan türetilir; oluşturma anı ve kimlik değişmediği için numara da değişmez.
/// Sıra numarası değildir; resmî belge numarası yerine geçmez.
/// </summary>
public static class PrintedDocumentNumber
{
    public const string PrescriptionPrefix = "R";
    public const string ExaminationPrefix = "M";

    public static string For(string prefix, DateTime createdAtUtc, Guid id)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix}-{OperationDayBounds.ToLocal(createdAtUtc):yyMMdd}-{id.ToString("N")[..6].ToUpperInvariant()}");
}
