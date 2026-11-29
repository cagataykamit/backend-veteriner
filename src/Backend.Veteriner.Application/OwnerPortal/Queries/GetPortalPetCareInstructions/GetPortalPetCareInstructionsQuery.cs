using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Domain.CareInstructions;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.OwnerPortal.Queries.GetPortalPetCareInstructions;

/// <param name="HospitalizationAdmittedAtUtc">Talimat bir yatışa bağlıysa yatış dönemi (taburcu talimatı); değilse boş.</param>
public sealed record PortalCareInstructionDto(
    Guid Id,
    string Text,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    DateTime? HospitalizationAdmittedAtUtc,
    DateTime? HospitalizationDischargedAtUtc);

/// <summary>
/// GET /api/portal/v1/links/{linkId}/pets/{petId}/care-instructions: hayvanın bakım ve taburcu talimatları, en yeni önce, en çok
/// <see cref="Take"/> (süreç denetimi bulgu 41; docs/PORTAL_API_CONTRACT.md §6.4). İptal edilmiş yatışın talimatı gösterilmez.
/// </summary>
public sealed record GetPortalPetCareInstructionsQuery(Guid OwnerAccountId, Guid LinkId, Guid PetId)
    : IRequest<Result<IReadOnlyList<PortalCareInstructionDto>>>, IAuditableRequest
{
    public const int Take = 20;

    public string AuditAction => "Portal.Read.CareInstructions";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};PetId={PetId}";
}

public sealed class GetPortalPetCareInstructionsQueryHandler
    : IRequestHandler<GetPortalPetCareInstructionsQuery, Result<IReadOnlyList<PortalCareInstructionDto>>>
{
    private readonly OwnerPortalAccess _access;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<CareInstruction> _instructions;
    private readonly IReadRepository<Hospitalization> _hospitalizations;

    public GetPortalPetCareInstructionsQueryHandler(
        OwnerPortalAccess access,
        IReadRepository<Pet> pets,
        IReadRepository<CareInstruction> instructions,
        IReadRepository<Hospitalization> hospitalizations)
    {
        _access = access;
        _pets = pets;
        _instructions = instructions;
        _hospitalizations = hospitalizations;
    }

    public async ValueTask<Result<IReadOnlyList<PortalCareInstructionDto>>> Handle(GetPortalPetCareInstructionsQuery request, CancellationToken ct)
    {
        var scope = await _access.ResolveLinkAsync(request.OwnerAccountId, request.LinkId, ct);
        if (!scope.IsSuccess)
            return Result<IReadOnlyList<PortalCareInstructionDto>>.Failure(scope.Error);

        var pet = await _pets.FirstOrDefaultAsync(new PortalPetOfClientSpec(scope.Value!.TenantId, scope.Value.ClientId, request.PetId), ct);
        if (pet is null)
            return Result<IReadOnlyList<PortalCareInstructionDto>>.Failure(OwnerPortalErrors.PetNotFound);

        var rows = await _instructions.ListAsync(new PortalCareInstructionsForPetSpec(scope.Value.TenantId, pet.Id), ct);
        var hospitalizationIds = rows.Where(r => r.HospitalizationId is not null).Select(r => r.HospitalizationId!.Value).Distinct().ToArray();
        var hospitalizations = hospitalizationIds.Length == 0
            ? new Dictionary<Guid, Hospitalization>()
            : (await _hospitalizations.ListAsync(new PortalHospitalizationsByIdsSpec(scope.Value.TenantId, hospitalizationIds), ct)).ToDictionary(h => h.Id);

        var items = rows
            .Where(r => r.HospitalizationId is not { } h || (hospitalizations.TryGetValue(h, out var x) && !x.IsCancelled))
            .Take(GetPortalPetCareInstructionsQuery.Take)
            .Select(r =>
            {
                var h = r.HospitalizationId is { } id ? hospitalizations.GetValueOrDefault(id) : null;
                return new PortalCareInstructionDto(r.Id, r.Text, r.CreatedAtUtc, r.UpdatedAtUtc, h?.AdmittedAtUtc, h?.DischargedAtUtc);
            })
            .ToList();
        return Result<IReadOnlyList<PortalCareInstructionDto>>.Success(items);
    }
}

public sealed class PortalCareInstructionsForPetSpec : Specification<CareInstruction>
{
    public PortalCareInstructionsForPetSpec(Guid tenantId, Guid petId)
    {
        Query.AsNoTracking();
        Query.Where(x => x.TenantId == tenantId && x.PetId == petId);
        Query.OrderByDescending(x => x.UpdatedAtUtc ?? x.CreatedAtUtc).ThenByDescending(x => x.Id);
        Query.Take(GetPortalPetCareInstructionsQuery.Take * 2);
    }
}

public sealed class PortalHospitalizationsByIdsSpec : Specification<Hospitalization>
{
    public PortalHospitalizationsByIdsSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        var array = ids.ToArray();
        Query.AsNoTracking();
        Query.Where(h => h.TenantId == tenantId && array.Contains(h.Id));
    }
}
