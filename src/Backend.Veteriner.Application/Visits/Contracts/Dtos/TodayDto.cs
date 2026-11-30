using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Pets.Contracts.Dtos;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Visits;

namespace Backend.Veteriner.Application.Visits.Contracts.Dtos;

/// <summary>
/// Ödeme göstergesi yalnızca alınan tahsilatın varlığını söyler; borç/bakiye bilgisi yoktur (temel finans sonrası).
/// Bakım durumunu hiçbir koşulda etkilemez.
/// </summary>
public enum TodayPaymentIndicator
{
    NoPaymentRecorded = 0,
    PaymentRecorded = 1
}

/// <summary>
/// Bugün satırı: tek hasta gelişi veya (Visit'i olmayan) planlı randevu. Randevulu Visit tek satırdır.
/// Planlı satırda <see cref="VisitId"/> ve <see cref="CareStatus"/> null'dır.
/// Tutar ve açık iş alanları (ziyaret ve müşteri bazında) handler tarafından doldurulur; <c>Charges.Read</c> yoksa hepsi null, ziyaretsiz satırda yalnızca müşteri tutarı dolu.
/// <see cref="PendingChargeCount"/>: ziyarete bağlı "ücret bekliyor" kalemi sayısı (ADR-018); tutar alanlarıyla aynı kural.
/// <see cref="IsVoided"/> yalnızca yanlış işaretlenenler görünümünde (<c>voided=true</c>) doludur.
/// </summary>
public sealed record TodayItemDto(
    Guid? VisitId,
    Guid? AppointmentId,
    Guid PetId,
    string PetName,
    string? SpeciesName,
    Guid ClientId,
    string ClientName,
    string? ClientPhone,
    DateTime? ScheduledAtUtc,
    DateTime? ArrivedAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] VisitCareStatus? CareStatus,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AppointmentStatus? AppointmentStatus,
    Guid? ResponsibleVeterinarianUserId,
    string? ResponsibleVeterinarianName,
    bool IsCarriedOver,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] TodayPaymentIndicator PaymentIndicator,
    bool HasActiveHospitalization,
    bool IsVoided,
    string? VoidReason,
    bool IsUrgent,
    PetAlertsDto PetAlerts,
    decimal? ChargedAmount = null,
    decimal? AllocatedAmount = null,
    decimal? OutstandingAmount = null,
    decimal? ClientOutstandingAmount = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] VisitChargeIndicator? ChargeIndicator = null,
    int? ChargeableWorkCount = null,
    int? AwaitingLabCount = null,
    int? PendingChargeCount = null)
{
    /// <summary>Randevu nedeni (APPT-005); randevusuz satırda veya nedensiz randevuda null. Geliş nedenine varsayılan önerilir.</summary>
    public string? AppointmentReasonName { get; init; }

    /// <summary>Randevu notu (çoğu zaman şikâyet; süreç denetimi 9). "Geldi"de geliş nedenine nedenle birlikte önerilir; randevusuz satırda null.</summary>
    public string? AppointmentNotes { get; init; }

    /// <summary>Geliş hazırlığı (CHECKIN-001): resepsiyonun yazdığı geliş nedeni; planlı satırda null.</summary>
    public string? ArrivalReason { get; init; }

    /// <summary>Geliş hazırlığı (CHECKIN-002/003): hazırlanan şablon/paket; ad şablon pasifleşse de döner.</summary>
    public Guid? PreparedExaminationTemplateId { get; init; }

    public string? PreparedExaminationTemplateName { get; init; }

    /// <summary>Sahip hatırlatma bağlantısıyla geleceğini onayladı (TIER-019); randevusuz satırda null. Durumu değiştirmez.</summary>
    public DateTime? OwnerConfirmedAtUtc { get; init; }

    /// <summary>
    /// Gelişe bağlı en son muayene (yoksa null); "Muayene aç" yeni muayene yerine bunu açar (2026-11-19). <c>Examinations.Read</c>
    /// yoksa null.
    /// </summary>
    public Guid? LatestExaminationId { get; init; }
}

public sealed record TodayHospitalizationDto(
    Guid HospitalizationId,
    Guid PetId,
    string PetName,
    string ClientName,
    DateTime AdmittedAtUtc,
    DateTime? PlannedDischargeAtUtc);

/// <param name="CancelledAppointmentCount">
/// Seçili günde planlanmış ve iptal edilmiş randevu (randevu raporunun iptal sayımı; hekim süzgecinden etkilenmez). Liste iptali göstermez;
/// sayaç gün başlığındadır (ADR-052). <c>Appointments.Read</c> yoksa ya da iptal edilen gelişler görünümünde null.
/// </param>
public sealed record TodayDto(
    DateOnly Date,
    Guid ClinicId,
    DateTime GeneratedAtUtc,
    IReadOnlyList<TodayItemDto> Items,
    IReadOnlyList<TodayHospitalizationDto> ActiveHospitalizations,
    OpenItemsSummaryDto? OpenItems = null,
    int? CancelledAppointmentCount = null);
