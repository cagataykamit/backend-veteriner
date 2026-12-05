using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Vaccinations;

namespace Backend.Veteriner.Application.Examinations.Contracts.Dtos;

/// <summary>
/// <see cref="PendingChargeCount"/>: muayeneye bağlı "ücret bekliyor" kalemi sayısı (ADR-018); <see cref="ChargeCount"/>: muayeneye bağlı iptal
/// edilmemiş ücret sayısı (ADR-056 K4; ikisi de sıfırsa kesinleştirme "ücret yok" uyarısı verir). <c>Charges.Read</c> yoksa ikisi de <c>null</c>.
/// </summary>
public sealed record ExaminationRelatedSummaryDto(
    Guid ExaminationId,
    Guid PetId,
    string PetName,
    Guid ClientId,
    string ClientName,
    IReadOnlyList<ExaminationRelatedTreatmentItemDto> Treatments,
    IReadOnlyList<ExaminationRelatedPrescriptionItemDto> Prescriptions,
    IReadOnlyList<ExaminationRelatedLabResultItemDto> LabResults,
    IReadOnlyList<ExaminationRelatedHospitalizationItemDto> Hospitalizations,
    IReadOnlyList<ExaminationRelatedAdministrationItemDto> Administrations,
    IReadOnlyList<ExaminationRelatedVaccinationItemDto> Vaccinations,
    IReadOnlyList<ExaminationRelatedImagingItemDto> Imaging,
    IReadOnlyList<ExaminationRelatedPaymentItemDto> Payments,
    int? PendingChargeCount = null,
    int? ChargeCount = null);

public sealed record ExaminationRelatedTreatmentItemDto(
    Guid Id,
    DateTime TreatmentDateUtc,
    Guid ClinicId,
    string ClinicName,
    string Title,
    bool IsCancelled = false,
    bool AddedAfterFinalization = false,
    DateTime? FollowUpDateUtc = null);

public sealed record ExaminationRelatedPrescriptionItemDto(
    Guid Id,
    DateTime PrescribedAtUtc,
    Guid ClinicId,
    string ClinicName,
    string Title,
    Guid? TreatmentId,
    bool IsCancelled = false,
    bool AddedAfterFinalization = false,
    DateTime? FollowUpDateUtc = null);

public sealed record ExaminationRelatedLabResultItemDto(
    Guid Id,
    DateTime? ResultDateUtc,
    Guid ClinicId,
    string ClinicName,
    string TestName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] LabResultStatus Status,
    DateTime RequestedAtUtc,
    bool AwaitingInterpretation,
    bool AddedAfterFinalization = false);

public sealed record ExaminationRelatedHospitalizationItemDto(
    Guid Id,
    DateTime AdmittedAtUtc,
    Guid ClinicId,
    string ClinicName,
    string Reason,
    DateTime? DischargedAtUtc,
    bool IsActive,
    bool IsCancelled = false);

/// <summary>İptal edilmemiş uygulama; <see cref="AddedAfterFinalization"/> "kesinleştirmeden sonra eklendi" rozetidir.</summary>
public sealed record ExaminationRelatedAdministrationItemDto(
    Guid Id,
    DateTime AdministeredAtUtc,
    Guid ClinicId,
    string ClinicName,
    string ProductName,
    string Unit,
    decimal Quantity,
    bool AddedAfterFinalization,
    string? LateEntryReason);

/// <summary>Muayeneye bağlı aşı kaydı (her durum); tarihlerden dolu olan(lar) durumla tutarlıdır.</summary>
public sealed record ExaminationRelatedVaccinationItemDto(
    Guid Id,
    Guid ClinicId,
    string ClinicName,
    string VaccineName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] VaccinationStatus Status,
    DateTime? AppliedAtUtc,
    DateTime? DueAtUtc,
    bool AddedAfterFinalization = false);

public sealed record ExaminationRelatedPaymentItemDto(
    Guid Id,
    DateTime PaidAtUtc,
    Guid ClinicId,
    string ClinicName,
    decimal Amount,
    string Currency,
    PaymentMethod Method);

/// <summary>Muayeneye bağlı görüntüleme kaydı (her durum; iptal <see cref="Status"/> ile ayrılır); <see cref="AddedAfterFinalization"/> "kesinleştirmeden sonra eklendi" rozetidir.</summary>
public sealed record ExaminationRelatedImagingItemDto(
    Guid Id,
    DateTime PerformedAtUtc,
    Guid ClinicId,
    string ClinicName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ImagingModality Modality,
    string? Description,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ImagingRecordStatus Status,
    bool AddedAfterFinalization);
