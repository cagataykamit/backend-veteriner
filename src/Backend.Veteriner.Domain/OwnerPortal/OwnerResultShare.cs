using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.OwnerPortal;

/// <summary>Hasta sahibiyle paylaşılabilen sonuç türü (PORTAL-012). Sayısal değerler stabildir.</summary>
public enum OwnerResultKind
{
    LabResult = 1,
    ImagingRecord = 2
}

/// <summary>
/// Lab sonucunun ya da görüntüleme kaydının hasta sahibi portalında görünürlüğü (ADR-031 AK-8 eki, 2026-12-03). Sonuç
/// kendiliğinden yayınlanmaz: hekim paylaşır (<see cref="Share"/>), isteğe bağlı sahibe görünen kısa not yazar, paylaşımı
/// geri alabilir (<see cref="Unshare"/>). Sonuç başına tek satırdır (veritabanında benzersiz indeks); geri alınan paylaşım
/// silinmez, yeniden paylaşım aynı satırı açar. Sonucun paylaşılabilirliği (kesinleşmiş olması) sonucun kendi kuralıdır
/// (<c>LabResult.IsShareableWithOwner</c>, <c>ImagingRecord.IsShareableWithOwner</c>); bu satır yalnız hekimin kararını tutar.
/// </summary>
public sealed class OwnerResultShare : ITenantOwned
{
    public const int OwnerNoteMaxLength = 1000;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }

    /// <summary>Sonucun kliniği (paylaşan hekimin kliniği).</summary>
    public Guid ClinicId { get; private set; }

    public Guid PetId { get; private set; }
    public OwnerResultKind Kind { get; private set; }
    public Guid ResultId { get; private set; }
    public bool IsShared { get; private set; }

    /// <summary>Hekim notu (sahibi görür): portalda görünen tek hekim metni. Paylaşım kaldırılınca silinmez.</summary>
    public string? OwnerNote { get; private set; }

    public DateTime? SharedAtUtc { get; private set; }
    public Guid? SharedByUserId { get; private set; }
    public DateTime? UnsharedAtUtc { get; private set; }
    public Guid? UnsharedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>SQL Server rowversion — iki hekimin aynı anda değiştirmesine karşı.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    private OwnerResultShare() { }

    /// <summary>Henüz paylaşılmamış satır; paylaşım <see cref="Share"/> ile açılır.</summary>
    public static OwnerResultShare Create(Guid tenantId, Guid clinicId, Guid petId, OwnerResultKind kind, Guid resultId, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (petId == Guid.Empty)
            throw new ArgumentException("PetId geçersiz.", nameof(petId));
        if (!Enum.IsDefined(kind))
            throw new ArgumentException("Sonuç türü geçersiz.", nameof(kind));
        if (resultId == Guid.Empty)
            throw new ArgumentException("ResultId geçersiz.", nameof(resultId));

        return new OwnerResultShare
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            PetId = petId,
            Kind = kind,
            ResultId = resultId,
            CreatedAtUtc = utcNow,
        };
    }

    /// <summary>
    /// Paylaşır ya da paylaşılmışsa notu günceller. Dönen değer: paylaşılmamıştan paylaşılmışa geçildi mi (bildirim yalnız bu
    /// geçişte gider; not güncellemesi yeniden bildirim üretmez).
    /// </summary>
    public Result<bool> Share(string? ownerNote, Guid sharedByUserId, DateTime utcNow)
    {
        if (sharedByUserId == Guid.Empty)
            return Result<bool>.Failure("OwnerResultShares.Validation", "Paylaşan kullanıcı geçersiz.");

        var note = string.IsNullOrWhiteSpace(ownerNote) ? null : ownerNote.Trim();
        if (note?.Length > OwnerNoteMaxLength)
            return Result<bool>.Failure("OwnerResultShares.Validation", $"Hekim notu en çok {OwnerNoteMaxLength} karakter olabilir.");

        var newlyShared = !IsShared;
        OwnerNote = note;
        UpdatedAtUtc = utcNow;
        if (newlyShared)
        {
            IsShared = true;
            SharedAtUtc = utcNow;
            SharedByUserId = sharedByUserId;
        }

        return Result<bool>.Success(newlyShared);
    }

    /// <summary>Paylaşımı kaldırır; zaten kapalıysa değişiklik yapmaz (<c>false</c> döner).</summary>
    public bool Unshare(Guid unsharedByUserId, DateTime utcNow)
    {
        if (!IsShared)
            return false;

        IsShared = false;
        UnsharedAtUtc = utcNow;
        UnsharedByUserId = unsharedByUserId;
        UpdatedAtUtc = utcNow;
        return true;
    }
}
