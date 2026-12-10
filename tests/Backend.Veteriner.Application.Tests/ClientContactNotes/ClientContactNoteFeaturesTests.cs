using Ardalis.Specification;
using AwesomeAssertions;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tests.TestHelpers;
using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Users;
using Moq;

namespace Backend.Veteriner.Application.Tests.ClientContactNotes;

/// <summary>
/// Görüşme notları (CLIENT_CONTACT_NOTES_API_CONTRACT.md): aktif klinikte yazılır; silinmiş ya da peşin müşteriye yazılmaz; hasta
/// müşterinin olmalı; başkasının notunu yalnız yönetme izni olan değiştirir; başka müşteriye ya da kliniğe ait not yokmuş gibi davranır.
/// </summary>
public sealed class ClientContactNoteFeaturesTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _clinicId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Client _customer;

    private readonly Mock<ITenantContext> _tenant = new();
    private readonly Mock<IClientContext> _client = new();
    private readonly Mock<IClinicContext> _clinic = new();
    private readonly Mock<IReadRepository<Client>> _clients = new();
    private readonly Mock<IReadRepository<Pet>> _pets = new();
    private readonly Mock<IRepository<ClientContactNote>> _notes = new();
    private readonly Mock<IReadRepository<ClientContactNote>> _readNotes = new();
    private readonly Mock<IReadRepository<User>> _users = new();
    private readonly Mock<ICurrentUserPermissionChecker> _permissions = new();
    private readonly List<ClientContactNote> _added = [];

    public ClientContactNoteFeaturesTests()
    {
        _customer = new Client(_tenantId, "Ayşe Yılmaz", DateTime.UtcNow);
        _tenant.SetupGet(t => t.TenantId).Returns(_tenantId);
        _client.SetupGet(c => c.UserId).Returns(_userId);
        _clinic.SetupGet(c => c.ClinicId).Returns(_clinicId);
        _clients.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Client>>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => _customer);
        _pets.Setup(r => r.AnyAsync(It.IsAny<ISpecification<Pet>>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _pets.Setup(r => r.ListAsync(It.IsAny<ISpecification<Pet, ClientContactNotePet>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _notes.Setup(r => r.AddAsync(It.IsAny<ClientContactNote>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientContactNote n, CancellationToken _) =>
            {
                _added.Add(n);
                return n;
            });
        _users.Setup(r => r.ListAsync(It.IsAny<ISpecification<User, ClientContactNoteUser>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ClientContactNoteUser(_userId, "Sekreter Ayşe", null)]);
        _permissions.Setup(p => p.HasPermission(PermissionCatalog.ClientContactNotes.Create)).Returns(true);
    }

    private static ClientContactNoteInput Input(string text = "Borcu hatırlattım", Guid? petId = null, DateOnly? followUpOn = null)
        => new(ClientContactChannel.Phone, text, null, petId, followUpOn);

    private CreateClientContactNoteCommandHandler CreateHandler()
        => new(_tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _clients.Object, _pets.Object,
            _notes.Object, _users.Object, _permissions.Object, TimeProvider.System);

    private UpdateClientContactNoteCommandHandler UpdateHandler()
        => new(_tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _clients.Object, _pets.Object,
            _notes.Object, _users.Object, _permissions.Object, TimeProvider.System);

    private DeleteClientContactNoteCommandHandler DeleteHandler()
        => new(_tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _clients.Object, _notes.Object,
            _permissions.Object, TimeProvider.System);

    private GetClientContactNotesQueryHandler ListHandler()
        => new(_tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _clients.Object, _pets.Object,
            _readNotes.Object, _users.Object, _permissions.Object);

    private ClientContactNote ExistingNote(Guid? authorId = null, Guid? clinicId = null, Guid? clientId = null)
    {
        var note = ClientContactNote.Create(
            _tenantId, clinicId ?? _clinicId, clientId ?? _customer.Id, null, DateTime.UtcNow.AddHours(-1),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), ClientContactChannel.Phone, "Aradım, açmadı", null, authorId ?? _userId,
            DateTime.UtcNow).Value!;
        _notes.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<ClientContactNote>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(note);
        return note;
    }

    [Fact]
    public async Task Create_Should_Write_Note_In_Active_Clinic_With_Author()
    {
        var result = await CreateHandler().Handle(
            new CreateClientContactNoteCommand(_customer.Id, Input(followUpOn: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2))),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var note = _added.Should().ContainSingle().Subject;
        note.ClinicId.Should().Be(_clinicId);
        note.CreatedByUserId.Should().Be(_userId);
        result.Value!.CreatedByName.Should().Be("Sekreter Ayşe");
        result.Value.CanEdit.Should().BeTrue();
        result.Value.ContactedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Create_Should_Treat_Unspecified_Time_As_Utc()
    {
        var given = DateTime.SpecifyKind(DateTime.UtcNow.AddHours(-2), DateTimeKind.Unspecified);

        var result = await CreateHandler().Handle(
            new CreateClientContactNoteCommand(_customer.Id, Input() with { ContactedAtUtc = given }), CancellationToken.None);

        result.Value!.ContactedAtUtc.Should().Be(DateTime.SpecifyKind(given, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Create_Should_Require_Active_Clinic()
    {
        _clinic.SetupGet(c => c.ClinicId).Returns((Guid?)null);

        var result = await CreateHandler().Handle(new CreateClientContactNoteCommand(_customer.Id, Input()), CancellationToken.None);

        result.Error.Code.Should().Be("ClientContactNotes.ClinicScopeRequired");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_Should_Reject_Deleted_Client()
    {
        _customer.Delete(Guid.NewGuid(), DateTime.UtcNow, RecordDeletionBlockers.None);

        var result = await CreateHandler().Handle(new CreateClientContactNoteCommand(_customer.Id, Input()), CancellationToken.None);

        result.Error.Code.Should().Be("Clients.Deleted");
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_Should_Reject_Walk_In_Client()
    {
        var walkIn = Client.CreateWalkIn(_tenantId, DateTime.UtcNow);
        _clients.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Client>>(), It.IsAny<CancellationToken>())).ReturnsAsync(walkIn);

        var result = await CreateHandler().Handle(new CreateClientContactNoteCommand(walkIn.Id, Input()), CancellationToken.None);

        result.Error.Code.Should().Be("Clients.WalkInReadOnly");
    }

    [Fact]
    public async Task Create_Should_Reject_Pet_Of_Another_Client()
    {
        _pets.Setup(r => r.AnyAsync(It.IsAny<ISpecification<Pet>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await CreateHandler().Handle(
            new CreateClientContactNoteCommand(_customer.Id, Input(petId: Guid.NewGuid())), CancellationToken.None);

        result.Error.Code.Should().Be(ClientContactNote.ValidationCode);
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task Author_Should_Update_Own_Note()
    {
        var note = ExistingNote();

        var result = await UpdateHandler().Handle(
            new UpdateClientContactNoteCommand(_customer.Id, note.Id, Input("Yarın gelecek")), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        note.Text.Should().Be("Yarın gelecek");
        note.UpdatedByUserId.Should().Be(_userId);
        _notes.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_Without_Time_Should_Keep_Contact_Time()
    {
        var note = ExistingNote();
        var before = note.ContactedAtUtc;

        await UpdateHandler().Handle(new UpdateClientContactNoteCommand(_customer.Id, note.Id, Input("x")), CancellationToken.None);

        note.ContactedAtUtc.Should().Be(before);
    }

    [Fact]
    public async Task Other_User_Without_Manage_Should_Not_Change_Note()
    {
        var note = ExistingNote(authorId: Guid.NewGuid());

        var update = await UpdateHandler().Handle(
            new UpdateClientContactNoteCommand(_customer.Id, note.Id, Input("değişti")), CancellationToken.None);
        var delete = await DeleteHandler().Handle(new DeleteClientContactNoteCommand(_customer.Id, note.Id), CancellationToken.None);

        update.Error.Code.Should().Be("ClientContactNotes.EditForbidden");
        delete.Error.Code.Should().Be("ClientContactNotes.EditForbidden");
        note.Text.Should().Be("Aradım, açmadı");
        note.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task Manager_Should_Delete_Others_Note()
    {
        _permissions.Setup(p => p.HasPermission(PermissionCatalog.ClientContactNotes.Manage)).Returns(true);
        var note = ExistingNote(authorId: Guid.NewGuid());

        var result = await DeleteHandler().Handle(new DeleteClientContactNoteCommand(_customer.Id, note.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        note.IsDeleted.Should().BeTrue();
        note.DeletedByUserId.Should().Be(_userId);
    }

    [Fact]
    public async Task Note_Of_Another_Client_Or_Clinic_Should_Be_Not_Found()
    {
        var otherClient = ExistingNote(clientId: Guid.NewGuid());
        (await DeleteHandler().Handle(new DeleteClientContactNoteCommand(_customer.Id, otherClient.Id), CancellationToken.None))
            .Error.Code.Should().Be(ClientContactNoteRules.NotFoundCode);

        var otherClinic = ExistingNote(clinicId: Guid.NewGuid());
        (await UpdateHandler().Handle(new UpdateClientContactNoteCommand(_customer.Id, otherClinic.Id, Input()), CancellationToken.None))
            .Error.Code.Should().Be(ClientContactNoteRules.NotFoundCode);
    }

    [Fact]
    public async Task List_Should_Mark_Only_Editable_Notes()
    {
        var own = ExistingNote();
        var others = ExistingNote(authorId: Guid.NewGuid());
        _readNotes.Setup(r => r.ListAsync(It.IsAny<ISpecification<ClientContactNote>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([own, others]);

        var result = await ListHandler().Handle(new GetClientContactNotesQuery(_customer.Id), CancellationToken.None);

        result.Value!.Select(n => n.CanEdit).Should().Equal(true, false);
    }

    [Fact]
    public async Task List_Of_Deleted_Client_Should_Be_Read_Only()
    {
        var own = ExistingNote();
        _readNotes.Setup(r => r.ListAsync(It.IsAny<ISpecification<ClientContactNote>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([own]);
        _customer.Delete(Guid.NewGuid(), DateTime.UtcNow, RecordDeletionBlockers.None);

        var result = await ListHandler().Handle(new GetClientContactNotesQuery(_customer.Id), CancellationToken.None);

        result.Value!.Should().ContainSingle().Which.CanEdit.Should().BeFalse();
    }

    [Fact]
    public async Task List_Should_Return_Not_Found_For_Unknown_Client()
    {
        _clients.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<Client>>(), It.IsAny<CancellationToken>())).ReturnsAsync((Client?)null);

        var result = await ListHandler().Handle(new GetClientContactNotesQuery(Guid.NewGuid()), CancellationToken.None);

        result.Error.Code.Should().Be("Clients.NotFound");
    }

    private CompleteClientContactFollowUpCommandHandler FollowUpDoneHandler()
        => new(_tenant.Object, _client.Object, _clinic.Object, ClinicReadScopeResolverMock.Default().Object, _clients.Object, _pets.Object,
            _notes.Object, _users.Object, _permissions.Object, TimeProvider.System);

    private ClientContactNote ExistingFollowUp(Guid? authorId = null, Guid? petId = null)
    {
        var note = ClientContactNote.Create(
            _tenantId, _clinicId, _customer.Id, petId, DateTime.UtcNow.AddDays(-2), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2)),
            ClientContactChannel.WhatsApp, "Sonuçlar gönderildi, yanıt yok", DateOnly.FromDateTime(DateTime.UtcNow), authorId ?? _userId,
            DateTime.UtcNow).Value!;
        _notes.Setup(r => r.FirstOrDefaultAsync(It.IsAny<ISpecification<ClientContactNote>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(note);
        return note;
    }

    [Fact]
    public async Task FollowUpDone_Should_Let_Any_Writer_Close_Others_Reminder()
    {
        // Notu hekim yazdı; geri aramayı yönetme izni olmayan sekreter yapar.
        var note = ExistingFollowUp(authorId: Guid.NewGuid());

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(_customer.Id, note.Id, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        note.FollowUpDoneByUserId.Should().Be(_userId);
        result.Value!.Note.FollowUpDoneAtUtc.Should().NotBeNull();
        result.Value.Note.FollowUpDoneByName.Should().Be("Sekreter Ayşe");
        result.Value.ResultNote.Should().BeNull();
        _added.Should().BeEmpty();
        _notes.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FollowUpDone_With_Result_Should_Add_New_Note_For_Same_Pet()
    {
        var petId = Guid.NewGuid();
        var note = ExistingFollowUp(petId: petId);
        var next = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(_customer.Id, note.Id, new ClientContactFollowUpDoneInput(null, "  Yine açmadı ", next)),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var added = _added.Should().ContainSingle().Subject;
        added.Text.Should().Be("Yine açmadı");
        added.Channel.Should().Be(ClientContactChannel.Phone);
        added.PetId.Should().Be(petId);
        added.ClinicId.Should().Be(_clinicId);
        added.FollowUpOn.Should().Be(next);
        added.ContactedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        result.Value!.ResultNote!.Id.Should().Be(added.Id);
        note.FollowUpDoneAtUtc.Should().NotBeNull();
        _notes.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FollowUpDone_Should_Reject_Next_Day_Without_Result()
    {
        var note = ExistingFollowUp();

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(
                _customer.Id, note.Id, new ClientContactFollowUpDoneInput(null, " ", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))),
            CancellationToken.None);

        result.Error.Code.Should().Be(ClientContactNote.ValidationCode);
        note.FollowUpDoneAtUtc.Should().BeNull();
        _notes.Verify(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FollowUpDone_Twice_Should_Conflict()
    {
        var note = ExistingFollowUp();
        note.MarkFollowUpDone(Guid.NewGuid(), DateTime.UtcNow);

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(_customer.Id, note.Id, new ClientContactFollowUpDoneInput(null, "Açtı", null)),
            CancellationToken.None);

        result.Error.Code.Should().Be(ClientContactNote.FollowUpAlreadyDoneCode);
        _added.Should().BeEmpty();
    }

    [Fact]
    public async Task FollowUpDone_Should_Hide_Note_Of_Other_Clinic()
    {
        var note = ExistingNote(clinicId: Guid.NewGuid());

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(_customer.Id, note.Id, null), CancellationToken.None);

        result.Error.Code.Should().Be(ClientContactNoteRules.NotFoundCode);
    }

    [Fact]
    public async Task FollowUpDone_Should_Reject_Deleted_Client()
    {
        var note = ExistingFollowUp();
        _customer.Delete(Guid.NewGuid(), DateTime.UtcNow, RecordDeletionBlockers.None);

        var result = await FollowUpDoneHandler().Handle(
            new CompleteClientContactFollowUpCommand(_customer.Id, note.Id, null), CancellationToken.None);

        result.Error.Code.Should().Be("Clients.Deleted");
        note.FollowUpDoneAtUtc.Should().BeNull();
    }
}
