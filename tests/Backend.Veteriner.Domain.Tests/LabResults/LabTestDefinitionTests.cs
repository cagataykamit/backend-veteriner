using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Products;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.LabResults;

/// <summary>ADR-056 K5 (süreç denetimi 22): lab test tanımı, türe özgü şablon, sistem kilidi, kopya ve ücret hizmeti kuralları.</summary>
public sealed class LabTestDefinitionTests
{
    private static readonly Guid Dog = Guid.NewGuid();
    private static readonly Guid Cat = Guid.NewGuid();
    private static readonly Guid TenantId = Guid.NewGuid();

    private static LabTestParameterInput[] Parameters() =>
    [
        new("WBC", "Lökosit", "10⁹/L", 5m, 16m, [new LabTestSpeciesRangeInput(Cat, 2.8m, 17m)]),
        new("HCT", "Hematokrit", "%", 37m, 55m),
    ];

    [Fact]
    public void TemplateFor_Should_Use_Species_Range_Then_General_Range()
    {
        var definition = LabTestDefinition.CreateSystem("HEMO", "Hemogram", "Hematoloji", Parameters(), DateTime.UtcNow);

        var cat = definition.TemplateFor(Cat);
        cat[0].Should().Be(new LabTestTemplateLine("Lökosit", "10⁹/L", 2.8m, 17m));
        cat[1].Should().Be(new LabTestTemplateLine("Hematokrit", "%", 37m, 55m), "türe özel aralık yoksa genel aralık");

        definition.TemplateFor(Dog)[0].ReferenceLow.Should().Be(5m);
        definition.TemplateFor(null)[0].ReferenceLow.Should().Be(5m);
    }

    [Fact]
    public void System_Definition_Should_Be_Locked_And_Copy_Should_Keep_Ranges()
    {
        var system = LabTestDefinition.CreateSystem("HEMO", "Hemogram", "Hematoloji", Parameters(), DateTime.UtcNow);

        system.Update("Yeni", null, Parameters(), DateTime.UtcNow).Error.Code.Should().Be(LabTestDefinition.SystemLockedCode);
        system.SetActive(false, DateTime.UtcNow).Error.Code.Should().Be(LabTestDefinition.SystemLockedCode);
        system.SetService(null, DateTime.UtcNow).Error.Code.Should().Be(LabTestDefinition.SystemLockedCode);

        var copy = system.CopyForTenant(TenantId, DateTime.UtcNow).Value!;
        copy.IsSystem.Should().BeFalse();
        copy.TenantId.Should().Be(TenantId);
        copy.CopiedFromId.Should().Be(system.Id);
        copy.Code.Should().BeNull();
        copy.TemplateFor(Cat)[0].ReferenceLow.Should().Be(2.8m);
        copy.Update("Hemogram (cihaz)", "Hematoloji", Parameters()[..1], DateTime.UtcNow).IsSuccess.Should().BeTrue();
        copy.Parameters.Should().ContainSingle();
    }

    [Fact]
    public void Invalid_Parameters_Should_Be_Rejected()
    {
        LabTestDefinition.CreateForTenant(TenantId, "Panel", null, [], DateTime.UtcNow).IsSuccess.Should().BeFalse();
        LabTestDefinition.CreateForTenant(TenantId, "Panel", null, [new("A", "Bir", null, 5m, 1m)], DateTime.UtcNow)
            .Error.Message.Should().Contain("alt sınırı");
        LabTestDefinition.CreateForTenant(TenantId, "Panel", null, [new("A", "Bir", null, null, null), new("a", "İki", null, null, null)], DateTime.UtcNow)
            .Error.Message.Should().Contain("benzersiz");
        LabTestDefinition.CreateForTenant(TenantId, "Panel", null,
                [new("A", "Bir", null, null, null, [new LabTestSpeciesRangeInput(Cat, 1m, 2m), new LabTestSpeciesRangeInput(Cat, 1m, 3m)])], DateTime.UtcNow)
            .Error.Message.Should().Contain("tek aralık");
    }

    [Fact]
    public void SetService_Should_Accept_Only_Active_Service_Of_Same_Tenant()
    {
        var definition = LabTestDefinition.CreateForTenant(TenantId, "Panel", null, Parameters(), DateTime.UtcNow).Value!;
        var service = new Product(TenantId, "Biyokimya", "Adet", 850m, "TRY", DateTime.UtcNow, kind: ProductKind.Service);
        var stock = new Product(TenantId, "Serum", "Adet", 75m, "TRY", DateTime.UtcNow);
        var foreign = new Product(Guid.NewGuid(), "Biyokimya", "Adet", 850m, "TRY", DateTime.UtcNow, kind: ProductKind.Service);

        definition.SetService(stock, DateTime.UtcNow).IsSuccess.Should().BeFalse();
        definition.SetService(foreign, DateTime.UtcNow).IsSuccess.Should().BeFalse();
        definition.SetService(service, DateTime.UtcNow).IsSuccess.Should().BeTrue();
        definition.ServiceProductId.Should().Be(service.Id);
        definition.SetService(null, DateTime.UtcNow).IsSuccess.Should().BeTrue();
        definition.ServiceProductId.Should().BeNull();
    }
}
