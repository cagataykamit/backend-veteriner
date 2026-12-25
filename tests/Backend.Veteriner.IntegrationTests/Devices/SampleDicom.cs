using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;

namespace Backend.IntegrationTests.Devices;

/// <summary>Testler için sentetik DICOM (gerçek hasta verisi yok): gradyan piksel, isteğe bağlı hasta kimliği ve istem numarası.</summary>
internal static class SampleDicom
{
    public static async Task<byte[]> CreateAsync(
        string? patientId,
        string? accessionNumber = null,
        int width = 64,
        int height = 48,
        int bits = 16,
        string photometric = "MONOCHROME2",
        string modality = "CR",
        string? sopInstanceUid = null,
        string? studyInstanceUid = null,
        DicomTransferSyntax? syntax = null)
    {
        var dataset = new DicomDataset(syntax ?? DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.SOPClassUID, DicomUID.ComputedRadiographyImageStorage },
            { DicomTag.SOPInstanceUID, sopInstanceUid ?? DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.StudyInstanceUID, studyInstanceUid ?? DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.SeriesInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.Modality, modality },
            { DicomTag.PatientName, "Deneme^Pati" },
            { DicomTag.StudyDate, "20261204" },
            { DicomTag.StudyTime, "093000" },
            { DicomTag.PhotometricInterpretation, photometric },
            { DicomTag.SamplesPerPixel, (ushort)1 },
            { DicomTag.Rows, (ushort)height },
            { DicomTag.Columns, (ushort)width },
            { DicomTag.BitsAllocated, (ushort)bits },
            { DicomTag.BitsStored, (ushort)(bits == 16 ? 12 : 8) },
            { DicomTag.HighBit, (ushort)(bits == 16 ? 11 : 7) },
            { DicomTag.PixelRepresentation, (ushort)0 },
        };
        if (patientId is not null)
            dataset.Add(DicomTag.PatientID, patientId);
        if (accessionNumber is not null)
            dataset.Add(DicomTag.AccessionNumber, accessionNumber);

        var bytesPerPixel = bits / 8;
        var pixels = new byte[width * height * bytesPerPixel];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = (x + y) * (bits == 16 ? 4095 : 255) / Math.Max(1, width + height - 2);
            var i = (y * width + x) * bytesPerPixel;
            pixels[i] = (byte)value;
            if (bits == 16)
                pixels[i + 1] = (byte)(value >> 8);
        }

        var pixelData = DicomPixelData.Create(dataset, true);
        pixelData.AddFrame(new MemoryByteBuffer(pixels));

        using var stream = new MemoryStream();
        await new DicomFile(dataset).SaveAsync(stream);
        return stream.ToArray();
    }

    /// <summary>PNG imzası ve IHDR'den genişlik/yükseklik.</summary>
    public static (int Width, int Height) ReadPngSize(byte[] png)
    {
        if (png.Length < 24 || png[0] != 0x89 || png[1] != (byte)'P' || png[2] != (byte)'N' || png[3] != (byte)'G')
            throw new InvalidOperationException("PNG değil.");
        static int BigEndian(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        return (BigEndian(png, 16), BigEndian(png, 20));
    }
}
