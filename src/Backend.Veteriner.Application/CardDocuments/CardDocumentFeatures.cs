using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Access;
using Backend.Veteriner.Application.Files.Commands.Upload;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Files.Queries.CreateAccessUrl;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.CardDocuments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Users;
using Mediator;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.CardDocuments;

// Hasta ve müşteri kartı belgeleri (P4-2; CARD_DOCUMENTS_API_CONTRACT.md). İzin uç politikasındadır: hasta belgesi Pets.Read /
// Pets.Update, müşteri belgesi Clients.Read / Clients.Update. Kapsam: kiracı + aktif klinik bağlamı + klinik ataması.

/// <summary>Kart belgesi; <see cref="File"/> belgenin tek dosyasıdır (ad, boyut, içerik türü).</summary>
public sealed record CardDocumentDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] CardDocumentSubject Subject,
    Guid SubjectId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] CardDocumentCategory Category,
    string? Description,
    Guid ClinicId,
    Guid CreatedByUserId,
    string? CreatedByName,
    DateTime CreatedAtUtc,
    StoredFileDto File);

public sealed record CreateCardDocumentCommand(
    CardDocumentSubject Subject,
    Guid SubjectId,
    CardDocumentCategory Category,
    string? Description,
    string? FileName,
    long Length,
    [property: JsonIgnore] Stream Content)
    : IRequest<Result<CardDocumentDto>>, IAuditableRequest
{
    public string AuditAction => "CardDocument.Create";

    public string? AuditTarget => $"{Subject}Id={SubjectId}";
}

public sealed record DeleteCardDocumentCommand(CardDocumentSubject Subject, Guid SubjectId, Guid DocumentId)
    : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "CardDocument.Delete";

    public string? AuditTarget => $"{Subject}Id={SubjectId};CardDocumentId={DocumentId}";
}

public sealed record GetCardDocumentsQuery(CardDocumentSubject Subject, Guid SubjectId)
    : IRequest<Result<IReadOnlyList<CardDocumentDto>>>;

public sealed record GetCardDocumentContentQuery(CardDocumentSubject Subject, Guid SubjectId, Guid DocumentId)
    : IRequest<Result<StoredFileContent>>;

public sealed record CreateCardDocumentAccessUrlQuery(CardDocumentSubject Subject, Guid SubjectId, Guid DocumentId)
    : IRequest<Result<StoredFileAccessUrlDto>>;

/// <summary>Kart belgesi kuralları (tek yer): kapsam, kart durumu, kart başına sınır.</summary>
public static class CardDocumentRules
{
    public const string NotFoundCode = "CardDocuments.NotFound";

    /// <summary>Kart başına en çok açık belge (eski programdan toplu taşımaya yeter, kötüye kullanımı sınırlar).</summary>
    public const int MaxDocumentsPerCard = 500;

    public static Error NotFound() => new(NotFoundCode, "Belge bulunamadı.");

    public static Error SubjectNotFound(CardDocumentSubject subject) => subject == CardDocumentSubject.Pet
        ? new Error("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.")
        : new Error("Clients.NotFound", "Müşteri bulunamadı.");

    /// <summary>Okuma: kart kiracıda var (silinmiş kartın belgeleri de okunur).</summary>
    public static async Task<Result> EnsureSubjectReadableAsync(
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        Guid tenantId,
        CardDocumentSubject subject,
        Guid subjectId,
        CancellationToken ct)
    {
        var exists = subject == CardDocumentSubject.Pet
            ? await pets.AnyAsync(new PetByIdSpec(tenantId, subjectId), ct)
            : await clients.AnyAsync(new ClientByIdSpec(tenantId, subjectId), ct);
        return exists ? Result.Success() : Result.Failure(SubjectNotFound(subject));
    }

