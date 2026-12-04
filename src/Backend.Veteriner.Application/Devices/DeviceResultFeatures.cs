using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Devices;

/// <summary>Kutu ve hasta kartı satırı (sözleşme §5.1).</summary>
public sealed record DeviceResultListItemDto(
    Guid Id,
    Guid ClinicId,
    Guid BridgeId,
    string? BridgeName,
    DeviceResultKind Kind,
    DeviceResultStatus Status,
    string DeviceName,
    string Protocol,
    DateTime ReceivedAtUtc,
    bool IsParsed,
    string? DevicePatientId,
    string? DevicePatientName,
    IReadOnlyList<string> CandidateCodes,
    string? TestName,
    DateTime? ResultAtUtc,
    int LineCount,
    ImagingModality? ImagingModality,
    bool HasPreview,
    Guid? PetId,
    string? PetName,
    Guid? LabResultId,
    Guid? ImagingRecordId,
    string? MatchCode,
    DateTime? MatchedAtUtc,
    bool MatchedAutomatically,
    DateTime? DismissedAtUtc,
    string? DismissNote);

/// <summary>Ayrıntı: liste satırı ve ayrıştırılmış değerler (ham sıra, sunucunun lab sonucuna çevirdiği hâl ayrıca değil).</summary>
public sealed record DeviceResultDetailDto(DeviceResultListItemDto Summary, IReadOnlyList<DeviceLabLine> Lines, string? Text, string RowVersion);

public sealed record GetDeviceResultsQuery(
    Guid? ClinicId,
    DeviceResultStatus? Status,
    Guid? PetId,
    int Page = 1,
    int PageSize = 20) : IRequest<Result<PagedResult<DeviceResultListItemDto>>>;

public sealed record GetDeviceResultByIdQuery(Guid Id) : IRequest<Result<DeviceResultDetailDto>>;

public enum DeviceResultContentKind
{
    Preview = 1,
    Raw = 2,
}

public sealed record DeviceResultContent(Stream Content, string ContentType, string FileName);

public sealed record GetDeviceResultContentQuery(Guid Id, DeviceResultContentKind Kind) : IRequest<Result<DeviceResultContent>>;

public sealed record LinkDeviceResultCommand(Guid Id, Guid PetId, string? RowVersion)
    : IRequest<Result<DeviceResultListItemDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "DeviceResult.Link";
    public string? AuditTarget => $"DeviceResultId={Id};PetId={PetId}";
}

public sealed record DismissDeviceResultCommand(Guid Id, string? Note, string? RowVersion)
    : IRequest<Result<DeviceResultListItemDto>>, IAuditableRequest
{
    public string AuditAction => "DeviceResult.Dismiss";
    public string? AuditTarget => $"DeviceResultId={Id}";
}

public sealed class GetDeviceResultsQueryValidator : AbstractValidator<GetDeviceResultsQuery>
{
    public GetDeviceResultsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class LinkDeviceResultCommandValidator : AbstractValidator<LinkDeviceResultCommand>
{
    public LinkDeviceResultCommandValidator() => RuleFor(x => x.PetId).NotEmpty();
}

public sealed class DismissDeviceResultCommandValidator : AbstractValidator<DismissDeviceResultCommand>
{
    public DismissDeviceResultCommandValidator() => RuleFor(x => x.Note).MaximumLength(DeviceResult.MaxNoteLength);
}

public sealed class DeviceResultsFilteredSpec : Specification<DeviceResult>
{
    public DeviceResultsFilteredSpec(Guid tenantId, ClinicReadScope scope, DeviceResultStatus? status, Guid? petId, int? page, int pageSize)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId).ApplyClinicScope(scope.SingleClinicId, scope.AccessibleClinicIds);
        if (status is { } s)
            Query.Where(r => r.Status == s);
        if (petId is { } p)
            Query.Where(r => r.PetId == p);
        Query.OrderByDescending(r => r.ReceivedAtUtc).ThenByDescending(r => r.Id);
        if (page is { } pg)
            Query.Skip((pg - 1) * pageSize).Take(pageSize);
    }
}

public sealed class DeviceResultByIdSpec : Specification<DeviceResult>, ISingleResultSpecification<DeviceResult>
{
    public DeviceResultByIdSpec(Guid tenantId, Guid id) => Query.Where(r => r.TenantId == tenantId && r.Id == id);
}

public sealed record DeviceResultPetName(Guid Id, string Name);

