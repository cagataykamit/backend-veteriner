using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.ResultShares;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>PUT gövdesi: isteğe bağlı hekim notu (sahibi görür), en çok 1000 karakter.</summary>
public sealed record OwnerResultShareBody(string? OwnerNote);

/// <summary>
/// Lab sonucunu ve görüntüleme kaydını hasta sahibi portalında paylaşma (ADR-031 AK-8 eki; docs/PORTAL_API_CONTRACT.md §15.2).
/// İzinler sonucun kendi izinleridir: okuma <c>*.Read</c>, paylaşma/kaldırma <c>*.Update</c>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Produces("application/json")]
[Authorize]
public sealed class OwnerResultSharesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public OwnerResultSharesController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    [HttpGet("lab-results/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.LabResults.Read)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetLab([FromRoute] Guid id, CancellationToken ct)
        => SendAsync(new GetOwnerResultShareQuery(OwnerResultKind.LabResult, id), ct);

    [HttpPut("lab-results/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.LabResults.Update)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> ShareLab([FromRoute] Guid id, [FromBody] OwnerResultShareBody? body, CancellationToken ct)
        => SendAsync(new ShareResultWithOwnerCommand(OwnerResultKind.LabResult, id, body?.OwnerNote), ct);

    [HttpDelete("lab-results/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.LabResults.Update)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UnshareLab([FromRoute] Guid id, CancellationToken ct)
        => SendAsync(new UnshareResultWithOwnerCommand(OwnerResultKind.LabResult, id), ct);

    [HttpGet("imaging-records/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.Imaging.Read)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetImaging([FromRoute] Guid id, CancellationToken ct)
        => SendAsync(new GetOwnerResultShareQuery(OwnerResultKind.ImagingRecord, id), ct);

    [HttpPut("imaging-records/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.Imaging.Update)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> ShareImaging([FromRoute] Guid id, [FromBody] OwnerResultShareBody? body, CancellationToken ct)
        => SendAsync(new ShareResultWithOwnerCommand(OwnerResultKind.ImagingRecord, id, body?.OwnerNote), ct);

    [HttpDelete("imaging-records/{id:guid}/owner-share")]
    [Authorize(Policy = PermissionCatalog.Imaging.Update)]
    [ProducesResponseType(typeof(OwnerResultShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> UnshareImaging([FromRoute] Guid id, CancellationToken ct)
        => SendAsync(new UnshareResultWithOwnerCommand(OwnerResultKind.ImagingRecord, id), ct);

    private async Task<IActionResult> SendAsync(IRequest<Result<OwnerResultShareDto>> request, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(request, ct);
        return result.ToActionResult(this);
    }
}
