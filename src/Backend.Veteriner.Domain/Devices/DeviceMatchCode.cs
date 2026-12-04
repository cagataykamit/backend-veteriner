using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Devices;

/// <summary>
/// Cihaza yazılan Vetinity numarası (ADR-059 K4): 5 haneli kiracı sırası + Luhn denetim hanesi. Hasta numarası hastaya bir kez
/// verilir (<see cref="LabResultId"/> boş); istem numarası sonuçsuz lab istemine verilir. İkisi aynı sıradan gelir, kiracıda benzersizdir.
/// Biçim ve denetim kuralı yalnız burada yaşar.
/// </summary>
public sealed class DeviceMatchCode : ITenantOwned
{
    public const int CodeLength = 6;
    public const int FirstSequence = 10000;
    public const int LastSequence = 99999;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public int Sequence { get; private set; }
    public string Code { get; private set; } = default!;
    public Guid PetId { get; private set; }
    public Guid? LabResultId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public bool IsLabRequestCode => LabResultId.HasValue;

    private DeviceMatchCode() { }

    public static Result<DeviceMatchCode> Create(
        Guid tenantId, int sequence, Guid petId, Guid? labResultId, Guid createdByUserId, DateTime nowUtc)
    {
        if (tenantId == Guid.Empty || petId == Guid.Empty || createdByUserId == Guid.Empty || labResultId == Guid.Empty)
            return Result<DeviceMatchCode>.Failure("DeviceMatchCodes.Validation", "Kiracı, hasta ve kullanıcı zorunludur.");
        if (sequence is < FirstSequence or > LastSequence)
        {
            return Result<DeviceMatchCode>.Failure(
                "DeviceMatchCodes.Exhausted", "Cihaz numarası sırası doldu; destekle iletişime geçin.");
        }

        return Result<DeviceMatchCode>.Success(new DeviceMatchCode
        {
            TenantId = tenantId,
            Sequence = sequence,
            Code = Format(sequence),
            PetId = petId,
            LabResultId = labResultId,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        });
    }

    /// <summary>Sıra → numara: sıranın beş hanesi ve Luhn denetim hanesi.</summary>
    public static string Format(int sequence) => $"{sequence:D5}{CheckDigit(sequence.ToString("D5"))}";

    /// <summary>
    /// Cihazdan gelen değer geçerli bir Vetinity numarası mı (boşluklar ve baştaki/sondaki boşluk atılır). Denetim hanesi tutmayan
    /// değer eşleştirmeye hiç girmez; cihazın kendi sıra numarası (1, 2, 3…) yanlışlıkla bir hastaya gitmez. Baştaki sıfırlar atılır:
    /// numara hiç 0 ile başlamaz, cihaz ise numune numarasını sabit uzunluğa tamamlayabilir (Hasvet VH3: 8 hane, "00100008").
    /// </summary>
    public static bool TryNormalize(string? candidate, out string code)
    {
        code = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
            return false;

        var compact = string.Concat(candidate.Where(c => !char.IsWhiteSpace(c))).TrimStart('0');
        if (compact.Length != CodeLength || !compact.All(char.IsAsciiDigit))
            return false;

        var body = compact[..(CodeLength - 1)];
        var sequence = int.Parse(body);
        if (sequence < FirstSequence || CheckDigit(body) != compact[^1] - '0')
            return false;

        code = compact;
        return true;
    }

    private static int CheckDigit(string digits)
    {
        var sum = 0;
        var doubleIt = true;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9)
                    d -= 9;
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return (10 - sum % 10) % 10;
    }
}
