using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.AppointmentRequests;
using Backend.Veteriner.Domain.Appointments;

namespace Backend.Veteriner.Application.AppointmentRequests;

/// <summary>
/// Online akışta seçilebilen neden (aktif + online'da görünür). <see cref="Id"/> boşsa sistemin "Diğer / emin değilim"
/// seçeneği: not zorunlu (<see cref="RequiresNote"/>; ADR-042 ek md. 1-2).
/// </summary>
public sealed record OnlineBookingReasonDto(Guid? Id, string Name, int DurationMinutes, bool RequiresNote);

/// <summary>
/// Bağlantı/portal talep sayfası: klinik iletişim bilgisi, talep sınırları ve nedenler. <see cref="Branding"/> yalnız kliniğe özel
/// bağlantıda dolar (APPT-022); portal ucunda <c>null</c>.
/// </summary>
public sealed record OnlineBookingPageDto(
    string ClinicName,
    string ClinicCity,
    string? ClinicPhone,
    string? ClinicAddress,
    int MinLeadMinutes,
    int MaxAdvanceDays,
    int MaxPendingRequests,
    IReadOnlyList<OnlineBookingReasonDto> Reasons,
    OnlineBookingBrandingDto? Branding = null);

/// <summary>
/// Bağlantı sayfasının markası, kliniğin yayındaki sitesinden (APPT-022). <see cref="AccentColor"/> <c>#rrggbb</c> ya da boş;
/// <see cref="HasLogo"/> doğruysa logo <c>GET …/booking/{kod}/logo</c> ucundadır. <see cref="LogoDisplay"/> kliniğin sitedeki
/// "Logo görünümü" seçimi (<c>logoVeAd</c> | <c>yalnizLogo</c>); seçim ya da logo yoksa boş, sayfa sitenin oran kuralını uygular.
/// </summary>
public sealed record OnlineBookingBrandingDto(string? AccentColor, bool HasLogo, string? LogoDisplay);

/// <summary>Talep oluşturma yanıtı; talep kesin randevu değildir.</summary>
/// <remarks>Portal ve bağlantı yüzeyinde <c>status</c> metindir (portal sözleşmesi §1, §13.4).</remarks>
public sealed record AppointmentRequestCreatedDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AppointmentRequestStatus Status,
    DateTime RequestedStartUtc);

/// <summary>Portal "taleplerim" satırı.</summary>
public sealed record PortalAppointmentRequestDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AppointmentRequestStatus Status,
    string ReasonName,
    DateTime RequestedStartUtc,
    int DurationMinutes,
    Guid? PetId,
    string? PetName,
    DateTime? ApprovedStartUtc,
    bool WasRescheduled,
    string? RejectionReason,
    DateTime CreatedAtUtc,
    bool CanCancel);

/// <summary>
/// Personel kuyruğu satırı; <see cref="PetName"/> kayıtlı hayvanın adı ya da sahibin yazdığı ad. <see cref="ReasonId"/> boşsa
/// "Diğer / emin değilim" talebi. <see cref="Channel"/> boşsa kaynak bilinmiyor (TIER-016 öncesi talep).
/// </summary>
public sealed record AppointmentRequestListItemDto(
    Guid Id,
    Guid ClinicId,
    AppointmentRequestStatus Status,
    AppointmentRequestSource Source,
    AppointmentRequestChannel? Channel,
    Guid? ReasonId,
    string ReasonName,
    DateTime RequestedStartUtc,
    int DurationMinutes,
    string ContactName,
    string ContactEmail,
    string? ContactPhone,
    Guid? ClientId,
    string? ClientName,
    Guid? PetId,
    string? PetName,
    DateTime CreatedAtUtc,
    Guid? AppointmentId);

/// <summary>Kaynak özeti satırı (TIER-016); <see cref="Channel"/> boşsa "bilinmiyor". <see cref="Approved"/> bugün onaylı olanlar.</summary>
public sealed record AppointmentRequestChannelSummaryRowDto(AppointmentRequestChannel? Channel, int Total, int Approved);

public sealed record AppointmentRequestChannelSummaryDto(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<AppointmentRequestChannelSummaryRowDto> Rows,
    int Total,
    int Approved);

/// <summary>
/// Durum geçişi (APPT-024): <see cref="FromStatus"/> boşsa talep oluşturuldu. <see cref="ActorName"/> yalnız personel satırında dolar.
/// </summary>
public sealed record AppointmentRequestHistoryDto(
    AppointmentRequestStatus? FromStatus,
    AppointmentRequestStatus ToStatus,
    AppointmentRequestActorKind ActorKind,
    Guid? ActorUserId,
    string? ActorName,
    string? Note,
    DateTime AtUtc);

public sealed record ClientMatchPetDto(Guid Id, string Name);

/// <summary>Onayda eşleştirme önerisi: aynı e-posta ya da telefonlu müşteri.</summary>
public sealed record ClientMatchDto(Guid ClientId, string FullName, string? Phone, string? Email, IReadOnlyList<ClientMatchPetDto> Pets);

public sealed record AppointmentRequestDetailDto(
    AppointmentRequestListItemDto Summary,
    string? PetSpecies,
    string? PetBreed,
    string? OwnerNote,
    DateTime? ApprovedStartUtc,
    Guid? ApprovedVeterinarianUserId,
    bool WasRescheduled,
    string? RejectionReason,
    DateTime? ClosedAtUtc,
    IReadOnlyList<AppointmentRequestHistoryDto> History,
    IReadOnlyList<ClientMatchDto> ClientMatches,
    bool RequestedSlotFree,
    IReadOnlyList<Guid> FreeVeterinarianUserIds,
    AppointmentRequestAppointmentDto? Appointment);

/// <summary>
/// Onaylı talepten oluşan randevunun güncel hali (APPT-024). <see cref="AppointmentRequestDetailDto.ApprovedStartUtc"/> onay anının
/// saatidir; randevu sonradan taşınmış, iptal edilmiş ya da tamamlanmış olabilir.
/// </summary>
public sealed record AppointmentRequestAppointmentDto(Guid Id, DateTime ScheduledAtUtc, int DurationMinutes, AppointmentStatus Status);

/// <summary>Onay/red ekranında gönderilecek e-postanın düzenlenmiş hali; boşsa şablon kullanılır.</summary>
public sealed record AppointmentRequestEmailOverride(string Subject, string Body);

public sealed record AppointmentRequestEmailPreviewDto(AppointmentRequestEmailKind Kind, string Subject, string Body);
