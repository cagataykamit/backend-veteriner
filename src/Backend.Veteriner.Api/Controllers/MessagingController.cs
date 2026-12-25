using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CardDocuments;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Messaging;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

/// <summary>Yanıt formu: <c>text</c>, <c>requestId</c> (zorunlu), <c>files</c> (en çok 5).</summary>
public class ConversationMessageForm
{
    public string? Text { get; init; }

    public Guid RequestId { get; init; }

    public List<IFormFile>? Files { get; init; }
}

/// <summary>Müşteri kartından yeni mesaj; <see cref="PetId"/> boşsa genel konu.</summary>
public sealed class NewConversationMessageForm : ConversationMessageForm
{
    public Guid? ClientId { get; init; }

    public Guid? PetId { get; init; }
}

public sealed record AssignConversationBody(Guid UserId);

public sealed record CloseConversationBody(int LastSequence);

public sealed record LinkConversationPetBody(Guid PetId);

public sealed record RecordConversationAppointmentBody(Guid AppointmentId);

public sealed record CreateConversationFollowUpBody(DateOnly FollowUpOn);

public sealed record UpdateClinicMessagingSettingsBody(bool IsEnabled, bool AfterHoursNoticeEnabled);

/// <summary>
/// Klinik–hasta sahibi mesajlaşması, klinik tarafı (ADR-060; docs/MESSAGING_API_CONTRACT.md §3). Aktif klinik zorunludur; konuşma her
/// istekte kiracı ve klinikle aranır, kapsam dışı 404 döner.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Produces("application/json")]
[Authorize]
public sealed class MessagingController(IMediator mediator, ITenantContext tenantContext) : ControllerBase
{
    /// <summary>Menü sayısı, Bugün çipi ve sayfa başlığı. Mesajlaşma kapalıysa <c>isEnabled=false</c>, sayılar 0.</summary>
    [HttpGet("messaging/summary")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(MessagingSummaryDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetSummary(CancellationToken ct) => SendAsync(new GetMessagingSummaryQuery(), ct);

    [HttpGet("messaging/conversations")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(PagedResult<ConversationListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> GetConversations(
        [FromQuery] ConversationStatus status = ConversationStatus.Open,
        [FromQuery] ConversationFilter filter = ConversationFilter.All,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = MessagingPaging.DefaultPageSize,
        CancellationToken ct = default)
        => SendAsync(new GetConversationsQuery(status, filter, search, page, pageSize), ct);

    /// <summary>Müşteri kartından yeni mesaj; aynı konu için açık ya da yeni kapanmış konuşma varsa ona yazılır.</summary>
    [HttpPost("messaging/conversations")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MessageUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MessageUpload.MaxRequestBytes)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> StartConversation([FromForm] NewConversationMessageForm form, CancellationToken ct)
        => WriteAsync(null, form.ClientId, form.PetId, form, ct);

    [HttpGet("messaging/conversations/{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetConversation([FromRoute] Guid id, CancellationToken ct) => SendAsync(new GetConversationQuery(id), ct);

    /// <summary>Zaman çizgisinin önceki kayıtları.</summary>
    [HttpGet("messaging/conversations/{id:guid}/entries")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(ConversationEntriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetEntries(
        [FromRoute] Guid id, [FromQuery] int? before = null, [FromQuery] int take = MessagingPaging.DefaultEntries, CancellationToken ct = default)
        => SendAsync(new GetConversationEntriesQuery(id, before, take), ct);

    [HttpPost("messaging/conversations/{id:guid}/messages")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MessageUpload.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MessageUpload.MaxRequestBytes)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Reply([FromRoute] Guid id, [FromForm] ConversationMessageForm form, CancellationToken ct)
        => WriteAsync(id, null, null, form, ct);

    /// <summary>Üstlenme ve devir ("Hekime sor").</summary>
    [HttpPost("messaging/conversations/{id:guid}/assign")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Assign([FromRoute] Guid id, [FromBody] AssignConversationBody body, CancellationToken ct)
        => SendAsync(new AssignConversationCommand(id, body.UserId), ct);

    /// <summary>Kapatır; <c>lastSequence</c>'tan sonra hasta sahibi yazdıysa <c>409 Messaging.NewMessageArrived</c>.</summary>
    [HttpPost("messaging/conversations/{id:guid}/close")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Close([FromRoute] Guid id, [FromBody] CloseConversationBody body, CancellationToken ct)
        => SendAsync(new CloseConversationCommand(id, body.LastSequence), ct);

    /// <summary>Kapatmayı geri alır.</summary>
    [HttpPost("messaging/conversations/{id:guid}/reopen")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> Reopen([FromRoute] Guid id, CancellationToken ct) => SendAsync(new ReopenConversationCommand(id), ct);

    [HttpPost("messaging/conversations/{id:guid}/pet")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> LinkPet([FromRoute] Guid id, [FromBody] LinkConversationPetBody body, CancellationToken ct)
        => SendAsync(new LinkConversationPetCommand(id, body.PetId), ct);

    /// <summary>Konuşmadan oluşturulmuş randevuyu yazışmaya kart olarak ekler.</summary>
    [HttpPost("messaging/conversations/{id:guid}/appointments")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> RecordAppointment(
        [FromRoute] Guid id, [FromBody] RecordConversationAppointmentBody body, CancellationToken ct)
        => SendAsync(new RecordConversationAppointmentCommand(id, body.AppointmentId), ct);

    /// <summary>Görüşme defterine "Tekrar ara" notu ekler.</summary>
    [HttpPost("messaging/conversations/{id:guid}/follow-up")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [Authorize(Policy = PermissionCatalog.ClientContactNotes.Create)]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> CreateFollowUp(
        [FromRoute] Guid id, [FromBody] CreateConversationFollowUpBody body, CancellationToken ct)
        => SendAsync(new CreateConversationFollowUpCommand(id, body.FollowUpOn), ct);

    /// <summary>Ek akışı (Bearer). <c>download=true</c> → <c>attachment</c>.</summary>
    [HttpGet("messaging/conversations/{id:guid}/files/{fileId:guid}/content")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFileContent(
        [FromRoute] Guid id, [FromRoute] Guid fileId, [FromQuery] bool download = false, CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        return (await mediator.Send(new GetConversationFileContentQuery(id, fileId), ct)).ToFileResult(this, download);
    }

    /// <summary>Önizleme için kısa ömürlü imzalı URL.</summary>
    [HttpPost("messaging/conversations/{id:guid}/files/{fileId:guid}/access-url")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(StoredFileAccessUrlDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> CreateFileAccessUrl([FromRoute] Guid id, [FromRoute] Guid fileId, CancellationToken ct)
        => SendAsync(new CreateConversationFileAccessUrlQuery(id, fileId), ct);

    /// <summary>Eki hastanın (yoksa müşterinin) belgelerine kopyalar; kartı güncelleme yetkisi ister.</summary>
    [HttpPost("messaging/conversations/{id:guid}/files/{fileId:guid}/save-to-card")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(CardDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> SaveFileToCard([FromRoute] Guid id, [FromRoute] Guid fileId, CancellationToken ct)
        => SendAsync(new SaveConversationFileToCardCommand(id, fileId), ct);

    /// <summary>Devredilebilecek kullanıcılar: yanıtlama izni olan ve kliniğe erişenler.</summary>
    [HttpGet("messaging/assignees")]
    [Authorize(Policy = PermissionCatalog.Messages.Reply)]
    [ProducesResponseType(typeof(IReadOnlyList<MessagingAssigneeDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetAssignees(CancellationToken ct) => SendAsync(new GetMessagingAssigneesQuery(), ct);

    /// <summary>Müşterinin aktif klinikteki portal yazışmaları (görüşme defteri).</summary>
    [HttpGet("clients/{clientId:guid}/conversations")]
    [Authorize(Policy = PermissionCatalog.Messages.Read)]
    [ProducesResponseType(typeof(PagedResult<ClientConversationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetClientConversations(
        [FromRoute] Guid clientId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => SendAsync(new GetClientConversationsQuery(clientId, page, pageSize), ct);

    [HttpGet("clinics/{clinicId:guid}/messaging-settings")]
    [Authorize(Policy = PermissionCatalog.Clinics.Read)]
    [ProducesResponseType(typeof(ClinicMessagingSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetSettings([FromRoute] Guid clinicId, CancellationToken ct)
        => SendAsync(new GetClinicMessagingSettingsQuery(clinicId), ct);

    [HttpPut("clinics/{clinicId:guid}/messaging-settings")]
    [Authorize(Policy = PermissionCatalog.Clinics.Update)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ClinicMessagingSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> PutSettings(
        [FromRoute] Guid clinicId, [FromBody] UpdateClinicMessagingSettingsBody body, CancellationToken ct)
        => SendAsync(new UpdateClinicMessagingSettingsCommand(clinicId, body.IsEnabled, body.AfterHoursNoticeEnabled), ct);

    private async Task<IActionResult> WriteAsync(
        Guid? conversationId, Guid? clientId, Guid? petId, ConversationMessageForm form, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(tenantContext, out _, out var problem))
            return problem!;

        await using var upload = MessageUpload.Open(form.Files);
        var result = await mediator.Send(
            new SendClinicMessageCommand(conversationId, clientId, petId, form.RequestId, form.Text, upload.Files), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : result.ToActionResult(this);
    }

    private async Task<IActionResult> SendAsync<TResponse>(IRequest<Result<TResponse>> request, CancellationToken ct)
        => this.TryGetResolvedTenant(tenantContext, out _, out var problem)
            ? (await mediator.Send(request, ct)).ToActionResult(this)
            : problem!;
}
