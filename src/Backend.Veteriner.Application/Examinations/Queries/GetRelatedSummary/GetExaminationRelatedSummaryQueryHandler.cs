using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Charges.Specs;
using Backend.Veteriner.Application.ChargeSuggestions.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Contracts.Dtos;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Pets.Access;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Treatments;
using Backend.Veteriner.Domain.Vaccinations;
using Mediator;

namespace Backend.Veteriner.Application.Examinations.Queries.GetRelatedSummary;

public sealed class GetExaminationRelatedSummaryQueryHandler
    : IRequestHandler<GetExaminationRelatedSummaryQuery, Result<ExaminationRelatedSummaryDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClientContext _clientContext;
    private readonly IUserOperationClaimRepository _userOperationClaims;
    private readonly IUserClinicRepository _userClinics;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Treatment> _treatments;
    private readonly IReadRepository<Prescription> _prescriptions;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IReadRepository<Administration> _administrations;
    private readonly IReadRepository<Product> _products;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<ImagingRecord> _imaging;
    private readonly IReadRepository<Payment> _payments;
    private readonly IReadRepository<ChargeSuggestion> _chargeSuggestions;
    private readonly IReadRepository<Domain.Charges.Charge> _charges;
    private readonly ICurrentUserPermissionChecker _permissionChecker;

    public GetExaminationRelatedSummaryQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClientContext clientContext,
        IUserOperationClaimRepository userOperationClaims,
        IUserClinicRepository userClinics,
        IReadRepository<Examination> examinations,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IReadRepository<Treatment> treatments,
        IReadRepository<Prescription> prescriptions,
        IReadRepository<LabResult> labResults,
        IReadRepository<Hospitalization> hospitalizations,
        IReadRepository<Administration> administrations,
        IReadRepository<Product> products,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<ImagingRecord> imaging,
        IReadRepository<Payment> payments,
        IReadRepository<ChargeSuggestion> chargeSuggestions,
        IReadRepository<Domain.Charges.Charge> charges,
        ICurrentUserPermissionChecker permissionChecker)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clientContext = clientContext;
        _userOperationClaims = userOperationClaims;
        _userClinics = userClinics;
        _examinations = examinations;
        _pets = pets;
        _clients = clients;
        _clinics = clinics;
        _treatments = treatments;
        _prescriptions = prescriptions;
        _labResults = labResults;
        _hospitalizations = hospitalizations;
        _administrations = administrations;
        _products = products;
        _vaccinations = vaccinations;
        _imaging = imaging;
        _payments = payments;
        _chargeSuggestions = chargeSuggestions;
        _charges = charges;
        _permissionChecker = permissionChecker;
    }

    public async ValueTask<Result<ExaminationRelatedSummaryDto>> Handle(
        GetExaminationRelatedSummaryQuery request,
        CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ExaminationRelatedSummaryDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (_clientContext.UserId is not { } userId)
        {
            return Result<ExaminationRelatedSummaryDto>.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı bağlamı yok.");
        }

        var examinationId = request.Id;
        var e = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, examinationId), ct);
        if (e is null)
            return Result<ExaminationRelatedSummaryDto>.Failure("Examinations.NotFound", "Muayene kaydı bulunamadı.");
        if (_clinicContext.ClinicId is { } activeClinicId && e.ClinicId != activeClinicId)
            return Result<ExaminationRelatedSummaryDto>.Failure("Examinations.NotFound", "Muayene kaydı bulunamadı.");

        var operationClaimNames = await _userOperationClaims.GetOperationClaimNamesByUserIdAsync(userId, ct);
        if (!TenantWideClaimNames.IsTenantWide(operationClaimNames))
        {
            if (!await _userClinics.ExistsAsync(userId, e.ClinicId, ct))
            {
                return Result<ExaminationRelatedSummaryDto>.Failure(
                    "Examinations.NotFound",
                    "Muayene kaydı bulunamadı.");
            }
        }

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, e.PetId), ct);
        var petName = pet?.Name ?? string.Empty;
        var clientId = pet?.ClientId ?? Guid.Empty;
        var clientName = string.Empty;
        if (pet is not null)
        {
            var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, pet.ClientId), ct);
            clientName = client?.FullName ?? string.Empty;
        }

        var clinicId = _clinicContext.ClinicId;
        var take = ExaminationRelatedSummaryConstants.RelatedItemsTake;

        var treatments = !CanRead(PetRecordKind.Treatment) ? [] : await _treatments.ListAsync(
            new TreatmentsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var prescriptions = !CanRead(PetRecordKind.Prescription) ? [] : await _prescriptions.ListAsync(
            new PrescriptionsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var labs = !CanRead(PetRecordKind.LabResult) ? [] : await _labResults.ListAsync(
            new LabResultsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var hosp = !CanRead(PetRecordKind.Hospitalization) ? [] : await _hospitalizations.ListAsync(
            new HospitalizationsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var admins = !_permissionChecker.HasPermission(PermissionCatalog.Administrations.Read) ? [] : await _administrations.ListAsync(
            new AdministrationsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var productRows = admins.Count == 0
            ? []
            : await _products.ListAsync(
                new ProductsByIdsSpec(tenantId, admins.Select(a => a.ProductId).Distinct().ToArray()), ct);
        var productById = productRows.ToDictionary(p => p.Id);
        var vaccs = !CanRead(PetRecordKind.Vaccination) ? [] : await _vaccinations.ListAsync(
            new VaccinationsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var images = !CanRead(PetRecordKind.Imaging) ? [] : await _imaging.ListAsync(
            new ImagingForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var pays = !CanRead(PetRecordKind.Payment) ? [] : await _payments.ListAsync(
            new PaymentsForExaminationRelatedSpec(tenantId, clinicId, examinationId, take), ct);
        var canReadCharges = _permissionChecker.HasPermission(PermissionCatalog.Charges.Read);
        int? pendingChargeCount = !canReadCharges ? null : await _chargeSuggestions.CountAsync(
            new PendingChargeSuggestionsForExaminationSpec(tenantId, clinicId, examinationId), ct);
        // Kesinleştirme kontrolü: muayeneye ücret yazıldı mı (ADR-056 K4); bekleyen kalem ayrı sayılır.
        int? chargeCount = !canReadCharges ? null : await _charges.CountAsync(
            new ActiveChargesForExaminationSpec(tenantId, clinicId, examinationId), ct);

        var clinicIds = new HashSet<Guid>();
        foreach (var t in treatments) clinicIds.Add(t.ClinicId);
        foreach (var p in prescriptions) clinicIds.Add(p.ClinicId);
        foreach (var l in labs) clinicIds.Add(l.ClinicId);
        foreach (var h in hosp) clinicIds.Add(h.ClinicId);
        foreach (var a in admins) clinicIds.Add(a.ClinicId);
        foreach (var v in vaccs) clinicIds.Add(v.ClinicId);
        foreach (var img in images) clinicIds.Add(img.ClinicId);
        foreach (var pay in pays) clinicIds.Add(pay.ClinicId);

        var clinicIdArr = clinicIds.ToArray();
        var clinicRows = clinicIdArr.Length == 0
            ? []
            : await _clinics.ListAsync(new ClinicsByTenantIdsSpec(tenantId, clinicIdArr), ct);
        var clinicNameById = clinicRows.ToDictionary(x => x.Id, x => x.Name);

        string ClinicName(Guid id) => clinicNameById.GetValueOrDefault(id, string.Empty);

        var treatmentDtos = treatments
            .Select(t => new ExaminationRelatedTreatmentItemDto(
                t.Id,
                t.TreatmentDateUtc,
                t.ClinicId,
                ClinicName(t.ClinicId),
                t.Title,
                t.IsCancelled,
                t.AddedAfterFinalization,
                t.FollowUpDateUtc))
            .ToList();

        var prescriptionDtos = prescriptions
            .Select(p => new ExaminationRelatedPrescriptionItemDto(
                p.Id,
                p.PrescribedAtUtc,
                p.ClinicId,
                ClinicName(p.ClinicId),
                p.Title,
                p.TreatmentId,
                p.IsCancelled,
                p.AddedAfterFinalization,
                p.FollowUpDateUtc))
            .ToList();

        var labDtos = labs
            .Select(l => new ExaminationRelatedLabResultItemDto(
                l.Id,
                l.ResultDateUtc,
                l.ClinicId,
                ClinicName(l.ClinicId),
                l.TestName,
                l.Status,
                l.RequestedAtUtc,
                l.AwaitingInterpretation,
                l.AddedAfterFinalization))
            .ToList();

        var hospDtos = hosp
            .Select(h => new ExaminationRelatedHospitalizationItemDto(
                h.Id,
                h.AdmittedAtUtc,
                h.ClinicId,
                ClinicName(h.ClinicId),
                h.Reason,
                h.DischargedAtUtc,
                h.IsActive,
                h.IsCancelled))
            .ToList();

        var adminDtos = admins
            .Select(a => new ExaminationRelatedAdministrationItemDto(
                a.Id,
                a.AdministeredAtUtc,
                a.ClinicId,
                ClinicName(a.ClinicId),
                productById.GetValueOrDefault(a.ProductId)?.Name ?? string.Empty,
                productById.GetValueOrDefault(a.ProductId)?.Unit ?? string.Empty,
                a.Quantity,
                a.AddedAfterFinalization,
                a.LateEntryReason))
            .ToList();

        var vaccDtos = vaccs
            .Select(v => new ExaminationRelatedVaccinationItemDto(
                v.Id,
                v.ClinicId,
                ClinicName(v.ClinicId),
                v.VaccineName,
                v.Status,
                v.AppliedAtUtc,
                v.DueAtUtc,
                v.AddedAfterFinalization))
            .ToList();

        var imagingDtos = images
            .Select(i => new ExaminationRelatedImagingItemDto(
                i.Id,
                i.PerformedAtUtc,
                i.ClinicId,
                ClinicName(i.ClinicId),
                i.Modality,
                i.Description,
                i.Status,
                i.AddedAfterExaminationFinalization))
            .ToList();

        var payDtos = pays
            .Select(p => new ExaminationRelatedPaymentItemDto(
                p.Id,
                p.PaidAtUtc,
                p.ClinicId,
                ClinicName(p.ClinicId),
                p.Amount,
                p.Currency,
                p.Method))
            .ToList();

        var dto = new ExaminationRelatedSummaryDto(
            examinationId,
            e.PetId,
            petName,
            clientId,
            clientName,
            treatmentDtos,
            prescriptionDtos,
            labDtos,
            hospDtos,
            adminDtos,
            vaccDtos,
            imagingDtos,
            payDtos,
            pendingChargeCount,
            chargeCount);

        return Result<ExaminationRelatedSummaryDto>.Success(dto);
    }

    private bool CanRead(PetRecordKind kind) => _permissionChecker.CanRead(kind);
}
