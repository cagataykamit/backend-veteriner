using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Shared;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.Appointments;

/// <summary>
/// Yetkili kullanıcının gerekçe yazarak aşabildiği planlama kuralları (süreç denetimi bulgu 5 ve 52) — tek yer. Aşılabilenler:
/// klinik ve hekim çakışması, mesai dışı, kapalı gün, mola. Hayvan çakışması, oda/cihaz kapasitesi, slot hizası ve tek yerel gün
/// kuralı aşılamaz (çalışma saati denetimi aşmayı yalnız saat kısmına uygular: <see cref="AppointmentWorkingHoursValidation"/>).
/// Aşılabilir hata gerekçe yokken <c>overridable: true</c> ekiyle döner; panel "Yine de kaydet" sorar.
/// İzin: <see cref="Auth.PermissionCatalog.Appointments.Override"/>.
/// </summary>
public sealed class AppointmentScheduleOverride
{
    public const string OverridableExtension = "overridable";

    private static readonly IReadOnlyDictionary<string, AppointmentRuleOverrides> Overridable =
        new Dictionary<string, AppointmentRuleOverrides>(StringComparer.Ordinal)
        {
            ["Appointments.ClinicTimeConflict"] = AppointmentRuleOverrides.ClinicTimeConflict,
            ["Appointments.VeterinarianTimeConflict"] = AppointmentRuleOverrides.VeterinarianTimeConflict,
            ["Appointments.ClinicClosed"] = AppointmentRuleOverrides.ClinicClosed,
            ["Appointments.OutsideWorkingHours"] = AppointmentRuleOverrides.OutsideWorkingHours,
            ["Appointments.BreakTimeConflict"] = AppointmentRuleOverrides.BreakTimeConflict,
        };

    private const AppointmentRuleOverrides All = AppointmentRuleOverrides.ClinicTimeConflict
                                                 | AppointmentRuleOverrides.VeterinarianTimeConflict
                                                 | AppointmentRuleOverrides.OutsideWorkingHours
                                                 | AppointmentRuleOverrides.ClinicClosed
                                                 | AppointmentRuleOverrides.BreakTimeConflict;

    private readonly AppointmentRuleOverrides _allowed;

    /// <summary>Gerekçe bu istekte yazıldı (yeni karar); taşınan aşma denetime yeniden yazılmaz.</summary>
    private readonly bool _fromRequest;

    private AppointmentScheduleOverride(AppointmentRuleOverrides allowed, string? reason, bool fromRequest = false)
    {
        _allowed = allowed;
        Reason = reason;
        _fromRequest = fromRequest;
    }

    public string? Reason { get; }

    /// <summary>Denetimde gerçekten aşılan kurallar.</summary>
    public AppointmentRuleOverrides Applied { get; private set; }

    /// <summary>Aşma yok (bekleme listesi, iptali geri alma).</summary>
    public static AppointmentScheduleOverride None() => new(AppointmentRuleOverrides.None, null);

    /// <summary>
    /// İstekte gerekçe varsa izin ve uzunluk denetlenir, bütün aşılabilir kurallar serbest kalır. Gerekçe yoksa
    /// <paramref name="carried"/> (planı değişmeyen randevunun önceki aşması) aynı gerekçeyle taşınır; düzenleyenin iznine bakılmaz.
    /// </summary>
    public static Result<AppointmentScheduleOverride> Resolve(
        string? requestReason,
        bool hasPermission,
        AppointmentRuleOverrides carried = AppointmentRuleOverrides.None,
        string? carriedReason = null)
    {
        var reason = requestReason?.Trim();
        if (string.IsNullOrEmpty(reason))
            return Result<AppointmentScheduleOverride>.Success(new(carried, carried == AppointmentRuleOverrides.None ? null : carriedReason));

        if (!hasPermission)
        {
            return Result<AppointmentScheduleOverride>.Failure(
                "Appointments.OverrideForbidden",
                "Çakışan ya da mesai dışı randevuyu kaydetmek için yetkiniz yok.");
        }

        if (reason.Length < Appointment.OverrideReasonMinLength || reason.Length > Appointment.OverrideReasonMaxLength)
        {
            return Result<AppointmentScheduleOverride>.Failure(
                "Appointments.Validation",
                $"Kuralı aşma gerekçesi {Appointment.OverrideReasonMinLength}-{Appointment.OverrideReasonMaxLength} karakter olmalıdır.");
        }

        return Result<AppointmentScheduleOverride>.Success(new(All, reason, fromRequest: true));
    }

    /// <summary>Kural sonucunu süzer: izinli aşılabilir hata kaydedilip geçilir; izinsizi <c>overridable</c> ekiyle döner.</summary>
    public Result Check(Result result)
    {
        if (result.IsSuccess)
            return result;

        if (!Overridable.TryGetValue(result.Error.Code, out var flag))
            return result;

        if ((_allowed & flag) == flag)
        {
            Applied |= flag;
            return Result.Success();
        }

        var extensions = new Dictionary<string, object?>(result.Error.Extensions ?? new Dictionary<string, object?>())
        {
            [OverridableExtension] = true,
        };
        return Result.Failure(new Error(result.Error.Code, result.Error.Message, extensions));
    }

    /// <summary>Denetim sonucunu randevuya yazar (aşma yoksa iz temizlenir).</summary>
    public Result ApplyTo(Appointment appointment, Guid? userId, DateTime utcNow)
        => appointment.ApplyScheduleOverride(Applied, Applied == AppointmentRuleOverrides.None ? null : Reason, userId, utcNow);

    /// <summary>Kaydedilen aşmayı denetim kaydına yazar (gerekçe ve kurallar; kişisel veri yok). Yazılamazsa işlem bozulmaz.</summary>
    public async Task AuditAsync(
        IAuditLogWriter writer,
        IClientContext client,
        ILogger logger,
        Appointment appointment,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (Applied == AppointmentRuleOverrides.None || !_fromRequest)
            return;

        var entry = new AuditLogEntry(
            client.UserId,
            "Appointment.ScheduleOverride",
            nameof(Appointment),
            appointment.Id.ToString("D"),
            true,
            null,
            client.Path,
            client.Method,
            client.IpAddress,
            client.UserAgent,
            client.CorrelationId,
            nameof(AppointmentScheduleOverride),
            System.Text.Json.JsonSerializer.Serialize(new { rules = Applied.ToString(), reason = Reason, appointment.ScheduledAtUtc }),
            utcNow);
        try
        {
            await writer.WriteAsync(entry, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Randevu kural aşma denetim kaydı yazılamadı. AppointmentId={AppointmentId}", appointment.Id);
        }
    }
}

/// <summary>Yanıtlarda aşılan kuralların adları (<c>ClinicClosed</c>, <c>VeterinarianTimeConflict</c>…); aşma yoksa boş liste.</summary>
public static class AppointmentRuleOverrideNames
{
    public static IReadOnlyList<string> From(AppointmentRuleOverrides rules)
        => rules == AppointmentRuleOverrides.None
            ? []
            : Enum.GetValues<AppointmentRuleOverrides>()
                .Where(r => r != AppointmentRuleOverrides.None && rules.HasFlag(r))
                .Select(r => r.ToString())
                .ToList();
}