    /// <summary>Ekleme ve silme: kart var ve silinmemiş (ADR-054 K3).</summary>
    public static async Task<Result> EnsureSubjectWritableAsync(
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        Guid tenantId,
        CardDocumentSubject subject,
        Guid subjectId,
        CancellationToken ct)
    {
        if (subject == CardDocumentSubject.Pet)
        {
            var pet = await pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, subjectId), ct);
            return pet is null ? Result.Failure(SubjectNotFound(subject)) : pet.EnsureNotDeleted();
        }

        var client = await clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, subjectId), ct);
        return client is null ? Result.Failure(SubjectNotFound(subject)) : client.EnsureNotDeleted();
    }

    /// <summary>
    /// Okunabilir belge: kiracı, silinmemiş, aktif klinik bağlamı ve klinik ataması; <paramref name="subject"/> verilirse belge o
    /// karta ait olmalı. Kapsam dışı belge yokmuş gibi davranır (IDOR).
    /// </summary>
    public static async Task<CardDocument?> FindReadableAsync(
        IReadRepositoryBase<CardDocument> documents,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid tenantId,
        Guid documentId,
        (CardDocumentSubject Subject, Guid SubjectId)? subject,
        CancellationToken ct)
    {
        var document = await documents.FirstOrDefaultAsync(new CardDocumentByIdSpec(tenantId, documentId), ct);
        if (document is null
            || document.IsDeleted
            || (subject is { } s && (document.Subject != s.Subject || document.SubjectId != s.SubjectId))
            || (clinicContext.ClinicId is { } contextClinicId && document.ClinicId != contextClinicId))
        {
            return null;
        }

        var scope = await scopeResolver.ResolveAsync(tenantId, document.ClinicId, ct);
        return scope.IsSuccess ? document : null;
    }

    public static Result<T> MissingTenant<T>()
        => Result<T>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
}

/// <summary>Belgenin dosyası: okuma belge kapsamıyla aynı; ekleme yalnız dosyası olmayan, silinmemiş belgeye (belge başına tek dosya).</summary>
internal sealed class CardDocumentFileOwnerAccess(
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<CardDocument> documents,
    IReadRepository<StoredFile> files) : IStoredFileOwnerAccess
{
    public StoredFileOwnerType OwnerType => StoredFileOwnerType.CardDocument;

    public async Task<Result<Guid>> ResolveForReadAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
    {
        var document = await CardDocumentRules.FindReadableAsync(documents, clinicContext, scopeResolver, tenantId, ownerId, null, ct);
        return document is null ? Result<Guid>.Failure(CardDocumentRules.NotFound()) : Result<Guid>.Success(document.ClinicId);
    }

    public async Task<Result<Guid>> ResolveForAttachAsync(Guid tenantId, Guid ownerId, CancellationToken ct)
    {
        var document = await CardDocumentRules.FindReadableAsync(documents, clinicContext, scopeResolver, tenantId, ownerId, null, ct);
        if (document is null)
            return Result<Guid>.Failure(CardDocumentRules.NotFound());

        var open = await files.CountAsync(new StoredFilesOpenByOwnerSpec(tenantId, OwnerType, document.Id), ct);
        return open > 0
            ? Result<Guid>.Failure("CardDocuments.FileAlreadyAttached", "Belgenin dosyası zaten yüklü.")
            : Result<Guid>.Success(document.ClinicId);
    }
}

