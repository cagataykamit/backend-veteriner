using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Application.Imaging;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.OwnerPortal.ResultShares;

/// <summary>Portalda sonuç türü (docs/PORTAL_API_CONTRACT.md §15.4); rotadaki <c>lab</c> / <c>imaging</c> ile eşleşir.</summary>
public enum PortalResultKind
{
    Lab = 1,
    Imaging = 2
}

public sealed record PortalResultListItemDto(
    Guid ResultId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] PortalResultKind Kind,
    DateTime DateUtc,
    string Title,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ImagingModality? Modality,
    int OutOfRangeCount,
    int FileCount,
    bool HasOwnerNote,
    DateTime? SharedAtUtc);

/// <summary>Portal dosya öğesi: yükleyen kullanıcı ve özet (SHA-256) dönmez.</summary>
public sealed record PortalResultFileDto(Guid FileId, string FileName, string ContentType, string Kind, long SizeBytes)
{
    public static PortalResultFileDto From(StoredFile file)
    {
        var staff = StoredFileDto.From(file);
        return new(staff.Id, staff.FileName, staff.ContentType, staff.Kind, staff.SizeBytes);
    }
}

/// <summary>Değer satırı; <see cref="Flag"/> sunucuda tek kuralla hesaplanır (<c>LabResultLine.Evaluate</c>), tanı değildir.</summary>
public sealed record PortalLabValueDto(
    string ParameterName,
    decimal Value,
    string? Unit,
    decimal? ReferenceLow,
    decimal? ReferenceHigh,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] LabValueFlag? Flag);

/// <summary>Lab sonucu detayı: hekim yorumu, iç not, istem ve iptal bilgisi dönmez (AK-8 eki).</summary>
public sealed record PortalLabResultDto(
    Guid ResultId,
    string TestName,
    DateTime ResultDateUtc,
    string ClinicName,
    string? ResultText,
    string? OwnerNote,
    DateTime? SharedAtUtc,
    IReadOnlyList<PortalLabValueDto> Lines,
    IReadOnlyList<PortalResultFileDto> Files);

/// <summary>Görüntüleme detayı: açıklama, klinik not ve muayene bağı dönmez (AK-8 eki).</summary>
public sealed record PortalImagingResultDto(
    Guid ResultId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ImagingModality Modality,
    string Title,
    DateTime PerformedAtUtc,
    string ClinicName,
    string? OwnerNote,
    DateTime? SharedAtUtc,
    IReadOnlyList<PortalResultFileDto> Files);

/// <summary>GET …/pets/{petId}/results: hayvanın paylaşılmış sonuçları, en yeni önce (en çok <see cref="Take"/>).</summary>
public sealed record GetPortalPetResultsQuery(Guid OwnerAccountId, Guid LinkId, Guid PetId)
    : IRequest<Result<IReadOnlyList<PortalResultListItemDto>>>, IAuditableRequest
{
    public const int Take = 100;

    public string AuditAction => "Portal.Read.Results";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};PetId={PetId}";
}

public sealed record GetPortalLabResultQuery(Guid OwnerAccountId, Guid LinkId, Guid PetId, Guid ResultId)
    : IRequest<Result<PortalLabResultDto>>, IAuditableRequest
{
    public string AuditAction => "Portal.Read.LabResult";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};PetId={PetId};ResultId={ResultId}";
}

public sealed record GetPortalImagingResultQuery(Guid OwnerAccountId, Guid LinkId, Guid PetId, Guid ResultId)
    : IRequest<Result<PortalImagingResultDto>>, IAuditableRequest
{
    public string AuditAction => "Portal.Read.ImagingResult";
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};PetId={PetId};ResultId={ResultId}";
}

/// <summary>Paylaşılmış sonucun dosyası. Personel akışından farklı olarak denetime yazılır (K4: her okuma).</summary>
public sealed record GetPortalResultFileContentQuery(
    Guid OwnerAccountId, Guid LinkId, Guid PetId, PortalResultKind Kind, Guid ResultId, Guid FileId)
    : IRequest<Result<StoredFileContent>>, IAuditableRequest
{
    public string AuditAction => "Portal.Read.ResultFile";
    // Hedef sütunu 200 karakterdir: hayvan, sonuçtan türetildiği için yazılmaz.
    public string? AuditTarget => $"OwnerAccountId={OwnerAccountId};LinkId={LinkId};ResultId={ResultId};FileId={FileId}";
}

