using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Prescriptions.Access;
using Backend.Veteriner.Application.Prescriptions.Items;
using Backend.Veteriner.Application.Examinations.Access;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Application.Treatments.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Treatments;
using Mediator;

namespace Backend.Veteriner.Application.Prescriptions.Commands.Create;

public sealed class CreatePrescriptionCommandHandler : IRequestHandler<CreatePrescriptionCommand, Result<Guid>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IReadRepository<Treatment> _treatments;
    private readonly IReadRepository<Product> _products;
    private readonly IRepository<Prescription> _prescriptionsWrite;
    private readonly IClientContext _clientContext;
    private readonly TimeProvider _timeProvider;

    public CreatePrescriptionCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Tenant> tenants,
        IReadRepository<Clinic> clinics,
        IReadRepository<Pet> pets,
        IReadRepository<Examination> examinations,
        IReadRepository<Treatment> treatments,
        IReadRepository<Product> products,
        IRepository<Prescription> prescriptionsWrite,
        IClientContext clientContext,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _tenants = tenants;
        _clinics = clinics;
        _pets = pets;
        _examinations = examinations;
        _treatments = treatments;
        _products = products;
        _prescriptionsWrite = prescriptionsWrite;
        _clientContext = clientContext;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<Guid>> Handle(CreatePrescriptionCommand request, CancellationToken ct)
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
                "Pasif kiracı için reçete kaydı oluşturulamaz.");
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
        {
            return Result<Guid>.Failure(ClinicContextRule.Mismatch("Prescriptions"));
        }

        var effectiveClinicId = _clinicContext.ClinicId ?? request.ClinicId;
        if (effectiveClinicId == Guid.Empty)
            return Result<Guid>.Failure("Prescriptions.Validation", "Klinik seçimi zorunludur.");

        var clinicAccess = await PrescriptionClinicWriteScope.EnsureWriteAccessAsync(
            _clinicScopeResolver, tenantId, effectiveClinicId, ct);
        if (!clinicAccess.IsSuccess)
            return Result<Guid>.Failure(clinicAccess.Error);

        var prescribedUtc = PrescribedAtUtcWindow.ToUtc(request.PrescribedAtUtc);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var window = PrescribedAtUtcWindow.Validate(prescribedUtc, utcNow);
        if (!window.IsSuccess)
            return Result<Guid>.Failure(window.Error);

        var followCheck = PrescribedAtUtcWindow.ValidateFollowUpNotBeforePrescription(
            prescribedUtc,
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

        if (request.ExaminationId is { } examId)
        {
            var exam = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, examId), ct);
            if (exam is null)
            {
                return Result<Guid>.Failure(
                    "Examinations.NotFound",
                    "Muayene bulunamadı veya kiracıya ait değil.");
            }

            if (exam.ClinicId != effectiveClinicId)
            {
                return Result<Guid>.Failure(
                    "Prescriptions.ExaminationClinicMismatch",
                    "Seçilen muayene bu kliniğe ait değil.");
            }

            if (exam.PetId != request.PetId)
            {
                return Result<Guid>.Failure(
                    "Prescriptions.ExaminationPetMismatch",
                    "Seçilen muayene bu hastaya ait değil.");
            }
        }

        Guid? linkedTreatmentExaminationId = null;
        if (request.TreatmentId is { } treatmentId)
        {
            var treatment = await _treatments.FirstOrDefaultAsync(new TreatmentByIdSpec(tenantId, treatmentId), ct);
            linkedTreatmentExaminationId = treatment?.ExaminationId;
            if (treatment is null)
            {
                return Result<Guid>.Failure(
                    "Treatments.NotFound",
                    "Tedavi kaydı bulunamadı.");
            }

            var acceptsLink = treatment.EnsureAcceptsLinkedRecords();
            if (!acceptsLink.IsSuccess)
                return Result<Guid>.Failure(acceptsLink.Error);

            if (treatment.ClinicId != effectiveClinicId)
            {
                return Result<Guid>.Failure(
                    "Prescriptions.TreatmentClinicMismatch",
                    "Seçilen tedavi bu kliniğe ait değil.");
            }

            if (treatment.PetId != request.PetId)
            {
                return Result<Guid>.Failure(
                    "Prescriptions.TreatmentPetMismatch",
                    "Seçilen tedavi bu hastaya ait değil.");
            }

            if (request.ExaminationId is { } prescribedExamId)
            {
                if (!treatment.ExaminationId.HasValue || treatment.ExaminationId.Value != prescribedExamId)
                {
                    return Result<Guid>.Failure(
                        "Prescriptions.ExaminationTreatmentMismatch",
                        "Seçilen tedavi, seçilen muayeneye ait değil.");
                }
            }
        }

        // Kesinleşmiş muayene yeni reçeteyi reddetmez (ADR-013 uyarlaması): gerekçeli sonradan ekleme olarak yazılır.
        var addedAfterFinalization = await ExaminationLinkedRecordLock.AnyFinalizedAsync(
            _examinations, tenantId, [request.ExaminationId, linkedTreatmentExaminationId], ct);

        IReadOnlyList<PrescriptionItemDraft>? itemDrafts = null;
        if (request.Items is { Count: > 0 } itemRequests)
        {
            var resolved = await PrescriptionItemResolver.ResolveAsync(_products, tenantId, itemRequests, ct);
            if (!resolved.IsSuccess)
                return Result<Guid>.Failure(resolved.Error);

            itemDrafts = resolved.Value!;
        }

        var prescription = new Prescription(
            tenantId,
            effectiveClinicId,
            request.PetId,
            request.ExaminationId,
            request.TreatmentId,
            prescribedUtc,
            request.Title,
            request.Content,
            request.Notes,
            request.FollowUpDateUtc,
            utcNow,
            prescribedByUserId: _clientContext.UserId);

        if (addedAfterFinalization)
        {
            var late = prescription.MarkAddedAfterFinalization(request.LateEntryReason);
            if (!late.IsSuccess)
                return Result<Guid>.Failure(late.Error);
        }

        if (itemDrafts is not null)
        {
            var itemsResult = prescription.ReplaceItems(itemDrafts);
            if (!itemsResult.IsSuccess)
                return Result<Guid>.Failure(itemsResult.Error);
        }

        await _prescriptionsWrite.AddAsync(prescription, ct);
        await _prescriptionsWrite.SaveChangesAsync(ct);
        return Result<Guid>.Success(prescription.Id);
    }
}