public sealed class PetNamesSpec : Specification<Pet, DeviceResultPetName>
{
    public PetNamesSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && ids.Contains(p.Id));
        Query.Select(p => new DeviceResultPetName(p.Id, p.Name));
    }
}

public sealed record DeviceBridgeName(Guid Id, string Name);

public sealed class DeviceBridgeNamesSpec : Specification<DeviceBridge, DeviceBridgeName>
{
    public DeviceBridgeNamesSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        Query.AsNoTracking();
        Query.Where(b => b.TenantId == tenantId && ids.Contains(b.Id));
        Query.Select(b => new DeviceBridgeName(b.Id, b.Name));
    }
}

/// <summary>Panel okuma ve erişim kuralı — tek yer: kayıt kullanıcının erişebildiği klinikte olmalı (değilse 404).</summary>
public sealed class DeviceResultReader
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<DeviceBridge> _bridges;

    public DeviceResultReader(
        ITenantContext tenantContext, IClinicReadScopeResolver scopes, IReadRepository<Pet> pets, IReadRepository<DeviceBridge> bridges)
    {
        _tenantContext = tenantContext;
        _scopes = scopes;
        _pets = pets;
        _bridges = bridges;
    }

    public static Error NotFound => new("DeviceResults.NotFound", "Cihaz sonucu bulunamadı.");

    public Result<Guid> TenantId()
        => _tenantContext.TenantId is { } t
            ? Result<Guid>.Success(t)
            : Result<Guid>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

    public async Task<Result<DeviceResult>> LoadAsync(IReadRepositoryBase<DeviceResult> results, Guid id, CancellationToken ct)
    {
        var tenant = TenantId();
        if (!tenant.IsSuccess)
            return Result<DeviceResult>.Failure(tenant.Error);

        var result = await results.FirstOrDefaultAsync(new DeviceResultByIdSpec(tenant.Value, id), ct);
        if (result is null)
            return Result<DeviceResult>.Failure(NotFound);

        var scope = await _scopes.ResolveAsync(tenant.Value, null, ct);
        return scope.IsSuccess && scope.Value!.Includes(result.ClinicId)
            ? Result<DeviceResult>.Success(result)
            : Result<DeviceResult>.Failure(NotFound);
    }

    public async Task<IReadOnlyList<DeviceResultListItemDto>> ToDtosAsync(IReadOnlyList<DeviceResult> results, CancellationToken ct)
    {
        if (results.Count == 0)
            return [];

        var tenantId = TenantId().Value;
        var petIds = results.Where(r => r.PetId.HasValue).Select(r => r.PetId!.Value).Distinct().ToArray();
        var bridgeIds = results.Select(r => r.BridgeId).Distinct().ToArray();
        var pets = petIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await _pets.ListAsync(new PetNamesSpec(tenantId, petIds), ct)).ToDictionary(p => p.Id, p => p.Name);
        var bridges = (await _bridges.ListAsync(new DeviceBridgeNamesSpec(tenantId, bridgeIds), ct)).ToDictionary(b => b.Id, b => b.Name);

        return results.Select(r => ToDto(r, bridges.GetValueOrDefault(r.BridgeId), r.PetId is { } p ? pets.GetValueOrDefault(p) : null))
            .ToList();
    }

    private static DeviceResultListItemDto ToDto(DeviceResult r, string? bridgeName, string? petName)
        => new(
            r.Id, r.ClinicId, r.BridgeId, bridgeName, r.Kind, r.Status, r.DeviceName, r.Protocol, r.ReceivedAtUtc, r.IsParsed,
            r.DevicePatientId, r.DevicePatientName, r.CandidateCodeList, r.TestName, r.ResultAtUtc,
            r.Kind == DeviceResultKind.LabMessage && r.IsParsed ? DeviceLabContent.Deserialize(r.ParsedJson).Lines.Count : 0,
            r.ImagingModality, r.HasPreview, r.PetId, petName, r.LabResultId, r.ImagingRecordId, r.MatchCode, r.MatchedAtUtc,
            r.Status == DeviceResultStatus.Matched && r.MatchedByUserId is null, r.DismissedAtUtc, r.DismissNote);
}

public sealed class GetDeviceResultsQueryHandler : IRequestHandler<GetDeviceResultsQuery, Result<PagedResult<DeviceResultListItemDto>>>
{
    private readonly DeviceResultReader _reader;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IReadRepository<DeviceResult> _results;

