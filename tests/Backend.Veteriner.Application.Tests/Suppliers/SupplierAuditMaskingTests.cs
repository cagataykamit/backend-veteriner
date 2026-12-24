using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Application.Common.Behaviors;
using Backend.Veteriner.Application.Suppliers;
using Backend.Veteriner.Domain.Shared;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Backend.Veteriner.Application.Tests.Suppliers;

/// <summary>Tedarikçinin VKN/TCKN'si (şahıs firmasında TCKN) denetim kaydına müşteri kimliğindeki gibi maskeli yazılır.</summary>
public sealed class SupplierAuditMaskingTests
{
    private const string Tckn = "10000000146";

    [Fact]
    public async Task Audit_Should_Mask_Supplier_Tax_Identity_In_Request_Payload()
    {
        AuditLogEntry? entry = null;
        var writer = new Mock<IAuditLogWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditLogEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogEntry, CancellationToken>((e, _) => entry = e)
            .Returns(Task.CompletedTask);
        var behavior = new AuditBehavior<CreateSupplierCommand, Result<SupplierDto>>(
            new Mock<IClientContext>().Object, writer.Object,
            NullLogger<AuditBehavior<CreateSupplierCommand, Result<SupplierDto>>>.Instance, TimeProvider.System);

        await behavior.Handle(
            new CreateSupplierCommand("Ayşe Yılmaz Medikal", Tckn, null, null, null, null),
            (_, _) => ValueTask.FromResult(Result<SupplierDto>.Failure("Test", "Test")),
            CancellationToken.None);

        entry!.Action.Should().Be("Supplier.Create");
        entry.RequestPayload.Should().Contain("\"taxIdentity\":\"100******46\"").And.NotContain(Tckn);
    }
}
