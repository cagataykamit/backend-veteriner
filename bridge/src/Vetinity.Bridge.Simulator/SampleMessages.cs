using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;

namespace Vetinity.Bridge.Simulator;

/// <summary>Sentetik cihaz mesajları (gerçek hasta verisi yok). Simülatör ve köprü testleri aynı örnekleri kullanır.</summary>
public static class SampleMessages
{
    /// <summary>Hemogram cihazına benzer HL7 v2.5 ORU^R01: cihaz numarası PID-3'te, beş değer, bir metin değeri ve bir histogram (ED).</summary>
    public static byte[] Hl7Oru(string patientCode, string controlId = "MSG0001")
        => Encoding.ASCII.GetBytes(string.Join('\r',
            $"MSH|^~\\&|VH3|HASVET|VETINITY|KLINIK|20261204093000||ORU^R01|{controlId}|P|2.5",
            $"PID|1||{patientCode}^^^VETINITY||Pati^Deneme||20200101|M",
            "OBR|1||S-1001|CBC^Hemogram|||20261204092800",
            "OBX|1|NM|WBC^WBC||12.5|10\\S\\9/L|6.0-17.0|N|||F",
            "OBX|2|NM|RBC^RBC||7.12|10\\S\\12/L|5.5-8.5|N|||F",
            "OBX|3|NM|HGB^HGB||15.1|g/dL|12.0-18.0|N|||F",
            "OBX|4|NM|HCT^HCT||45.2|%|37.0-55.0|N|||F",
            "OBX|5|NM|PLT^PLT||520|10\\S\\9/L|200-500|H|||F",
            "OBX|6|ST|MORF^Morfoloji||Anizositoz +||||||F",
            "OBX|7|ED|WBCHIST^WBC Histogram||^Application^Octet-stream^Base64^AAAA||||||F",
            "NTE|1||Deneme notu") + "\r");

    /// <summary>Ayrıştırıcısı olmayan biyokimya cihazı için örnek ham içerik (biçim bilinmiyor; düz metin varsayımı).</summary>
    public static byte[] RawChemistry(string patientCode)
        => Encoding.ASCII.GetBytes($"ID={patientCode};PANEL=Biyokimya;ALT=45 U/L;AST=30 U/L;CREA=1.1 mg/dL\r\n");

    /// <summary>Sıkıştırılmamış 16 bit CR görüntüsü (gradyan). Hasta numarası PatientID'de.</summary>
    public static async Task<DicomFile> CrImageAsync(string? patientId, int width = 256, int height = 192, string? accessionNumber = null)
    {
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.SOPClassUID, DicomUID.ComputedRadiographyImageStorage },
            { DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.StudyInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.SeriesInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID().UID },
            { DicomTag.Modality, "CR" },
            { DicomTag.PatientName, "Deneme^Pati" },
            { DicomTag.StudyDate, "20261204" },
            { DicomTag.StudyTime, "093000" },
            { DicomTag.PhotometricInterpretation, PhotometricInterpretation.Monochrome2.Value },
            { DicomTag.SamplesPerPixel, (ushort)1 },
            { DicomTag.Rows, (ushort)height },
            { DicomTag.Columns, (ushort)width },
            { DicomTag.BitsAllocated, (ushort)16 },
            { DicomTag.BitsStored, (ushort)12 },
            { DicomTag.HighBit, (ushort)11 },
            { DicomTag.PixelRepresentation, (ushort)0 },
        };
        if (patientId is not null)
            dataset.Add(DicomTag.PatientID, patientId);
        if (accessionNumber is not null)
            dataset.Add(DicomTag.AccessionNumber, accessionNumber);

        var pixels = new byte[width * height * 2];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = (x + y) * 4095 / Math.Max(1, width + height - 2);
            var i = (y * width + x) * 2;
            pixels[i] = (byte)value;
            pixels[i + 1] = (byte)(value >> 8);
        }

        DicomPixelData.Create(dataset, true).AddFrame(new MemoryByteBuffer(pixels));
        await Task.CompletedTask;
        return new DicomFile(dataset);
    }
}
