using Backend.Veteriner.Application.Common.Security;

namespace Backend.Veteriner.Application.ExternalApi;

/// <summary>
/// Dış API anahtarının biçimi (TIER-009; docs/EXTERNAL_API_CONTRACT.md §2): <c>vtk_</c> + 8 karakter ön ek + <c>_</c> + 43 karakter.
/// Biçim, üretim ve doğrulama kuralı <see cref="PrefixedSecretKey"/>'dedir; uzunlukların <c>ApiKey</c> ile uyumu testte denetlenir.
/// </summary>
public static class ApiKeySecret
{
    public const string Marker = "vtk_";
    public const int KeyLength = PrefixedSecretKey.KeyLength;

    private static readonly PrefixedSecretKey Format = new(Marker);

    public static PrefixedSecretKey.Generated Generate() => Format.Generate();

    /// <summary>Biçim uygunsa ön eki verir; özet doğrulaması ayrıca yapılır.</summary>
    public static bool TryGetPrefix(string? presented, out string prefix) => Format.TryGetPrefix(presented, out prefix);

    public static byte[] Hash(string plainText) => PrefixedSecretKey.Hash(plainText);

    /// <summary>Sunulan anahtarın özeti saklanan özetle eşit mi; saklanan yoksa da aynı karşılaştırma yapılır, sonuç <c>false</c>.</summary>
    public static bool Verify(string presented, byte[]? storedHash) => PrefixedSecretKey.Verify(presented, storedHash);
}