/// <summary>
/// Belge + dosya tek istekte: belge kaydı yazılır, dosya genel yükleme hattından geçer (boyut, deneme kotası, tür, virüs taraması).
/// Dosya reddedilirse belge kaydı geri silinir; istemci yarım belge görmez.
/// </summary>
public sealed class CreateCardDocumentCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Pet> pets,
    IReadRepository<Client> clients,
    IRepository<CardDocument> documents,
    IReadRepository<User> users,
    IOptions<FileStorageOptions> fileOptions,
    IMediator mediator,
    TimeProvider timeProvider)
    : IRequestHandler<CreateCardDocumentCommand, Result<CardDocumentDto>>
{
    public async ValueTask<Result<CardDocumentDto>> Handle(CreateCardDocumentCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return CardDocumentRules.MissingTenant<CardDocumentDto>();
        if (clientContext.UserId is not { } userId)
            return Result<CardDocumentDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");
        if (clinicContext.ClinicId is not { } clinicId)
        {
            return Result<CardDocumentDto>.Failure(
                "CardDocuments.ClinicScopeRequired",
                "Belge eklemek için aktif klinik seçili olmalıdır.");
        }

        var scope = await scopeResolver.ResolveAsync(tenantId, clinicId, ct);
        if (!scope.IsSuccess)
            return Result<CardDocumentDto>.Failure(scope.Error);

        var writable = await CardDocumentRules.EnsureSubjectWritableAsync(pets, clients, tenantId, request.Subject, request.SubjectId, ct);
        if (!writable.IsSuccess)
            return Result<CardDocumentDto>.Failure(writable.Error);

        // Boş ve büyük dosya belge kaydı açılmadan reddedilir; tür ve virüs kontrolü yükleme hattındadır.
        var maxBytes = fileOptions.Value.EffectiveMaxFileBytes;
        if (request.Length <= 0)
            return Result<CardDocumentDto>.Failure("Files.Validation", "Dosya boş olamaz.");
        if (request.Length > maxBytes)
            return Result<CardDocumentDto>.Failure("Files.TooLarge", $"Dosya en çok {maxBytes / (1024 * 1024)} MB olabilir.");

        var count = await documents.CountAsync(new CardDocumentsOpenBySubjectSpec(tenantId, request.Subject, request.SubjectId), ct);
        if (count >= CardDocumentRules.MaxDocumentsPerCard)
        {
            return Result<CardDocumentDto>.Failure(
                "CardDocuments.LimitReached",
                $"Bir karta en çok {CardDocumentRules.MaxDocumentsPerCard} belge eklenebilir.");
        }

        var created = CardDocument.Create(
            tenantId, clinicId, request.Subject, request.SubjectId, request.Category, request.Description, userId,
            timeProvider.GetUtcNow().UtcDateTime);
        if (!created.IsSuccess)
            return Result<CardDocumentDto>.Failure(created.Error);

        var document = created.Value!;
        await documents.AddAsync(document, ct);
        await documents.SaveChangesAsync(ct);

        var upload = await mediator.Send(
            new UploadStoredFileCommand(StoredFileOwnerType.CardDocument, document.Id, request.FileName, request.Length, request.Content), ct);
        if (!upload.IsSuccess)
        {
            await documents.DeleteAsync(document, CancellationToken.None);
            await documents.SaveChangesAsync(CancellationToken.None);
            return Result<CardDocumentDto>.Failure(upload.Error);
        }

        var names = await CardDocumentUserNames.LoadAsync(users, [userId], ct);
        return Result<CardDocumentDto>.Success(CardDocumentMapping.ToDto(document, upload.Value!, names));
    }
}

/// <summary>Yumuşak silme: belge listeden kalkar, dosyasının erişimi aynı kayıtta kapanır (fiziksel içerik bakım kuralına kalır).</summary>
public sealed class DeleteCardDocumentCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Pet> pets,
    IReadRepository<Client> clients,
    IRepository<CardDocument> documents,
    StoredFileAccessCloser fileCloser,
    TimeProvider timeProvider)
    : IRequestHandler<DeleteCardDocumentCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteCardDocumentCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        if (clientContext.UserId is not { } userId)
            return Result.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var writable = await CardDocumentRules.EnsureSubjectWritableAsync(pets, clients, tenantId, request.Subject, request.SubjectId, ct);
        if (!writable.IsSuccess)
            return writable;

        var document = await CardDocumentRules.FindReadableAsync(
            documents, clinicContext, scopeResolver, tenantId, request.DocumentId, (request.Subject, request.SubjectId), ct);
        if (document is null)
            return Result.Failure(CardDocumentRules.NotFound());

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        document.Delete(userId, nowUtc);
        await fileCloser.MarkOwnerFilesDeletedAsync(tenantId, StoredFileOwnerType.CardDocument, document.Id, userId, nowUtc, ct);
        await documents.UpdateAsync(document, ct);
        await documents.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>Kartın belgeleri, yeniden eskiye; dosyası hazır olmayan (yüklemesi sürüp yarım kalan) belge listelenmez.</summary>