    public GetDeviceResultsQueryHandler(
        DeviceResultReader reader, IClinicContext clinicContext, IClinicReadScopeResolver scopes, IReadRepository<DeviceResult> results)
    {
        _reader = reader;
        _clinicContext = clinicContext;
        _scopes = scopes;
        _results = results;
    }

    public async ValueTask<Result<PagedResult<DeviceResultListItemDto>>> Handle(GetDeviceResultsQuery request, CancellationToken ct)
    {
        var tenant = _reader.TenantId();
        if (!tenant.IsSuccess)
            return Result<PagedResult<DeviceResultListItemDto>>.Failure(tenant.Error);
        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result<PagedResult<DeviceResultListItemDto>>.Failure(ClinicContextRule.Mismatch("DeviceResults"));

        var scope = await _scopes.ResolveAsync(tenant.Value, request.ClinicId ?? _clinicContext.ClinicId, ct);
        if (!scope.IsSuccess)
            return Result<PagedResult<DeviceResultListItemDto>>.Failure(scope.Error);

        var total = await _results.CountAsync(
            new DeviceResultsFilteredSpec(tenant.Value, scope.Value!, request.Status, request.PetId, null, request.PageSize), ct);
        var page = await _results.ListAsync(
            new DeviceResultsFilteredSpec(tenant.Value, scope.Value!, request.Status, request.PetId, request.Page, request.PageSize), ct);
        var items = await _reader.ToDtosAsync(page, ct);
        return Result<PagedResult<DeviceResultListItemDto>>.Success(
            PagedResult<DeviceResultListItemDto>.Create(items, total, request.Page, request.PageSize));
    }
}

public sealed class GetDeviceResultByIdQueryHandler : IRequestHandler<GetDeviceResultByIdQuery, Result<DeviceResultDetailDto>>
{
    private readonly DeviceResultReader _reader;
    private readonly IReadRepository<DeviceResult> _results;

    public GetDeviceResultByIdQueryHandler(DeviceResultReader reader, IReadRepository<DeviceResult> results)
    {
        _reader = reader;
        _results = results;
    }

    public async ValueTask<Result<DeviceResultDetailDto>> Handle(GetDeviceResultByIdQuery request, CancellationToken ct)
    {
        var loaded = await _reader.LoadAsync(_results, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result<DeviceResultDetailDto>.Failure(loaded.Error);

        var result = loaded.Value!;
        var parsed = DeviceLabContent.Deserialize(result.ParsedJson);
        var summary = (await _reader.ToDtosAsync([result], ct))[0];
        return Result<DeviceResultDetailDto>.Success(
            new DeviceResultDetailDto(summary, parsed.Lines, parsed.Text, Convert.ToBase64String(result.RowVersion ?? [])));
    }
}

public sealed class GetDeviceResultContentQueryHandler : IRequestHandler<GetDeviceResultContentQuery, Result<DeviceResultContent>>
{
    private readonly DeviceResultReader _reader;
    private readonly IReadRepository<DeviceResult> _results;
    private readonly IFileStorage _storage;

    public GetDeviceResultContentQueryHandler(DeviceResultReader reader, IReadRepository<DeviceResult> results, IFileStorage storage)
    {
        _reader = reader;
        _results = results;
        _storage = storage;
    }

    public async ValueTask<Result<DeviceResultContent>> Handle(GetDeviceResultContentQuery request, CancellationToken ct)
    {
        var loaded = await _reader.LoadAsync(_results, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result<DeviceResultContent>.Failure(loaded.Error);
        var result = loaded.Value!;

        var (key, contentType, extension) = request.Kind == DeviceResultContentKind.Preview
            ? (result.PreviewStorageKey, "image/png", ".png")
            : (result.RawStorageKey, result.RawContentType, result.Kind == DeviceResultKind.Image ? ".dcm" : ".txt");
        if (key is null)
            return Result<DeviceResultContent>.Failure("DeviceResults.NoPreview", "Bu sonuç için önizleme yok.");

        var stream = await _storage.OpenReadAsync(key, ct);
        if (stream is null)
            return Result<DeviceResultContent>.Failure("DeviceResults.ContentMissing", "Dosya içeriği bulunamadı.");

        var name = $"{result.DeviceName}-{result.ReceivedAtUtc:yyyyMMdd-HHmmss}{extension}";
        return Result<DeviceResultContent>.Success(new DeviceResultContent(stream, contentType, name));
    }
}

public sealed class LinkDeviceResultCommandHandler : IRequestHandler<LinkDeviceResultCommand, Result<DeviceResultListItemDto>>
{
    private readonly DeviceResultReader _reader;
    private readonly IClientContext _clientContext;
    private readonly IRepository<DeviceResult> _results;
    private readonly DeviceResultLinker _linker;
    private readonly DeviceUploadPipeline _pipeline;
    private readonly TimeProvider _timeProvider;

