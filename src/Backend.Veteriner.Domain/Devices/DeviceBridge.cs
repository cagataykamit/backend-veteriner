using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Devices;

/// <summary>
/// Kliniğe kurulan cihaz köprüsü (ADR-059 K1, K3, K8). Anahtarın kendisi saklanmaz: yalnız SHA-256 özeti ve kısa ön eki tutulur
/// (dış API anahtarı deseni). Döndürme eski anahtarı hemen geçersiz kılar; iptal geri alınmaz, kayıt silinmez. Köprünün bildirdiği
/// durum (son görülme, kuyruk, hata, dinleyiciler) aynı kayıtta durur.
/// </summary>
public sealed class DeviceBridge : ITenantOwned, IClinicScoped
{
    public const int MaxNameLength = 100;
    public const int PrefixLength = 12;
    public const int SecretHashLength = 32;
    public const int MaxVersionLength = 50;
    public const int MaxMachineNameLength = 100;
    public const int MaxErrorLength = 1000;
    public const int MaxListenersJsonLength = 8000;

    /// <summary>Klinik başına en çok etkin (iptal edilmemiş) köprü.</summary>
    public const int MaxActivePerClinic = 5;

    /// <summary>Son görülme bu süreden yeniyse köprü çevrimiçi sayılır (durum bildirimi dakikada bir).</summary>
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(3);

    /// <summary>Yükleme isteklerinde son görülme her istekte değil, bu aralıktan eskiyse yazılır.</summary>
    public static readonly TimeSpan LastSeenPrecision = TimeSpan.FromMinutes(1);

    public const string ValidationCode = "DeviceBridges.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public string Name { get; private set; } = default!;
    public string KeyPrefix { get; private set; } = default!;
    public byte[] KeySecretHash { get; private set; } = default!;
    public DateTime KeyIssuedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? RevokedByUserId { get; private set; }
    public bool IsRevoked => RevokedAtUtc.HasValue;

    public DateTime? LastSeenAtUtc { get; private set; }
    public string? BridgeVersion { get; private set; }
    public string? MachineName { get; private set; }
    public int? QueueLength { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? LastErrorAtUtc { get; private set; }

    /// <summary>Köprünün bildirdiği dinleyici listesi (JSON; biçimi sözleşmede). Sunucu yorumlamaz, panele aynen verir.</summary>
    public string? ListenersJson { get; private set; }

    private DeviceBridge() { }

    public static Result<DeviceBridge> Create(
        Guid tenantId,
        Guid clinicId,
        string? name,
        string keyPrefix,
        byte[] keySecretHash,
        Guid createdByUserId,
        DateTime nowUtc)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            return Invalid("Kiracı ve klinik zorunludur.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Oluşturan kullanıcı geçersiz.");

        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return Invalid("Köprü adı zorunludur.");
        if (trimmed.Length > MaxNameLength)
            return Invalid($"Köprü adı en fazla {MaxNameLength} karakter olabilir.");

        var key = ValidateKey(keyPrefix, keySecretHash);
        if (!key.IsSuccess)
            return Result<DeviceBridge>.Failure(key.Error);

        var now = NormalizeUtc(nowUtc);
        return Result<DeviceBridge>.Success(new DeviceBridge
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Name = trimmed,
            KeyPrefix = keyPrefix,
            KeySecretHash = keySecretHash,
            KeyIssuedAtUtc = now,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = now,
        });
    }

    /// <summary>Yeni anahtar; eskisi hemen geçersizdir (ADR-059 K3). İptal edilmiş köprüde yapılamaz.</summary>
    public Result RotateKey(string keyPrefix, byte[] keySecretHash, DateTime nowUtc)
    {
        if (IsRevoked)
            return Revoked();

        var key = ValidateKey(keyPrefix, keySecretHash);
        if (!key.IsSuccess)
            return key;

        KeyPrefix = keyPrefix;
        KeySecretHash = keySecretHash;
        KeyIssuedAtUtc = NormalizeUtc(nowUtc);
        return Result.Success();
    }

    public Result Revoke(Guid revokedByUserId, DateTime nowUtc)
    {
        if (IsRevoked)
            return Revoked();
        if (revokedByUserId == Guid.Empty)
            return Result.Failure(ValidationCode, "İptal eden kullanıcı geçersiz.");

        RevokedAtUtc = NormalizeUtc(nowUtc);
        RevokedByUserId = revokedByUserId;
        return Result.Success();
    }

    /// <summary>Köprünün durum bildirimi (ADR-059 K8). Metinler sınıra kırpılır; bildirim hiçbir zaman reddedilmez.</summary>
    public void ReportStatus(
        string? bridgeVersion,
        string? machineName,
        int? queueLength,
        string? lastError,
        DateTime? lastErrorAtUtc,
        string? listenersJson,
        DateTime nowUtc)
    {
        LastSeenAtUtc = NormalizeUtc(nowUtc);
        BridgeVersion = Clip(bridgeVersion, MaxVersionLength);
        MachineName = Clip(machineName, MaxMachineNameLength);
        QueueLength = queueLength is < 0 ? 0 : queueLength;
        LastError = Clip(lastError, MaxErrorLength);
        LastErrorAtUtc = LastError is null ? null : lastErrorAtUtc is { } at ? NormalizeUtc(at) : LastSeenAtUtc;
        ListenersJson = listenersJson is { Length: > 0 and <= MaxListenersJsonLength } ? listenersJson : null;
    }

    /// <summary>Yükleme isteğinde son görülmeyi günceller; aralık dolmadıysa <c>false</c>, kayıt gerekmez.</summary>
    public bool MarkSeen(DateTime nowUtc)
    {
        var now = NormalizeUtc(nowUtc);
        if (LastSeenAtUtc is { } last && now - last < LastSeenPrecision)
            return false;

        LastSeenAtUtc = now;
        return true;
    }

    public bool IsOnline(DateTime nowUtc)
        => !IsRevoked && LastSeenAtUtc is { } seen && NormalizeUtc(nowUtc) - seen <= OnlineWindow;

    private static Result ValidateKey(string keyPrefix, byte[] keySecretHash)
    {
        if (keyPrefix is null || keyPrefix.Length != PrefixLength)
            return Result.Failure(ValidationCode, "Anahtar ön eki geçersiz.");
        if (keySecretHash is null || keySecretHash.Length != SecretHashLength)
            return Result.Failure(ValidationCode, "Anahtar özeti geçersiz.");
        return Result.Success();
    }

    private static Result Revoked() => Result.Failure("DeviceBridges.Revoked", "Köprü iptal edilmiş.");

    private static Result<DeviceBridge> Invalid(string message) => Result<DeviceBridge>.Failure(ValidationCode, message);

    private static string? Clip(string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
