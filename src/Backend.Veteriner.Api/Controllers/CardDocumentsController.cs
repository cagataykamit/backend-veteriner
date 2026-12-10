using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CardDocuments;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Domain.CardDocuments;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>Kart belgesi yükleme formu: <c>file</c> (zorunlu), <c>category</c> (ör. <c>LabResult</c>), <c>description</c>.</summary>
public sealed class CardDocumentUploadForm
{
    public IFormFile? File { get; init; }

    public CardDocumentCategory? Category { get; init; }

    public string? Description { get; init; }
}

/// <summary>
/// Hasta ve müşteri kartı belgeleri (P4-2; docs/CARD_DOCUMENTS_API_CONTRACT.md). Her pakette açık. Hasta belgesi
/// <c>Pets.Read</c> / <c>Pets.Update</c>, müşteri belgesi <c>Clients.Read</c> / <c>Clients.Update</c> ister; dosya kuralları
/// (tür, boyut, virüs taraması, deneme kotası) görüntüleme dosyalarıyla aynıdır (IMAGING_API_CONTRACT.md §5).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Produces("application/json")]
[Authorize]
public sealed class CardDocumentsController(IMediator mediator, ITenantContext tenantContext) : ControllerBase
{
    [HttpGet("pets/{petId:guid}/documents")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<CardDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetPetDocuments([FromRoute] Guid petId, CancellationToken ct)
        => ListAsync(CardDocumentSubject.Pet, petId, ct);

    [HttpPost("pets/{petId:guid}/documents")]
    [Authorize(Policy = PermissionCatalog.Pets.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(StoredFileHttpResults.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = StoredFileHttpResults.MaxRequestBytes)]
    [ProducesResponseType(typeof(CardDocumentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public Task<IActionResult> UploadPetDocument([FromRoute] Guid petId, [FromForm] CardDocumentUploadForm form, CancellationToken ct)
        => UploadAsync(CardDocumentSubject.Pet, petId, form, ct);

    /// <summary>Belge akışı (Bearer). <c>download=true</c> → <c>attachment</c>.</summary>
    [HttpGet("pets/{petId:guid}/documents/{documentId:guid}/content")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetPetDocumentContent(
        [FromRoute] Guid petId, [FromRoute] Guid documentId, [FromQuery] bool download = false, CancellationToken ct = default)
        => ContentAsync(CardDocumentSubject.Pet, petId, documentId, download, ct);

    /// <summary>Önizleme için kısa ömürlü imzalı URL.</summary>
    [HttpPost("pets/{petId:guid}/documents/{documentId:guid}/access-url")]
    [Authorize(Policy = PermissionCatalog.Pets.Read)]
    [ProducesResponseType(typeof(StoredFileAccessUrlDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> CreatePetDocumentAccessUrl([FromRoute] Guid petId, [FromRoute] Guid documentId, CancellationToken ct)
        => AccessUrlAsync(CardDocumentSubject.Pet, petId, documentId, ct);

    [HttpDelete("pets/{petId:guid}/documents/{documentId:guid}")]
    [Authorize(Policy = PermissionCatalog.Pets.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> DeletePetDocument([FromRoute] Guid petId, [FromRoute] Guid documentId, CancellationToken ct)
        => DeleteAsync(CardDocumentSubject.Pet, petId, documentId, ct);

    [HttpGet("clients/{clientId:guid}/documents")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<CardDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetClientDocuments([FromRoute] Guid clientId, CancellationToken ct)
        => ListAsync(CardDocumentSubject.Client, clientId, ct);

    [HttpPost("clients/{clientId:guid}/documents")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(StoredFileHttpResults.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = StoredFileHttpResults.MaxRequestBytes)]
    [ProducesResponseType(typeof(CardDocumentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public Task<IActionResult> UploadClientDocument([FromRoute] Guid clientId, [FromForm] CardDocumentUploadForm form, CancellationToken ct)
        => UploadAsync(CardDocumentSubject.Client, clientId, form, ct);

    [HttpGet("clients/{clientId:guid}/documents/{documentId:guid}/content")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetClientDocumentContent(
        [FromRoute] Guid clientId, [FromRoute] Guid documentId, [FromQuery] bool download = false, CancellationToken ct = default)
        => ContentAsync(CardDocumentSubject.Client, clientId, documentId, download, ct);

    [HttpPost("clients/{clientId:guid}/documents/{documentId:guid}/access-url")]
    [Authorize(Policy = PermissionCatalog.Clients.Read)]
    [ProducesResponseType(typeof(StoredFileAccessUrlDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> CreateClientDocumentAccessUrl([FromRoute] Guid clientId, [FromRoute] Guid documentId, CancellationToken ct)
        => AccessUrlAsync(CardDocumentSubject.Client, clientId, documentId, ct);

    [HttpDelete("clients/{clientId:guid}/documents/{documentId:guid}")]
    [Authorize(Policy = PermissionCatalog.Clients.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> DeleteClientDocument([FromRoute] Guid clientId, [FromRoute] Guid documentId, CancellationToken ct)
        => DeleteAsync(CardDocumentSubject.Client, clientId, documentId, ct);

    private async Task<IActionResult> ListAsync(CardDocumentSubject subject, Guid subjectId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new GetCardDocumentsQuery(subject, subjectId), ct)).ToActionResult(this);
    }

    private async Task<IActionResult> UploadAsync(CardDocumentSubject subject, Guid subjectId, CardDocumentUploadForm form, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        var valid = StoredFileHttpResults.ValidateUpload(form.File);
        if (!valid.IsSuccess)
            return valid.ToActionResult(this);

        await using var content = form.File!.OpenReadStream();
        var result = await mediator.Send(
            new CreateCardDocumentCommand(
                subject, subjectId, form.Category ?? CardDocumentCategory.Other, form.Description, form.File.FileName, form.File.Length, content),
            ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : result.ToActionResult(this);
    }

    private async Task<IActionResult> ContentAsync(CardDocumentSubject subject, Guid subjectId, Guid documentId, bool download, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        var result = await mediator.Send(new GetCardDocumentContentQuery(subject, subjectId, documentId), ct);
        return result.ToFileResult(this, download);
    }

    private async Task<IActionResult> AccessUrlAsync(CardDocumentSubject subject, Guid subjectId, Guid documentId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new CreateCardDocumentAccessUrlQuery(subject, subjectId, documentId), ct)).ToActionResult(this);
    }

    private async Task<IActionResult> DeleteAsync(CardDocumentSubject subject, Guid subjectId, Guid documentId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        var result = await mediator.Send(new DeleteCardDocumentCommand(subject, subjectId, documentId), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }
}
