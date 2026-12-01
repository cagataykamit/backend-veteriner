using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.ClinicSites;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Tenants;

/// <summary>
/// Deneme kullanım kotası (TRIAL-006): deneme kiracısında toplam müşteri, hasta ve dosya depolama tavanı. Kayıt oluşturan
/// komutlar yazmadan önce çağırır; ücretli kiracıda sorgu yapmadan başarı döner. Tavanlar <see cref="TrialLimits"/> içindedir.
/// Eşzamanlı iki istek tavanı bir kayıt aşabilir (kilitsiz sayım; kötüye kullanım sınırı için yeterli, bilinçli seçim).
/// İçe aktarmanın açtığı müşteri ve hasta kotaya bakmaz (<c>fromImport</c>; kullanıcı kararı 2026-11-30, ADR-001 eki): klinik eski verisini
/// denemede tam taşır; elle açılan yeni kayıt kotada kalır. Kural yalnız burada yaşar.
/// </summary>
public interface ITrialQuotaGuard
{
    /// <param name="fromImport">İçe aktarmanın açtığı kayıt: kota uygulanmaz.</param>
    Task<Result> EnsureCanAddClientAsync(Guid tenantId, CancellationToken ct, bool fromImport = false);

    /// <param name="fromImport">İçe aktarmanın açtığı kayıt: kota uygulanmaz.</param>
    Task<Result> EnsureCanAddPetAsync(Guid tenantId, CancellationToken ct, bool fromImport = false);

    /// <summary><paramref name="incomingBytes"/>: yüklenecek dosyanın bildirilen boyutu.</summary>
    Task<Result> EnsureCanStoreAsync(Guid tenantId, long incomingBytes, CancellationToken ct);
}

public sealed class TrialQuotaGuard : ITrialQuotaGuard
{
    private readonly ITrialLimitPolicy _policy;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<StoredFile> _files;
    private readonly IReadRepository<ClinicSiteImage> _siteImages;

    public TrialQuotaGuard(
        ITrialLimitPolicy policy,
        IReadRepository<Client> clients,
        IReadRepository<Pet> pets,
        IReadRepository<StoredFile> files,
        IReadRepository<ClinicSiteImage> siteImages)
    {
        _policy = policy;
        _clients = clients;
        _pets = pets;
        _files = files;
        _siteImages = siteImages;
    }

    public async Task<Result> EnsureCanAddClientAsync(Guid tenantId, CancellationToken ct, bool fromImport = false)
    {
        if (fromImport || !await _policy.IsTrialAsync(tenantId, ct))
            return Result.Success();

        var count = await _clients.CountAsync(new TenantClientsCountSpec(tenantId), ct);
        return count < TrialLimits.MaxClients ? Result.Success() : Result.Failure(TrialLimits.ClientQuotaExceeded());
    }

    public async Task<Result> EnsureCanAddPetAsync(Guid tenantId, CancellationToken ct, bool fromImport = false)
    {
        if (fromImport || !await _policy.IsTrialAsync(tenantId, ct))
            return Result.Success();

        var count = await _pets.CountAsync(new TenantPetsCountSpec(tenantId), ct);
        return count < TrialLimits.MaxPets ? Result.Success() : Result.Failure(TrialLimits.PetQuotaExceeded());
    }

    public async Task<Result> EnsureCanStoreAsync(Guid tenantId, long incomingBytes, CancellationToken ct)
    {
        if (!await _policy.IsTrialAsync(tenantId, ct))
            return Result.Success();

        // Deneme kiracısında dosya sayısı küçüktür (tavan bunu garanti eder); toplam bellekte alınır.
        var sizes = await _files.ListAsync(new TenantStoredFileSizesSpec(tenantId), ct);
        var siteImageSizes = await _siteImages.ListAsync(new TenantSiteImageSizesSpec(tenantId), ct);
        return sizes.Sum() + siteImageSizes.Sum() + Math.Max(0, incomingBytes) <= TrialLimits.MaxStorageBytes
            ? Result.Success()
            : Result.Failure(TrialLimits.StorageQuotaExceeded());
    }

    /// <summary>Kiracının tüm müşterileri (arşivli dahil): kota oluşturulan kayıt sayısını sınırlar.</summary>
    private sealed class TenantClientsCountSpec : Specification<Client>
    {
        public TenantClientsCountSpec(Guid tenantId) => Query.Where(c => c.TenantId == tenantId);
    }

    private sealed class TenantPetsCountSpec : Specification<Pet>
    {
        public TenantPetsCountSpec(Guid tenantId) => Query.Where(p => p.TenantId == tenantId);
    }

    /// <summary>Silinmemiş dosyaların boyutu (yükleniyor durumundakiler 0 sayılır).</summary>
    private sealed class TenantStoredFileSizesSpec : Specification<StoredFile, long>
    {
        public TenantStoredFileSizesSpec(Guid tenantId)
        {
            Query.AsNoTracking();
            Query.Where(f => f.TenantId == tenantId && f.Status != StoredFileStatus.Deleted);
            Query.Select(f => f.SizeBytes);
        }
    }

    /// <summary>Silinmemiş site görsellerinin boyutu: kota kiracının toplam depolamasıdır.</summary>
    private sealed class TenantSiteImageSizesSpec : Specification<ClinicSiteImage, long>
    {
        public TenantSiteImageSizesSpec(Guid tenantId)
        {
            Query.AsNoTracking();
            Query.Where(i => i.TenantId == tenantId && i.DeletedAtUtc == null);
            Query.Select(i => i.SizeBytes);
        }
    }
}
