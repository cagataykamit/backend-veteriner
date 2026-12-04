using System.Text.Json;

namespace Vetinity.Bridge.Queue;

/// <summary>
/// Çevrimdışı kuyruk (ADR-059 K9): her kayıt <c>kuyruk\</c> altında içerik (<c>.bin</c>) ve üst bilgi (<c>.json</c>) çiftidir. Önce
/// içerik, sonra üst bilgi yazılır; üst bilgi dosyası varsa kayıt tamdır (elektrik kesintisinde yarım kayıt gönderilmez). Gönderilen
/// <c>gonderildi\yyyyMMdd\</c> altına taşınır ve 7 gün tutulur; kalıcı hata alan <c>hatali\</c> altına gerekçesiyle taşınır.
/// </summary>
public sealed class FileQueue
{
    public static readonly TimeSpan SentRetention = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _pending;
    private readonly string _sent;
    private readonly string _failed;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _signal = new(0);

    public FileQueue(string dataDirectory, TimeProvider time)
    {
        _pending = Path.Combine(dataDirectory, "kuyruk");
        _sent = Path.Combine(dataDirectory, "gonderildi");
        _failed = Path.Combine(dataDirectory, "hatali");
        _time = time;
        Directory.CreateDirectory(_pending);
        Directory.CreateDirectory(_sent);
        Directory.CreateDirectory(_failed);
        DeleteIncomplete();
    }

    public string PendingDirectory => _pending;
    public string FailedDirectory => _failed;

    public int Count => Directory.EnumerateFiles(_pending, "*.json").Count();

    public Task<string> EnqueueAsync(QueueItem item, byte[] payload, CancellationToken ct)
        => EnqueueAsync(item, (stream, token) => stream.WriteAsync(payload, token).AsTask(), ct);

    public async Task<string> EnqueueAsync(QueueItem item, Func<Stream, CancellationToken, Task> writePayload, CancellationToken ct)
    {
        var id = $"{_time.GetUtcNow():yyyyMMddHHmmssfff}_{Guid.NewGuid():N}";
        var payloadPath = Path.Combine(_pending, id + ".bin");
        var metaPath = Path.Combine(_pending, id + ".json");

        await using (var stream = new FileStream(payloadPath + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await writePayload(stream, ct);
            await stream.FlushAsync(ct);
        }

        File.Move(payloadPath + ".tmp", payloadPath);
        await File.WriteAllTextAsync(metaPath + ".tmp", JsonSerializer.Serialize(item, Json), ct);
        File.Move(metaPath + ".tmp", metaPath);

        _signal.Release();
        return id;
    }

    /// <summary>Geliş sırasıyla tam kayıtlar.</summary>
    public IReadOnlyList<QueueEntry> List()
        => Directory.EnumerateFiles(_pending, "*.json")
            .Select(meta => Path.GetFileNameWithoutExtension(meta))
            .Order(StringComparer.Ordinal)
            .Select(id => new QueueEntry(id, Path.Combine(_pending, id + ".json"), Path.Combine(_pending, id + ".bin")))
            .ToList();

    public QueueItem Read(QueueEntry entry)
        => JsonSerializer.Deserialize<QueueItem>(File.ReadAllText(entry.MetaPath), Json)
           ?? throw new InvalidDataException($"Kuyruk kaydı okunamadı: {entry.Id}");

    public Stream OpenPayload(QueueEntry entry) => new FileStream(entry.PayloadPath, FileMode.Open, FileAccess.Read, FileShare.Read);

    public void MarkSent(QueueEntry entry)
    {
        var day = Path.Combine(_sent, _time.GetUtcNow().ToString("yyyyMMdd"));
        Directory.CreateDirectory(day);
        MovePair(entry, day);
    }

    public void MarkFailed(QueueEntry entry, string reason)
    {
        MovePair(entry, _failed);
        File.WriteAllText(Path.Combine(_failed, entry.Id + ".hata.txt"), $"{_time.GetUtcNow():O} {reason}");
    }

    /// <summary>Saklama süresini aşan gönderilmiş gün klasörlerini siler; silinen klasör sayısı.</summary>
    public int PurgeSent()
    {
        var limit = _time.GetUtcNow().UtcDateTime.Date - SentRetention;
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(_sent))
        {
            if (DateTime.TryParseExact(Path.GetFileName(dir), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var day)
                && day < limit)
            {
                Directory.Delete(dir, recursive: true);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>Yeni kayıt gelene ya da süre dolana kadar bekler.</summary>
    public Task<bool> WaitForItemAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

    private static void MovePair(QueueEntry entry, string targetDirectory)
    {
        if (File.Exists(entry.PayloadPath))
            File.Move(entry.PayloadPath, Path.Combine(targetDirectory, Path.GetFileName(entry.PayloadPath)), overwrite: true);
        File.Move(entry.MetaPath, Path.Combine(targetDirectory, Path.GetFileName(entry.MetaPath)), overwrite: true);
    }

    /// <summary>Yazılırken kesilen kayıtlar (yalnız .tmp ya da üst bilgisiz içerik) açılışta temizlenir.</summary>
    private void DeleteIncomplete()
    {
        foreach (var tmp in Directory.EnumerateFiles(_pending, "*.tmp"))
            File.Delete(tmp);
        foreach (var bin in Directory.EnumerateFiles(_pending, "*.bin"))
        {
            if (!File.Exists(Path.ChangeExtension(bin, ".json")))
                File.Delete(bin);
        }
    }
}
