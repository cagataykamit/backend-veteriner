namespace Vetinity.Bridge;

/// <summary>
/// Köprü ayarları (ADR-059 K1, K11). Kurulum klasöründeki <c>appsettings.json</c> varsayılanları taşır; klinik değişiklikleri
/// <c>%ProgramData%\Vetinity\Kopru\ayarlar.json</c> dosyasına yazılır ve yeniden kurulumda korunur. Anahtar bu dosyalarda değil,
/// DPAPI ile şifreli <see cref="BridgeKeyStore"/> dosyasındadır.
/// </summary>
public sealed class BridgeOptions
{
    public const string Section = "Bridge";

    /// <summary>Sunucu adresi (yalnız HTTPS; yerel geliştirmede http://localhost kabul edilir).</summary>
    public string ServerUrl { get; set; } = "https://api.vetinity.com";

    /// <summary>Boşsa <c>%ProgramData%\Vetinity\Kopru</c>.</summary>
    public string? DataDirectory { get; set; }

    public DicomListenerOptions Dicom { get; set; } = new();
    public Hl7ListenerOptions Hl7 { get; set; } = new();
    public DeviceListenerOptions RawTcp { get; set; } = new() { Port = 5100, DeviceName = "MNCHIP Pointcare" };
    public HttpPostListenerOptions HttpPost { get; set; } = new() { Port = 5101, DeviceName = "MNCHIP Pointcare" };

    public string ResolveDataDirectory()
        => string.IsNullOrWhiteSpace(DataDirectory) ? DefaultDataDirectory : DataDirectory;

    public static string DefaultDataDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vetinity", "Kopru");

    /// <summary>Kliniğe özel ayar dosyası (sunucu adresi, port değişiklikleri).</summary>
    public static string OverridesFile(string dataDirectory) => Path.Combine(dataDirectory, "ayarlar.json");
}

public class DeviceListenerOptions
{
    public bool Enabled { get; set; }
    public int Port { get; set; }
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>Dinlenecek yerel adres; boşsa tüm ağ kartları. Testler 127.0.0.1 verir.</summary>
    public string? BindAddress { get; set; }
}

public sealed class DicomListenerOptions : DeviceListenerOptions
{
    public DicomListenerOptions()
    {
        Enabled = true;
        Port = 104;
        DeviceName = "Konica Minolta Regius Σ II";
    }

    /// <summary>Cihazda "hedef AE Title" olarak girilen ad. Boşsa her çağrılan ad kabul edilir.</summary>
    public string AeTitle { get; set; } = "VETINITY";
}

public enum Hl7Mode
{
    /// <summary>Köprü sunucudur; cihaz köprünün portuna bağlanır.</summary>
    Listen = 1,

    /// <summary>Köprü istemcidir; cihazın IP ve portuna bağlanıp sonuçları dinler.</summary>
    Connect = 2,
}

public sealed class Hl7ListenerOptions : DeviceListenerOptions
{
    public Hl7ListenerOptions()
    {
        Enabled = true;
        Port = 2575;
        DeviceName = "Hasvet VH3";
    }

    public Hl7Mode Mode { get; set; } = Hl7Mode.Listen;
    public string? DeviceHost { get; set; }
    public int DevicePort { get; set; }
}

public sealed class HttpPostListenerOptions : DeviceListenerOptions;
