using Ardalis.Specification;
using Backend.Veteriner.Application.Administrations.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.StockBatches.Specs;
using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Vaccinations;
using Mediator;

namespace Backend.Veteriner.Application.Vaccinations.Queries.GetCard;

/// <summary>Hasta sahibine verilen aşı kartının verisi (yazdırılabilir çıktı). Kapsam hasta özetiyle aynıdır: aktif klinik ya da erişilen klinikler.</summary>
public sealed record GetPetVaccinationCardQuery(Guid PetId, Guid? ClinicId = null) : IRequest<Result<PetVaccinationCardDto>>;

/// <param name="Applied">Uygulanmış aşılar, en yeni önce.</param>
/// <param name="Upcoming">
/// Vadeli aşılar (<see cref="VaccinationDueRule.IsOpenDue(Guid, VaccinationStatus, DateTime?, DateTime?, IReadOnlySet{Guid})"/>): planlı aşı ya da
/// karşılanmamış sonraki tarih; vadeye göre en erken önce, gecikmişler dahil.
/// </param>
/// <param name="Signatory">En son uygulanan aşıyı yapan hekim; o kayıtta yapan yoksa (eski kayıt) boş, kart imza alanı adsız kalır.</param>
public sealed record PetVaccinationCardDto(
    Guid PetId,
    IReadOnlyList<VaccinationCardItemDto> Applied,
    IReadOnlyList<VaccinationCardItemDto> Upcoming,
    DocumentSignatoryDto? Signatory);

/// <param name="LotNumber">Bağlı uygulamanın (stok düşümü) parti numarası; uygulamasız aşıda boş.</param>
/// <param name="Route">Uygulama yolu (<see cref="AdministrationRoute"/> adı).</param>
public sealed record VaccinationCardItemDto(
    Guid Id,
    string VaccineName,
    DateTime? AppliedAtUtc,
    DateTime? DueAtUtc,
    string? LotNumber,
    string? Route,
    string? Site);

public sealed class GetPetVaccinationCardQueryHandler : IRequestHandler<GetPetVaccinationCardQuery, Result<PetVaccinationCardDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Administration> _administrations;
    private readonly IReadRepository<StockBatch> _batches;
    private readonly IClinicVeterinarianReader _veterinarians;

    public GetPetVaccinationCardQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Pet> pets,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Administration> administrations,
        IReadRepository<StockBatch> batches,
        IClinicVeterinarianReader veterinarians)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _pets = pets;
        _vaccinations = vaccinations;
        _administrations = administrations;
        _batches = batches;
        _veterinarians = veterinarians;
    }

    public async ValueTask<Result<PetVaccinationCardDto>> Handle(GetPetVaccinationCardQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PetVaccinationCardDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.PetId), ct);
        if (pet is null)
            return Result<PetVaccinationCardDto>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        var scopeResult = await _clinicScopeResolver.ResolveAsync(tenantId, request.ClinicId ?? _clinicContext.ClinicId, ct);
        if (!scopeResult.IsSuccess)
            return Result<PetVaccinationCardDto>.Failure(scopeResult.Error);

        var clinicId = scopeResult.Value!.SingleClinicId;
        var accessibleClinicIds = scopeResult.Value.AccessibleClinicIds;

        var rows = await _vaccinations.ListAsync(
            new CardVaccinationsForPetSpec(tenantId, clinicId, request.PetId, accessibleClinicIds), ct);
        var fulfilled = await _vaccinations.FulfilledNextDueIdsAsync(
            tenantId, clinicId, accessibleClinicIds, null, null, ct, petIds: [request.PetId]);

        var applied = rows
            .Where(v => v.Status == VaccinationStatus.Applied && v.AppliedAtUtc != null)
            .OrderByDescending(v => v.AppliedAtUtc)
            .ThenByDescending(v => v.Id)
            .ToList();
        var upcoming = rows
            .Where(v => v.DueAtUtc != null && VaccinationDueRule.IsOpenDue(v.Id, v.Status, v.AppliedAtUtc, v.DueAtUtc, fulfilled))
            .OrderBy(v => v.DueAtUtc)
            .ThenBy(v => v.VaccineName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var lots = await LotNumbersAsync(tenantId, applied.Select(v => v.Id).ToList(), ct);
        var signatory = applied.Count == 0 ? null : await _veterinarians.GetSignatoryAsync(applied[0].AdministeredByUserId, ct);

        return Result<PetVaccinationCardDto>.Success(new PetVaccinationCardDto(
            request.PetId,
            applied.Select(v => ToItem(v, lots.GetValueOrDefault(v.Id))).ToList(),
            upcoming.Select(v => ToItem(v, null)).ToList(),
            signatory));
    }

    private async Task<IReadOnlyDictionary<Guid, string>> LotNumbersAsync(Guid tenantId, IReadOnlyCollection<Guid> vaccinationIds, CancellationToken ct)
    {
        if (vaccinationIds.Count == 0)
            return new Dictionary<Guid, string>();

        var administrations = (await _administrations.ListAsync(new AdministrationsByVaccinationIdsSpec(tenantId, vaccinationIds), ct))
            .Where(a => a.BatchId != null)
            .ToList();
        if (administrations.Count == 0)
            return new Dictionary<Guid, string>();

        var batches = await _batches.ListAsync(
            new StockBatchesByIdsSpec(tenantId, administrations.Select(a => a.BatchId!.Value).Distinct().ToList()), ct);
        var lotByBatch = batches
            .Where(b => !string.IsNullOrWhiteSpace(b.LotNumber))
            .ToDictionary(b => b.Id, b => b.LotNumber!);

        var result = new Dictionary<Guid, string>();
        foreach (var a in administrations)
        {
            if (lotByBatch.TryGetValue(a.BatchId!.Value, out var lot))
                result[a.VaccinationId!.Value] = lot;
        }

        return result;
    }

    private static VaccinationCardItemDto ToItem(Vaccination v, string? lotNumber)
        => new(v.Id, v.VaccineName, v.AppliedAtUtc, v.DueAtUtc, lotNumber, v.Route?.ToString(), v.Site);
}

/// <summary>Kartta görünebilecek aşılar: hastanın iptal edilmemiş bütün aşı kayıtları (kapsamdaki kliniklerde).</summary>
public sealed class CardVaccinationsForPetSpec : Specification<Vaccination>
{
    public CardVaccinationsForPetSpec(Guid tenantId, Guid? clinicId, Guid petId, IReadOnlyCollection<Guid>? accessibleClinicIds)
    {
        Query.Where(v => v.TenantId == tenantId && v.PetId == petId && v.Status != VaccinationStatus.Cancelled);
        Query.ApplyClinicScope(clinicId, accessibleClinicIds);
        Query.AsNoTracking();
    }
}
