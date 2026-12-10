using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Common.Abstractions;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>
/// Müşteri kartı görüşme notları (P4-14; docs/CLIENT_CONTACT_NOTES_API_CONTRACT.md). Her pakette açık. Liste <c>Clients.Read</c>,
/// yazma <c>ClientContactNotes.Create</c>; başkasının notunu değiştirmek ayrıca <c>ClientContactNotes.Manage</c> ister.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/clients/{clientId:guid}/contact-notes")]
[Produces("application/json")]
[Authorize]
public sealed class ClientContactNotesController(IMediator mediator, ITenantContext tenantContext) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<ClientContactNoteDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List([FromRoute] Guid clientId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new GetClientContactNotesQuery(clientId), ct)).ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.ClientContactNotes.Create)]
    [ProducesResponseType(typeof(ClientContactNoteDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromRoute] Guid clientId, [FromBody] ClientContactNoteInput body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        var result = await mediator.Send(new CreateClientContactNoteCommand(clientId, body), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : result.ToActionResult(this);
    }

    [HttpPut("{noteId:guid}")]
    [Authorize(Policy = PermissionCatalog.ClientContactNotes.Create)]
    [ProducesResponseType(typeof(ClientContactNoteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid clientId, [FromRoute] Guid noteId, [FromBody] ClientContactNoteInput body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new UpdateClientContactNoteCommand(clientId, noteId, body), ct)).ToActionResult(this);
    }

    /// <summary>"Arandı": tekrar arama hatırlatmasını kapatır; isteğe bağlı sonuç notu yeni görüşme kaydı olarak eklenir.</summary>
    [HttpPost("{noteId:guid}/follow-up-done")]
    [Authorize(Policy = PermissionCatalog.ClientContactNotes.Create)]
    [ProducesResponseType(typeof(ClientContactFollowUpDoneDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteFollowUp(
        [FromRoute] Guid clientId, [FromRoute] Guid noteId, [FromBody] ClientContactFollowUpDoneInput? body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new CompleteClientContactFollowUpCommand(clientId, noteId, body), ct)).ToActionResult(this);
    }

    [HttpDelete("{noteId:guid}")]
    [Authorize(Policy = PermissionCatalog.ClientContactNotes.Create)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([FromRoute] Guid clientId, [FromRoute] Guid noteId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        var result = await mediator.Send(new DeleteClientContactNoteCommand(clientId, noteId), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }
}
