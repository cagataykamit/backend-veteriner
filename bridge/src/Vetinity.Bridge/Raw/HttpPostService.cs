using System.Net;
using Microsoft.Extensions.Options;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Raw;

/// <summary>
/// Yerel HTTP POST alıcısı (MNCHIP Pointcare HTTP kipi; ADR-059 K1, K5): herhangi bir yola gelen POST gövdesi ham olarak kuyruğa
/// yazılır ve 200 döner. Yalnız yerel ağ (güvenlik duvarı kuralı kurulumda LocalSubnet'e sınırlanır). Ayrıştırma yoktur.
/// </summary>
public sealed class HttpPostService : BackgroundService
{
    public const string Protocol = "http-post";

    private readonly HttpPostListenerOptions _options;
    private readonly FileQueue _queue;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<HttpPostService> _logger;

    public HttpPostService(
        IOptions<BridgeOptions> options, FileQueue queue, BridgeState state, TimeProvider time, ILogger<HttpPostService> logger)
    {
        _options = options.Value.HttpPost;
        _queue = queue;
        _state = state;
        _time = time;
        _logger = logger;
    }

    internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        var host = string.IsNullOrWhiteSpace(_options.BindAddress) ? "+" : _options.BindAddress;
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://{host}:{_options.Port}/");
        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            _state.SetListener(new ListenerInfo(Protocol, _options.Port, _options.DeviceName, $"error: {ex.Message}"));
            _state.ReportError($"HTTP portu {_options.Port} açılamadı: {ex.Message}", _time.GetUtcNow().UtcDateTime);
            _logger.LogError(ex, "HTTP POST dinleyicisi açılamadı");
            Started.TrySetException(ex);
            return;
        }

        _state.SetListener(new ListenerInfo(Protocol, _options.Port, _options.DeviceName, "listening"));
        Started.TrySetResult();
        await using var stop = stoppingToken.Register(listener.Stop);
        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context, stoppingToken), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken ct)
    {
        var response = context.Response;
        try
        {
            if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                return;
            }

            if (context.Request.ContentLength64 > RawTcpService.MaxMessageBytes)
            {
                response.StatusCode = (int)HttpStatusCode.RequestEntityTooLarge;
                return;
            }

            using var body = new MemoryStream();
            await context.Request.InputStream.CopyToAsync(body, ct);
            if (body.Length == 0 || body.Length > RawTcpService.MaxMessageBytes)
            {
                response.StatusCode = (int)HttpStatusCode.BadRequest;
                return;
            }

            var contentType = string.IsNullOrWhiteSpace(context.Request.ContentType) ? "application/octet-stream" : context.Request.ContentType;
            await _queue.EnqueueAsync(
                new QueueItem(QueueItemKind.LabMessage, _options.DeviceName, Protocol, _time.GetUtcNow().UtcDateTime, contentType),
                body.ToArray(), ct);
            response.StatusCode = (int)HttpStatusCode.OK;
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException)
        {
            _logger.LogWarning("HTTP POST işlenemedi: {Message}", ex.Message);
            response.StatusCode = (int)HttpStatusCode.InternalServerError;
        }
        finally
        {
            response.Close();
        }
    }
}