/// <summary>
/// Portaldan paylaşılmış sonuca erişimin tek yeri (ADR-031 AK-8 eki): bağ (<see cref="OwnerPortalAccess.ResolveLinkAsync"/>), hayvan bağın
/// müşterisinin, sonuç bu hayvanın, paylaşılmış (<see cref="OwnerResultShare.IsShared"/>) ve hâlâ paylaşılabilir (sonucun kuralı; iptal
/// edilen düşer). Aksi her durum aynı 404'tür (sebep ayırt edilmez).
/// </summary>
public sealed class PortalSharedResultReader
{
    public static readonly Error ResultNotFound = new("Portal.Results.NotFound", "Kayıt bulunamadı.");

    private readonly OwnerPortalAccess _access;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<OwnerResultShare> _shares;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IReadRepository<ImagingRecord> _imagingRecords;
    private readonly IReadRepository<StoredFile> _files;
    private readonly IReadRepository<Clinic> _clinics;

    public PortalSharedResultReader(
        OwnerPortalAccess access,
        IReadRepository<Pet> pets,
        IReadRepository<OwnerResultShare> shares,
        IReadRepository<LabResult> labResults,
        IReadRepository<ImagingRecord> imagingRecords,
        IReadRepository<StoredFile> files,
        IReadRepository<Clinic> clinics)
    {
        _access = access;
        _pets = pets;
        _shares = shares;
        _labResults = labResults;
        _imagingRecords = imagingRecords;
        _files = files;
        _clinics = clinics;
    }

    /// <summary>Bağ ve hayvan; hayvan bağın müşterisinin değilse <c>Portal.Pets.NotFound</c>.</summary>
    public async Task<Result<(OwnerPortalLinkScope Scope, Pet Pet)>> ResolvePetAsync(
        Guid ownerAccountId, Guid linkId, Guid petId, CancellationToken ct)
    {
        var scope = await _access.ResolveLinkAsync(ownerAccountId, linkId, ct);
        if (!scope.IsSuccess)
            return Result<(OwnerPortalLinkScope, Pet)>.Failure(scope.Error);

        var pet = await _pets.FirstOrDefaultAsync(new PortalPetOfClientSpec(scope.Value!.TenantId, scope.Value.ClientId, petId), ct);
        return pet is null
            ? Result<(OwnerPortalLinkScope, Pet)>.Failure(OwnerPortalErrors.PetNotFound)
            : Result<(OwnerPortalLinkScope, Pet)>.Success((scope.Value, pet));
    }

    public Task<List<OwnerResultShare>> ListSharesAsync(Guid tenantId, Guid petId, CancellationToken ct)
        => _shares.ListAsync(new PortalSharedResultsForPetSpec(tenantId, petId), ct);

