using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.OwnerPortal;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.OwnerPortal;

/// <summary>ADR-031 AK-8 eki (PORTAL-012): sonucu sahibiyle paylaşma, not, kaldırma ve paylaşılabilirlik kuralı.</summary>
public sealed class OwnerResultShareTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);

    private static OwnerResultShare NewShare()
        => OwnerResultShare.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), OwnerResultKind.LabResult, Guid.NewGuid(), Now);

    [Fact]
    public void New_Row_Is_Not_Shared()
    {
        var share = NewShare();

        share.IsShared.Should().BeFalse();
        share.SharedAtUtc.Should().BeNull();
        share.OwnerNote.Should().BeNull();
    }

    [Fact]
    public void Share_Should_Open_Once_And_Note_Update_Should_Not_Count_As_New_Share()
    {
        var share = NewShare();
        var vet = Guid.NewGuid();

        share.Share("  Değerler normal.  ", vet, Now).Value.Should().BeTrue();
        share.IsShared.Should().BeTrue();
        share.OwnerNote.Should().Be("Değerler normal.");
        share.SharedAtUtc.Should().Be(Now);
        share.SharedByUserId.Should().Be(vet);

        share.Share("   ", Guid.NewGuid(), Now.AddHours(1)).Value.Should().BeFalse();
        share.OwnerNote.Should().BeNull();
        share.SharedAtUtc.Should().Be(Now, "not güncellemesi paylaşım zamanını değiştirmez");
        share.SharedByUserId.Should().Be(vet);
    }

    [Fact]
    public void Share_Should_Reject_Long_Note_And_Empty_User_Without_Change()
    {
        var share = NewShare();

        share.Share(new string('a', OwnerResultShare.OwnerNoteMaxLength + 1), Guid.NewGuid(), Now).Error.Code
            .Should().Be("OwnerResultShares.Validation");
        share.Share("not", Guid.Empty, Now).Error.Code.Should().Be("OwnerResultShares.Validation");
        share.IsShared.Should().BeFalse();

        share.Share(new string('a', OwnerResultShare.OwnerNoteMaxLength), Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Unshare_Should_Be_Idempotent_And_Reshare_Should_Count_As_New()
    {
        var share = NewShare();
        share.Unshare(Guid.NewGuid(), Now).Should().BeFalse();

        share.Share(null, Guid.NewGuid(), Now).Value.Should().BeTrue();
        var staff = Guid.NewGuid();
        share.Unshare(staff, Now.AddHours(1)).Should().BeTrue();
        share.IsShared.Should().BeFalse();
        share.UnsharedByUserId.Should().Be(staff);
        share.UnsharedAtUtc.Should().Be(Now.AddHours(1));
        share.Unshare(Guid.NewGuid(), Now.AddHours(2)).Should().BeFalse();

        share.Share(null, Guid.NewGuid(), Now.AddHours(3)).Value.Should().BeTrue();
        share.SharedAtUtc.Should().Be(Now.AddHours(3));
    }

    [Fact]
    public void Only_Resulted_Lab_And_Active_Imaging_Are_Shareable()
    {
        LabResult Lab(string? resultText) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, Guid.NewGuid(),
            resultText is null ? null : Now, "Hemogram", resultText, null, null, Now);

        Lab(null).ShareableWithOwner.Should().BeFalse("istenmiş, sonucu yok");
        var resulted = Lab("Normal");
        resulted.ShareableWithOwner.Should().BeTrue();
        resulted.Cancel(Guid.NewGuid(), "yanlış hasta", Now).IsSuccess.Should().BeTrue();
        resulted.ShareableWithOwner.Should().BeFalse("iptal edilmiş");

        var imaging = ImagingRecord.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, false, Now, ImagingModality.XRay,
            null, null, Guid.NewGuid(), Now).Value!;
        imaging.ShareableWithOwner.Should().BeTrue();
        imaging.Cancel(Guid.NewGuid(), "tekrar", Now).IsSuccess.Should().BeTrue();
        imaging.ShareableWithOwner.Should().BeFalse();
    }
}
