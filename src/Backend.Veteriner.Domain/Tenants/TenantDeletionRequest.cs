using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Tenants;

/// <summary>Silme talebi durumu. Sayısal değerler stabildir.</summary>
public enum TenantDeletionRequestStatus
{
    PendingApproval = 0,
    Approved = 1,
    Cancelled = 2,
    Completed = 3,
}

/// <summary>Onayın hangi yoldan verildiği (ADR-058 K4). Sayısal değerler stabildir.</summary>
public enum TenantDeletionApprovalMode
{
    SecondAdmin = 0,
    SoleAdminAfterWait = 1,
}

/// <summary>
/// Kiracının kalıcı silme talebi ve silme izi (ADR-058 K3–K7). Kiracıya ait değildir: kiracıyı <see cref="TargetTenantId"/> ile
/// yabancı anahtarsız gösterir ve adının kopyasını taşır; kiracı silindikten sonra da "kim istedi, kim onayladı, kim yürüttü, yedek
/// nerede" yanıtı kalır (silme planında korunan tablo). Kişi adları işlem anındaki görünen adlardır.
/// </summary>
public sealed class TenantDeletionRequest
{
    public const int MaxNameLength = 200;
    public const int MaxBackupDirectoryLength = 500;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TargetTenantId { get; private set; }
    public string TenantName { get; private set; } = default!;

    /// <summary>Talep anındaki kapanış anı; yürütmede kiracının hâlâ aynı kapanışta olduğu buna göre denetlenir.</summary>
    public DateTime TenantClosedAtUtc { get; private set; }

    public TenantDeletionRequestStatus Status { get; private set; }
    public string Reason { get; private set; } = default!;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = default!;
    public DateTime RequestedAtUtc { get; private set; }

    public Guid? ApprovedByUserId { get; private set; }
    public string? ApprovedByName { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public TenantDeletionApprovalMode? ApprovalMode { get; private set; }

    public Guid? CancelledByUserId { get; private set; }
    public string? CancelledByName { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public string? CancelReason { get; private set; }

    public DateTime? BackupTakenAtUtc { get; private set; }
    public string? BackupDirectory { get; private set; }

    public Guid? CompletedByUserId { get; private set; }
    public string? CompletedByName { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public long? DeletedRowCount { get; private set; }

    private TenantDeletionRequest() { }

    public TenantDeletionRequest(
        Guid targetTenantId, string tenantName, DateTime tenantClosedAtUtc, string reason, Guid requestedByUserId, string requestedByName,
        DateTime requestedAtUtc)
    {
        if (targetTenantId == Guid.Empty || requestedByUserId == Guid.Empty || string.IsNullOrWhiteSpace(tenantName))
            throw new ArgumentException("Kiracı, kiracı adı ve talep eden kimliği zorunludur.");

        TargetTenantId = targetTenantId;
        TenantName = Clip(tenantName, MaxNameLength);
        TenantClosedAtUtc = tenantClosedAtUtc;
        Status = TenantDeletionRequestStatus.PendingApproval;
        Reason = TenantDeletionPolicy.NormalizeReason(reason);
        RequestedByUserId = requestedByUserId;
        RequestedByName = Clip(requestedByName, MaxNameLength);
        RequestedAtUtc = requestedAtUtc;
    }

    /// <summary>Onay bekleyen ya da süresi dolmamış onaylı talep: kiracının açık talebi.</summary>
    public bool IsOpenAt(DateTime nowUtc)
        => Status == TenantDeletionRequestStatus.PendingApproval
           || (Status == TenantDeletionRequestStatus.Approved && !IsApprovalExpiredAt(nowUtc));

    public DateTime? ApprovalExpiresAtUtc
        => ApprovedAtUtc is { } approvedAt ? TenantDeletionPolicy.ApprovalExpiresAtUtc(approvedAt) : null;

    public bool IsApprovalExpiredAt(DateTime nowUtc) => ApprovalExpiresAtUtc is { } expiresAt && nowUtc >= expiresAt;

    /// <summary>Onay kararı <see cref="TenantDeletionPolicy.DecideApproval"/>'dan gelir; burada yalnız durum geçişi yapılır.</summary>
    public Result Approve(Guid approverUserId, string approverName, TenantDeletionApprovalMode mode, DateTime nowUtc)
    {
        if (Status != TenantDeletionRequestStatus.PendingApproval)
            return Result.Failure(TenantClosureErrors.DeletionRequestNotPending);

        Status = TenantDeletionRequestStatus.Approved;
        ApprovedByUserId = approverUserId;
        ApprovedByName = Clip(approverName, MaxNameLength);
        ApprovedAtUtc = nowUtc;
        ApprovalMode = mode;
        return Result.Success();
    }

    public Result Cancel(Guid? byUserId, string byName, string reason, DateTime nowUtc)
    {
        if (Status is TenantDeletionRequestStatus.Cancelled or TenantDeletionRequestStatus.Completed)
            return Result.Failure(TenantClosureErrors.DeletionRequestClosed);

        Status = TenantDeletionRequestStatus.Cancelled;
        CancelledByUserId = byUserId;
        CancelledByName = Clip(byName, MaxNameLength);
        CancelledAtUtc = nowUtc;
        CancelReason = Clip(reason, TenantDeletionPolicy.MaxReasonLength);
        return Result.Success();
    }

    /// <summary>Zorunlu yedek alındı (K6); yalnız onaylı talepte, silmeden önce yazılır.</summary>
    public Result RecordBackup(string directory, DateTime takenAtUtc)
    {
        if (Status != TenantDeletionRequestStatus.Approved)
            return Result.Failure(TenantClosureErrors.DeletionRequestNotApproved);

        BackupDirectory = Clip(directory, MaxBackupDirectoryLength);
        BackupTakenAtUtc = takenAtUtc;
        return Result.Success();
    }

    public Result Complete(Guid byUserId, string byName, long deletedRowCount, DateTime nowUtc)
    {
        if (Status != TenantDeletionRequestStatus.Approved || BackupTakenAtUtc is null)
            return Result.Failure(TenantClosureErrors.DeletionRequestNotApproved);

        Status = TenantDeletionRequestStatus.Completed;
        CompletedByUserId = byUserId;
        CompletedByName = Clip(byName, MaxNameLength);
        CompletedAtUtc = nowUtc;
        DeletedRowCount = deletedRowCount;
        return Result.Success();
    }

    private static string Clip(string? value, int max)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? "Platform yöneticisi" : value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }
}
