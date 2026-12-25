using System.Globalization;
using System.Text;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Shared;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Devices;

/// <summary>
/// DICOM okuyucu (ADR-059 K6, fo-dicom). Alanlar dosyadan okunur; önizleme yalnız sıkıştırılmamış, tek kanallı (gri) ya da 8 bit RGB
/// pikselden üretilir: modalite LUT'u (eğim/kesişim), dosyadaki ilk pencere değeri (yoksa en küçük/en büyük), MONOCHROME1'de ters
/// çevirme, en uzun kenar <see cref="IDicomInstanceReader.PreviewMaxEdge"/> olacak şekilde blok ortalamasıyla küçültme. Yerel kod
/// çözücü kullanılmaz; sıkıştırılmış dosyada önizleme boş döner, orijinal yine saklanır.
/// </summary>
public sealed class FoDicomInstanceReader : IDicomInstanceReader
{
    private static readonly byte[][] DeflateSyntaxUids =
    [
        Encoding.ASCII.GetBytes(DicomTransferSyntax.DeflatedExplicitVRLittleEndian.UID.UID),
        Encoding.ASCII.GetBytes(DicomTransferSyntax.JPIPReferencedDeflate.UID.UID),
    ];

    private readonly ILogger<FoDicomInstanceReader> _logger;

    static FoDicomInstanceReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public FoDicomInstanceReader(ILogger<FoDicomInstanceReader> logger) => _logger = logger;

    public async Task<Result<DicomInstanceInfo>> ReadAsync(Stream content, CancellationToken ct)
    {
        DicomFile file;
        try
        {
            if (await IsDeflatedAsync(content, ct))
                return Invalid("Sıkıştırılmış (deflate) DICOM dosyası desteklenmiyor.");
            content.Seek(0, SeekOrigin.Begin);
            file = await DicomFile.OpenAsync(content, FileReadOption.ReadAll);
        }
        catch (Exception ex) when (ex is DicomFileException or DicomDataException or EndOfStreamException or InvalidOperationException)
        {
            return Invalid("Dosya geçerli bir DICOM dosyası değil.");
        }

        var ds = file.Dataset;
        var sop = Text(ds, DicomTag.SOPInstanceUID);
        var study = Text(ds, DicomTag.StudyInstanceUID);
        if (sop is null || study is null)
            return Invalid("DICOM dosyasında SOP Instance UID ya da Study Instance UID yok.");

        byte[]? preview = null;
        try
        {
            preview = RenderPreview(ds, file.FileMetaInfo.TransferSyntax ?? ds.InternalTransferSyntax);
        }
        catch (Exception ex) when (ex is DicomDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException
                                       or OverflowException or NotSupportedException)
        {
            _logger.LogWarning("DICOM preview failed. Sop={Sop} Exception={ExceptionType}", sop, ex.GetType().FullName);
        }

        return Result<DicomInstanceInfo>.Success(new DicomInstanceInfo(
            sop,
            study,
            Text(ds, DicomTag.Modality),
            StudyAt(ds),
            Text(ds, DicomTag.PatientID),
            Text(ds, DicomTag.PatientName)?.Replace('^', ' ').Trim(),
            Text(ds, DicomTag.AccessionNumber),
            ds.TryGetValues<string>(DicomTag.OtherPatientIDsRETIRED, out var others)
                ? others.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList()
                : [],
            preview));
    }

    /// <summary>
    /// Deflate sözdiziminde fo-dicom bütün veri kümesini sınırsız belleğe açar; küçük dosya API belleğini tüketebilir. Sözdizimi
    /// kimliği dosyada düz metin durduğu için (başlığın kodlaması ne olursa olsun) dosya açılmadan aranır.
    /// </summary>
    private static async Task<bool> IsDeflatedAsync(Stream content, CancellationToken ct)
    {
        var overlap = DeflateSyntaxUids.Max(u => u.Length) - 1;
        var buffer = new byte[81_920];
        var kept = 0;
        int read;
        while ((read = await content.ReadAsync(buffer.AsMemory(kept), ct)) > 0)
        {
            var filled = kept + read;
            if (DeflateSyntaxUids.Any(uid => buffer.AsSpan(0, filled).IndexOf(uid) >= 0))
                return true;

            kept = Math.Min(overlap, filled);
            buffer.AsSpan(filled - kept, kept).CopyTo(buffer);
        }

        return false;
    }

    private static Result<DicomInstanceInfo> Invalid(string message)
        => Result<DicomInstanceInfo>.Failure("DeviceResults.InvalidDicom", message);

