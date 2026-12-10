using AwesomeAssertions;
using Backend.Veteriner.Domain.CardDocuments;

namespace Backend.Veteriner.Domain.Tests.CardDocuments;

public sealed class CardDocumentTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly Guid PetId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

    private static Backend.Veteriner.Domain.Shared.Result<CardDocument> Create(
        string? description = null,
        CardDocumentCategory category = CardDocumentCategory.LabResult,
        CardDocumentSubject subject = CardDocumentSubject.Pet)
        => CardDocument.Create(TenantId, ClinicId, subject, PetId, category, description, UserId, Now);

    [Fact]
    public void Create_Should_Trim_Description_And_Keep_Card_Link()
    {
        var document = Create("  Dış laboratuvar  ").Value!;

        document.Description.Should().Be("Dış laboratuvar");
        document.Subject.Should().Be(CardDocumentSubject.Pet);
        document.SubjectId.Should().Be(PetId);
        document.ClinicId.Should().Be(ClinicId);
        document.CreatedAtUtc.Should().Be(Now);
        document.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void Blank_Description_Should_Be_Stored_As_Null()
        => Create("   ").Value!.Description.Should().BeNull();

    [Fact]
    public void Description_Over_Limit_Should_Be_Rejected()
        => Create(new string('a', CardDocument.MaxDescriptionLength + 1)).Error.Code.Should().Be(CardDocument.ValidationCode);

    [Fact]
    public void Undefined_Category_Should_Be_Rejected()
        => Create(category: (CardDocumentCategory)42).Error.Code.Should().Be(CardDocument.ValidationCode);

    [Fact]
    public void Undefined_Subject_Should_Be_Rejected()
        => Create(subject: (CardDocumentSubject)9).Error.Code.Should().Be(CardDocument.ValidationCode);

    [Fact]
    public void Delete_Should_Be_Soft_And_Idempotent()
    {
        var document = Create().Value!;
        var otherUser = Guid.NewGuid();

        document.Delete(UserId, Now);
        document.Delete(otherUser, Now.AddHours(1));

        document.IsDeleted.Should().BeTrue();
        document.DeletedAtUtc.Should().Be(Now);
        document.DeletedByUserId.Should().Be(UserId);
    }
}
