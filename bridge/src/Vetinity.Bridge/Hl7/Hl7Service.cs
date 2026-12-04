using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Hl7;

/// <summary>
/// HL7 v2 MLLP (Hasvet VH3; ADR-059 K1). Cihazın istemci mi sunucu mu olduğu bilinmediği için iki kip: <c>Listen</c> köprü portu
/// dinler; <c>Connect</c> köprü cihazın IP/portuna bağlanır ve koparsa yeniden bağlanır. Her mesaj ham olarak kuyruğa yazılır, sonra ACK.
/// </summary>
public sealed class Hl7Service : BackgroundService
{
    public const string Protocol = "hl7-mllp";
    public const string ContentType = "application/hl7-v2";

    private readonly Hl7ListenerOptions _options;
    private readonly FileQueue _queue;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<Hl7Service> _logger;

    public Hl7Service(IOptions<BridgeOptions> options, FileQueue queue, BridgeState state, TimeProvider time, ILogger<Hl7Service> logger)
    {
        _options = options.Value.Hl7;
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

        if (_options.Mode == Hl7Mode.Connect)
        {
            await ConnectLoopAsync(stoppingToken);
            return;
        }

        try
        {
            var run = Host.RunAsync(_options.BindAddress, _options.Port, (c, ct) => HandleAsync(c.GetStream(), ct), _logger, stoppingToken);
            var port = await Host.BoundPort;
            SetStatus(port, "listening");
            await run;
        }
        catch (Exception ex) when (ex is SocketException)
        {
            SetStatus(_options.Port, $"error: {ex.Message}");
            _state.ReportError($"HL7 portu {_options.Port} açılamadı: {ex.Message}", _time.GetUtcNow().UtcDateTime);
            _logger.LogError(ex, "HL7 dinleyicisi açılamadı");
        }
    }

    private async Task ConnectLoopAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(_options.DeviceHost!, _options.DevicePort, ct);
                SetStatus(_options.DevicePort, "connected");
                delay = TimeSpan.FromSeconds(5);
                await HandleAsync(client.GetStream(), ct);
                SetStatus(_options.DevicePort, "disconnected");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException)
            {
                SetStatus(_options.DevicePort, $"error: {ex.Message}");
                _logger.LogInformation("Cihaza bağlanılamadı ({Host}:{Port}): {Message}", _options.DeviceHost, _options.DevicePort, ex.Message);
            }

            await Task.Delay(delay, _time, ct);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromMinutes(1).Ticks));
        }
    }

    /// <summary>Bir bağlantıdaki tüm mesajlar: kuyruğa yaz, ACK gönder.</summary>
    internal async Task HandleAsync(Stream stream, CancellationToken ct)
    {
        var reader = new MllpReader(stream);
        while (await reader.ReadAsync(ct) is { } raw)
        {
            var message = Hl7Message.TryParse(Hl7Message.Decode(raw), out var m) ? m : null;
            var accepted = true;
            try
            {
                var parsed = message is null ? null : Hl7OruParser.Parse(message);
                await _queue.EnqueueAsync(
                    new QueueItem(QueueItemKind.LabMessage, _options.DeviceName, Protocol, _time.GetUtcNow().UtcDateTime, ContentType, parsed),
                    raw, ct);
            }
            catch (IOException ex)
            {
                accepted = false;
                _state.ReportError($"HL7 mesajı kuyruğa yazılamadı: {ex.Message}", _time.GetUtcNow().UtcDateTime);
                _logger.LogError(ex, "HL7 mesajı kuyruğa yazılamadı");
            }

            var ack = Hl7Ack.Create(message, accepted, _time.GetLocalNow().DateTime);
            await stream.WriteAsync(Mllp.Frame(ack), ct);
            await stream.FlushAsync(ct);
        }
    }

    private void SetStatus(int port, string status)
        => _state.SetListener(new ListenerInfo(
            "hl7-mllp", port, _options.DeviceName, status, Mode: _options.Mode == Hl7Mode.Connect ? $"connect {_options.DeviceHost}" : "listen"));
}