    private static string? Text(DicomDataset ds, DicomTag tag)
        => ds.TryGetString(tag, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>Çalışma tarihi/saati (yoksa içerik ya da edinim tarihi); dosyadaki yerel saattir.</summary>
    private static DateTime? StudyAt(DicomDataset ds)
    {
        foreach (var (dateTag, timeTag) in new[]
                 {
                     (DicomTag.StudyDate, DicomTag.StudyTime),
                     (DicomTag.ContentDate, DicomTag.ContentTime),
                     (DicomTag.AcquisitionDate, DicomTag.AcquisitionTime),
                 })
        {
            if (Text(ds, dateTag) is not { } date
                || !DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;

            var time = Text(ds, timeTag);
            if (time is { Length: >= 4 }
                && int.TryParse(time.AsSpan(0, 2), CultureInfo.InvariantCulture, out var hh)
                && int.TryParse(time.AsSpan(2, 2), CultureInfo.InvariantCulture, out var mm))
            {
                var ss = time.Length >= 6 && int.TryParse(time.AsSpan(4, 2), CultureInfo.InvariantCulture, out var s) ? s : 0;
                if (hh is >= 0 and < 24 && mm is >= 0 and < 60 && ss is >= 0 and < 60)
                    return DateTime.SpecifyKind(day.AddHours(hh).AddMinutes(mm).AddSeconds(ss), DateTimeKind.Unspecified);
            }

            return DateTime.SpecifyKind(day.AddHours(12), DateTimeKind.Unspecified);
        }

        return null;
    }

    private static byte[]? RenderPreview(DicomDataset ds, DicomTransferSyntax syntax)
    {
        if (syntax.IsEncapsulated || !ds.Contains(DicomTag.PixelData))
            return null;

        var pixelData = DicomPixelData.Create(ds);
        int width = pixelData.Width, height = pixelData.Height;
        if (width <= 0 || height <= 0 || pixelData.NumberOfFrames < 1)
            return null;

        var frame = pixelData.GetFrame(0).Data;
        var gray = pixelData.SamplesPerPixel switch
        {
            1 => Monochrome(ds, pixelData, frame, width, height),
            3 when pixelData.BitsAllocated == 8 => RgbToGray(ds, frame, width, height),
            _ => null,
        };
        if (gray is null)
            return null;

        var (scaled, w, h) = Downscale(gray, width, height, IDicomInstanceReader.PreviewMaxEdge);
        return GrayscalePngEncoder.Encode(scaled, w, h);
    }

    private static byte[]? Monochrome(DicomDataset ds, DicomPixelData pixelData, byte[] frame, int width, int height)
    {
        int bitsAllocated = pixelData.BitsAllocated, bitsStored = pixelData.BitsStored;
        if (bitsAllocated is not (8 or 16) || bitsStored is < 1 or > 16)
            return null;

        var bytesPerPixel = bitsAllocated / 8;
        if (frame.Length < (long)width * height * bytesPerPixel)
            return null;
        var count = width * height;

        var signed = pixelData.PixelRepresentation == PixelRepresentation.Signed;
        var slope = ds.GetSingleValueOrDefault(DicomTag.RescaleSlope, 1.0);
        var intercept = ds.GetSingleValueOrDefault(DicomTag.RescaleIntercept, 0.0);
        if (slope == 0)
            slope = 1;

        var mask = (1 << bitsStored) - 1;
        var signBit = 1 << (bitsStored - 1);

        // Değerler diziye alınmaz (büyük filmde piksel başına 8 bayt); her geçişte çerçeveden okunur.
        double ValueAt(int i)
        {
            int raw = bytesPerPixel == 1 ? frame[i] : frame[2 * i] | (frame[2 * i + 1] << 8);
            raw &= mask;
            if (signed && (raw & signBit) != 0)
                raw -= 1 << bitsStored;
            return raw * slope + intercept;
        }

        double lower, upper;
        if (ds.TryGetValue<double>(DicomTag.WindowCenter, 0, out var center)
            && ds.TryGetValue<double>(DicomTag.WindowWidth, 0, out var windowWidth) && windowWidth >= 1)
        {
            lower = center - 0.5 - (windowWidth - 1) / 2;
            upper = center - 0.5 + (windowWidth - 1) / 2;
        }
        else
        {
            lower = double.MaxValue;
            upper = double.MinValue;
            for (var i = 0; i < count; i++)
            {
                var v = ValueAt(i);
                lower = Math.Min(lower, v);
                upper = Math.Max(upper, v);
            }
        }

        var invert = string.Equals(
            pixelData.PhotometricInterpretation?.Value, PhotometricInterpretation.Monochrome1.Value, StringComparison.Ordinal);
        var range = Math.Max(upper - lower, 1e-9);
        var output = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var scaled = (ValueAt(i) - lower) / range * 255.0;
            var b = (byte)Math.Clamp((int)Math.Round(scaled), 0, 255);
            output[i] = invert ? (byte)(255 - b) : b;
        }

        return output;
    }

    private static byte[]? RgbToGray(DicomDataset ds, byte[] frame, int width, int height)
    {
        if (frame.Length < (long)width * height * 3)
            return null;
        var count = width * height;

        var planar = ds.GetSingleValueOrDefault(DicomTag.PlanarConfiguration, (ushort)0) == 1;
        var output = new byte[count];
        for (var i = 0; i < count; i++)
        {
            int r, g, b;
            if (planar)
            {
                r = frame[i];
                g = frame[count + i];
                b = frame[2 * count + i];
            }
            else
            {
                r = frame[3 * i];
                g = frame[3 * i + 1];
                b = frame[3 * i + 2];
            }

            output[i] = (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
        }

        return output;
    }

    /// <summary>Tam sayı katsayılı blok ortalaması; zaten küçükse aynen döner.</summary>
    internal static (byte[] Pixels, int Width, int Height) Downscale(byte[] pixels, int width, int height, int maxEdge)
    {
        var factor = (int)Math.Ceiling(Math.Max(width, height) / (double)maxEdge);
        if (factor <= 1)
            return (pixels, width, height);

        var w = (width + factor - 1) / factor;
        var h = (height + factor - 1) / factor;
        var output = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                int sum = 0, n = 0;
                var yEnd = Math.Min((y + 1) * factor, height);
                var xEnd = Math.Min((x + 1) * factor, width);
                for (var yy = y * factor; yy < yEnd; yy++)
                {
                    var row = yy * width;
                    for (var xx = x * factor; xx < xEnd; xx++)
                    {
                        sum += pixels[row + xx];
                        n++;
                    }
                }

                output[y * w + x] = (byte)(sum / n);
            }
        }

        return (output, w, h);
    }
}
