using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.LabResults.Access;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.Visits.Access;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Visits;
using Mediator;

namespace Backend.Veteriner.Application.LabResults.Commands.Create;

public sealed class CreateLabResultCommandHandler : IRequestHandler<CreateLabResultCommand, Result<Guid>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IReadRepository<Visit> _visits;
    private readonly IRepository<LabResult> _labResultsWrite;
    private readonly Catalog.LabTestCatalogService _catalog;
    private readonly TimeProvider _timeProvider;

    public CreateLabResultCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Tenant> tenants,
        IReadRepository<Clinic> clinics,
        IReadRepository<Pet> pets,
        IReadRepository<Examination> examinations,
        IReadRepository<Visit> visits,
        IRepository<LabResult> labResultsWrite,
        TimeProvider timeProvider,
        Catalog.LabTestCatalogService catalog)
    {
        _catalog = catalog;
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _clinicScopeResolver = clinicScopeResolver;
        _tenants = tenants;
        _clinics = clinics;
        _pets = pets;
        _examinations = examinations;
        _visits = visits;
        _labResultsWrite = labResultsWrite;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<Guid>> Handle(CreateLabResultCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<Guid>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
            return Result<Guid>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result<Guid>.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        if (!tenant.IsActive)
        {
            return Result<Guid>.Failure(
                "Tenants.TenantInactive",
                "Pasif kiracı için laboratuvar sonucu kaydı oluşturulamaz.");
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<Guid>.Failure(ClinicContextRule.Mismatch("LabResults"));
        }

        var effectiveClinicId = _clinicContext.ClinicId ?? request.ClinicId;
        if (effectiveClinicId == Guid.Empty)
            return Result<Guid>.Failure("LabResults.Validation", "Klinik seçimi zorunludur.");

        var clinicAccess = await LabResultClinicWriteScope.EnsureWriteAccessAsync(
            _clinicScopeResolver, tenantId, effectiveClinicId, ct);
        if (!clinicAccess.IsSuccess)
            return Result<Guid>.Failure(clinicAccess.Error);

        DateTime? resultUtc = null;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (request.ResultDateUtc is { } resultDate)
        {
            resultUtc = ResultDateUtcWindow.ToUtc(resultDate);
            var window = ResultDateUtcWindow.Validate(resultUtc.Value, utcNow);
            if (!window.IsSuccess)
                return Result<Guid>.Failure(window.Error);
        }

        var clinic = await _clinics.FirstOrDefaultAsync(
            new ClinicByIdSpec(tenantId, effectiveClinicId), ct);
        if (clinic is null)
            return Result<Guid>.Failure("Clinics.NotFound", "Klinik bulunamadı veya kiracıya ait değil.");

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.PetId), ct);
        if (pet is null)
            return Result<Guid>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        Examination? exam = null;
        if (request.ExaminationId is { } examId)
        {
            exam = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, examId), ct);
            if (exam is null)
            {
                return Result<Guid>.Failure(
                    "Examinations.NotFound",
                    "Muayene bulunamadı veya kiracıya ait değil.");
            }

            if (exam.ClinicId != effectiveClinicId)
            {
                return Result<Guid>.Failure(
                    "LabResults.ExaminationClinicMismatch",
                    "Seçilen muayene bu kliniğe ait değil.");
            }

            if (exam.PetId != request.PetId)
            {
                return Result<Guid>.Failure(
                    "LabResults.ExaminationPetMismatch",
                    "Seçilen muayene bu hastaya ait değil.");
            }
        }

        var visit = await LinkedRecordVisitResolver.ResolveAsync(
            _visits, tenantId, effectiveClinicId, request.PetId, exam, request.VisitId, "LabResults", "lab kaydı", ct);
        if (!visit.IsSuccess)
            return Result<Guid>.Failure(visit.Error);

        Domain.LabResults.LabTestDefinition? definition = null;
        if (request.LabTestDefinitionId is { } definitionId)
        {
            var resolved = await _catalog.ResolveForRequestAsync(tenantId, definitionId, ct);
            if (!resolved.IsSuccess)
                return Result<Guid>.Failure(resolved.Error);
            definition = resolved.Value;
        }

        var lines = request.Lines?.Select(l => l.ToDraft()).ToList();
        var resultCheck = LabResult.ValidateResult(resultUtc, request.ResultText, request.Interpretation, lines);
        if (!resultCheck.IsSuccess)
            return Result<Guid>.Failure(resultCheck.Error);

        var entity = new LabResult(
            tenantId,
            effectiveClinicId,
            request.PetId,
            request.ExaminationId,
            visit.Value,
            userId,
            resultUtc,
            string.IsNullOrWhiteSpace(request.TestName) && definition is not null ? definition.Name : request.TestName!,
            request.ResultText,
            request.Interpretation,
            request.Notes,
            utcNow,
            lines);

        // Tanısal kayıt kesinleşmiş muayeneye serbest eklenir; rozet taşır (ADR-043 AK-4, ADR-013 Ek 2).
        if (exam is { IsFinalized: true })
            entity.MarkAddedAfterFinalization();

        // Katalog tanımı ve (fiyatlıysa) lab ücreti kalemi istemle aynı SaveChanges'te (ADR-056 K5).
        if (definition is not null)
        {
            var applied = await _catalog.ApplyOnCreateAsync(entity, definition, ct);
            if (!applied.IsSuccess)
                return Result<Guid>.Failure(applied.Error);
        }

        await _labResultsWrite.AddAsync(entity, ct);
        await _labResultsWrite.SaveChangesAsync(ct);
        return Result<Guid>.Success(entity.Id);
    }
}
