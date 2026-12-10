using AwesomeAssertions;
using Backend.Veteriner.Domain.ClientContactNotes;

namespace Backend.Veteriner.Domain.Tests.ClientContactNotes;

/// <summary>Görüşme notu kuralları (CLIENT_CONTACT_NOTES_API_CONTRACT.md §1): metin, kanal, zaman, "tekrar ara" günü.</summary>
public sealed class ClientContactNoteTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static Domain.Shared.Result<ClientContactNote> Create(
        string? text = " Aradım, açmadı. ",
        ClientContactChannel channel = ClientContactChannel.Phone,
        DateTime? contactedAtUtc = null,
        DateOnly? followUpOn = null,
        Guid? petId = null)
        => ClientContactNote.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), petId, contactedAtUtc ?? Now, Today, channel, text, followUpOn, Guid.NewGuid(), Now);

    [Fact]
    public void Create_Should_Trim_Text_And_Keep_Fields()
    {
        var petId = Guid.NewGuid();
        var result = Create(followUpOn: Today.AddDays(1), petId: petId);

        result.IsSuccess.Should().BeTrue();
        var note = result.Value!;
        note.Text.Should().Be("Aradım, açmadı.");
        note.Channel.Should().Be(ClientContactChannel.Phone);
        note.FollowUpOn.Should().Be(Today.AddDays(1));
        note.PetId.Should().Be(petId);
        note.ContactedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        note.UpdatedAtUtc.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Create_Should_Reject_Empty_Text(string? text)
        => Create(text: text).Error.Code.Should().Be(ClientContactNote.ValidationCode);

    [Fact]
    public void Create_Should_Reject_Too_Long_Text()
        => Create(text: new string('a', ClientContactNote.MaxTextLength + 1)).IsSuccess.Should().BeFalse();

    [Fact]
    public void Create_Should_Reject_Unknown_Channel()
        => Create(channel: (ClientContactChannel)99).IsSuccess.Should().BeFalse();

    [Fact]
    public void Create_Should_Reject_Future_Contact_Beyond_Tolerance()
    {
        Create(contactedAtUtc: Now.AddMinutes(4)).IsSuccess.Should().BeTrue();
        Create(contactedAtUtc: Now.AddMinutes(6)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Create_Should_Reject_Follow_Up_Before_Contact_Day()
    {
        Create(followUpOn: Today).IsSuccess.Should().BeTrue();
        Create(followUpOn: Today.AddDays(-1)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Update_Should_Rewrite_Fields_And_Stamp_Editor()
    {
        var note = Create(followUpOn: Today.AddDays(2), petId: Guid.NewGuid()).Value!;
        var editor = Guid.NewGuid();

        var result = note.Update(null, Now.AddHours(-1), Today, ClientContactChannel.WhatsApp, "Yarın gelecek", null, editor, Now);

        result.IsSuccess.Should().BeTrue();
        note.Text.Should().Be("Yarın gelecek");
        note.Channel.Should().Be(ClientContactChannel.WhatsApp);
        note.PetId.Should().BeNull();
        note.FollowUpOn.Should().BeNull();
        note.UpdatedByUserId.Should().Be(editor);
        note.UpdatedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Invalid_Update_Should_Leave_Note_Unchanged()
    {
        var note = Create().Value!;

        note.Update(null, Now, Today, ClientContactChannel.Other, "  ", null, Guid.NewGuid(), Now).IsSuccess.Should().BeFalse();

        note.Text.Should().Be("Aradım, açmadı.");
        note.Channel.Should().Be(ClientContactChannel.Phone);
        note.UpdatedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Deleted_Note_Should_Not_Be_Updated()
    {
        var note = Create().Value!;
        note.Delete(Guid.NewGuid(), Now);

        note.Update(null, Now, Today, ClientContactChannel.Phone, "x", null, Guid.NewGuid(), Now).Error.Code
            .Should().Be("ClientContactNotes.NotFound");
    }

    [Fact]
    public void Anonymize_Should_Remove_Text_And_Close_Note()
    {
        var note = Create(followUpOn: Today).Value!;

        note.Anonymize(Guid.NewGuid(), Now);

        note.Text.Should().Be(ClientContactNote.AnonymizedText);
        note.FollowUpOn.Should().BeNull();
        note.IsDeleted.Should().BeTrue();
    }
}