    public LinkDeviceResultCommandHandler(
        DeviceResultReader reader,
        IClientContext clientContext,
        IRepository<DeviceResult> results,
        DeviceResultLinker linker,
        DeviceUploadPipeline pipeline,
        TimeProvider timeProvider)
    {
        _reader = reader;
        _clientContext = clientContext;
        _results = results;
        _linker = linker;
        _pipeline = pipeline;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceResultListItemDto>> Handle(LinkDeviceResultCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<DeviceResultListItemDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var loaded = await _reader.LoadAsync(_results, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result<DeviceResultListItemDto>.Failure(loaded.Error);
        var result = loaded.Value!;
        if (DeviceResultRowVersion.Apply(result, request.RowVersion) is { IsSuccess: false } stale)
            return Result<DeviceResultListItemDto>.Failure(stale.Error);

        var linked = await _linker.LinkAsync(result, request.PetId, null, userId, userId, _timeProvider.GetUtcNow().UtcDateTime, ct);
        if (!linked.IsSuccess)
            return Result<DeviceResultListItemDto>.Failure(linked.Error);

        try
        {
            await _results.UpdateAsync(result, ct);
            await _results.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await _pipeline.DiscardAsync(linked.Value!.WrittenStorageKeys);
            return DeviceResultRowVersion.Conflict<DeviceResultListItemDto>();
        }
        catch
        {
            await _pipeline.DiscardAsync(linked.Value!.WrittenStorageKeys);
            throw;
        }

        return Result<DeviceResultListItemDto>.Success((await _reader.ToDtosAsync([result], ct))[0]);
    }
}

public sealed class DismissDeviceResultCommandHandler : IRequestHandler<DismissDeviceResultCommand, Result<DeviceResultListItemDto>>
{
    private readonly DeviceResultReader _reader;
    private readonly IClientContext _clientContext;
    private readonly IRepository<DeviceResult> _results;
    private readonly TimeProvider _timeProvider;

    public DismissDeviceResultCommandHandler(
        DeviceResultReader reader, IClientContext clientContext, IRepository<DeviceResult> results, TimeProvider timeProvider)
    {
        _reader = reader;
        _clientContext = clientContext;
        _results = results;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceResultListItemDto>> Handle(DismissDeviceResultCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<DeviceResultListItemDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var loaded = await _reader.LoadAsync(_results, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result<DeviceResultListItemDto>.Failure(loaded.Error);
        var result = loaded.Value!;
        if (DeviceResultRowVersion.Apply(result, request.RowVersion) is { IsSuccess: false } stale)
            return Result<DeviceResultListItemDto>.Failure(stale.Error);

        var dismissed = result.Dismiss(userId, request.Note, _timeProvider.GetUtcNow().UtcDateTime);
        if (!dismissed.IsSuccess)
            return Result<DeviceResultListItemDto>.Failure(dismissed.Error);

        await _results.UpdateAsync(result, ct);
        try
        {
            await _results.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DeviceResultRowVersion.Conflict<DeviceResultListItemDto>();
        }

        return Result<DeviceResultListItemDto>.Success((await _reader.ToDtosAsync([result], ct))[0]);
    }
}

/// <summary>İsteğe bağlı iyimser eşzamanlılık: panel gördüğü sürümü gönderirse başka biri önce davrandıysa 409.</summary>
internal static class DeviceResultRowVersion
{
    public static Result Apply(DeviceResult result, string? rowVersion)
    {
        if (string.IsNullOrWhiteSpace(rowVersion))
            return Result.Success();

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(rowVersion);
        }
        catch (FormatException)
        {
            return Result.Failure("DeviceResults.Validation", "Sürüm bilgisi geçersiz.");
        }

        if (bytes.Length == 0)
            return Result.Failure("DeviceResults.Validation", "Sürüm bilgisi geçersiz.");
        result.SetExpectedRowVersion(bytes);
        return Result.Success();
    }

    public static Result<T> Conflict<T>()
        => Result<T>.Failure("DeviceResults.ConcurrencyConflict", "Sonuç bu arada başka biri tarafından değiştirildi; listeyi yenileyip tekrar deneyin.");
}
