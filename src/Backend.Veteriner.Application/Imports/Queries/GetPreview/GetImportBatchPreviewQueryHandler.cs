using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Imports.Access;
using Backend.Veteriner.Application.Imports.Commit;
using Backend.Veteriner.Application.Imports.Contracts.Dtos;
using Backend.Veteriner.Application.Imports.Specs;
using Backend.Veteriner.Application.Imports.Validation;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Imports.Queries.GetPreview;

/// <summary>
/// Kuru çalıştırma önizlemesi (IMPORT_API_CONTRACT.md §7.6). Sayaçlar partiden, eşlenemeyen değerler/sorun sayıları
/// saklanan satır sonuçlarından türetilir; hatırlatma etkisi uygulama öncesi normalize satırlardan, sonrası gerçek
/// kayıtlardan (<see cref="ImportReminderImpactReader"/>); engeller ve <c>canCommit</c> <see cref="ImportCommitGate"/>.
/// </summary>
public sealed class GetImportBatchPreviewQueryHandler : IRequestHandler<GetImportBatchPreviewQuery, Result<ImportPreviewDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<ImportBatch> _batches;
    private readonly IReadRepository<ImportBatchRow> _rows;
    private readonly ImportReminderImpactReader _reminderImpact;
    private readonly TimeProvider _timeProvider;

    public GetImportBatchPreviewQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<ImportBatch> batches,
        IReadRepository<ImportBatchRow> rows,
        ImportReminderImpactReader reminderImpact,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _batches = batches;
        _rows = rows;
        _reminderImpact = reminderImpact;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ImportPreviewDto>> Handle(GetImportBatchPreviewQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ImportPreviewDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var batch = await _batches.FirstOrDefaultAsync(new ImportBatchByIdSpec(tenantId, request.Id), ct);
        if (batch is null || !await ImportBatchVisibility.IsVisibleAsync(batch, _clinicContext, _clinicScopeResolver, ct))
            return Result<ImportPreviewDto>.Failure(ImportBatchVisibility.NotFound());

        if (!batch.HasValidationResult)
        {
            return Result<ImportPreviewDto>.Failure(
                "Imports.InvalidState",
                $"Parti '{batch.Status}' durumundayken önizleme yok; önce doğrulayın.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var summary = batch.ToDto(now).Summary;

        // Uygulama başladıysa etki gerçek kayıtlardan (satır verisi temizlenmiş olsa da) hesaplanır.
        var impact = await _reminderImpact.ReadAsync(batch, now, ct);

        if (batch.PayloadPurgedAtUtc is not null)
        {
            return Result<ImportPreviewDto>.Success(new ImportPreviewDto(
                batch.ValidationId, batch.Status, summary, [], impact,
                [], false, ImportCommitGate.FileBlockers(batch), PayloadPurged: true, NotImportedReasons: [], PetCandidates: [], PetRows: []));
        }

        var issueRows = await _rows.ListAsync(new ImportIssueRowsSpec(batch.Id), ct);
        var (unmapped, issueCounts) = ImportPreviewAggregator.AggregateIssues(issueRows.Select(r => r.IssuesJson));
        var reasons = ImportPreviewAggregator.NotImportedReasons(issueRows.Select(r => (r.Table, r.Status, r.IssuesJson)));
        var blockers = ImportCommitGate.Blockers(batch, unmapped);
        var canCommit = ImportCommitGate.CanCommit(batch, blockers);
        var (candidates, petRows) = await AmbiguousPetsAsync(batch.Id, unmapped, ct);
        var balanceRows = issueCounts.Any(c => c.Code == ImportRules.BalanceDifference.Code)
            ? await _rows.ListAsync(new ImportBalanceDifferenceRowsSpec(batch.Id), ct)
            : [];

        return Result<ImportPreviewDto>.Success(new ImportPreviewDto(
            batch.ValidationId, batch.Status, summary, unmapped, impact, issueCounts, canCommit, blockers, PayloadPurged: false,
            NotImportedReasons: reasons, PetCandidates: candidates, PetRows: petRows)
        {
            Overlap = ImportPreviewAggregator.Overlap(batch.CountsOf, reasons, issueCounts),
            BalanceDifferences = ImportPreviewAggregator.BalanceDifferences(balanceRows.Select(r => (r.RowNumber, r.NormalizedJson))),
            OpeningBalances = ImportPreviewAggregator.OpeningBalances(
                (await _rows.ListAsync(new ImportOpeningBalanceRowsSpec(batch.Id), ct)).Select(r => r.NormalizedJson)),
        });
    }

    /// <summary>Belirsiz hasta gruplarının adayları ve kayıtları; grup yoksa satırlar okunmaz.</summary>
    private async Task<(IReadOnlyList<ImportPetCandidateDto> Candidates, IReadOnlyList<ImportPetRowDto> Rows)> AmbiguousPetsAsync(
        Guid batchId, IReadOnlyList<ImportUnmappedValueDto> unmapped, CancellationToken ct)
    {
        var references = unmapped
            .Where(u => u.Kind == ImportPreviewAggregator.AmbiguousPetKind)
            .Select(u => u.Source)
            .ToHashSet(StringComparer.Ordinal);
        if (references.Count == 0)
            return ([], []);

        var petNos = references.SelectMany(Mapping.ImportPetChoice.CandidatesOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pets = await _rows.ListAsync(new ImportTableSourceRowsSpec(batchId, ImportTable.Pets), ct);
        var rows = await _rows.ListAsync(new ImportAmbiguousPetRowsSpec(batchId), ct);
        return (
            ImportPreviewAggregator.PetCandidates(pets.Select(r => (r.RowNumber, r.SourceJson)), petNos),
            ImportPreviewAggregator.PetRows(rows.Select(r => (r.Table, r.RowNumber, r.SourceJson)), references));
    }
}
