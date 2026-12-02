using Asp.Versioning;
using Backend.Veteriner.Api.Auth;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Tenants.Accounts;
using Backend.Veteriner.Application.Tenants.Closure;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Klinik hesapları (ADR-058): platform yöneticisi kiracıyı kapatır, yeniden açar, kalıcı silme talebini açar, onaylar ve iptal eder.
/// Kalıcı silmenin kendisi burada yoktur (DbMigrator <c>purge-tenant --request</c>). Klinik rolleri 403.
/// Sözleşme: docs/TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/tenants")]
[Authorize(Policy = AuthorizationPolicyNames.PlatformAdmin)]
[PlatformTenantScope]
[Produces("application/json")]
public sealed class TenantsAdminController : ControllerBase
{
    private readonly IMediator _mediator;

    public TenantsAdminController(IMediator mediator) => _mediator = mediator;

    /// <summary>
    /// Hesap listesi (§9.2): açık/kapalı (varsayılan açık), abonelik durumu, iç hesap ve arama (kurum, sahip, e-posta) filtresi;
    /// kayıt tarihine göre yeniden eskiye. Yanıtta açık ve kapalı hesap sayıları da vardır.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AdminTenantListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] string? state,
        [FromQuery] bool excludeInternal = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => (await _mediator.Send(new GetAdminTenantsQuery(search, status, state, excludeInternal, page, pageSize), ct)).ToActionResult(this);

    /// <summary>Listedeki filtreyle CSV (§9.5); her indirme denetim kaydına yazılır.</summary>
    [HttpGet("export.csv")]
    [Produces(ReportFileContentTypes.CsvUtf8, "application/json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportCsv(
        [FromQuery] string? search, [FromQuery] string? status, [FromQuery] string? state, [FromQuery] bool excludeInternal, CancellationToken ct)
    {
        var result = await _mediator.Send(new ExportAdminTenantsQuery(search, status, state, excludeInternal), ct);
        if (!result.IsSuccess)
            return result.ToActionResult(this);

        return File(result.Value!.ContentUtf8Bom, ReportFileContentTypes.CsvUtf8, result.Value.FileDownloadName);
    }

    /// <summary>Tam VKN/TCKN (§9.4); her okuma denetim kaydına yazılır.</summary>
    [HttpGet("{tenantId:guid}/tax-identity")]
    [ProducesResponseType(typeof(AdminTenantTaxIdentityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TaxIdentity([FromRoute] Guid tenantId, CancellationToken ct)
        => (await _mediator.Send(new GetAdminTenantTaxIdentityQuery(tenantId), ct)).ToActionResult(this);

    /// <summary>İç hesap (tanıtım/test) işareti (§9.6): deneme ölçümlerinden hariç tutulur; değişiklik denetim kaydına yazılır.</summary>
    [HttpPut("{tenantId:guid}/internal")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetInternal([FromRoute] Guid tenantId, [FromBody] TenantInternalBody body, CancellationToken ct)
        => (await _mediator.Send(new SetTenantInternalCommand(tenantId, body.IsInternal), ct)).ToActionResult(this);

    /// <summary>Tamamlanmış kalıcı silmeler (silme izi); kiracı satırı artık yoktur.</summary>
    [HttpGet("deleted")]
    [ProducesResponseType(typeof(PagedResult<TenantDeletionRequestDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Deleted([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => (await _mediator.Send(new GetDeletedTenantsQuery(page, pageSize), ct)).ToActionResult(this);

    [HttpGet("{tenantId:guid}")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Detail([FromRoute] Guid tenantId, CancellationToken ct)
        => (await _mediator.Send(new GetAdminTenantDetailQuery(tenantId), ct)).ToActionResult(this);

    [HttpPost("{tenantId:guid}/close")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close([FromRoute] Guid tenantId, [FromBody] TenantConfirmReasonBody body, CancellationToken ct)
        => (await _mediator.Send(new CloseTenantCommand(tenantId, body.ConfirmName, body.Reason), ct)).ToActionResult(this);

    [HttpPost("{tenantId:guid}/reopen")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reopen([FromRoute] Guid tenantId, [FromBody] TenantReasonBody body, CancellationToken ct)
        => (await _mediator.Send(new ReopenTenantCommand(tenantId, body.Reason), ct)).ToActionResult(this);

    [HttpPost("{tenantId:guid}/deletion-requests")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestDeletion([FromRoute] Guid tenantId, [FromBody] TenantConfirmReasonBody body, CancellationToken ct)
        => (await _mediator.Send(new RequestTenantDeletionCommand(tenantId, body.ConfirmName, body.Reason), ct)).ToActionResult(this);

    [HttpPost("{tenantId:guid}/deletion-requests/{requestId:guid}/approve")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApproveDeletion(
        [FromRoute] Guid tenantId, [FromRoute] Guid requestId, [FromBody] TenantConfirmBody body, CancellationToken ct)
        => (await _mediator.Send(new ApproveTenantDeletionCommand(tenantId, requestId, body.ConfirmName), ct)).ToActionResult(this);

    [HttpPost("{tenantId:guid}/deletion-requests/{requestId:guid}/cancel")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AdminTenantDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelDeletion(
        [FromRoute] Guid tenantId, [FromRoute] Guid requestId, [FromBody] TenantReasonBody body, CancellationToken ct)
        => (await _mediator.Send(new CancelTenantDeletionCommand(tenantId, requestId, body.Reason), ct)).ToActionResult(this);
}

public sealed class TenantConfirmReasonBody
{
    /// <summary>Kiracı adı, birebir.</summary>
    public string? ConfirmName { get; init; }

    public string? Reason { get; init; }
}

public sealed class TenantReasonBody
{
    public string? Reason { get; init; }
}

public sealed class TenantConfirmBody
{
    public string? ConfirmName { get; init; }
}

public sealed class TenantInternalBody
{
    public bool IsInternal { get; init; }
}
