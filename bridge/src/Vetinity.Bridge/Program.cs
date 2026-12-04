using System.Text.Json;
using System.Text.Json.Nodes;
using FellowOakDicom;
using Microsoft.Extensions.Options;
using Vetinity.Bridge;
using Vetinity.Bridge.Dicom;
using Vetinity.Bridge.Hl7;
using Vetinity.Bridge.Queue;
using Vetinity.Bridge.Raw;
using Vetinity.Bridge.Upload;

// Vetinity Köprü (ADR-059). Komutlar:
//   VetinityKopru.exe                         Windows hizmeti ya da konsolda çalışır.
//   VetinityKopru.exe eslestir [--sunucu URL] Anahtarı standart girişten okur, DPAPI ile saklar.
//   VetinityKopru.exe durum                   Kuyruk, hatalı kayıt ve eşleştirme durumunu yazar.
var command = args.FirstOrDefault()?.ToLowerInvariant();
if (command is "eslestir" or "pair")
    return Commands.Pair(args.Skip(1).ToArray());
if (command is "durum" or "status")
    return Commands.Status();

// Windows hizmeti System32 klasöründe başlar; ayar dosyası kurulum klasöründen okunmalı.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
BridgeHostSetup.Configure(builder);
var host = builder.Build();
DicomSetupBuilder.UseServiceProvider(host.Services);
await host.RunAsync();
return 0;

/// <summary>Hizmet kaydı; testler aynı kaydı kullanır.</summary>
public static class BridgeHostSetup
{
    public static void Configure(HostApplicationBuilder builder)
    {
        builder.Services.AddWindowsService(o => o.ServiceName = "VetinityKopru");

        var dataDirectory = builder.Configuration.GetSection(BridgeOptions.Section).Get<BridgeOptions>()?.ResolveDataDirectory()
                            ?? BridgeOptions.DefaultDataDirectory;
        builder.Configuration.AddJsonFile(BridgeOptions.OverridesFile(dataDirectory), optional: true, reloadOnChange: false);

        builder.Services.Configure<BridgeOptions>(builder.Configuration.GetSection(BridgeOptions.Section));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<BridgeState>();
        builder.Services.AddSingleton(sp => new FileQueue(sp.GetRequiredService<IOptions<BridgeOptions>>().Value.ResolveDataDirectory(), sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => new BridgeKeyStore(sp.GetRequiredService<IOptions<BridgeOptions>>().Value.ResolveDataDirectory()));
        builder.Services.AddHttpClient<BridgeApiClient>((sp, http) =>
        {
            http.BaseAddress = new Uri(sp.GetRequiredService<IOptions<BridgeOptions>>().Value.ServerUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromMinutes(10);
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"VetinityKopru/{HeartbeatWorker.Version}");
        });
        builder.Services.AddFellowOakDicom();

        builder.Services.AddHostedService<UploadWorker>();
        builder.Services.AddHostedService<HeartbeatWorker>();
        builder.Services.AddHostedService<DicomScpService>();
        builder.Services.AddHostedService<Hl7Service>();
        builder.Services.AddHostedService<RawTcpService>();
        builder.Services.AddHostedService<HttpPostService>();
    }
}

internal static class Commands
{
    public static int Pair(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Eşleştirme yalnız Windows'ta yapılır.");
            return 2;
        }

        var dataDirectory = BridgeOptions.DefaultDataDirectory;
        var serverIndex = Array.FindIndex(args, a => a is "--sunucu" or "--server");
        if (serverIndex >= 0 && serverIndex + 1 < args.Length)
        {
            var url = args[serverIndex + 1].Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback))
            {
                Console.Error.WriteLine("Sunucu adresi https:// ile başlamalıdır.");
                return 2;
            }

            WriteOverride(dataDirectory, "ServerUrl", url);
        }

        Console.Error.Write("Panelde gösterilen köprü anahtarını yapıştırıp Enter'a basın: ");
        var key = Console.ReadLine()?.Trim();
        if (!BridgeKeyStore.IsWellFormed(key))
        {
            Console.Error.WriteLine("Anahtar biçimi geçersiz (vtb_ ile başlayan 56 karakter olmalı).");
            return 2;
        }

        new BridgeKeyStore(dataDirectory).Save(key!);
        Console.WriteLine("Köprü eşleştirildi. Hizmet bir dakika içinde sunucuya bağlanır.");
        return 0;
    }

    public static int Status()
    {
        var dataDirectory = BridgeOptions.DefaultDataDirectory;
        var queue = new FileQueue(dataDirectory, TimeProvider.System);
        Console.WriteLine($"Veri klasörü     : {dataDirectory}");
        Console.WriteLine($"Eşleştirildi mi  : {(new BridgeKeyStore(dataDirectory).Exists ? "evet" : "hayır")}");
        Console.WriteLine($"Kuyrukta bekleyen: {queue.Count}");
        Console.WriteLine($"Hatalı kayıt     : {Directory.EnumerateFiles(queue.FailedDirectory, "*.json").Count()}");
        return 0;
    }

    private static void WriteOverride(string dataDirectory, string property, string value)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = BridgeOptions.OverridesFile(dataDirectory);
        var root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        var section = root[BridgeOptions.Section] as JsonObject ?? new JsonObject();
        section[property] = value;
        root[BridgeOptions.Section] = section;
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
