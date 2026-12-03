using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.ClinicSites;

/// <summary>
/// Kliniğin web sitesi (ADR-045 K2): klinik başına bir kayıt; üzerinde çalışılan taslak burada, yayınlananlar değişmez
/// <see cref="ClinicSiteVersion"/> satırlarındadır. Önceki sürüme dönüş taslağa kopyalar; yayınlamak yine kliniğin onayıyladır.
/// Geçici kapatma klinik kararıdır; abonelikten doğan kapanma burada tutulmaz, okuma anında abonelik durumundan türer (K13).
/// </summary>
public sealed class ClinicSite : ITenantOwned
{
    /// <summary>
    /// Saklanan ve gösterilen sürüm sayısı (K2, 2026-12-03 kullanıcı kararı: son 3). Yayında en eskisi silinir; yayındaki sürüm hep
    /// en yenisidir, eski sürüme dönüş de yeni sürüm olarak yayınlanır. Görseller sürümle silinmez.
    /// </summary>
    public const int MaxRetainedVersions = 3;

    /// <summary>
    /// Yayınlanmış sitenin adres değiştirme hakkı (K10, kullanıcı kararı): adres kapmayı önler, eski adres hiç serbest kalmaz.
    /// Yayınlanmamış adres paylaşılmadığı için sayılmaz. Hak bitince destek <see cref="GrantAddressChanges"/> ile artırır.
    /// </summary>
    public const int IncludedAddressChanges = 3;

    public const string AddressChangeLimitReachedCode = "ClinicSites.AddressChangeLimitReached";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }

    /// <summary>Güncel adres; eski adresler <see cref="ClinicSiteAddress"/> satırlarında kalır.</summary>
    public string Slug { get; private set; } = default!;

    public string DraftConfigJson { get; private set; } = default!;
    public DateTime DraftUpdatedAtUtc { get; private set; }

    /// <summary>Taslak yayındaki sürümden farklı olabilir ("değişiklik var, yayında değil", K9).</summary>
    public bool HasUnpublishedChanges { get; private set; }

    /// <summary>Yayındaki sürüm; hiç yayınlanmadıysa boş.</summary>
    public int? PublishedVersionNumber { get; private set; }

    public DateTime? PublishedAtUtc { get; private set; }

    /// <summary>Kliniğin elle verdiği geçici kapatma (K9).</summary>
    public bool IsTemporarilyClosed { get; private set; }

    /// <summary>Yayınlandıktan sonra yapılan adres değişikliği sayısı.</summary>
    public int AddressChangesUsed { get; private set; }

    /// <summary>Destekçe tanınan ek adres değiştirme hakkı.</summary>
    public int AddressChangesGranted { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>SQL Server rowversion — iki sekmeden kaydın birbirini ezmesini önler.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    private ClinicSite() { }

    public bool IsPublished => PublishedVersionNumber is not null;

    public int AddressChangesRemaining => RemainingAddressChanges(AddressChangesUsed, AddressChangesGranted);

    /// <summary>Toplam hak: dahil olan 3 ve destekçe tanınan ek hak.</summary>
    public static int TotalAddressChanges(int granted) => IncludedAddressChanges + granted;

    /// <summary>Kalan hak; projeksiyonla okunan listeler de bu kuralı kullanır.</summary>
    public static int RemainingAddressChanges(int used, int granted) => Math.Max(0, TotalAddressChanges(granted) - used);

    public static ClinicSite Create(Guid tenantId, Guid clinicId, string slug, ClinicSiteConfig draft, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        ArgumentNullException.ThrowIfNull(draft);
        if (ClinicSiteSlug.Check(slug) != ClinicSiteSlugCheck.Valid)
            throw new ArgumentException("Adres geçersiz.", nameof(slug));

        return new ClinicSite
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Slug = slug,
            DraftConfigJson = draft.Json,
            DraftUpdatedAtUtc = utcNow,
            HasUnpublishedChanges = true,
            CreatedAtUtc = utcNow,
        };
    }

    public void SaveDraft(ClinicSiteConfig draft, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.Equals(DraftConfigJson, draft.Json, StringComparison.Ordinal))
            return;

        DraftConfigJson = draft.Json;
        DraftUpdatedAtUtc = utcNow;
        HasUnpublishedChanges = true;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Eski sürümü taslağa kopyalar; sürüm ve yayın değişmez (K2).</summary>
    public void RestoreToDraft(ClinicSiteVersion version, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.SiteId != Id)
            throw new ArgumentException("Sürüm bu siteye ait değil.", nameof(version));

        DraftConfigJson = version.ConfigJson;
        DraftUpdatedAtUtc = utcNow;
        HasUnpublishedChanges = version.VersionNumber != PublishedVersionNumber;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Taslağı yeni sürüm olarak yayınlar. Zorunlu liste (K9) çağıran tarafta denetlenir; yapılandırma yeniden doğrulanır.</summary>
    public Result<ClinicSiteVersion> Publish(Guid publishedByUserId, DateTime utcNow)
    {
        var config = ClinicSiteConfig.Parse(DraftConfigJson);
        if (!config.IsSuccess)
            return Result<ClinicSiteVersion>.Failure(config.Error);

        var version = new ClinicSiteVersion(TenantId, Id, (PublishedVersionNumber ?? 0) + 1, config.Value!, publishedByUserId, utcNow);
        PublishedVersionNumber = version.VersionNumber;
        PublishedAtUtc = utcNow;
        HasUnpublishedChanges = false;
        UpdatedAtUtc = utcNow;
        return Result<ClinicSiteVersion>.Success(version);
    }

    /// <summary>Adresi değiştirir; yayınlanmış sitede bir hak harcanır, hak yoksa destek yönlendirmesiyle reddedilir.</summary>
    public Result ChangeSlug(string slug, DateTime utcNow)
    {
        if (ClinicSiteSlug.Check(slug) != ClinicSiteSlugCheck.Valid)
            throw new ArgumentException("Adres geçersiz.", nameof(slug));

        if (IsPublished)
        {
            if (AddressChangesRemaining == 0)
            {
                return Result.Failure(new Error(
                    AddressChangeLimitReachedCode,
                    "Adres değiştirme hakkınız doldu. Adresi yeniden değiştirmek için destekle iletişime geçin.",
                    new Dictionary<string, object?> { ["addressChangesRemaining"] = 0 }));
            }

            AddressChangesUsed++;
        }

        Slug = slug;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Destek ek adres değiştirme hakkı tanır (platform yöneticisi ucu).</summary>
    public void GrantAddressChanges(int count, DateTime utcNow)
    {
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count));

        AddressChangesGranted += count;
        UpdatedAtUtc = utcNow;
    }

    public void Close(DateTime utcNow)
    {
        IsTemporarilyClosed = true;
        UpdatedAtUtc = utcNow;
    }

    public void Reopen(DateTime utcNow)
    {
        IsTemporarilyClosed = false;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>İstemcinin gördüğü sürüm: kalıcı yazma yalnız veritabanındaki sürüm bu değere eşitse gerçekleşir.</summary>
    public void SetExpectedRowVersion(byte[] expectedRowVersion)
    {
        if (expectedRowVersion is null || expectedRowVersion.Length == 0)
            throw new ArgumentException("RowVersion geçersiz.", nameof(expectedRowVersion));

        RowVersion = expectedRowVersion;
    }
}
