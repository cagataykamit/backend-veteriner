using Backend.Veteriner.Application.Appointments;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Backend.Veteriner.Application.Tests.TestHelpers;

/// <summary>Randevu komutu testleri için gerekçeli kural aşma politikası (süreç denetimi bulgu 5/52).</summary>
public static class AppointmentOverridePolicyStub
{
    /// <summary>Varsayılan: kullanıcının <c>Appointments.Override</c> izni yok.</summary>
    public static AppointmentScheduleOverridePolicy Create(bool canOverride = false, Mock<IAuditLogWriter>? audit = null, Guid? userId = null)
    {
        var permissions = new Mock<ICurrentUserPermissionChecker>();
        permissions.Setup(p => p.HasPermission(PermissionCatalog.Appointments.Override)).Returns(canOverride);
        var client = new Mock<IClientContext>();
        client.SetupGet(c => c.UserId).Returns(userId ?? Guid.NewGuid());
        return new AppointmentScheduleOverridePolicy(
            permissions.Object,
            (audit ?? new Mock<IAuditLogWriter>()).Object,
            client.Object,
            NullLogger<AppointmentScheduleOverridePolicy>.Instance);
    }
}
