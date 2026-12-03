using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Api.Middleware;
using Backend.Veteriner.Api.Auth;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Invites;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Klinik düzeyinde portal daveti (docs/PORTAL_API_CONTRACT.md §4.5): yeni müşteri formundaki kutunun uygunluğu ve toplu davet.
/// Uygunluk <c>OwnerPortal.Invite</c> ya da <c>OwnerPortal.Manage</c>; toplu davet yalnız <c>OwnerPortal.Manage</c> (2026-12-03).
/// Klinik context-first (rota kliniği aktif bağlamla uyuşmazsa 400).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/clinics/{clinicId:guid}/portal-invites")]
[Produces("application/json")]
[Authorize]
public sealed class ClinicPortalInvitesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public ClinicPortalInvitesController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>Bu klinikten portal daveti gönderilebilir mi (paket, klinik portal ayarı).</summary>
    [HttpGet("availability")]
    [Authorize(Policy = AuthorizationPolicyNames.OwnerPortalInviteAccess)]
    [ProducesResponseType(typeof(ClinicPortalInviteAvailabilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAvailability([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetClinicPortalInviteAvailabilityQuery(clinicId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Toplu davet önizlemesi: kaç müşteriye gider, kimler neden atlanır.</summary>
    [HttpGet("bulk-preview")]
    [Authorize(Policy = PermissionCatalog.OwnerPortal.Manage)]
    [ProducesResponseType(typeof(BulkPortalInvitePreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetBulkPreview([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetBulkPortalInvitePreviewQuery(clinicId), ct);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// E-postası olan uygun müşterilere portal daveti gönderir (en çok 200; kalan için yeniden çağrılır). Daha önce davet
    /// edilmiş ya da bağlanmış, KVKK Ret ve e-postasız müşteri atlanır.
    /// </summary>
    [HttpPost("bulk")]
    [Authorize(Policy = PermissionCatalog.OwnerPortal.Manage)]
    [EnableRateLimiting(RateLimitingExtensions.PortalBulkInvitePolicy)]
    [ProducesResponseType(typeof(BulkPortalInviteResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendBulk([FromRoute] Guid clinicId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new SendBulkPortalInvitesCommand(clinicId), ct);
        return result.ToActionResult(this);
    }
}
