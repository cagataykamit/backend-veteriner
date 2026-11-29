using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Shared;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.Appointments;

/// <summary>
/// Randevu yazma komutları (oluşturma, düzenleme, yeniden zamanlama) için <see cref="AppointmentScheduleOverride"/> bağlamı:
/// kullanıcının <see cref="PermissionCatalog.Appointments.Override"/> izni, aşmanın randevuya yazılması ve denetim kaydı.
/// </summary>
public sealed class AppointmentScheduleOverridePolicy
{
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IClientContext _client;
    private readonly ILogger<AppointmentScheduleOverridePolicy> _logger;

    public AppointmentScheduleOverridePolicy(
        ICurrentUserPermissionChecker permissions,
        IAuditLogWriter auditLogWriter,
        IClientContext client,
        ILogger<AppointmentScheduleOverridePolicy> logger)
    {
        _permissions = permissions;
        _auditLogWriter = auditLogWriter;
        _client = client;
        _logger = logger;
    }

    public Result<AppointmentScheduleOverride> Resolve(
        string? requestReason,
        AppointmentRuleOverrides carried = AppointmentRuleOverrides.None,
        string? carriedReason = null)
        => AppointmentScheduleOverride.Resolve(
            requestReason, _permissions.HasPermission(PermissionCatalog.Appointments.Override), carried, carriedReason);

    public Result ApplyTo(AppointmentScheduleOverride scheduleOverride, Appointment appointment, DateTime utcNow)
        => scheduleOverride.ApplyTo(appointment, _client.UserId, utcNow);

    /// <summary>Kayıttan sonra çağrılır (denetim ayrı bağlantıyla yazılır; geri alınan işlem için kayıt düşmesin).</summary>
    public Task AuditAsync(AppointmentScheduleOverride scheduleOverride, Appointment appointment, DateTime utcNow, CancellationToken ct)
        => scheduleOverride.AuditAsync(_auditLogWriter, _client, _logger, appointment, utcNow, ct);
}