    public Task<List<LabResult>> ListLabResultsAsync(Guid tenantId, Guid petId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => ids.Count == 0 ? Task.FromResult(new List<LabResult>()) : _labResults.ListAsync(new PortalShareableLabResultsSpec(tenantId, petId, ids), ct);

    public Task<List<ImagingRecord>> ListImagingRecordsAsync(Guid tenantId, Guid petId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => ids.Count == 0
            ? Task.FromResult(new List<ImagingRecord>())
            : _imagingRecords.ListAsync(new PortalShareableImagingRecordsSpec(tenantId, petId, ids), ct);

    /// <summary>Paylaşılmış lab sonucu ve paylaşım satırı.</summary>
    public async Task<Result<(LabResult Result, OwnerResultShare Share)>> FindLabAsync(Guid tenantId, Guid petId, Guid resultId, CancellationToken ct)
    {
        var share = await FindShareAsync(tenantId, petId, OwnerResultKind.LabResult, resultId, ct);
        var lab = share is null ? null : (await ListLabResultsAsync(tenantId, petId, [resultId], ct)).SingleOrDefault();
        return lab is null
            ? Result<(LabResult, OwnerResultShare)>.Failure(ResultNotFound)
            : Result<(LabResult, OwnerResultShare)>.Success((lab, share!));
    }

    /// <summary>Paylaşılmış görüntüleme kaydı ve paylaşım satırı.</summary>
    public async Task<Result<(ImagingRecord Result, OwnerResultShare Share)>> FindImagingAsync(
        Guid tenantId, Guid petId, Guid resultId, CancellationToken ct)
    {
        var share = await FindShareAsync(tenantId, petId, OwnerResultKind.ImagingRecord, resultId, ct);
        var record = share is null ? null : (await ListImagingRecordsAsync(tenantId, petId, [resultId], ct)).SingleOrDefault();
        return record is null
            ? Result<(ImagingRecord, OwnerResultShare)>.Failure(ResultNotFound)
            : Result<(ImagingRecord, OwnerResultShare)>.Success((record, share!));
    }

    public async Task<IReadOnlyList<PortalResultFileDto>> ListFilesAsync(
        Guid tenantId, StoredFileOwnerType ownerType, Guid ownerId, CancellationToken ct)
        => (await _files.ListAsync(new StoredFilesReadyByOwnerSpec(tenantId, ownerType, ownerId), ct)).Select(PortalResultFileDto.From).ToList();

    /// <summary>Sahiplerin hazır dosya sayıları (liste).</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> CountFilesAsync(
        Guid tenantId, StoredFileOwnerType ownerType, IReadOnlyCollection<Guid> ownerIds, CancellationToken ct)
        => ownerIds.Count == 0
            ? new Dictionary<Guid, int>()
            : (await _files.ListAsync(new StoredFileReadyOwnerIdsSpec(tenantId, ownerType, ownerIds), ct))
                .GroupBy(id => id)
                .ToDictionary(g => g.Key, g => g.Count());

    public async Task<string> ClinicNameAsync(Guid clinicId, CancellationToken ct)
        => (await _clinics.ListAsync(new PortalClinicsByIdsSpec([clinicId]), ct)).FirstOrDefault()?.Name ?? string.Empty;

    private Task<OwnerResultShare?> FindShareAsync(Guid tenantId, Guid petId, OwnerResultKind kind, Guid resultId, CancellationToken ct)
        => _shares.FirstOrDefaultAsync(new PortalSharedResultSpec(tenantId, petId, kind, resultId), ct);
}

public sealed class GetPortalPetResultsQueryHandler
    : IRequestHandler<GetPortalPetResultsQuery, Result<IReadOnlyList<PortalResultListItemDto>>>
{
    private readonly PortalSharedResultReader _reader;

    public GetPortalPetResultsQueryHandler(PortalSharedResultReader reader) => _reader = reader;

    public async ValueTask<Result<IReadOnlyList<PortalResultListItemDto>>> Handle(GetPortalPetResultsQuery request, CancellationToken ct)
    {
        var resolved = await _reader.ResolvePetAsync(request.OwnerAccountId, request.LinkId, request.PetId, ct);
        if (!resolved.IsSuccess)
            return Result<IReadOnlyList<PortalResultListItemDto>>.Failure(resolved.Error);

        var (scope, pet) = resolved.Value;
        var shares = await _reader.ListSharesAsync(scope.TenantId, pet.Id, ct);
        var labShares = shares.Where(s => s.Kind == OwnerResultKind.LabResult).ToDictionary(s => s.ResultId);
        var imagingShares = shares.Where(s => s.Kind == OwnerResultKind.ImagingRecord).ToDictionary(s => s.ResultId);

        var labs = await _reader.ListLabResultsAsync(scope.TenantId, pet.Id, labShares.Keys, ct);
        var imaging = await _reader.ListImagingRecordsAsync(scope.TenantId, pet.Id, imagingShares.Keys, ct);
        var labFiles = await _reader.CountFilesAsync(scope.TenantId, StoredFileOwnerType.LabResult, labs.Select(l => l.Id).ToArray(), ct);
        var imagingFiles = await _reader.CountFilesAsync(scope.TenantId, StoredFileOwnerType.ImagingRecord, imaging.Select(r => r.Id).ToArray(), ct);

        var items = labs
            .Select(l => new PortalResultListItemDto(
                l.Id,
                PortalResultKind.Lab,
                l.ResultDateUtc ?? l.RequestedAtUtc,
                l.TestName,
                null,
                l.Lines.Count(x => x.Flag is LabValueFlag.Low or LabValueFlag.High),
                labFiles.GetValueOrDefault(l.Id),
                labShares[l.Id].OwnerNote is not null,
                labShares[l.Id].SharedAtUtc))
            .Concat(imaging.Select(r => new PortalResultListItemDto(
                r.Id,
                PortalResultKind.Imaging,
                r.PerformedAtUtc,
                ImagingModalityLabels.Of(r.Modality),
                r.Modality,
                0,
                imagingFiles.GetValueOrDefault(r.Id),
                imagingShares[r.Id].OwnerNote is not null,
                imagingShares[r.Id].SharedAtUtc)))
            .OrderByDescending(i => i.DateUtc)
            .ThenByDescending(i => i.ResultId)
            .Take(GetPortalPetResultsQuery.Take)
            .ToList();
        return Result<IReadOnlyList<PortalResultListItemDto>>.Success(items);
    }
}

public sealed class GetPortalLabResultQueryHandler : IRequestHandler<GetPortalLabResultQuery, Result<PortalLabResultDto>>
{
    private readonly PortalSharedResultReader _reader;

