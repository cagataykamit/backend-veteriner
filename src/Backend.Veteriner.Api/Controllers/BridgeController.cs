using System.Text.Json;
using Asp.Versioning;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record BridgeHeartbeatBody(
    string? BridgeVersion,
    string? MachineName,
    int? QueueLength,
    string? LastError,
    DateTime? LastErrorAtUtc,
    JsonElement? Listeners);

/// <summary>Ham içerik base64; <c>parsed</c> köprünün ayrıştırdığı satırlardır (MNCHIP gibi ayrıştırıcısı olmayanlarda boş).</summary>
public sealed record BridgeLabMessageBody(
    string? DeviceName,
    string? Protocol,
    DateTime ReceivedAtUtc,
    string? RawBase64,
    string? RawContentType,
    DeviceLabUpload? Parsed);

public sealed class BridgeDicomUploadForm
{
    public IFormFile? File { get; set; }
    public string? DeviceName { get; set; }
    public DateTime? ReceivedAtUtc { get; set; }
}

/// <summary>
/// Klinik köprüsünün sunucu uçları (ADR-059 K1/K3; docs/DEVICE_INTEGRATION_API_CONTRACT.md §4). Kimlik yalnız <c>X-Bridge-Key</c>;
/// kiracı ve köprü anahtardan gelir. Yüklemeler idempotenttir: aynı içerik ikinci kez gelirse <c>duplicate=true</c> ile ilk kayıt döner.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/bridge")]
[Produces("application/json")]
[Authorize(Policy = DeviceBridgeAuth.Policy)]
public sealed class BridgeController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly TimeProvider _timeProvider;

    public BridgeController(IMediator mediator, TimeProvider timeProvider)
    {
        _mediator = mediator;
        _timeProvider = timeProvider;
    }

    /// <summary>Dakikada bir durum bildirimi; yanıt yüklemenin açık olup olmadığını söyler (paket ya da abonelik kapalıysa köprü bekletir).</summary>
    [HttpPost("heartbeat")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(DeviceBridgeHeartbeatResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Heartbeat([FromBody] BridgeHeartbeatBody body, CancellationToken ct)
        => (await _mediator.Send(new ReportDeviceBridgeStatusCommand(
            BridgeId, body.BridgeVersion, body.MachineName, body.QueueLength, body.LastError, body.LastErrorAtUtc, body.Listeners), ct))
            .ToActionResult(this);

    [HttpPost("lab-messages")]
    [Consumes("application/json")]
    [RequestSizeLimit(DeviceUploadLimits.MaxLabRequestBytes)]
    [ProducesResponseType(typeof(DeviceUploadResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UploadLabMessage([FromBody] BridgeLabMessageBody body, CancellationToken ct)
    {
        if (!TryDecode(body.RawBase64, out var raw))
            return Result.Failure("DeviceResults.Validation", "Ham içerik geçerli base64 olmalıdır.").ToActionResult(this);

        return (await _mediator.Send(new UploadDeviceLabMessageCommand(
            BridgeId, body.DeviceName, body.Protocol, body.ReceivedAtUtc, raw, body.RawContentType, body.Parsed), ct))
            .ToActionResult(this);
    }

    /// <summary>Tek DICOM örneği (multipart <c>file</c>). Tekrar anahtarı SOP Instance UID'dir.</summary>
    [HttpPost("dicom-instances")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(DeviceUploadLimits.MaxDicomRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = DeviceUploadLimits.MaxDicomRequestBytes)]
    [ProducesResponseType(typeof(DeviceUploadResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> UploadDicom([FromForm] BridgeDicomUploadForm form, CancellationToken ct)
    {
        if (form.File is null || form.File.Length == 0)
            return Result.Failure("DeviceResults.Validation", "DICOM dosyası gönderilmedi.").ToActionResult(this);

        await using var stream = form.File.OpenReadStream();
        return (await _mediator.Send(new UploadDicomInstanceCommand(
            BridgeId, form.DeviceName, form.ReceivedAtUtc ?? _timeProvider.GetUtcNow().UtcDateTime, stream, form.File.Length), ct))
            .ToActionResult(this);
    }

    /// <summary>Politika köprü kimliği talebini zorunlu kılar; burada yalnız okunur.</summary>
    private Guid BridgeId => Guid.Parse(User.FindFirst(DeviceBridgeAuth.BridgeIdClaim)!.Value);

    private static bool TryDecode(string? base64, out byte[] raw)
    {
        raw = [];
        if (string.IsNullOrEmpty(base64))
            return false;
        try
        {
            raw = Convert.FromBase64String(base64);
            return raw.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
