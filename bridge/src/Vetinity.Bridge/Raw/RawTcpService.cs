using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Raw;

/// <summary>
/// Ham TCP alıcısı (MNCHIP Pointcare SOCKET kipi; ADR-059 K1, K5). Biçim bilinmediği için ayrıştırılmaz: bağlantı kapanınca ya da
/// 3 sn sessizlikten sonra gelen baytlar bir mesaj sayılır ve ham olarak kuyruğa yazılır. Cihaza yanıt gönderilmez.
/// </summary>
public sealed class RawTcpService : BackgroundService
{
    public const string Protocol = "tcp-raw";
    public static readonly TimeSpan IdleGap = TimeSpan.FromSeconds(3);
    public const int MaxMessageBytes = 1024 * 1024;

    private readonly DeviceListenerOptions _options;
    private readonly FileQueue _queue;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<RawTcpService> _logger;

    public RawTcpService(IOptions<BridgeOptions> options, FileQueue queue, BridgeState state, TimeProvider time, ILogger<RawTcpService> logger)
    {
        _options = options.Value.RawTcp;
        _queue = queue;
        _state = state;
        _time = time;
        _logger = logger;
    }

    internal TcpServerHost Host { get; } = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        try
        {
            var run = Host.RunAsync(_options.BindAddress, _options.Port, HandleAsync, _logger, stoppingToken);
            _state.SetListener(new ListenerInfo(Protocol, await Host.BoundPort, _options.DeviceName, "listening"));
            await run;
        }
        catch (SocketException ex)
        {
            _state.SetListener(new ListenerInfo(Protocol, _options.Port, _options.DeviceName, $"error: {ex.Message}"));
            _state.ReportError($"Ham TCP portu {_options.Port} açılamadı: {ex.Message}", _time.GetUtcNow().UtcDateTime);
            _logger.LogError(ex, "Ham TCP dinleyicisi açılamadı");
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        var stream = client.GetStream();
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            int read;
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (message.Length > 0)
                    idle.CancelAfter(IdleGap);
                try
                {
                    read = await stream.ReadAsync(buffer, idle.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await FlushAsync(message, ct);
                    continue;
                }
            }

            if (read == 0)
            {
                await FlushAsync(message, ct);
                return;
            }

            if (message.Length + read > MaxMessageBytes)
                throw new InvalidDataException($"Ham mesaj {MaxMessageBytes / 1024} KB sınırını aştı.");
            message.Write(buffer, 0, read);
        }
    }

    private async Task FlushAsync(MemoryStream message, CancellationToken ct)
    {
        if (message.Length == 0)
            return;

        var item = new QueueItem(QueueItemKind.LabMessage, _options.DeviceName, Protocol, _time.GetUtcNow().UtcDateTime, "application/octet-stream");
        await _queue.EnqueueAsync(item, message.ToArray(), ct);
        message.SetLength(0);
    }
}
