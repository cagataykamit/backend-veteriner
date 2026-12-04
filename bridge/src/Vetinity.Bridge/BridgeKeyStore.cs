using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Vetinity.Bridge;

/// <summary>
/// Köprü anahtarının bilgisayardaki tek yeri (ADR-059 K3): DPAPI LocalMachine kapsamıyla şifreli dosya. Dosya başka bilgisayara
/// kopyalansa çözülemez. Anahtar ayar dosyasına, günlüğe ve komut satırına yazılmaz; eşleştirme anahtarı standart girişten okur.
/// </summary>
public sealed class BridgeKeyStore
{
    private const string Marker = "vtb_";
    private const int KeyLength = 56;
    private static readonly byte[] Entropy = "Vetinity.Bridge.Key.v1"u8.ToArray();

    private readonly string _path;

    public BridgeKeyStore(string dataDirectory) => _path = Path.Combine(dataDirectory, "anahtar.dat");

    public bool Exists => File.Exists(_path);

    /// <summary>Panelde gösterilen biçim: <c>vtb_</c> ile başlar, 56 karakter, yalnız harf, rakam, '-' ve '_'.</summary>
    public static bool IsWellFormed(string? key)
        => key is { Length: KeyLength } && key.StartsWith(Marker, StringComparison.Ordinal)
           && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    [SupportedOSPlatform("windows")]
    public void Save(string key)
    {
        if (!IsWellFormed(key))
            throw new ArgumentException("Köprü anahtarı biçimi geçersiz.", nameof(key));

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.LocalMachine);
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, protectedBytes);
        File.Move(temp, _path, overwrite: true);
    }

    /// <summary>Anahtar yoksa ya da çözülemiyorsa <c>null</c>; köprü bu durumda yalnız kuyruğa yazar, göndermez.</summary>
    public string? TryLoad()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_path))
            return null;

        try
        {
            var key = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.LocalMachine));
            return IsWellFormed(key) ? key : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
