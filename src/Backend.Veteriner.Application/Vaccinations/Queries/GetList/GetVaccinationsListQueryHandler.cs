using Backend.Veteriner.Application.Administrations.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Hbs;
using Backend.Veteriner.Application.Pets.ReadModels;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Vaccinations.Contracts.Dtos;
using Backend.Veteriner.Application.Vaccinations.Specs;
using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Vaccinations;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace Backend.Veteriner.Application.Vaccinations.Queries.GetList;

public sealed class GetVaccinationsListQueryHandler
    : IRequestHandler<GetVaccinationsListQuery, Result<PagedResult<VaccinationListItemDto>>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Administration> _administrations;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IPetReadModelLookupReader _petLookupReader;
    private readonly QueryReadModelsOptions _queryReadModelsOptions;
    private readonly ILogger<GetVaccinationsListQueryHandler> _logger;
    private readonly TimeProvider _timeProvider;

    public GetVaccinationsListQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Administration> administrations,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IPetReadModelLookupReader petLookupReader,
        IOptions<QueryReadModelsOptions> queryReadModelsOptions,
        TimeProvider timeProvider,
        ILogger<GetVaccinationsListQueryHandler>? logger = null)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _vaccinations = vaccinations;
        _administrations = administrations;
        _pets = pets;
        _clients = clients;
        _petLookupReader = petLookupReader;
        _queryReadModelsOptions = queryReadModelsOptions.Value;
        _logger = logger ?? NullLogger<GetVaccinationsListQueryHandler>.Instance;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<PagedResult<VaccinationListItemDto>>> Handle(
        GetVaccinationsListQuery request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PagedResult<VaccinationListItemDto>>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var page = Math.Max(1, request.PageRequest.Page);
        var pageSize = Math.Clamp(request.PageRequest.PageSize, 1, 200);
        var listAsOfUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var totalSw = Stopwatch.StartNew();
        var stepSw = Stopwatch.StartNew();
        var querySteps = 0;
        var slowestStep = string.Empty;
        long slowestMs = 0;

        void MarkStep(string name)
        {
            querySteps++;
            var elapsed = stepSw.ElapsedMilliseconds;
            if (elapsed > slowestMs)
            {
                slowestMs = elapsed;
                slowestStep = name;
            }

            stepSw.Restart();
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<PagedResult<VaccinationListItemDto>>.Failure(ClinicContextRule.Mismatch("Vaccinations"));
        }

        var requestedClinicId = request.ClinicId ?? _clinicContext.ClinicId;

        // Güvenlik: açık bir klinik kapsamı (request.ClinicId veya aktif clinic context) yoksa
        // tüm kiracı aşı kayıtlarını DÖNDÜRME. Tenant-wide kullanıcılar dahil, kapsamsız list/okuma engellenir.
        if (requestedClinicId is null)
        {
            return Result<PagedResult<VaccinationListItemDto>>.Failure(
                "Vaccinations.ClinicScopeRequired",
                "Klinik kapsamı gerekli: aktif klinik bağlamı yok ve clinicId belirtilmedi. Aşılar klinik kapsamı olmadan listelenemez.");
        }

        var scopeResult = await _clinicScopeResolver.ResolveAsync(tenantId, requestedClinicId, ct);
        if (!scopeResult.IsSuccess)
            return Result<PagedResult<VaccinationListItemDto>>.Failure(scopeResult.Error);

        var effectiveClinicId = scopeResult.Value!.SingleClinicId;
        var accessibleClinicIds = scopeResult.Value!.AccessibleClinicIds;

        var clientPetIds = await ClientListPetIds.ResolveAsync(tenantId, request.ClientId, _pets, ct);
        if (clientPetIds is { Length: 0 })
        {
            return Result<PagedResult<VaccinationListItemDto>>.Success(
                PagedResult<VaccinationListItemDto>.Create([], 0, page, pageSize));
        }

        if (clientPetIds is not null)
            MarkStep("clientPetIdsLookup");

        var sort = VaccinationListSort.Catalog.Resolve(request.PageRequest);

        var normalized = ListQueryTextSearch.Normalize(request.PageRequest.Search);
        string? searchPattern = normalized is null ? null : ListQueryTextSearch.BuildContainsLikePattern(normalized);
        Guid[] searchPetIds = [];
        if (searchPattern is not null)
        {
            searchPetIds = await SharedSearchPetIdsLookup.ResolveAsync(
                tenantId,
                searchPattern,
                _queryReadModelsOptions.SharedSearchLookupEnabled,
                _petLookupReader,
                _clients,
                _pets,
                ct);
            MarkStep("searchPetIdsLookup");
        }

        // Gecikmiş liste her zaman, diğer listeler istenirse bakım dışı hayvanları dışlar (ADR-020 S5).
        IReadOnlyCollection<Guid>? notReceivingCarePetIds = null;
        if (request.OnlyOverdue || request.OnlyReceivingCare)
        {
            notReceivingCarePetIds = await _pets.ListAsync(new PetIdsNotReceivingCareSpec(tenantId), ct);
            MarkStep("petsNotReceivingCareLookup");
        }

        // Gecikmiş liste uygulanmış aşının karşılanmamış sonraki tarihini de içerir (VaccinationDueRule).
        IReadOnlyCollection<Guid>? fulfilledNextDueIds = null;
        if (request.OnlyOverdue)
        {
            fulfilledNextDueIds = await _vaccinations.FulfilledNextDueIdsAsync(
                tenantId, effectiveClinicId, accessibleClinicIds, VaccinationDueRule.OverdueWindow(listAsOfUtc, request.OverdueScope), ct);
            MarkStep("fulfilledNextDueLookup");
        }

        var total = await _vaccinations.CountAsync(
            new VaccinationsFilteredCountSpec(
                tenantId,
                effectiveClinicId,
                request.PetId,
                request.Status,
                request.DueFromUtc,
                request.DueToUtc,
                request.AppliedFromUtc,
                request.AppliedToUtc,
                searchPattern,
                searchPetIds,
                accessibleClinicIds,
                request.OnlyOverdue,
                listAsOfUtc,
                request.ExaminationId,
                notReceivingCarePetIds,
                clientPetIds,
                request.DateFromUtc,
                request.DateToUtc,
                request.HbsStatus,
                fulfilledNextDueIds,
                request.OverdueScope),
            ct);
        MarkStep("vaccinationsCount");

        var rows = await _vaccinations.ListAsync(
            new VaccinationsFilteredPagedSpec(
                tenantId,
                effectiveClinicId,
                request.PetId,
                request.Status,
                request.DueFromUtc,
                request.DueToUtc,
                request.AppliedFromUtc,
                request.AppliedToUtc,
                page,
                pageSize,
                searchPattern,
                searchPetIds,
                accessibleClinicIds,
                request.OnlyOverdue,
                listAsOfUtc,
                request.ExaminationId,
                notReceivingCarePetIds,
                clientPetIds,
                request.DateFromUtc,
                request.DateToUtc,
                sort,
                request.HbsStatus,
                fulfilledNextDueIds,
                request.OverdueScope),
            ct);
        MarkStep("vaccinationsPage");

        var petIds = rows.Select(x => x.PetId).Distinct().ToArray();
        var pets = petIds.Length == 0
            ? []
            : await _pets.ListAsync(new PetsByTenantIdsNameClientSpec(tenantId, petIds), ct);
        if (petIds.Length > 0)
            MarkStep("petsLookup");
        var petById = pets.ToDictionary(x => x.Id);

        var clientIds = pets.Select(x => x.ClientId).Distinct().ToArray();
        var clients = clientIds.Length == 0
            ? []
            : await _clients.ListAsync(new ClientsByTenantIdsNameSpec(tenantId, clientIds), ct);
        if (clientIds.Length > 0)
            MarkStep("clientsLookup");
        var clientNameById = clients.ToDictionary(x => x.Id, x => x.FullName);

        var administrationByVaccinationId = rows.Count == 0
            ? []
            : (await _administrations.ListAsync(
                    new AdministrationsByVaccinationIdsSpec(tenantId, rows.Select(x => x.Id).ToArray()), ct))
                .ToDictionary(a => a.VaccinationId!.Value, a => a.Id);
        if (rows.Count > 0)
            MarkStep("administrationsLookup");

        var items = rows
            .Select(v =>
            {
                petById.TryGetValue(v.PetId, out var pet);
                var petName = pet?.Name ?? string.Empty;
                var clientId = pet?.ClientId ?? Guid.Empty;
                var clientName = clientId != Guid.Empty && clientNameById.TryGetValue(clientId, out var cName)
                    ? cName
                    : string.Empty;

                return new VaccinationListItemDto(
                    v.Id,
                    v.VaccineDefinitionId,
                    v.PetId,
                    petName,
                    clientId,
                    clientName,
                    v.ClinicId,
                    v.ExaminationId,
                    v.VaccineName,
                    v.AppliedAtUtc,
                    v.DueAtUtc,
                    v.Status,
                    administrationByVaccinationId.TryGetValue(v.Id, out var administrationId) ? administrationId : null,
                    HbsTracking.IsTracked(v) ? v.HbsStatus : null);
            })
            .ToList();

        _logger.LogInformation(
            "Vaccinations list generated. TenantId={TenantId} ClinicId={ClinicId} Page={Page} PageSize={PageSize} QuerySteps={QuerySteps} SlowestStep={SlowestStep} SlowestStepMs={SlowestStepMs} TotalElapsedMs={TotalElapsedMs}",
            tenantId,
            effectiveClinicId,
            page,
            pageSize,
            querySteps,
            slowestStep,
            slowestMs,
            totalSw.ElapsedMilliseconds);

        return Result<PagedResult<VaccinationListItemDto>>.Success(
            PagedResult<VaccinationListItemDto>.Create(items, total, page, pageSize));
    }
}
