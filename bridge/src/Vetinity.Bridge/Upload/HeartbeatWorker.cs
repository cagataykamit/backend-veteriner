using System.Reflection;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Upload;

/// <summary>Dakikada bir durum bildirimi (ADR-059 K8): sürüm, bilgisayar adı, kuyruk, son hata, dinleyiciler. Yanıt yükleme engelini açar/kapatır.</summary>
public sealed class HeartbeatWorker : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly BridgeApiClient _api;
    private readonly FileQueue _queue;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<HeartbeatWorker> _logger;

    public HeartbeatWorker(BridgeApiClient api, FileQueue queue, BridgeState state, TimeProvider time, ILogger<HeartbeatWorker> logger)
    {
        _api = api;
        _queue = queue;
        _state = state;
        _time = time;
        _logger = logger;
    }

    public static string Version
        => typeof(HeartbeatWorker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
           ?? "0.0.0";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Dinleyiciler açılsın diye kısa gecikme; ilk bildirim panelde "çevrimiçi"yi hemen gösterir.
        await Task.Delay(TimeSpan.FromSeconds(3), _time, stoppingToken);
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            await BeatAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task BeatAsync(CancellationToken ct)
    {
        var (error, errorAt) = _state.LastError;
        var status = new
        {
            bridgeVersion = Version,
            machineName = Environment.MachineName,
            queueLength = _queue.Count,
            lastError = error,
            lastErrorAtUtc = errorAt,
            listeners = _state.Listeners,
        };

        var result = await _api.HeartbeatAsync(status, ct);
        switch (result.Kind)
        {
            case UploadResultKind.Sent when result.UploadsAllowed:
                _state.Unblock();
                break;
            case UploadResultKind.Sent:
                _state.Block(result.Message ?? "Paket ya da abonelik yüklemeye kapalı.");
                break;
            case UploadResultKind.Blocked:
                _state.Block(result.Message ?? "Anahtar geçersiz.");
                _logger.LogWarning("Durum bildirimi reddedildi: {Message}", result.Message);
                break;
            default:
                _logger.LogInformation("Durum bildirimi gönderilemedi: {Message}", result.Message);
                break;
        }
    }
}
