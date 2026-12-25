using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Messaging;
using Backend.Veteriner.Application.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Veteriner.Api.Controllers.Portal;

/// <summary>Hasta sahibinin mesajı: <c>conversationId</c> ya da <c>petId</c> (ikisi de boşsa genel konu).</summary>
public sealed class PortalMessageForm
{
    public Guid? ConversationId { get; init; }

    public Guid? PetId { get; init; }

    public string? Text { get; init; }

    public Guid RequestId { get; init; }

    public List<IFormFile>? Files { get; init; }
}

public sealed record MarkPortalConversationReadBody(int Sequence);

/// <summary>
/// Klinikle yazışma, hasta sahibi tarafı (ADR-060; docs/MESSAGING_API_CONTRACT.md §4). Hesap yalnız kendi bağının müşterisine ait
/// konuşmaları görür; klinik içi olaylar (üstlenme, devir, kapatma) dönmez.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/portal/v{version:apiVersion}/links/{linkId:guid}")]
[Produces("application/json")]
[Authorize(Policy = OwnerPortalAuth.Policy)]
[EnableRateLimiting("portal")]
public sealed class PortalMessagingController(IMediator mediator) : ControllerBase
{
    /// <summary>Yazılabilir mi, klinik açık mı, okunmamış konuşma sayısı.</summary>
    [HttpGet("messaging")]
    [ProducesResponseType(typeof(PortalMessagingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetMessaging([FromRoute] Guid linkId, CancellationToken ct)
        => SendAsync(account => new GetPortalMessagingQuery(account, linkId), ct);

    [HttpGet("conversations")]
    [ProducesResponseType(typeof(PagedResult<PortalConversationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetConversations(
        [FromRoute] Guid linkId, [FromQuery] int page = 1, [FromQuery] int pageSize = MessagingPaging.DefaultPageSize, CancellationToken ct = default)
        => SendAsync(account => new GetPortalConversationsQuery(account, linkId, page, pageSize), ct);

    [HttpGet("conversations/{conversationId:guid}")]
    [ProducesResponseType(typeof(PortalConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetConversation(
        [FromRoute] Guid linkId,
        [FromRoute] Guid conversationId,
        [FromQuery] int? before = null,
        [FromQuery] int take = MessagingPaging.DefaultEntries,
        CancellationToken ct = default)
        => SendAsync(account => new GetPortalConversationQuery(account, linkId, conversationId, before, take), ct);

    /// <summary>Okundu işareti; geri gitmez.</summary>
    [HttpPost("conversations/{conversationId:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(
        [FromRoute] Guid linkId, [FromRoute] Guid conversationId, [FromBody] MarkPortalConversationReadBody body, CancellationToken ct)
    {
        if (!this.TryGetOwnerAccountId(out var account, out var problem))
            return problem!;

        var result = await mediator.Send(new MarkPortalConversationReadCommand(account, linkId, conversationId, body.Sequence), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }

    /// <summary>Mesaj gönderir. Aynı <c>requestId</c> tekrar gelirse ikinci mesaj yazılmaz, ilkinin konuşması döner.</summary>
    [HttpPost("messages")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MessageUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MessageUpload.MaxRequestBytes)]
    [ProducesResponseType(typeof(PortalConversationDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendMessage([FromRoute] Guid linkId, [FromForm] PortalMessageForm form, CancellationToken ct)
    {
        if (!this.TryGetOwnerAccountId(out var account, out var problem))
            return problem!;

        await using var upload = MessageUpload.Open(form.Files);
        var result = await mediator.Send(
            new SendPortalMessageCommand(account, linkId, form.ConversationId, form.PetId, form.RequestId, form.Text, upload.Files), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : result.ToActionResult(this);
    }

    [HttpGet("conversations/{conversationId:guid}/files/{fileId:guid}/content")]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFileContent(
        [FromRoute] Guid linkId, [FromRoute] Guid conversationId, [FromRoute] Guid fileId, [FromQuery] bool download = false, CancellationToken ct = default)
    {
        if (!this.TryGetOwnerAccountId(out var account, out var problem))
            return problem!;

        return (await mediator.Send(new GetPortalConversationFileContentQuery(account, linkId, conversationId, fileId), ct))
            .ToFileResult(this, download);
    }

    private async Task<IActionResult> SendAsync<TResponse>(Func<Guid, IRequest<Result<TResponse>>> create, CancellationToken ct)
        => this.TryGetOwnerAccountId(out var account, out var problem)
            ? (await mediator.Send(create(account), ct)).ToActionResult(this)
            : problem!;
}
