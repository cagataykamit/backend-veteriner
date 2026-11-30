using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.LabResults.Catalog;
using Backend.Veteriner.Domain.LabResults;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Lab test kataloğu (ADR-056 K5, süreç denetimi 22): sistem şablonları (Hemogram, Biyokimya) ve kliniğin kendi tanımları.
/// Okuma LabResults.Read; yazma Clinics.Update. Sistem şablonu değişmez (409), kopyalanıp düzenlenir.
/// Sözleşme: docs/LAB_TEST_CATALOG_API_CONTRACT.md.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/lab-test-definitions")]
[Produces("application/json")]
[Authorize]
public sealed class LabTestDefinitionsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public LabTestDefinitionsController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>Görünür tanımlar (sistem + kiracı), parametre ve tür aralıklarıyla; varsayılan yalnız aktif.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.LabResults.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<LabTestDefinitionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetList([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetLabTestDefinitionsQuery(includeInactive), ct);
        return result.ToActionResult(this);
    }

    /// <summary>İstem formu için sonuç satırı şablonu; <c>petId</c> verilirse hayvanın türüne özgü referans aralığı seçilir.</summary>
    [HttpGet("{id:guid}/template")]
    [Authorize(Policy = PermissionCatalog.LabResults.Read)]
    [ProducesResponseType(typeof(LabTestTemplateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTemplate([FromRoute] Guid id, [FromQuery] Guid? petId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetLabTestTemplateQuery(id, petId), ct);
        return result.ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(LabTestDefinitionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Create([FromBody] LabTestDefinitionWriteDto body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new CreateLabTestDefinitionCommand(body), ct);
        return result.ToActionResult(this);
    }

    /// <summary>Tam güncelleme: ad, kategori, ücret hizmeti, parametreler ve aktiflik birlikte yazılır.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(LabTestDefinitionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateLabTestDefinitionBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(
            new UpdateLabTestDefinitionCommand(id, new LabTestDefinitionWriteDto(body.Name, body.Category, body.ServiceProductId, body.Parameters), body.IsActive),
            ct);
        return result.ToActionResult(this);
    }

    /// <summary>Sistem şablonundan (ya da kiracı tanımından) kliniğe ait düzenlenebilir kopya.</summary>
    [HttpPost("{id:guid}/copy")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [ProducesResponseType(typeof(LabTestDefinitionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Copy([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new CopyLabTestDefinitionCommand(id), ct);
        return result.ToActionResult(this);
    }
}

public sealed record UpdateLabTestDefinitionBody(
    string? Name,
    string? Category,
    Guid? ServiceProductId,
    IReadOnlyList<LabTestParameterInput> Parameters,
    bool IsActive = true);