public sealed class GetCardDocumentsQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Pet> pets,
    IReadRepository<Client> clients,
    IReadRepository<CardDocument> documents,
    IReadRepository<StoredFile> files,
    IReadRepository<User> users)
    : IRequestHandler<GetCardDocumentsQuery, Result<IReadOnlyList<CardDocumentDto>>>
{
    public async ValueTask<Result<IReadOnlyList<CardDocumentDto>>> Handle(GetCardDocumentsQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return CardDocumentRules.MissingTenant<IReadOnlyList<CardDocumentDto>>();

        var readable = await CardDocumentRules.EnsureSubjectReadableAsync(pets, clients, tenantId, request.Subject, request.SubjectId, ct);
        if (!readable.IsSuccess)
            return Result<IReadOnlyList<CardDocumentDto>>.Failure(readable.Error);

        var scope = await scopeResolver.ResolveAsync(tenantId, clinicContext.ClinicId, ct);
        if (!scope.IsSuccess)
            return Result<IReadOnlyList<CardDocumentDto>>.Failure(scope.Error);

        var rows = await documents.ListAsync(
            new CardDocumentsBySubjectSpec(tenantId, request.Subject, request.SubjectId, scope.Value!), ct);
        if (rows.Count == 0)
            return Result<IReadOnlyList<CardDocumentDto>>.Success([]);

        var readyFiles = (await files.ListAsync(new CardDocumentReadyFilesSpec(tenantId, rows.Select(r => r.Id).ToArray()), ct))
            .GroupBy(f => f.OwnerId)
            .ToDictionary(g => g.Key, g => g.First());
        var names = await CardDocumentUserNames.LoadAsync(users, rows.Select(r => r.CreatedByUserId).Distinct().ToArray(), ct);

        return Result<IReadOnlyList<CardDocumentDto>>.Success(rows
            .Where(r => readyFiles.ContainsKey(r.Id))
            .Select(r => CardDocumentMapping.ToDto(r, StoredFileDto.From(readyFiles[r.Id]), names))
            .ToList());
    }
}

/// <summary>Belgenin dosya akışı (Bearer); belge karta ait ve okunabilir olmalı.</summary>
public sealed class GetCardDocumentContentQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<CardDocument> documents,
    IReadRepository<StoredFile> files,
    StoredFileContentReader reader)
    : IRequestHandler<GetCardDocumentContentQuery, Result<StoredFileContent>>
{
    public async ValueTask<Result<StoredFileContent>> Handle(GetCardDocumentContentQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return CardDocumentRules.MissingTenant<StoredFileContent>();

        var file = await CardDocumentFiles.FindReadyAsync(
            documents, files, clinicContext, scopeResolver, tenantId, request.Subject, request.SubjectId, request.DocumentId, ct);
        return file is null ? Result<StoredFileContent>.Failure(CardDocumentRules.NotFound()) : await reader.OpenAsync(file, ct);
    }
}

/// <summary>Önizleme (<c>&lt;img&gt;</c>, PDF çerçevesi) için kısa ömürlü imzalı URL; imzalama genel dosya kuralındadır.</summary>
public sealed class CreateCardDocumentAccessUrlQueryHandler(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<CardDocument> documents,
    IReadRepository<StoredFile> files,
    IMediator mediator)
    : IRequestHandler<CreateCardDocumentAccessUrlQuery, Result<StoredFileAccessUrlDto>>
{
    public async ValueTask<Result<StoredFileAccessUrlDto>> Handle(CreateCardDocumentAccessUrlQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return CardDocumentRules.MissingTenant<StoredFileAccessUrlDto>();

        var file = await CardDocumentFiles.FindReadyAsync(
            documents, files, clinicContext, scopeResolver, tenantId, request.Subject, request.SubjectId, request.DocumentId, ct);
        if (file is null)
            return Result<StoredFileAccessUrlDto>.Failure(CardDocumentRules.NotFound());

        return await mediator.Send(new CreateStoredFileAccessUrlQuery(StoredFileOwnerType.CardDocument, file.OwnerId, file.Id), ct);
    }
}

