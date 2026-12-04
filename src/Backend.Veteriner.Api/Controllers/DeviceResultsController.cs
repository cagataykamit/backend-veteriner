using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Devices;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record LinkDeviceResultBody(Guid PetId, string? RowVersion);

public sealed record DismissDeviceResultBody(string? Note, string? RowVersion);

/// <summary>
/// Cihaz sonuçları (ADR-059 K7; docs/DEVICE_INTEGRATION_API_CONTRACT.md §5): Eşleşmeyen sonuçlar kutusu, hasta kartındaki cihaz
/// sonuçları, önizleme ve ham içerik. Kutu işlemleri <c>DeviceResults.Manage</c>; hastaya göre okuma lab ya da görüntüleme okuma izniyle.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/device-results")]
[Produces("application/json")]
[Authorize]
public sealed class DeviceResultsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;
    private readonly IAuthorizationService _authorization;

    public DeviceResultsController(IMediator mediator, ITenantContext tenantContext, IAuthorizationService authorization)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
        _authorization = authorization;
    }

    /// <summary>
    /// <c>petId</c> verilirse hastanın cihaz sonuçları (lab ya da görüntüleme okuma izni yeterli); verilmezse kutu (<c>DeviceResults.Manage</c>).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<DeviceResultListItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetList(
        [FromQuery] Guid? clinicId,
        [FromQuery] DeviceResultStatus? status,
        [FromQuery] Guid? petId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        if (!await CanReadAsync(petId.HasValue))
            return Forbid();

        return (await _mediator.Send(new GetDeviceResultsQuery(clinicId, status, petId, page, pageSize), ct)).ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(DeviceResultDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        if (!await CanReadAsync(petScoped: true))
            return Forbid();

        return (await _mediator.Send(new GetDeviceResultByIdQuery(id), ct)).ToActionResult(this);
    }

    /// <summary>Görüntü önizlemesi (PNG).</summary>
    [HttpGet("{id:guid}/preview")]
    [Produces("image/png", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetPreview([FromRoute] Guid id, CancellationToken ct)
        => ContentAsync(id, DeviceResultContentKind.Preview, download: false, ct);

    /// <summary>Ham içerik: HL7/ham mesaj ya da orijinal DICOM dosyası (indirme).</summary>
    [HttpGet("{id:guid}/raw")]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetRaw([FromRoute] Guid id, CancellationToken ct)
        => ContentAsync(id, DeviceResultContentKind.Raw, download: true, ct);

    [HttpPost("{id:guid}/link")]
    [Authorize(Policy = PermissionCatalog.DeviceResults.Manage)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(DeviceResultListItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Link([FromRoute] Guid id, [FromBody] LinkDeviceResultBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new LinkDeviceResultCommand(id, body.PetId, body.RowVersion), ct)).ToActionResult(this);
    }

    [HttpPost("{id:guid}/dismiss")]
    [Authorize(Policy = PermissionCatalog.DeviceResults.Manage)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(DeviceResultListItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Dismiss([FromRoute] Guid id, [FromBody] DismissDeviceResultBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new DismissDeviceResultCommand(id, body.Note, body.RowVersion), ct)).ToActionResult(this);
    }

    private async Task<IActionResult> ContentAsync(Guid id, DeviceResultContentKind kind, bool download, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;
        if (!await CanReadAsync(petScoped: true))
            return Forbid();

        var result = await _mediator.Send(new GetDeviceResultContentQuery(id, kind), ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        var content = result.Value!;
        Response.Headers.CacheControl = "private, no-store";
        return download
            ? File(content.Content, content.ContentType, content.FileName)
            : File(content.Content, content.ContentType);
    }

    /// <summary>Kutu yönetimi her okumayı açar; hasta kartı (ve tek kayıt) lab ya da görüntüleme okumasıyla da açılır.</summary>
    private async Task<bool> CanReadAsync(bool petScoped)
    {
        if ((await _authorization.AuthorizeAsync(User, PermissionCatalog.DeviceResults.Manage)).Succeeded)
            return true;
        if (!petScoped)
            return false;

        return (await _authorization.AuthorizeAsync(User, PermissionCatalog.LabResults.Read)).Succeeded
               || (await _authorization.AuthorizeAsync(User, PermissionCatalog.Imaging.Read)).Succeeded;
    }
}

/// <summary>Cihaz numarası (ADR-059 K4; sözleşme §6): hastanın kalıcı numarası ve lab isteminin numarası.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Produces("application/json")]
[Authorize]
public sealed class DeviceMatchCodesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public DeviceMatchCodesController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>Numara yoksa <c>null</c> döner (204 değil; panel tek biçim okur).</summary>
    [HttpGet("pets/{petId:guid}/device-code")]
    [Authorize(Policy = PermissionCatalog.LabResults.Read)]
    [ProducesResponseType(typeof(DeviceMatchCodeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPetCode([FromRoute] Guid petId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetPetDeviceCodeQuery(petId), ct);
        return result.IsSuccess ? Ok(result.Value) : result.ToActionResult(this);
    }

    [HttpPost("pets/{petId:guid}/device-code")]
    [Authorize(Policy = PermissionCatalog.LabResults.Create)]
    [ProducesResponseType(typeof(DeviceMatchCodeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AssignPetCode([FromRoute] Guid petId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new AssignPetDeviceCodeCommand(petId), ct)).ToActionResult(this);
    }

    [HttpPost("lab-results/{labResultId:guid}/device-code")]
    [Authorize(Policy = PermissionCatalog.LabResults.Create)]
    [ProducesResponseType(typeof(DeviceMatchCodeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignLabRequestCode([FromRoute] Guid labResultId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new AssignLabRequestDeviceCodeCommand(labResultId), ct)).ToActionResult(this);
    }
}
