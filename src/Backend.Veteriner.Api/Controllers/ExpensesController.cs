using System.Text.Json.Serialization;
using Asp.Versioning;
using Backend.Veteriner.Api.Common;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Files.Commands.Upload;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Files.Queries.CreateAccessUrl;
using Backend.Veteriner.Application.Files.Queries.GetContent;
using Backend.Veteriner.Application.Files.Queries.GetList;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Payments;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Controllers;

public sealed record CreateExpenseBody(
    Guid? ClinicId,
    DateOnly ExpenseDate,
    Guid CategoryId,
    decimal Amount,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PaymentMethod Method,
    Guid? CashRegisterId,
    string? Description,
    string? DocumentNumber,
    Guid? SupplierId = null);

public sealed record VoidExpenseBody(string? Reason);

/// <summary>
/// Gider kaydı (M1; docs/EXPENSES_API_CONTRACT.md): kliniğin yaptığı ödemeler. Her pakette açık; nakit gider kasadan çıkış da yazar.
/// Düzeltme kaydı ezmez: gerekçeli iptal ve yeni kayıt. Belge eki dosya katmanıyla (IMAGING_API_CONTRACT.md §5).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/expenses")]
[Produces("application/json")]
[Authorize]
public sealed class ExpensesController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;

    public ExpensesController(IMediator mediator, ITenantContext tenantContext)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
    }

    /// <summary>Giderler (tek klinik, en çok 366 gün); tür ve yöntem filtresi. Varsayılan iptal edilenler hariç.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(ExpenseListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetList(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] Guid? clinicId = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] PaymentMethod? method = null,
        [FromQuery] bool includeVoided = false,
        [FromQuery] Guid? supplierId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = RegisterReportConstants.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var query = new GetExpensesQuery(from, to, clinicId, categoryId, method, includeVoided, page, pageSize, supplierId);
        return (await _mediator.Send(query, ct)).ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(ExpenseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetExpenseByIdQuery(id), ct)).ToActionResult(this);
    }

    [HttpPost]
    [Authorize(Policy = PermissionCatalog.Expenses.Create)]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(ExpenseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Create([FromBody] CreateExpenseBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var command = new CreateExpenseCommand(
            body.ClinicId, body.ExpenseDate, body.CategoryId, body.Amount, body.Method, body.CashRegisterId, body.Description, body.DocumentNumber,
            body.SupplierId);
        return (await _mediator.Send(command, ct)).ToActionResult(this);
    }

    /// <summary>Gerekçeli iptal (5–500 karakter); nakit giderin kasa çıkışı da iptal edilir. Zaten iptalse 409.</summary>
    [HttpPost("{id:guid}/void")]
    [Authorize(Policy = PermissionCatalog.Expenses.Void)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Void([FromRoute] Guid id, [FromBody] VoidExpenseBody body, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new VoidExpenseCommand(id, body.Reason), ct);
        return result.IsSuccess ? NoContent() : result.ToActionResult(this);
    }

    /// <summary>Giderin hazır belgeleri, yükleme sırasına göre.</summary>
    [HttpGet("{id:guid}/files")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<StoredFileDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFiles([FromRoute] Guid id, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new GetStoredFilesQuery(StoredFileOwnerType.Expense, id), ct)).ToActionResult(this);
    }

    /// <summary>Gidere tek belge yükler (<c>multipart/form-data</c>, alan <c>file</c>; JPEG, PNG, WebP, PDF); iptal edilmiş gidere eklenemez.</summary>
    [HttpPost("{id:guid}/files")]
    [Authorize(Policy = PermissionCatalog.Expenses.Create)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(StoredFileHttpResults.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = StoredFileHttpResults.MaxRequestBytes)]
    [ProducesResponseType(typeof(StoredFileDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<IActionResult> UploadFile([FromRoute] Guid id, [FromForm] StoredFileUploadForm form, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var valid = StoredFileHttpResults.ValidateUpload(form.File);
        if (!valid.IsSuccess)
            return valid.ToActionResult(this);

        await using var content = form.File!.OpenReadStream();
        var result = await _mediator.Send(
            new UploadStoredFileCommand(StoredFileOwnerType.Expense, id, form.File.FileName, form.File.Length, content), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : result.ToActionResult(this);
    }

    /// <summary>Belge akışı (Bearer). <c>download=true</c> → <c>attachment</c>.</summary>
    [HttpGet("{id:guid}/files/{fileId:guid}/content")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [Produces("application/octet-stream", "application/problem+json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetFileContent(
        [FromRoute] Guid id,
        [FromRoute] Guid fileId,
        [FromQuery] bool download = false,
        CancellationToken ct = default)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        var result = await _mediator.Send(new GetStoredFileContentQuery(StoredFileOwnerType.Expense, id, fileId), ct);
        return result.ToFileResult(this, download);
    }

    /// <summary><c>&lt;img src&gt;</c> için kısa ömürlü imzalı URL.</summary>
    [HttpPost("{id:guid}/files/{fileId:guid}/access-url")]
    [Authorize(Policy = PermissionCatalog.Expenses.Read)]
    [ProducesResponseType(typeof(StoredFileAccessUrlDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateFileAccessUrl([FromRoute] Guid id, [FromRoute] Guid fileId, CancellationToken ct)
    {
        if (!this.TryGetResolvedTenant(_tenantContext, out _, out var problem))
            return problem!;

        return (await _mediator.Send(new CreateStoredFileAccessUrlQuery(StoredFileOwnerType.Expense, id, fileId), ct)).ToActionResult(this);
    }
}