    public GetPortalLabResultQueryHandler(PortalSharedResultReader reader) => _reader = reader;

    public async ValueTask<Result<PortalLabResultDto>> Handle(GetPortalLabResultQuery request, CancellationToken ct)
    {
        var resolved = await _reader.ResolvePetAsync(request.OwnerAccountId, request.LinkId, request.PetId, ct);
        if (!resolved.IsSuccess)
            return Result<PortalLabResultDto>.Failure(resolved.Error);

        var tenantId = resolved.Value.Scope.TenantId;
        var found = await _reader.FindLabAsync(tenantId, request.PetId, request.ResultId, ct);
        if (!found.IsSuccess)
            return Result<PortalLabResultDto>.Failure(found.Error);

        var (lab, share) = found.Value;
        var lines = lab.Lines
            .OrderBy(l => l.SortOrder)
            .Select(l => new PortalLabValueDto(l.ParameterName, l.Value, l.Unit, l.ReferenceLow, l.ReferenceHigh, l.Flag))
            .ToList();
        return Result<PortalLabResultDto>.Success(new PortalLabResultDto(
            lab.Id,
            lab.TestName,
            lab.ResultDateUtc ?? lab.RequestedAtUtc,
            await _reader.ClinicNameAsync(lab.ClinicId, ct),
            lab.ResultText,
            share.OwnerNote,
            share.SharedAtUtc,
            lines,
            await _reader.ListFilesAsync(tenantId, StoredFileOwnerType.LabResult, lab.Id, ct)));
    }
}

public sealed class GetPortalImagingResultQueryHandler : IRequestHandler<GetPortalImagingResultQuery, Result<PortalImagingResultDto>>
{
    private readonly PortalSharedResultReader _reader;

    public GetPortalImagingResultQueryHandler(PortalSharedResultReader reader) => _reader = reader;

    public async ValueTask<Result<PortalImagingResultDto>> Handle(GetPortalImagingResultQuery request, CancellationToken ct)
    {
        var resolved = await _reader.ResolvePetAsync(request.OwnerAccountId, request.LinkId, request.PetId, ct);
        if (!resolved.IsSuccess)
            return Result<PortalImagingResultDto>.Failure(resolved.Error);

        var tenantId = resolved.Value.Scope.TenantId;
        var found = await _reader.FindImagingAsync(tenantId, request.PetId, request.ResultId, ct);
        if (!found.IsSuccess)
            return Result<PortalImagingResultDto>.Failure(found.Error);

        var (record, share) = found.Value;
        return Result<PortalImagingResultDto>.Success(new PortalImagingResultDto(
            record.Id,
            record.Modality,
            ImagingModalityLabels.Of(record.Modality),
            record.PerformedAtUtc,
            await _reader.ClinicNameAsync(record.ClinicId, ct),
            share.OwnerNote,
            share.SharedAtUtc,
            await _reader.ListFilesAsync(tenantId, StoredFileOwnerType.ImagingRecord, record.Id, ct)));
    }
}

public sealed class GetPortalResultFileContentQueryHandler : IRequestHandler<GetPortalResultFileContentQuery, Result<StoredFileContent>>
{
    private readonly PortalSharedResultReader _reader;
    private readonly IReadRepository<StoredFile> _files;
    private readonly StoredFileContentReader _contentReader;

