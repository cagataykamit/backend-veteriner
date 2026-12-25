using Backend.Veteriner.Application.AppointmentRequests;
using Backend.Veteriner.Application.AppointmentRequests.Public;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Application.Common.Behaviors;
using Backend.Veteriner.Domain.Shared;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Backend.Veteriner.Application.Tests.AppointmentRequests;

/// <summary>Randevu talebini doğrulayan e-posta kodu denetim kaydına yazılmaz.</summary>
public sealed class OnlineBookingAuditMaskingTests
{
    [Fact]
    public async Task Audit_Should_Mask_Verification_Code_In_Request_Payload()
    {
        AuditLogEntry? entry = null;
        var writer = new Mock<IAuditLogWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditLogEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogEntry, CancellationToken>((e, _) => entry = e)
            .Returns(Task.CompletedTask);
        var behavior = new AuditBehavior<CreateOnlineBookingRequestCommand, Result<AppointmentRequestCreatedDto>>(
            new Mock<IClientContext>().Object, writer.Object,
            NullLogger<AuditBehavior<CreateOnlineBookingRequestCommand, Result<AppointmentRequestCreatedDto>>>.Instance, TimeProvider.System);

        await behavior.Handle(
            new CreateOnlineBookingRequestCommand(
                "klinik", "sahip@example.com", "482913", "Ayşe", "05320000000", "Boncuk", null, null, null, DateTime.UtcNow, null, null),
            (_, _) => ValueTask.FromResult(Result<AppointmentRequestCreatedDto>.Failure("Test", "Test")),
            CancellationToken.None);

        entry!.RequestPayload.Should().Contain("\"verificationCode\":\"***\"").And.NotContain("482913");
    }
}
