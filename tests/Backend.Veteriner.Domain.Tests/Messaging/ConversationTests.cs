using Backend.Veteriner.Domain.Messaging;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Messaging;

/// <summary>Konuşma kuralları (ADR-060; MESSAGING_API_CONTRACT.md §1): sıra, üstlenme, kapatma, yeniden açma, mesai notu, okundu.</summary>
public sealed class ConversationTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
    private static readonly ConversationAuthor Secretary = new(Guid.NewGuid(), "Elif Kaya", "Sekreter");
    private static readonly ConversationAuthor Vet = new(Guid.NewGuid(), "Ece Tuna", "Hekim");

    private static Conversation Start() => Conversation.Start(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);

    private static IReadOnlyList<ConversationEntry> OwnerWrites(Conversation c, DateTime at, string text = "Merhaba")
        => c.AddOwnerMessage(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), text, 0, at).Value!;

    private static IReadOnlyList<ConversationEntry> ClinicWrites(Conversation c, ConversationAuthor author, DateTime at, bool reopen = false)
        => c.AddClinicMessage(Guid.NewGuid(), author, Guid.NewGuid(), "Yanıt", 0, reopen, at).Value!;

    [Fact]
    public void Waiting_Should_Start_From_First_Unanswered_Owner_Message()
    {
        var c = Start();
        OwnerWrites(c, Now);
        OwnerWrites(c, Now.AddMinutes(10));

        c.Turn.Should().Be(ConversationTurn.Clinic);
        c.AwaitingSinceUtc.Should().Be(Now);
        c.LastMessageAtUtc.Should().Be(Now.AddMinutes(10));
        c.MessageCount.Should().Be(2);
    }

    [Fact]
    public void Clinic_Reply_Should_Claim_Conversation_And_Pass_Turn()
    {
        var c = Start();
        OwnerWrites(c, Now);

        var entries = ClinicWrites(c, Secretary, Now.AddMinutes(5));

        entries.Select(e => e.Kind).Should().Equal(ConversationEntryKind.Assigned, ConversationEntryKind.ClinicMessage);
        entries.Select(e => e.Sequence).Should().Equal(2, 3);
        entries[1].AuthorName.Should().Be("Elif Kaya");
        entries[1].AuthorTitle.Should().Be("Sekreter");
        c.AssignedUserId.Should().Be(Secretary.UserId);
        c.Turn.Should().Be(ConversationTurn.Owner);
        c.AwaitingSinceUtc.Should().BeNull();
        c.HasUnreadForOwner.Should().BeTrue();
        ClinicWrites(c, Secretary, Now.AddMinutes(6)).Should().ContainSingle("zaten üstlenen yeniden üstlenmez");
    }

    [Fact]
    public void Handover_Should_Keep_Turn_And_Waiting()
    {
        var c = Start();
        OwnerWrites(c, Now);

        var entry = c.AssignTo(Secretary, Vet.UserId, Vet.Name, Now.AddMinutes(3)).Value!;

        entry.TargetName.Should().Be("Ece Tuna");
        c.AssignedUserId.Should().Be(Vet.UserId);
        c.Turn.Should().Be(ConversationTurn.Clinic);
        c.AwaitingSinceUtc.Should().Be(Now);
        c.AssignTo(Secretary, Vet.UserId, Vet.Name, Now).Value.Should().BeNull("aynı kişiye ikinci devir kayıt yazmaz");
    }

    [Fact]
    public void Close_Should_Be_Rejected_When_Owner_Wrote_After_Seen_Sequence()
    {
        var c = Start();
        OwnerWrites(c, Now);
        var seen = c.LastSequence;
        OwnerWrites(c, Now.AddMinutes(1));

        c.Close(Secretary, seen, Now.AddMinutes(2)).Error.Code.Should().Be("Messaging.NewMessageArrived");
        c.IsOpen.Should().BeTrue();
        c.Close(Secretary, c.LastSequence, Now.AddMinutes(2)).Value!.Kind.Should().Be(ConversationEntryKind.Closed);
        c.Close(Secretary, c.LastSequence, Now.AddMinutes(3)).Value.Should().BeNull("ikinci kapatma etkisizdir");
    }

    [Fact]
    public void Reply_To_Closed_Conversation_Should_Be_Rejected_And_Undo_Should_Restore_Turn()
    {
        var c = Start();
        OwnerWrites(c, Now);
        c.Close(Secretary, c.LastSequence, Now.AddMinutes(1));

        c.AddClinicMessage(Guid.NewGuid(), Secretary, Guid.NewGuid(), "x", 0, false, Now).Error.Code.Should().Be("Messaging.ConversationClosed");
        c.AssignTo(Secretary, Vet.UserId, Vet.Name, Now).Error.Code.Should().Be("Messaging.ConversationClosed");

        c.UndoClose(Secretary, Now.AddMinutes(2))!.Kind.Should().Be(ConversationEntryKind.Reopened);
        c.Turn.Should().Be(ConversationTurn.Clinic);
        c.AwaitingSinceUtc.Should().Be(Now, "geri alma beklemeyi kaldığı yerden sürdürür");
    }

    [Fact]
    public void Owner_Reopening_Should_Return_To_Shared_Queue_With_Fresh_Waiting()
    {
        var c = Start();
        OwnerWrites(c, Now);
        c.AssignTo(Secretary, Secretary.UserId, Secretary.Name, Now);
        c.Close(Secretary, c.LastSequence, Now.AddHours(1));

        var entries = OwnerWrites(c, Now.AddDays(2));

        entries.Select(e => e.Kind).Should().Equal(ConversationEntryKind.Reopened, ConversationEntryKind.OwnerMessage);
        c.IsOpen.Should().BeTrue();
        c.AssignedUserId.Should().BeNull();
        c.AwaitingSinceUtc.Should().Be(Now.AddDays(2));
    }

    [Theory]
    [InlineData(7, 0, true)]
    [InlineData(7, 1, false)]
    public void Closed_Conversation_Should_Continue_Within_Seven_Days(int days, int minutes, bool expected)
    {
        var c = Start();
        OwnerWrites(c, Now);
        c.Close(Secretary, c.LastSequence, Now);

        c.CanContinueAt(Now.AddDays(days).AddMinutes(minutes)).Should().Be(expected);
    }

    [Fact]
    public void After_Hours_Notice_Should_Be_Written_Once_Per_Opening()
    {
        var c = Start();
        var opens = Now.AddHours(12);

        c.AddAfterHoursNotice(opens, Now)!.EventAtUtc.Should().Be(opens);
        c.AddAfterHoursNotice(opens, Now.AddMinutes(5)).Should().BeNull();
        c.AddAfterHoursNotice(opens.AddDays(1), Now.AddDays(1)).Should().NotBeNull();
    }

    [Fact]
    public void Owner_Read_Mark_Should_Not_Go_Back_Or_Beyond_Last_Entry()
    {
        var c = Start();
        OwnerWrites(c, Now);
        ClinicWrites(c, Secretary, Now);

        c.MarkReadByOwner(999).Should().BeTrue();
        c.OwnerLastReadSequence.Should().Be(c.LastSequence);
        c.HasUnreadForOwner.Should().BeFalse();
        c.MarkReadByOwner(1).Should().BeFalse();
    }

    [Fact]
    public void Pet_Can_Be_Linked_Once()
    {
        var c = Conversation.Start(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Now);

        c.LinkPet(Secretary, Guid.NewGuid(), "Pamuk", Now).Value!.TargetName.Should().Be("Pamuk");
        c.LinkPet(Secretary, Guid.NewGuid(), "Boncuk", Now).Error.Code.Should().Be("Messaging.PetAlreadyLinked");
    }

    [Theory]
    [InlineData("  ", 0, false)]
    [InlineData(null, 1, true)]
    [InlineData("a", 0, true)]
    public void Message_Should_Have_Text_Or_Attachment(string? text, int attachments, bool valid)
        => ConversationEntry.NormalizeText(text, attachments).IsSuccess.Should().Be(valid);

    [Fact]
    public void Text_Limit_Should_Be_Enforced()
    {
        ConversationEntry.NormalizeText(new string('a', ConversationEntry.MaxTextLength), 0).IsSuccess.Should().BeTrue();
        ConversationEntry.NormalizeText(new string('a', ConversationEntry.MaxTextLength + 1), 0).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Messaging_Should_Be_Closed_Without_Settings_Row()
    {
        ClinicMessagingSettings.IsOpen(null).Should().BeFalse();
        var row = ClinicMessagingSettings.Create(Guid.NewGuid(), Guid.NewGuid(), Now);
        ClinicMessagingSettings.IsOpen(row).Should().BeFalse();
        row.Update(true, true, Guid.NewGuid(), Now);
        ClinicMessagingSettings.IsOpen(row).Should().BeTrue();
    }
}
