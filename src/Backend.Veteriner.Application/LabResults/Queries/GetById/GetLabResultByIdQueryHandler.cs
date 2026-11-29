using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations;
using Backend.Veteriner.Application.LabResults.Contracts.Dtos;
using Backend.Veteriner.Application.LabResults.Lines;
using Backend.Veteriner.Application.LabResults.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.LabResults.Queries.GetById;

public sealed class GetLabResultByIdQueryHandler
    : IRequestHandler<GetLabResultByIdQuery, Result<LabResultDetailDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IUserOperationClaimRepository _userOperationClaims;
    private readonly IUserClinicRepository _userClinics;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;

    public GetLabResultByIdQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IUserOperationClaimRepository userOperationClaims,
        IUserClinicRepository userClinics,
        IReadRepository<LabResult> labResults,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _userOperationClaims = userOperationClaims;
        _userClinics = userClinics;
        _labResults = labResults;
        _pets = pets;
        _clients = clients;
    }

    public async ValueTask<Result<LabResultDetailDto>> Handle(GetLabResultByIdQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<LabResultDetailDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
        {
            return Result<LabResultDetailDto>.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı bağlamı yok.");
        }

        var row = await _labResults.FirstOrDefaultAsync(
            new LabResultByIdSpec(tenantId, request.Id), ct);
        if (row is null)
            return Result<LabResultDetailDto>.Failure("LabResults.NotFound", "Laboratuvar sonucu bulunamadı.");
        if (_clinicContext.ClinicId is { } clinicId && row.ClinicId != clinicId)
            return Result<LabResultDetailDto>.Failure("LabResults.NotFound", "Laboratuvar sonucu bulunamadı.");

        var operationClaimNames = await _userOperationClaims.GetOperationClaimNamesByUserIdAsync(userId, ct);
        if (!TenantWideClaimNames.IsTenantWide(operationClaimNames))
        {
            if (!await _userClinics.ExistsAsync(userId, row.ClinicId, ct))
            {
                return Result<LabResultDetailDto>.Failure(
                    "LabResults.NotFound",
                    "Laboratuvar sonucu bulunamadı.");
            }
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, row.PetId), ct);
        var petName = pet?.Name ?? string.Empty;
        var clientId = pet?.ClientId ?? Guid.Empty;

        var client = clientId != Guid.Empty
            ? await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, clientId), ct)
            : null;
        var clientName = client?.FullName ?? string.Empty;

        var dto = new LabResultDetailDto(
            row.Id,
            row.TenantId,
            row.ClinicId,
            row.PetId,
            petName,
            clientId,
            clientName,
            row.ExaminationId,
            row.ResultDateUtc,
            row.TestName,
            row.ResultText,
            row.Interpretation,
            row.Notes,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.Status,
            row.RequestedAtUtc,
            row.RequestedByUserId,
            row.VisitId,
            row.AwaitingInterpretation,
            row.CancelledAtUtc,
            row.CancelledByUserId,
            row.CancelReason,
            ExaminationRowVersion.Encode(row.RowVersion),
            row.AddedAfterFinalization,
            await BuildLinesAsync(tenantId, row, ct),
            row.LabTestDefinitionId);

        return Result<LabResultDetailDto>.Success(dto);
    }

    /// <summary>Satırlar ve aynı klinikte aynı hastanın bir önceki karşılaştırılabilir değeri (REF-001 Dilim 3).</summary>
    private async Task<IReadOnlyList<LabResultLineDto>> BuildLinesAsync(Guid tenantId, LabResult row, CancellationToken ct)
    {
        if (row.Lines.Count == 0)
            return [];

        IReadOnlyList<LabResult> prior = row.ResultDateUtc is { } resultDate
            ? await _labResults.ListAsync(
                new LabResultsWithParameterLinesSpec(
                    tenantId,
                    row.PetId,
                    row.ClinicId,
                    null,
                    row.Lines.Select(l => l.ParameterKey).ToList(),
                    (resultDate, row.CreatedAtUtc)),
                ct)
            : [];

        return LabResultLineComparison.Build(row.Lines, prior);
    }
}