    public GetPortalResultFileContentQueryHandler(
        PortalSharedResultReader reader,
        IReadRepository<StoredFile> files,
        StoredFileContentReader contentReader)
    {
        _reader = reader;
        _files = files;
        _contentReader = contentReader;
    }

    public async ValueTask<Result<StoredFileContent>> Handle(GetPortalResultFileContentQuery request, CancellationToken ct)
    {
        var resolved = await _reader.ResolvePetAsync(request.OwnerAccountId, request.LinkId, request.PetId, ct);
        if (!resolved.IsSuccess)
            return Result<StoredFileContent>.Failure(resolved.Error);

        var tenantId = resolved.Value.Scope.TenantId;
        StoredFileOwnerType ownerType;
        Error? ownerError;
        switch (request.Kind)
        {
            case PortalResultKind.Lab:
                ownerType = StoredFileOwnerType.LabResult;
                var lab = await _reader.FindLabAsync(tenantId, request.PetId, request.ResultId, ct);
                ownerError = lab.IsSuccess ? null : lab.Error;
                break;
            case PortalResultKind.Imaging:
                ownerType = StoredFileOwnerType.ImagingRecord;
                var imaging = await _reader.FindImagingAsync(tenantId, request.PetId, request.ResultId, ct);
                ownerError = imaging.IsSuccess ? null : imaging.Error;
                break;
            default:
                return Result<StoredFileContent>.Failure(PortalSharedResultReader.ResultNotFound);
        }

        if (ownerError is not null)
            return Result<StoredFileContent>.Failure(ownerError.Value);

        // Dosya rotadaki sonuca ait ve hazır olmalı (StoredFileContentReader ile aynı kural; sahip erişimi yukarıda portal kuralıyla).
        var file = await _files.FirstOrDefaultAsync(new StoredFileByIdSpec(tenantId, request.FileId), ct);
        if (file is null || file.OwnerType != ownerType || file.OwnerId != request.ResultId || file.Status != StoredFileStatus.Ready)
            return Result<StoredFileContent>.Failure(StoredFileContentReader.NotFoundCode, "Dosya bulunamadı.");

        return await _contentReader.OpenAsync(file, ct);
    }
}

/// <summary>Hayvanın paylaşılmış sonuç satırları (sonucun kendisi ayrıca paylaşılabilirlik kuralıyla okunur).</summary>
public sealed class PortalSharedResultsForPetSpec : Specification<OwnerResultShare>
{
    public PortalSharedResultsForPetSpec(Guid tenantId, Guid petId)
    {
        Query.AsNoTracking();
        Query.Where(s => s.TenantId == tenantId && s.PetId == petId && s.IsShared);
    }
}

public sealed class PortalSharedResultSpec : Specification<OwnerResultShare>
{
    public PortalSharedResultSpec(Guid tenantId, Guid petId, OwnerResultKind kind, Guid resultId)
    {
        Query.AsNoTracking();
        Query.Where(s => s.TenantId == tenantId && s.PetId == petId && s.Kind == kind && s.ResultId == resultId && s.IsShared);
    }
}

public sealed class PortalShareableLabResultsSpec : Specification<LabResult>
{
    public PortalShareableLabResultsSpec(Guid tenantId, Guid petId, IReadOnlyCollection<Guid> ids)
    {
        var array = ids.ToArray();
        Query.AsNoTracking();
        Query.Where(l => l.TenantId == tenantId && l.PetId == petId && array.Contains(l.Id));
        Query.Where(LabResult.IsShareableWithOwner);
        Query.Include(l => l.Lines);
    }
}

public sealed class PortalShareableImagingRecordsSpec : Specification<ImagingRecord>
{
    public PortalShareableImagingRecordsSpec(Guid tenantId, Guid petId, IReadOnlyCollection<Guid> ids)
    {
        var array = ids.ToArray();
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId && r.PetId == petId && array.Contains(r.Id));
        Query.Where(ImagingRecord.IsShareableWithOwner);
    }
}
