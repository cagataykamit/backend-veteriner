using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Devices;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record CreateDeviceBridgeBody(Guid? ClinicId, string? Name);

/// <summary>
/// Cihaz köprülerinin panel yönetimi (ADR-059; docs/DEVICE_INTEGRATION_API_CONTRACT.md §3). Yalnız personel JWT'si; köprü anahtarı
/// yalnız ekleme ve döndürme yanıtında bir kez döner. Ekleme pakette <c>DeviceIntegration</c> ister; liste ve iptal her pakette açık.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/device-bridges")]
[Produces("application/json")]
[Authorize(Policy = PermissionCatalog.DeviceBridges.Manage)]
public sealed class DeviceBridgesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public DeviceBridgesController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet]
    [ProducesResponseType(typeof(DeviceBridgeListDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetList([FromQuery] Guid? clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetDeviceBridgesQuery(clinicId), ct)).ToActionResult(this);
    }

    /// <summary>Yanıttaki <c>plainTextKey</c> bir daha gösterilmez; sunucuda yalnız özeti ve ön eki kalır.</summary>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(DeviceBridgeKeyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateDeviceBridgeBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        Response.Headers.CacheControl = "no-store";
        return (await _mediator.Send(new CreateDeviceBridgeCommand(body.ClinicId, body.Name), ct)).ToActionResult(this);
    }

    /// <summary>Yeni anahtar; eskisi hemen geçersiz olur. Köprüye yeni anahtar girilene kadar köprü kuyrukta biriktirir.</summary>
    [HttpPost("{id:guid}/rotate-key")]
    [ProducesResponseType(typeof(DeviceBridgeKeyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RotateKey([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        Response.Headers.CacheControl = "no-store";
        return (await _mediator.Send(new RotateDeviceBridgeKeyCommand(id), ct)).ToActionResult(this);
    }

    [HttpPost("{id:guid}/revoke")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Revoke([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new RevokeDeviceBridgeCommand(id), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }
}
