using Ardalis.Specification;
using AwesomeAssertions;
using Backend.Veteriner.Application.CardDocuments;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Files.Commands.Upload;
using Backend.Veteriner.Application.Files.Contracts.Dtos;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.CardDocuments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Users;
using Mediator;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Backend.Veteriner.Application.Tests.CardDocuments;

/// <summary>
/// Kart belgeleri (CARD_DOCUMENTS_API_CONTRACT.md): belge + dosya tek istekte, reddedilen dosyada belge kalmaz; silinmiş karta
/// ekleme yok; başka karta ya da başka kliniğe ait belge yokmuş gibi davranır; belge başına tek dosya; silme dosya erişimini kapatır.
/// </summary>
public sealed class CardDocumentFeaturesTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _clinicId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Pet _pet;

    private readonly Mock<ITenantContext> _tenant = new();
    private readonly Mock<IClientContext> _client = new();
    private readonly Mock<IClinicContext> _clinic = new();
    private readonly Mock<IReadRepository<Pet>> _pets = new();
    private readonly Mock<IReadRepository<Client>> _clients = new();
    private readonly Mock<IRepository<CardDocument>> _documents = new();
    private readonly Mock<IRepository<StoredFile>> _files = new();
    private readonly Mock<IReadRepository<CardDocument>> _readDocuments = new();
    private readonly Mock<IReadRepository<StoredFile>> _readFiles = new();
    private readonly Mock<IReadRepository<User>> _users = new();
    private readonly Mock<IMediator> _mediator = new();
    private readonly List<CardDocument> _added = [];

    public CardDocumentFeaturesTests()
    {
        _pet = new Pet(_tenantId, Guid.NewGuid(), "Pamuk", TestSpeciesIds.Cat, null, null);
        _tenant.SetupGet(t => t.TenantId).Returns(_tenantId);
        _client.SetupGet(c => c.UserId).Returns(_userId);
        _clinic.SetupGet(c => c.ClinicId).Returns(_clinicId);
        _pets.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Pet>>(), It.IsAny<CancellationToken>())).ReturnsAsync(_pet);
        _pets.Setup(r => r.AnyAsync(It.IsAny<ISpecification<Pet>>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _documents.Setup(r => r.CountAsync(It.IsAny<ISpecification<CardDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _documents.Setup(r => r.AddAsync(It.IsAny<CardDocument>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CardDocument d, CancellationToken _) =>
            {
                _added.Add(d);
                return d;
            });
        _users.Setup(r => r.ListAsync(It.IsAny<ISpecification<User, CardDocumentUser>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new CardDocumentUser(_userId, "Dr. Elif", null)]);
    }

    private CreateCardDocumentCommandHandler CreateHandler()
        => new(
            _tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _pets.Object, _clients.Object,
            _documents.Object, _users.Object, Options.Create(new FileStorageOptions { MaxFileBytes = 1024 }), _mediator.Object,
            TimeProvider.System);

    private CreateCardDocumentCommand Command(long length = 10)
        => new(CardDocumentSubject.Pet, _pet.Id, CardDocumentCategory.Consent, " İmzalı ", "onam.pdf", length, new MemoryStream(new byte[10]));

    private static StoredFileDto FileDto(Guid id) => new(id, "onam.pdf", "application/pdf", "Pdf", 10, null, DateTime.UtcNow, Guid.NewGuid());

    private CardDocument ExistingDocument(Guid? clinicId = null, CardDocumentSubject subject = CardDocumentSubject.Pet, Guid? subjectId = null)
    {
        var document = CardDocument.Create(
            _tenantId, clinicId ?? _clinicId, subject, subjectId ?? _pet.Id, CardDocumentCategory.LabResult, null, _userId, DateTime.UtcNow).Value!;
        _documents.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<CardDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);
        _readDocuments.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<CardDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);
        return document;
    }

    private StoredFile ReadyFile(Guid ownerId)
    {
        var file = new StoredFile(_tenantId, _clinicId, StoredFileOwnerType.CardDocument, ownerId, "hemogram.pdf", StoredFileType.Pdf, _userId, DateTime.UtcNow);
        file.MarkReady(10, new string('a', 64), DateTime.UtcNow);
        return file;
    }

    [Fact]
    public async Task Upload_Should_Create_Document_And_Send_File_To_Shared_Pipeline()
    {
        UploadStoredFileCommand? sent = null;
        _mediator.Setup(m => m.Send(It.IsAny<UploadStoredFileCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<StoredFileDto>>, CancellationToken>((c, _) => sent = (UploadStoredFileCommand)c)
            .Returns((IRequest<Result<StoredFileDto>> _, CancellationToken _) => ValueTask.FromResult(Result<StoredFileDto>.Success(FileDto(Guid.NewGuid()))));

        var result = await CreateHandler().Handle(Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var document = _added.Should().ContainSingle().Subject;
        document.ClinicId.Should().Be(_clinicId);
        sent!.OwnerType.Should().Be(StoredFileOwnerType.CardDocument);
        sent.OwnerId.Should().Be(document.Id);
        result.Value!.Category.Should().Be(CardDocumentCategory.Consent);
        result.Value.Description.Should().Be("İmzalı");
        result.Value.CreatedByName.Should().Be("Dr. Elif");
        _documents.Verify(r => r.DeleteAsync(It.IsAny<CardDocument>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Rejected_File_Should_Remove_Document()
    {
        _mediator.Setup(m => m.Send(It.IsAny<UploadStoredFileCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<Result<StoredFileDto>> _, CancellationToken _) =>
                ValueTask.FromResult(Result<StoredFileDto>.Failure("Files.UnsupportedType", "tür")));

        var result = await CreateHandler().Handle(Command(), CancellationToken.None);

        result.Error.Code.Should().Be("Files.UnsupportedType");
        var document = _added.Should().ContainSingle().Subject;
        _documents.Verify(r => r.DeleteAsync(document, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Deleted_Pet_Should_Not_Accept_Documents()
    {
        _pet.Delete(Guid.NewGuid(), DateTime.UtcNow, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();

        var result = await CreateHandler().Handle(Command(), CancellationToken.None);

        result.Error.Code.Should().Be("Pets.Deleted");
        _added.Should().BeEmpty();
        _mediator.Verify(m => m.Send(It.IsAny<UploadStoredFileCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Upload_Without_Active_Clinic_Should_Be_Rejected()
    {
        _clinic.SetupGet(c => c.ClinicId).Returns((Guid?)null);

        (await CreateHandler().Handle(Command(), CancellationToken.None)).Error.Code.Should().Be("CardDocuments.ClinicScopeRequired");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Oversized_File_Should_Be_Rejected_Before_Document_Is_Written()
    {
        (await CreateHandler().Handle(Command(length: 2048), CancellationToken.None)).Error.Code.Should().Be("Files.TooLarge");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Card_Limit_Should_Be_Enforced()
    {
        _documents.Setup(r => r.CountAsync(It.IsAny<ISpecification<CardDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CardDocumentRules.MaxDocumentsPerCard);

        (await CreateHandler().Handle(Command(), CancellationToken.None)).Error.Code.Should().Be("CardDocuments.LimitReached");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Document_With_File_Should_Not_Accept_Second_File()
    {
        var document = ExistingDocument();
        _readFiles.Setup(r => r.CountAsync(It.IsAny<ISpecification<StoredFile>>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var access = new CardDocumentFileOwnerAccess(_clinic.Object, ClinicReadScopeResolverMock.Default().Object, _readDocuments.Object, _readFiles.Object);

        var result = await access.ResolveForAttachAsync(_tenantId, document.Id, CancellationToken.None);

        result.Error.Code.Should().Be("CardDocuments.FileAlreadyAttached");
    }

    [Fact]
    public async Task Client_Document_Should_Not_Open_Through_Pet_Route()
    {
        var document = ExistingDocument(subject: CardDocumentSubject.Client, subjectId: Guid.NewGuid());
        var handler = ContentHandler();

        var result = await handler.Handle(new GetCardDocumentContentQuery(CardDocumentSubject.Pet, _pet.Id, document.Id), CancellationToken.None);

        result.Error.Code.Should().Be(CardDocumentRules.NotFoundCode);
    }

    [Fact]
    public async Task Document_Of_Another_Clinic_Should_Not_Open()
    {
        var document = ExistingDocument(clinicId: Guid.NewGuid());

        var result = await ContentHandler().Handle(new GetCardDocumentContentQuery(CardDocumentSubject.Pet, _pet.Id, document.Id), CancellationToken.None);

        result.Error.Code.Should().Be(CardDocumentRules.NotFoundCode);
    }

    [Fact]
    public async Task Deleted_Document_Should_Not_Open()
    {
        var document = ExistingDocument();
        document.Delete(_userId, DateTime.UtcNow);

        var result = await ContentHandler().Handle(new GetCardDocumentContentQuery(CardDocumentSubject.Pet, _pet.Id, document.Id), CancellationToken.None);

        result.Error.Code.Should().Be(CardDocumentRules.NotFoundCode);
    }

    [Fact]
    public async Task Delete_Should_Soft_Delete_Document_And_Close_Its_File()
    {
        var document = ExistingDocument();
        var file = ReadyFile(document.Id);
        _files.Setup(r => r.ListAsync(It.IsAny<ISpecification<StoredFile>>(), It.IsAny<CancellationToken>())).ReturnsAsync([file]);
        var handler = new DeleteCardDocumentCommandHandler(
            _tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _pets.Object, _clients.Object,
            _documents.Object, new StoredFileAccessCloser(_files.Object), TimeProvider.System);

        var result = await handler.Handle(new DeleteCardDocumentCommand(CardDocumentSubject.Pet, _pet.Id, document.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        document.IsDeleted.Should().BeTrue();
        document.DeletedByUserId.Should().Be(_userId);
        file.Status.Should().Be(StoredFileStatus.Deleted);
        _documents.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task List_Should_Skip_Documents_Whose_Upload_Did_Not_Finish()
    {
        var finished = CardDocument.Create(_tenantId, _clinicId, CardDocumentSubject.Pet, _pet.Id, CardDocumentCategory.Photo, "yara", _userId, DateTime.UtcNow).Value!;
        var unfinished = CardDocument.Create(_tenantId, _clinicId, CardDocumentSubject.Pet, _pet.Id, CardDocumentCategory.Other, null, _userId, DateTime.UtcNow).Value!;
        _readDocuments.Setup(r => r.ListAsync(It.IsAny<ISpecification<CardDocument>>(), It.IsAny<CancellationToken>())).ReturnsAsync([finished, unfinished]);
        _readFiles.Setup(r => r.ListAsync(It.IsAny<ISpecification<StoredFile>>(), It.IsAny<CancellationToken>())).ReturnsAsync([ReadyFile(finished.Id)]);
        var handler = new GetCardDocumentsQueryHandler(
            _tenant.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _pets.Object, _clients.Object,
            _readDocuments.Object, _readFiles.Object, _users.Object);

        var result = await handler.Handle(new GetCardDocumentsQuery(CardDocumentSubject.Pet, _pet.Id), CancellationToken.None);

        var row = result.Value!.Should().ContainSingle().Subject;
        row.Id.Should().Be(finished.Id);
        row.File.FileName.Should().Be("hemogram.pdf");
        row.CreatedByName.Should().Be("Dr. Elif");
    }

    private GetCardDocumentContentQueryHandler ContentHandler()
        => new(
            _tenant.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _readDocuments.Object, _readFiles.Object,
            new StoredFileContentReader([], _readFiles.Object, Mock.Of<IFileStorage>(), NullLogger<StoredFileContentReader>.Instance));
}
