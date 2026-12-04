using System.Security.Cryptography;
using System.Text;

namespace Backend.Veteriner.Application.Common.Security;

/// <summary>
/// Ön ekli gizli anahtar biçimi — tek yer (dış API anahtarı TIER-009, köprü anahtarı ADR-059 K3). Biçim <c>{marker}</c> (4 karakter) +
/// 8 karakter ön ek + <c>_</c> + 32 rastgele baytın base64url hâli (43 karakter). Saklanan, anahtarın tamamının SHA-256 özetidir;
/// anahtar 256 bit rastgele olduğundan yavaş parola özeti gerekmez. Karşılaştırma sabit zamanlıdır.
/// </summary>
public sealed class PrefixedSecretKey
{
    public const int PrefixLength = 12;
    public const int HashLength = 32;
    private const int PrefixRandomLength = 8;
    private const int SecretBytes = 32;
    private const int SecretLength = 43;
    public const int KeyLength = PrefixLength + 1 + SecretLength;

    private const string PrefixAlphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>Ön ek bulunamadığında da aynı sürede karşılaştırma yapılsın diye kullanılan özet.</summary>
    private static readonly byte[] MissingKeyHash = new byte[HashLength];

    public PrefixedSecretKey(string marker)
    {
        if (marker is null || marker.Length != PrefixLength - PrefixRandomLength)
            throw new ArgumentException("İşaret 4 karakter olmalıdır.", nameof(marker));
        Marker = marker;
    }

    public string Marker { get; }

    public sealed record Generated(string PlainText, string Prefix, byte[] Hash);

    public Generated Generate()
    {
        var prefix = Marker + RandomNumberGenerator.GetString(PrefixAlphabet, PrefixRandomLength);
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretBytes))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var plainText = $"{prefix}_{secret}";
        return new Generated(plainText, prefix, Hash(plainText));
    }

    /// <summary>Biçim uygunsa ön eki verir; özet doğrulaması ayrıca yapılır.</summary>
    public bool TryGetPrefix(string? presented, out string prefix)
    {
        prefix = string.Empty;
        if (presented is null || presented.Length != KeyLength || !presented.StartsWith(Marker, StringComparison.Ordinal)
            || presented[PrefixLength] != '_')
            return false;

        for (var i = Marker.Length; i < PrefixLength; i++)
        {
            if (!PrefixAlphabet.Contains(presented[i]))
                return false;
        }

        for (var i = PrefixLength + 1; i < presented.Length; i++)
        {
            var c = presented[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                return false;
        }

        prefix = presented[..PrefixLength];
        return true;
    }

    public static byte[] Hash(string plainText) => SHA256.HashData(Encoding.UTF8.GetBytes(plainText));

    /// <summary>Sunulan anahtarın özeti saklanan özetle eşit mi; saklanan yoksa da aynı karşılaştırma yapılır, sonuç <c>false</c>.</summary>
    public static bool Verify(string presented, byte[]? storedHash)
    {
        var equal = CryptographicOperations.FixedTimeEquals(Hash(presented), storedHash ?? MissingKeyHash);
        return storedHash is not null && equal;
    }
}