internal static class CardDocumentFiles
{
    public static async Task<StoredFile?> FindReadyAsync(
        IReadRepository<CardDocument> documents,
        IReadRepository<StoredFile> files,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid tenantId,
        CardDocumentSubject subject,
        Guid subjectId,
        Guid documentId,
        CancellationToken ct)
    {
        var document = await CardDocumentRules.FindReadableAsync(
            documents, clinicContext, scopeResolver, tenantId, documentId, (subject, subjectId), ct);
        if (document is null)
            return null;

        return await files.FirstOrDefaultAsync(
            new StoredFilesReadyByOwnerSpec(tenantId, StoredFileOwnerType.CardDocument, document.Id), ct);
    }
}

internal static class CardDocumentMapping
{
    public static CardDocumentDto ToDto(CardDocument document, StoredFileDto file, IReadOnlyDictionary<Guid, string?> names)
        => new(
            document.Id,
            document.Subject,
            document.SubjectId,
            document.Category,
            document.Description,
            document.ClinicId,
            document.CreatedByUserId,
            names.GetValueOrDefault(document.CreatedByUserId),
            document.CreatedAtUtc,
            file);
}

internal static class CardDocumentUserNames
{
    public static async Task<IReadOnlyDictionary<Guid, string?>> LoadAsync(
        IReadRepository<User> users,
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct)
        => (await users.ListAsync(new CardDocumentUsersSpec(userIds), ct))
            .ToDictionary(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email));
}

public sealed record CardDocumentUser(Guid Id, string? DisplayName, string? Email);

public sealed class CardDocumentUsersSpec : Specification<User, CardDocumentUser>
{
    public CardDocumentUsersSpec(IReadOnlyCollection<Guid> userIds)
    {
        Query.AsNoTracking();
        Query.Where(u => userIds.Contains(u.Id));
        Query.Select(u => new CardDocumentUser(u.Id, u.DisplayName, u.Email));
    }
}

public sealed class CardDocumentByIdSpec : Specification<CardDocument>, ISingleResultSpecification<CardDocument>
{
    public CardDocumentByIdSpec(Guid tenantId, Guid id)
        => Query.Where(d => d.TenantId == tenantId && d.Id == id);
}

/// <summary>Kartın silinmemiş belgeleri (kart başına sınır; kapsamdan bağımsız sayılır).</summary>
public sealed class CardDocumentsOpenBySubjectSpec : Specification<CardDocument>
{
    public CardDocumentsOpenBySubjectSpec(Guid tenantId, CardDocumentSubject subject, Guid subjectId)
        => Query.Where(d => d.TenantId == tenantId && d.Subject == subject && d.SubjectId == subjectId && d.DeletedAtUtc == null);
}

public sealed class CardDocumentsBySubjectSpec : Specification<CardDocument>
{
    public CardDocumentsBySubjectSpec(Guid tenantId, CardDocumentSubject subject, Guid subjectId, ClinicReadScope scope)
    {
        Query.AsNoTracking();
        Query.Where(d => d.TenantId == tenantId && d.Subject == subject && d.SubjectId == subjectId && d.DeletedAtUtc == null);
        Query.ApplyClinicScope(scope.SingleClinicId, scope.AccessibleClinicIds);
        Query.OrderByDescending(d => d.CreatedAtUtc).ThenByDescending(d => d.Id);
    }
}

public sealed class CardDocumentReadyFilesSpec : Specification<StoredFile>
{
    public CardDocumentReadyFilesSpec(Guid tenantId, IReadOnlyCollection<Guid> documentIds)
    {
        Query.AsNoTracking();
        Query.Where(f => f.TenantId == tenantId
                         && f.OwnerType == StoredFileOwnerType.CardDocument
                         && documentIds.Contains(f.OwnerId)
                         && f.Status == StoredFileStatus.Ready);
    }
}
