using Backend.Veteriner.Application.Appointments;
using Backend.Veteriner.Application.Appointments.Contracts.Dtos;
using Backend.Veteriner.Application.Appointments.ReadModels;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Pets.ReadModels;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace Backend.Veteriner.Application.Appointments.Queries.GetList;

public sealed class GetAppointmentsListQueryHandler
    : IRequestHandler<GetAppointmentsListQuery, Result<PagedResult<AppointmentListItemDto>>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IAppointmentReadModelReader _readModelReader;
    private readonly IPetReadModelLookupReader _petLookupReader;
    private readonly QueryReadModelsOptions _queryReadModelsOptions;
    private readonly IClinicVeterinarianReader _veterinarians;
    private readonly ILogger<GetAppointmentsListQueryHandler> _logger;

    public GetAppointmentsListQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Appointment> appointments,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IAppointmentReadModelReader readModelReader,
        IPetReadModelLookupReader petLookupReader,
        IOptions<QueryReadModelsOptions> queryReadModelsOptions,
        IClinicVeterinarianReader veterinarians,
        ILogger<GetAppointmentsListQueryHandler>? logger = null)
    {
        _veterinarians = veterinarians;
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _appointments = appointments;
        _pets = pets;
        _clients = clients;
        _clinics = clinics;
        _readModelReader = readModelReader;
        _petLookupReader = petLookupReader;
        _queryReadModelsOptions = queryReadModelsOptions.Value;
        _logger = logger ?? NullLogger<GetAppointmentsListQueryHandler>.Instance;
    }

    public async ValueTask<Result<PagedResult<AppointmentListItemDto>>> Handle(
        GetAppointmentsListQuery request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PagedResult<AppointmentListItemDto>>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var page = Math.Max(1, request.PageRequest.Page);
        var pageSize = Math.Clamp(request.PageRequest.PageSize, 1, 200);

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<PagedResult<AppointmentListItemDto>>.Failure(ClinicContextRule.Mismatch("Appointments"));
        }

        var requestedClinicId = request.ClinicId ?? _clinicContext.ClinicId;
        if (requestedClinicId is null)
        {
            return Result<PagedResult<AppointmentListItemDto>>.Failure(
                "Appointments.ClinicScopeRequired",
                "Klinik kapsamı gerekli: aktif klinik bağlamı yok ve clinicId belirtilmedi. Randevular klinik kapsamı olmadan listelenemez.");
        }

        var scopeResult = await _clinicScopeResolver.ResolveAsync(tenantId, requestedClinicId, ct);
        if (!scopeResult.IsSuccess)
            return Result<PagedResult<AppointmentListItemDto>>.Failure(scopeResult.Error);

        var effectiveClinicId = scopeResult.Value!.SingleClinicId ?? requestedClinicId.Value;

        if (_queryReadModelsOptions.AppointmentsEnabled)
        {
            return await HandleFromQueryReadModelAsync(
                request,
                tenantId,
                effectiveClinicId,
                page,
                pageSize,
                ct);
        }

        return await HandleFromCommandDbAsync(
            request,
            tenantId,
            effectiveClinicId,
            page,
            pageSize,
            ct);
    }

    private async Task<Result<PagedResult<AppointmentListItemDto>>> HandleFromQueryReadModelAsync(
        GetAppointmentsListQuery request,
        Guid tenantId,
        Guid clinicId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var normalized = ListQueryTextSearch.Normalize(request.PageRequest.Search);
        string? searchPattern = normalized is null ? null : ListQueryTextSearch.BuildContainsLikePattern(normalized);
        var scheduledAtDescending = AppointmentListSort.ResolveScheduledAtDescending(request.PageRequest);

        var readResult = await _readModelReader.GetListAsync(
            new AppointmentListReadRequest(
                new AppointmentReadScope(tenantId, clinicId),
                request.PetId,
                request.Status,
                request.DateFromUtc,
                request.DateToUtc,
                page,
                pageSize,
                searchPattern,
                scheduledAtDescending,
                request.ClientId),
            ct);

        _logger.LogInformation(
            "Appointments list generated from query read-model. TenantId={TenantId} ClinicId={ClinicId} Page={Page} PageSize={PageSize} TotalItems={TotalItems}",
            tenantId,
            clinicId,
            page,
            pageSize,
            readResult.TotalCount);

        return Result<PagedResult<AppointmentListItemDto>>.Success(
            PagedResult<AppointmentListItemDto>.Create(readResult.Items, readResult.TotalCount, page, pageSize));
    }

    private async Task<Result<PagedResult<AppointmentListItemDto>>> HandleFromCommandDbAsync(
        GetAppointmentsListQuery request,
        Guid tenantId,
        Guid effectiveClinicId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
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

        var clientPetIds = await ClientListPetIds.ResolveAsync(tenantId, request.ClientId, _pets, ct);
        if (clientPetIds is { Length: 0 })
        {
            return Result<PagedResult<AppointmentListItemDto>>.Success(
                PagedResult<AppointmentListItemDto>.Create([], 0, page, pageSize));
        }

        if (clientPetIds is not null)
            MarkStep("clientPetIdsLookup");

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

        var scheduledAtDescending = AppointmentListSort.ResolveScheduledAtDescending(request.PageRequest);

        var total = await _appointments.CountAsync(
            new AppointmentsFilteredCountSpec(
                tenantId,
                effectiveClinicId,
                request.PetId,
                request.Status,
                request.DateFromUtc,
                request.DateToUtc,
                searchPattern,
                searchPetIds,
                clientPetIds),
            ct);
        MarkStep("appointmentsCount");

        var rows = await _appointments.ListAsync(
            new AppointmentsFilteredPagedSpec(
                tenantId,
                effectiveClinicId,
                request.PetId,
                request.Status,
                request.DateFromUtc,
                request.DateToUtc,
                page,
                pageSize,
                searchPattern,
                searchPetIds,
                scheduledAtDescending,
                clientPetIds),
            ct);
        MarkStep("appointmentsPage");

        var petIds = rows.Select(x => x.PetId).Distinct().ToArray();

        var pets = petIds.Length == 0
            ? []
            : await _pets.ListAsync(new PetsByTenantIdsNameClientSpeciesSpec(tenantId, petIds), ct);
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

        Dictionary<Guid, string> clinicNameById;
        if (rows.Count == 0)
        {
            clinicNameById = [];
        }
        else if (rows.All(a => a.ClinicId == effectiveClinicId))
        {
            var scopedClinics = await _clinics.ListAsync(
                new ClinicsByTenantIdsNameSpec(tenantId, new[] { effectiveClinicId }),
                ct);
            MarkStep("clinicsLookup");
            clinicNameById = scopedClinics.ToDictionary(x => x.Id, x => x.Name);
        }
        else
        {
            var distinctClinicIds = rows.Select(x => x.ClinicId).Distinct().ToArray();
            var clinics = distinctClinicIds.Length == 0
                ? []
                : await _clinics.ListAsync(new ClinicsByTenantIdsNameSpec(tenantId, distinctClinicIds), ct);
            if (distinctClinicIds.Length > 0)
                MarkStep("clinicsLookup");
            clinicNameById = clinics.ToDictionary(x => x.Id, x => x.Name);
        }

        var vetIds = rows.Where(a => a.VeterinarianUserId.HasValue).Select(a => a.VeterinarianUserId!.Value).Distinct().ToArray();
        var vetNames = vetIds.Length == 0 ? new Dictionary<Guid, string?>() : await _veterinarians.GetNamesAsync(vetIds, ct);

        var items = rows
            .Select(a =>
            {
                petById.TryGetValue(a.PetId, out var pet);
                var clientId = pet?.ClientId ?? Guid.Empty;
                var clientName = clientId != Guid.Empty && clientNameById.TryGetValue(clientId, out var cName)
                    ? cName
                    : string.Empty;
                var petName = pet?.Name ?? string.Empty;
                var speciesId = pet?.SpeciesId ?? Guid.Empty;
                var speciesName = pet?.SpeciesName ?? string.Empty;
                var clinicName = clinicNameById.TryGetValue(a.ClinicId, out var clName)
                    ? clName
                    : string.Empty;

                return new AppointmentListItemDto(
                    a.Id,
                    a.TenantId,
                    a.ClinicId,
                    clinicName,
                    a.PetId,
                    petName,
                    speciesId,
                    speciesName,
                    a.AppointmentType,
                    clientId,
                    clientName,
                    a.ScheduledAtUtc,
                    a.DurationMinutes,
                    a.ScheduledEndUtc,
                    a.Status,
                    a.Notes,
                    a.VeterinarianUserId,
                    a.VeterinarianUserId is { } vetId ? vetNames.GetValueOrDefault(vetId) : null);
            })
            .ToList();

        _logger.LogInformation(
            "Appointments list generated. TenantId={TenantId} ClinicId={ClinicId} Page={Page} PageSize={PageSize} QuerySteps={QuerySteps} SlowestStep={SlowestStep} SlowestStepMs={SlowestStepMs} TotalElapsedMs={TotalElapsedMs}",
            tenantId,
            effectiveClinicId,
            page,
            pageSize,
            querySteps,
            slowestStep,
            slowestMs,
            totalSw.ElapsedMilliseconds);

        return Result<PagedResult<AppointmentListItemDto>>.Success(
            PagedResult<AppointmentListItemDto>.Create(items, total, page, pageSize));
    }
}
