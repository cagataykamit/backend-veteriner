using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Upload;

/// <summary>
/// Kuyruğu sırayla sunucuya taşır (ADR-059 K9). Geçici hatada aynı kayıt bekleme süresi 5 sn'den 15 dk'ya kadar katlanarak yeniden
/// denenir (sıra bozulmaz); kalıcı hatada kayıt "hatali" klasörüne gider; anahtar/paket engelinde dakikada bir yeniden bakılır.
/// </summary>
public sealed class UploadWorker : BackgroundService
{
    public static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan BlockedRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    private readonly FileQueue _queue;
    private readonly BridgeApiClient _api;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<UploadWorker> _logger;
    private TimeSpan _backoff = TimeSpan.Zero;

    public UploadWorker(FileQueue queue, BridgeApiClient api, BridgeState state, TimeProvider time, ILogger<UploadWorker> logger)
    {
        _queue = queue;
        _api = api;
        _state = state;
        _time = time;
        _logger = logger;
    }

    /// <summary>Son geçişteki geçici hatadan sonra beklenecek süre (test için görünür).</summary>
    internal TimeSpan Backoff => _backoff;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastPurge = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_time.GetUtcNow() - lastPurge > PurgeInterval)
            {
                _queue.PurgeSent();
                lastPurge = _time.GetUtcNow();
            }

            var pass = await RunPassAsync(stoppingToken);
            try
            {
                var wait = pass switch
                {
                    UploadResultKind.Transient => _backoff,
                    UploadResultKind.Blocked => BlockedRetry,
                    _ => IdleWait,
                };
                if (pass is UploadResultKind.Transient or UploadResultKind.Blocked)
                    await Task.Delay(wait, _time, stoppingToken);
                else
                    await _queue.WaitForItemAsync(wait, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Kuyruk boşalana ya da gönderim durana kadar sırayla gönderir. Dönüş: <see cref="UploadResultKind.Sent"/> kuyruk boş,
    /// <see cref="UploadResultKind.Transient"/> ya da <see cref="UploadResultKind.Blocked"/> bekleme gerekiyor.
    /// </summary>
    internal async Task<UploadResultKind> RunPassAsync(CancellationToken ct)
    {
        foreach (var entry in _queue.List())
        {
            ct.ThrowIfCancellationRequested();
            UploadResult result;
            QueueItem item;
            try
            {
                item = _queue.Read(entry);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                _queue.MarkFailed(entry, $"Kuyruk kaydı okunamadı: {ex.Message}");
                continue;
            }

            result = await _api.UploadAsync(item, () => _queue.OpenPayload(entry), ct);
            switch (result.Kind)
            {
                case UploadResultKind.Sent:
                    _queue.MarkSent(entry);
                    _backoff = TimeSpan.Zero;
                    _state.Unblock();
                    _state.ClearError();
                    break;
                case UploadResultKind.Permanent:
                    _logger.LogWarning("Kayıt sunucu tarafından reddedildi, 'hatali' klasörüne taşındı: {Id} {Message}", entry.Id, result.Message);
                    _queue.MarkFailed(entry, result.Message ?? "Sunucu reddetti.");
                    _state.ReportError($"Gönderilemeyen kayıt: {result.Message}", _time.GetUtcNow().UtcDateTime);
                    break;
                case UploadResultKind.Blocked:
                    _state.Block(result.Message ?? "Yükleme kapalı.");
                    _state.ReportError(result.Message ?? "Yükleme kapalı.", _time.GetUtcNow().UtcDateTime);
                    return UploadResultKind.Blocked;
                default:
                    _backoff = _backoff == TimeSpan.Zero ? MinBackoff : TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
                    _logger.LogWarning("Gönderim ertelendi ({Backoff}): {Message}", _backoff, result.Message);
                    _state.ReportError(result.Message ?? "Gönderim ertelendi.", _time.GetUtcNow().UtcDateTime);
                    return UploadResultKind.Transient;
            }
        }

        return UploadResultKind.Sent;
    }
}
