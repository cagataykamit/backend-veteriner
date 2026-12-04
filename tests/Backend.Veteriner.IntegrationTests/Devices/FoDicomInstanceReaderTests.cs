using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Infrastructure.Devices;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backend.IntegrationTests.Devices;

/// <summary>ADR-059 K6: DICOM alanları ve PNG önizleme (sentetik dosyalar; veritabanı gerekmez).</summary>
public sealed class FoDicomInstanceReaderTests
{
    private readonly FoDicomInstanceReader _reader = new(NullLogger<FoDicomInstanceReader>.Instance);

    [Fact]
    public async Task Should_Read_Identifiers_And_Render_Preview()
    {
        var bytes = await SampleDicom.CreateAsync("100008", accessionNumber: "ACC-1", sopInstanceUid: "1.2.826.0.1.3680043.2.1125.1");

        var info = (await _reader.ReadAsync(new MemoryStream(bytes), CancellationToken.None)).Value!;

        info.SopInstanceUid.Should().Be("1.2.826.0.1.3680043.2.1125.1");
        info.PatientId.Should().Be("100008");
        info.AccessionNumber.Should().Be("ACC-1");
        info.Modality.Should().Be("CR");
        info.StudyAtLocal.Should().Be(new DateTime(2026, 12, 4, 9, 30, 0));
        SampleDicom.ReadPngSize(info.PreviewPng!).Should().Be((64, 48));
    }

    [Theory]
    [InlineData(8, "MONOCHROME1")]
    [InlineData(16, "MONOCHROME2")]
    public async Task Should_Downscale_Large_Images_To_Preview_Edge(int bits, string photometric)
    {
        var bytes = await SampleDicom.CreateAsync(null, width: 2000, height: 1000, bits: bits, photometric: photometric);

        var info = (await _reader.ReadAsync(new MemoryStream(bytes), CancellationToken.None)).Value!;

        // Tam sayı katsayılı blok ortalaması: 2000 → 1000 (en uzun kenar sınırın altında, en-boy oranı korunur).
        var (width, height) = SampleDicom.ReadPngSize(info.PreviewPng!);
        width.Should().BeLessThanOrEqualTo(IDicomInstanceReader.PreviewMaxEdge);
        (width, height).Should().Be((1000, 500));
    }

    [Fact]
    public async Task Should_Reject_Non_Dicom_Content()
    {
        var result = await _reader.ReadAsync(new MemoryStream("MSH|^~\\&|ORU"u8.ToArray()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("DeviceResults.InvalidDicom");
    }
}
