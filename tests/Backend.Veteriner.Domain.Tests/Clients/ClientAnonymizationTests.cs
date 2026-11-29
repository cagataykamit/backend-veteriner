using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Clients;

/// <summary>ADR-055: KVKK anonimleştirme (süreç denetimi bulgu 54).</summary>
public sealed class ClientAnonymizationTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();

    private static Client CreateClient()
    {
        var client = new Client(Guid.NewGuid(), "Ayşe Yılmaz", Now.AddDays(-10), "05321234567", "ayse@example.com", "Kadıköy");
        client.ApplyNotes("Kapıda zil çalışmıyor").IsSuccess.Should().BeTrue();
        return client;
    }

    [Fact]
    public void Anonymize_Should_Clear_Personal_Fields_Delete_And_Record_Trace()
    {
        var client = CreateClient();

        client.Anonymize(UserId, Now, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();

        client.FullName.Should().Be(AnonymizedValues.ClientFullName);
        client.Email.Should().BeNull();
        client.Phone.Should().BeNull();
        client.PhoneNormalized.Should().BeNull();
        client.Address.Should().BeNull();
        client.Notes.Should().BeNull();
        client.RemindersOptedOut.Should().BeTrue();
        client.IsDeleted.Should().BeTrue();
        client.DeletedByUserId.Should().Be(UserId);
        client.AnonymizedAtUtc.Should().Be(Now);
        client.AnonymizedByUserId.Should().Be(UserId);
    }

    [Fact]
    public void Anonymize_Should_Keep_Earlier_Deletion_Trace()
    {
        var client = CreateClient();
        var deleter = Guid.NewGuid();
        client.Delete(deleter, Now.AddDays(-1), RecordDeletionBlockers.None);

        client.Anonymize(UserId, Now, RecordDeletionBlockers.None).IsSuccess.Should().BeTrue();

        client.DeletedAtUtc.Should().Be(Now.AddDays(-1));
        client.DeletedByUserId.Should().Be(deleter);
        client.IsAnonymized.Should().BeTrue();
    }

    [Fact]
    public void Anonymize_Should_Be_Blocked_With_All_Reasons_And_Change_Nothing()
    {
        var client = CreateClient();

        var result = client.Anonymize(UserId, Now, new RecordDeletionBlockers(true, 1, 2));

        result.Error.Code.Should().Be("Clients.AnonymizeBlocked");
        result.Error.Message.Should().StartWith("Müşteri anonimleştirilemez");
        client.FullName.Should().Be("Ayşe Yılmaz");
        client.IsAnonymized.Should().BeFalse();
    }

    [Fact]
    public void Anonymize_Walk_In_Should_Fail_And_Second_Call_Should_Be_No_Op()
    {
        Client.CreateWalkIn(Guid.NewGuid(), Now).Anonymize(UserId, Now, RecordDeletionBlockers.None)
            .Error.Code.Should().Be("Clients.WalkInReadOnly");

        var client = CreateClient();
        client.Anonymize(UserId, Now, RecordDeletionBlockers.None);
        client.Anonymize(Guid.NewGuid(), Now.AddHours(1), new RecordDeletionBlockers(true, 0, 0)).IsSuccess.Should().BeTrue();
        client.AnonymizedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Anonymized_Client_And_Pet_Should_Not_Be_Restored()
    {
        var client = CreateClient();
        var pet = new Pet(client.TenantId, client.Id, "Pamuk", Guid.NewGuid(), microchipNumber: "982000123456789");
        client.Anonymize(UserId, Now, RecordDeletionBlockers.None);
        pet.Anonymize(UserId, Now);

        client.Restore(Now.AddDays(1)).Error.Code.Should().Be("Clients.Anonymized");
        client.IsDeleted.Should().BeTrue();
        pet.Restore(clientIsDeleted: false).Error.Code.Should().Be("Pets.Anonymized");
    }

    [Fact]
    public void Pet_Anonymize_Should_Clear_Identifiers_And_Keep_Clinical_Data()
    {
        var pet = new Pet(Guid.NewGuid(), Guid.NewGuid(), "Pamuk", Guid.NewGuid(), birthDate: new DateOnly(2022, 3, 1),
            gender: PetGender.Female, weight: 4.2m, notes: "Sahibi Ayşe", microchipNumber: "982000123456789",
            passportOrTagNumber: "TR-1", specialProtocolNumber: "P-1", isNeutered: true);

        pet.Anonymize(UserId, Now);

        pet.Name.Should().Be(AnonymizedValues.PetName);
        pet.Notes.Should().BeNull();
        pet.MicrochipNumber.Should().BeNull();
        pet.PassportOrTagNumber.Should().BeNull();
        pet.SpecialProtocolNumber.Should().BeNull();
        pet.IsDeleted.Should().BeTrue();
        pet.DeletedWithClient.Should().BeTrue();
        pet.BirthDate.Should().Be(new DateOnly(2022, 3, 1));
        pet.Gender.Should().Be(PetGender.Female);
        pet.Weight.Should().Be(4.2m);
        pet.IsNeutered.Should().BeTrue();
    }

    [Fact]
    public void Portal_Copies_Should_Be_Anonymized()
    {
        var invite = OwnerPortalInviteTestFactory();
        invite.Anonymize(UserId, Now);
        invite.Status.Should().Be(OwnerPortalInviteStatus.Revoked);
        invite.Email.Should().Be(AnonymizedValues.Email);
    }

    private static OwnerPortalInvite OwnerPortalInviteTestFactory()
        => OwnerPortalInvite.CreatePending(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "ayse@example.com", "hash", UserId, Now.AddDays(7), Now);
}
