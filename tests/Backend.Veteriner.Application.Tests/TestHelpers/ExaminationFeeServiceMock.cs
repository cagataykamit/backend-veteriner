using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations.Fees;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Products;
using Moq;

namespace Backend.Veteriner.Application.Tests.TestHelpers;

/// <summary>Muayene ücreti servisi: klinik ücret ayarı yoksa (varsayılan) hiçbir kalem doğmaz.</summary>
public static class ExaminationFeeServiceMock
{
    public static ExaminationFeeService WithoutSettings()
        => new(new Mock<IReadRepository<ClinicChargeSettings>>().Object, new Mock<IReadRepository<Product>>().Object, new Mock<IRepository<ChargeSuggestion>>().Object);
}
