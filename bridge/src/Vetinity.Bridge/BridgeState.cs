namespace Vetinity.Bridge;

/// <summary>Panelde görünen dinleyici bilgisi (docs/DEVICE_INTEGRATION_API_CONTRACT.md §4.1).</summary>
public sealed record ListenerInfo(string Kind, int Port, string DeviceName, string Status, string? AeTitle = null, string? Mode = null);

/// <summary>
/// Köprünün anlık durumu: dinleyiciler, son hata ve yüklemenin bekletilme nedeni. Durum bildirimi (heartbeat) buradan okur;
/// dinleyiciler ve yükleyici buraya yazar.
/// </summary>
public sealed class BridgeState
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ListenerInfo> _listeners = new(StringComparer.Ordinal);
    private string? _lastError;
    private DateTime? _lastErrorAtUtc;
    private string? _blockedReason;

    public void SetListener(ListenerInfo info)
    {
        lock (_gate)
            _listeners[info.Kind] = info;
    }

    public IReadOnlyList<ListenerInfo> Listeners
    {
        get
        {
            lock (_gate)
                return _listeners.Values.OrderBy(l => l.Kind, StringComparer.Ordinal).ToList();
        }
    }

    public void ReportError(string message, DateTime atUtc)
    {
        lock (_gate)
        {
            _lastError = message;
            _lastErrorAtUtc = atUtc;
        }
    }

    public void ClearError()
    {
        lock (_gate)
        {
            _lastError = null;
            _lastErrorAtUtc = null;
        }
    }

    public (string? Message, DateTime? AtUtc) LastError
    {
        get
        {
            lock (_gate)
                return (_lastError, _lastErrorAtUtc);
        }
    }

    /// <summary>Anahtar geçersiz, paket ya da abonelik kapalıysa yükleme bekler; kuyruk silinmez.</summary>
    public void Block(string reason)
    {
        lock (_gate)
            _blockedReason = reason;
    }

    public void Unblock()
    {
        lock (_gate)
            _blockedReason = null;
    }

    public string? BlockedReason
    {
        get
        {
            lock (_gate)
                return _blockedReason;
        }
    }
}
