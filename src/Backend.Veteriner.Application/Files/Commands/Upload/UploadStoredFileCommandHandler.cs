using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files.Access;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Files.Specs;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.Files.Commands.Upload;

/// <summary>
/// Panelden sahip kayda dosya ekleme: sahip ve kapsam → sayı sınırı → ortak yazma hattı (<see cref="StoredFileWriter"/>: boyut, kota,
/// tür, virüs taraması, içerik).
/// </summary>
public sealed class UploadStoredFileCommandHandler : IRequestHandler<UploadStoredFileCommand, Result<StoredFileDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IEnumerable<IStoredFileOwnerAccess> _ownerAccesses;
    private readonly IRepository<StoredFile> _files;
    private readonly StoredFileWriter _writer;
    private readonly FileStorageOptions _options;

    public UploadStoredFileCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IEnumerable<IStoredFileOwnerAccess> ownerAccesses,
        IRepository<StoredFile> files,
        StoredFileWriter writer,
        IOptions<FileStorageOptions> options)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _ownerAccesses = ownerAccesses;
        _files = files;
        _writer = writer;
        _options = options.Value;
    }

    public async ValueTask<Result<StoredFileDto>> Handle(UploadStoredFileCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Fail("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        if (_clientContext.UserId is not { } userId)
            return Fail("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var owner = await _ownerAccesses.For(request.OwnerType).ResolveForAttachAsync(tenantId, request.OwnerId, ct);
        if (!owner.IsSuccess)
            return Result<StoredFileDto>.Failure(owner.Error);

        var openFiles = await _files.CountAsync(
            new StoredFilesOpenByOwnerSpec(tenantId, request.OwnerType, request.OwnerId), ct);
        if (openFiles >= _options.MaxFilesPerOwner)
        {
            return Fail(
                "Files.LimitReached",
                $"Bir kayda en çok {_options.MaxFilesPerOwner} dosya eklenebilir.");
        }

        var written = await _writer.WriteAsync(
            new StoredFileTarget(tenantId, owner.Value, request.OwnerType, request.OwnerId, userId),
            request.FileName, request.Length, request.Content, request, ct);
        return written.IsSuccess
            ? Result<StoredFileDto>.Success(StoredFileDto.From(written.Value!))
            : Result<StoredFileDto>.Failure(written.Error);
    }

    private static Result<StoredFileDto> Fail(string code, string message)
        => Result<StoredFileDto>.Failure(code, message);
}
