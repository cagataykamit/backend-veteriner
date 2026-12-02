using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Tenants;

/// <summary>
/// SaaS kiracısı (tenant) kök agregatı.
/// </summary>
public sealed class Tenant : AggregateRoot
{
    /// <summary>
    /// Platform yöneticilerinin bağlandığı, içi boş tutulan kiracı adı (<c>create-platform-admin</c>).
    /// Müşteri kiracısı bu adı alamaz (<see cref="IsReservedName"/>).
    /// </summary>
    public const string PlatformTenantName = "Platform";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Name { get; private set; } = default!;
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Platform yöneticisinin hesabı kapattığı an; açık hesapta <c>null</c> (ADR-058).</summary>
    public DateTime? ClosedAtUtc { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public string? ClosedReason { get; private set; }

    /// <summary>
    /// İç hesap (tanıtım ya da test): deneme ölçümlerinden ve dönüşüm oranlarından hariç tutulur; klinik hesapları listesinde rozetle
    /// görünür (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9). Hesabın işleyişini değiştirmez.
    /// </summary>
    public bool IsInternal { get; private set; }

    private Tenant() { }

    public Tenant(string name, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Tenant adı boş olamaz.", nameof(name));

        Name = name.Trim();
        IsActive = true;
        CreatedAtUtc = utcNow;
    }

    public static bool IsReservedName(string? name)
        => string.Equals(name?.Trim(), PlatformTenantName, StringComparison.OrdinalIgnoreCase);

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Tenant adı boş olamaz.", nameof(name));
        Name = name.Trim();
    }

    /// <summary>İç hesap işaretini koyar ya da kaldırır; değişiklik yoksa <c>false</c>.</summary>
    public bool SetInternal(bool isInternal)
    {
        if (IsInternal == isInternal)
            return false;

        IsInternal = isInternal;
        return true;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;

    /// <summary>
    /// Hesabı kapatır (ADR-058 K2): giriş, yenileme, yazma, portal ve site <see cref="IsActive"/> üzerinden durur; veri kalır.
    /// Kapanış anı kalıcı silmenin 30 gün sayacını başlatır (<see cref="TenantDeletionPolicy"/>).
    /// </summary>
    public Result Close(Guid? byUserId, string reason, DateTime utcNow)
    {
        if (IsReservedName(Name))
            return Result.Failure(TenantClosureErrors.Protected);
        // Kapanış anı olmadan pasif kalmış eski kayıt da kapatılabilir; böylece silme sayacı başlar.
        if (ClosedAtUtc is not null)
            return Result.Failure(TenantClosureErrors.AlreadyClosed);

        IsActive = false;
        ClosedAtUtc = utcNow;
        ClosedByUserId = byUserId;
        ClosedReason = TenantDeletionPolicy.NormalizeReason(reason);
        return Result.Success();
    }

    /// <summary>Kapalı hesabı yeniden açar; kapanış alanları temizlenir, sonraki kapanışta 30 gün yeniden başlar.</summary>
    public Result Reopen()
    {
        if (IsReservedName(Name))
            return Result.Failure(TenantClosureErrors.Protected);
        if (ClosedAtUtc is null && IsActive)
            return Result.Failure(TenantClosureErrors.NotClosed);

        IsActive = true;
        ClosedAtUtc = null;
        ClosedByUserId = null;
        ClosedReason = null;
        return Result.Success();
    }
}
