using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Treatments.Access;
using Backend.Veteriner.Application.Examinations.Access;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Treatments;
using Mediator;

namespace Backend.Veteriner.Application.Treatments.Commands.Create;

public sealed class CreateTreatmentCommandHandler : IRequestHandler<CreateTreatmentCommand, Result<Guid>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IRepository<Treatment> _treatmentsWrite;
    private readonly IReadRepository<Product> _products;
    private readonly IRepository<ChargeSuggestion> _chargeSuggestions;
    private readonly TimeProvider _timeProvider;

    public CreateTreatmentCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Tenant> tenants,
        IReadRepository<Clinic> clinics,
        IReadRepository<Pet> pets,
        IReadRepository<Examination> examinations,
        IRepository<Treatment> treatmentsWrite,
        IReadRepository<Product> products,
        IRepository<ChargeSuggestion> chargeSuggestions,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _tenants = tenants;
        _clinics = clinics;
        _pets = pets;
        _examinations = examinations;
        _treatmentsWrite = treatmentsWrite;
        _products = products;
        _chargeSuggestions = chargeSuggestions;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<Guid>> Handle(CreateTreatmentCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<Guid>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result<Guid>.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        if (!tenant.IsActive)
        {
            return Result<Guid>.Failure(
                "Tenants.TenantInactive",
                "Pasif kiracı için tedavi kaydı oluşturulamaz.");
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<Guid>.Failure(ClinicContextRule.Mismatch("Treatments"));
        }

        var effectiveClinicId = _clinicContext.ClinicId ?? request.ClinicId;
        if (effectiveClinicId == Guid.Empty)
            return Result<Guid>.Failure("Treatments.Validation", "Klinik seçimi zorunludur.");

        var clinicAccess = await TreatmentClinicWriteScope.EnsureWriteAccessAsync(
            _clinicScopeResolver, tenantId, effectiveClinicId, ct);
        if (!clinicAccess.IsSuccess)
            return Result<Guid>.Failure(clinicAccess.Error);

        var treatmentUtc = TreatmentDateUtcWindow.ToUtc(request.TreatmentDateUtc);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var window = TreatmentDateUtcWindow.Validate(treatmentUtc, utcNow);
        if (!window.IsSuccess)
            return Result<Guid>.Failure(window.Error);

        var followCheck = TreatmentDateUtcWindow.ValidateFollowUpNotBeforeTreatment(
            treatmentUtc,
            request.FollowUpDateUtc);
        if (!followCheck.IsSuccess)
            return Result<Guid>.Failure(followCheck.Error);

        var clinic = await _clinics.FirstOrDefaultAsync(
            new ClinicByIdSpec(tenantId, effectiveClinicId), ct);
        if (clinic is null)
            return Result<Guid>.Failure("Clinics.NotFound", "Klinik bulunamadı veya kiracıya ait değil.");

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.PetId), ct);
        if (pet is null)
            return Result<Guid>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        Guid? visitId = null;
        if (request.ExaminationId is { } eid)
        {
            var exam = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, eid), ct);
            if (exam is null)
            {
                return Result<Guid>.Failure(
                    "Examinations.NotFound",
                    "Muayene bulunamadı veya kiracıya ait değil.");
            }

            if (exam.ClinicId != effectiveClinicId)
            {
                return Result<Guid>.Failure(
                    "Treatments.ExaminationClinicMismatch",
                    "Seçilen muayene bu kliniğe ait değil.");
            }

            if (exam.PetId != request.PetId)
            {
                return Result<Guid>.Failure(
                    "Treatments.ExaminationPetMismatch",
                    "Seçilen muayene bu hastaya ait değil.");
            }

            visitId = exam.VisitId;
        }

        Product? service = null;
        if (request.ServiceProductId is { } serviceId)
        {
            service = await _products.FirstOrDefaultAsync(new ProductByIdSpec(tenantId, serviceId), ct);
            if (service is null)
                return Result<Guid>.Failure("Products.NotFound", "Hizmet bulunamadı veya kiracıya ait değil.");
        }

        // Kesinleşmiş muayene yeni tedaviyi reddetmez (ADR-043 AK-6): gerekçeli sonradan ekleme olarak yazılır.
        var addedAfterFinalization = await ExaminationLinkedRecordLock.AnyFinalizedAsync(
            _examinations, tenantId, [request.ExaminationId], ct);

        var treatment = new Treatment(
            tenantId,
            effectiveClinicId,
            request.PetId,
            request.ExaminationId,
            treatmentUtc,
            string.IsNullOrWhiteSpace(request.Title) && service is not null ? service.Name : request.Title!,
            request.Description,
            request.Notes,
            request.FollowUpDateUtc,
            utcNow);

        if (addedAfterFinalization)
        {
            var late = treatment.MarkAddedAfterFinalization(request.LateEntryReason);
            if (!late.IsSuccess)
                return Result<Guid>.Failure(late.Error);
        }

        if (service is not null)
        {
            var linked = treatment.LinkService(service, request.ServiceQuantity ?? 1m);
            if (!linked.IsSuccess)
                return Result<Guid>.Failure(linked.Error);
        }

        await _treatmentsWrite.AddAsync(treatment, ct);

        // Fiyatlı hizmet "ücret bekliyor" kalemi doğurur (ADR-018, ADR-055 K3); tedaviyle aynı SaveChanges'te yazılır.
        if (service is not null && ChargeSuggestion.IsChargeable(service))
        {
            var suggestion = ChargeSuggestion.ForTreatment(treatment, service, visitId);
            if (!suggestion.IsSuccess)
                return Result<Guid>.Failure(suggestion.Error);

            await _chargeSuggestions.AddAsync(suggestion.Value!, ct);
        }

        await _treatmentsWrite.SaveChangesAsync(ct);
        return Result<Guid>.Success(treatment.Id);
    }
}
