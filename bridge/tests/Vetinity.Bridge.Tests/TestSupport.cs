using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Vetinity.Bridge.Queue;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace Vetinity.Bridge.Tests;

/// <summary>Her test kendi geçici veri klasörüyle çalışır; anahtar test başına üretilir (sabit anahtar yok).</summary>
internal sealed class BridgeSandbox : IDisposable
{
    public BridgeSandbox()
    {
        DataDirectory = Path.Combine(Path.GetTempPath(), "vetinity-kopru-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        Queue = new FileQueue(DataDirectory, Time);
        Keys = new BridgeKeyStore(DataDirectory);
        State = new BridgeState();
    }

    public string DataDirectory { get; }
    public FakeTimeProvider Time { get; }
    public FileQueue Queue { get; }
    public BridgeKeyStore Keys { get; }
    public BridgeState State { get; }

    public static string NewKey()
        => "vtb_" + Guid.NewGuid().ToString("N")[..8] + "_" + Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray())
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public IOptions<BridgeOptions> Options(Action<BridgeOptions> configure)
    {
        var options = new BridgeOptions { DataDirectory = DataDirectory };
        options.Dicom.Enabled = options.Hl7.Enabled = options.RawTcp.Enabled = options.HttpPost.Enabled = false;
        configure(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Kuyrukta beklenen sayıya ulaşılana kadar (en çok 10 sn) bekler.</summary>
    public async Task<IReadOnlyList<QueueEntry>> WaitForQueueAsync(int count)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            var entries = Queue.List();
            if (entries.Count >= count)
                return entries;
            await Task.Delay(50);
        }

        return Queue.List();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class TestLog
{
    public static Microsoft.Extensions.Logging.ILogger<T> For<T>() => NullLogger<T>.Instance;
}

/// <summary>Sunucu taklidi: istekleri kaydeder, sıradaki yanıtı döner.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    private readonly Queue<HttpStatusCode> _statuses = new();

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];
    public HttpStatusCode DefaultStatus { get; set; } = HttpStatusCode.OK;
    public string ResponseJson { get; set; } = "{\"id\":\"00000000-0000-0000-0000-000000000001\",\"status\":1,\"duplicate\":false,\"matched\":false}";

    public void Enqueue(params HttpStatusCode[] statuses)
    {
        foreach (var s in statuses)
            _statuses.Enqueue(s);
    }

    public HttpClient Client() => new(this) { BaseAddress = new Uri("https://sunucu.test/") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        var status = _statuses.Count > 0 ? _statuses.Dequeue() : DefaultStatus;
        var json = (int)status < 300 ? ResponseJson : "{\"detail\":\"Reddedildi\",\"code\":\"Test.Rejected\"}";
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, (int)status < 300 ? "application/json" : "application/problem+json"),
        };
    }
}
