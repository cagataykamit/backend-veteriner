using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Imports.Access;
using Backend.Veteriner.Application.Imports.Contracts.Dtos;
using Backend.Veteriner.Application.Imports.Reporting;
using Backend.Veteriner.Application.Imports.Specs;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Vaccinations;
using Mediator;

namespace Backend.Veteriner.Application.Imports.Queries.GetOverdueVaccinations;

/// <summary>
/// GET /api/v1/imports/batches/{id}/overdue-vaccinations: "eski programdan gelen gecikmiş aşılar" (ADR-028 eki, 2026-11-30). Partinin
/// oluşturduğu aşılardan bugün gecikmiş olanlar, yaşına bakılmadan (<see cref="VaccinationOverdueScope.All"/>): gecikmiş planlı aşı ve
/// karşılanmamış sonraki doz; vefat eden hastanınki çıkmaz. Klinik bu listeyle sahipleri arar. İndirme audit'e yazılır (satır verisi yok).
/// </summary>
public sealed record GetImportBatchOverdueVaccinationsQuery(Guid Id, string? Format)
    : IRequest<Result<ImportTemplateFileDto>>, IAuditableRequest
{
    public string AuditAction => "ImportBatch.OverdueVaccinations";
    public string? AuditTarget => $"ImportBatchId={Id}; format={Format ?? GetErrors.GetImportBatchErrorsQuery.Xlsx}";
}

public sealed class GetImportBatchOverdueVaccinationsQueryHandler
    : IRequestHandler<GetImportBatchOverdueVaccinationsQuery, Result<ImportTemplateFileDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<ImportBatch> _batches;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly TimeProvider _timeProvider;

    public GetImportBatchOverdueVaccinationsQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<ImportBatch> batches,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _batches = batches;
        _vaccinations = vaccinations;
        _pets = pets;
        _clients = clients;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ImportTemplateFileDto>> Handle(GetImportBatchOverdueVaccinationsQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ImportTemplateFileDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var batch = await _batches.FirstOrDefaultAsync(new ImportBatchByIdSpec(tenantId, request.Id), ct);
        if (batch is null || !await ImportBatchVisibility.IsVisibleAsync(batch, _clinicContext, _clinicScopeResolver, ct))
            return Result<ImportTemplateFileDto>.Failure(ImportBatchVisibility.NotFound());

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var window = VaccinationDueRule.OverdueWindow(nowUtc, VaccinationOverdueScope.All);
        // Karşılanmış sonraki doz yalnız partinin hastalarında aranır (kiracının bütün aşılarını okumamak için).
        var candidates = await _vaccinations.ListAsync(new ImportBatchOverdueVaccinationsSpec(tenantId, batch.Id, window, []), ct);
        var fulfilled = candidates.Count == 0
            ? new HashSet<Guid>() as IReadOnlySet<Guid>
            : await _vaccinations.FulfilledNextDueIdsAsync(
                tenantId, null, null, window.FromUtc, window.BeforeUtc, ct, petIds: candidates.Select(v => v.PetId).Distinct().ToList());
        var overdue = candidates.Where(v => !fulfilled.Contains(v.Id)).ToList();

        var pets = overdue.Count == 0
            ? new Dictionary<Guid, Pet>()
            : (await _pets.ListAsync(new ImportPetsByIdsSpec(tenantId, overdue.Select(v => v.PetId).Distinct().ToList()), ct))
                .ToDictionary(p => p.Id);
        var clients = pets.Count == 0
            ? new Dictionary<Guid, Client>()
            : (await _clients.ListAsync(new ImportClientsByIdsSpec(tenantId, pets.Values.Select(p => p.ClientId).Distinct().ToList()), ct))
                .ToDictionary(c => c.Id);

        var today = OperationDayBounds.ToLocalDate(nowUtc);
        var rows = overdue
            .Where(v => pets.TryGetValue(v.PetId, out var pet) && pet.IsReceivingCare)
            .Select(v =>
            {
                var pet = pets[v.PetId];
                var client = clients.GetValueOrDefault(pet.ClientId);
                var due = OperationDayBounds.ToLocalDate(v.DueAtUtc!.Value);
                return new ImportOverdueVaccinationRow(
                    client?.FullName, client?.Phone, pet.Name, v.VaccineName, due, today.DayNumber - due.DayNumber,
                    v.Status == VaccinationStatus.Scheduled);
            })
            .OrderBy(r => r.ClientName, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"), true))
            .ThenBy(r => r.PetName)
            .ThenBy(r => r.DueOn)
            .ToList();

        return Result<ImportTemplateFileDto>.Success(
            string.Equals(request.Format, GetErrors.GetImportBatchErrorsQuery.Csv, StringComparison.OrdinalIgnoreCase)
                ? new ImportTemplateFileDto(
                    ImportOverdueVaccinationsWriter.BuildCsv(rows), ImportErrorReportWriter.CsvContentType, ImportOverdueVaccinationsWriter.CsvFileName)
                : new ImportTemplateFileDto(
                    ImportOverdueVaccinationsWriter.BuildXlsx(rows), ImportErrorReportWriter.XlsxContentType, ImportOverdueVaccinationsWriter.XlsxFileName));
    }
}

/// <summary>Partinin bugün gecikmiş aşıları (<see cref="VaccinationDueRule.IsOverdue"/>; kural tek yer).</summary>
public sealed class ImportBatchOverdueVaccinationsSpec : Specification<Vaccination>
{
    public ImportBatchOverdueVaccinationsSpec(Guid tenantId, Guid batchId, VaccinationOverdueWindow window, IReadOnlyCollection<Guid> fulfilled)
    {
        Query.AsNoTracking();
        Query.Where(v => v.TenantId == tenantId && v.ImportBatchId == batchId);
        Query.Where(VaccinationDueRule.IsOverdue(window, fulfilled));
    }
}
