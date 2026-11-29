using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Treatments;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.ChargeSuggestions;

/// <summary>
/// ADR-055 K3/K4 (süreç denetimi 16, 29): hizmet seçilen tedavi ve muayene ücreti "ücret bekliyor" kalemi doğurur; muayene ücreti kuralı
/// randevu nedeni, yoksa klinik varsayılanıdır.
/// </summary>
public sealed class ServiceChargeSourcesTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _clinicId = Guid.NewGuid();

    private Product Service(decimal price = 500m, Guid? tenantId = null, ProductKind kind = ProductKind.Service)
        => new(tenantId ?? _tenantId, "Genel muayene", "Adet", price, "TRY", Now, kind: kind);

    private Treatment Treatment() => new(_tenantId, _clinicId, Guid.NewGuid(), Guid.NewGuid(), Now, "Sıvı tedavisi", null, null, null, Now);

    [Fact]
    public void Treatment_Description_Is_Optional_And_Service_Links_Once_With_Valid_Quantity()
    {
        var treatment = Treatment();
        treatment.Description.Should().BeEmpty();

        treatment.LinkService(Service(kind: ProductKind.Other), 1m).Error.Code.Should().Be("Treatments.ServiceInvalid");
        treatment.LinkService(Service(tenantId: Guid.NewGuid()), 1m).Error.Code.Should().Be("Treatments.ServiceInvalid");
        treatment.LinkService(Service(), 0m).IsSuccess.Should().BeFalse();

        var service = Service();
        treatment.LinkService(service, 2m).IsSuccess.Should().BeTrue();
        treatment.ServiceProductId.Should().Be(service.Id);
        treatment.ServiceQuantity.Should().Be(2m);
        treatment.LinkService(service, 1m).IsSuccess.Should().BeFalse("hizmet sonradan değiştirilemez");
    }

    [Fact]
    public void Treatment_Suggestion_Takes_Service_Price_And_Quantity()
    {
        var treatment = Treatment();
        var service = Service(250m);
        treatment.LinkService(service, 2m);
        var visitId = Guid.NewGuid();

        var suggestion = ChargeSuggestion.ForTreatment(treatment, service, visitId).Value!;

        suggestion.SourceType.Should().Be(ChargeSuggestion.TreatmentSource);
        suggestion.SourceId.Should().Be(treatment.Id);
        suggestion.Quantity.Should().Be(2m);
        suggestion.SuggestedUnitPrice.Should().Be(250m);
        suggestion.VisitId.Should().Be(visitId);
        ChargeSuggestion.ForTreatment(Treatment(), service, null).IsSuccess.Should().BeFalse("hizmeti bağlanmamış tedavi");
    }

    [Fact]
    public void Examination_Fee_Suggestion_Is_One_Unit_Of_Service_With_Own_Source_Id()
    {
        var exam = new Examination(_tenantId, _clinicId, Guid.NewGuid(), null, Now, "Kontrol", "Bulgu yok", null, null, Now);

        var suggestion = ChargeSuggestion.ForExaminationFee(exam, Service(500m), Now).Value!;

        suggestion.SourceType.Should().Be(ChargeSuggestion.ExaminationFeeSource);
        suggestion.SourceId.Should().Be(suggestion.Id);
        suggestion.ExaminationId.Should().Be(exam.Id);
        suggestion.Quantity.Should().Be(1m);
        suggestion.SuggestedUnitPrice.Should().Be(500m);
        ChargeSuggestion.ForExaminationFee(exam, Service(kind: ProductKind.Other), Now).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Clinic_Charge_Settings_Resolve_Reason_Fee_Then_Default()
    {
        var settings = ClinicChargeSettings.Create(_tenantId, _clinicId, Now);
        settings.ExaminationFeeProductIdFor(null).Should().BeNull("ayar yoksa ücret önerilmez");

        var general = Guid.NewGuid();
        var control = Guid.NewGuid();
        var controlReason = Guid.NewGuid();
        settings.Replace(general, [(controlReason, control)], Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();

        settings.ExaminationFeeProductIdFor(controlReason).Should().Be(control);
        settings.ExaminationFeeProductIdFor(Guid.NewGuid()).Should().Be(general, "ücreti tanımsız neden varsayılanı alır");
        settings.ExaminationFeeProductIdFor(null).Should().Be(general);

        settings.Replace(null, [], Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        settings.ExaminationFeeProductIdFor(controlReason).Should().BeNull();
        settings.Replace(null, [(controlReason, control), (controlReason, general)], Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("neden başına tek ücret");
    }
}
