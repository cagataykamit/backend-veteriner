using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Imaging;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Devices;

/// <summary>ADR-059: cihaz numarası (Luhn), köprü anahtarı ve durumu, cihaz sonucunun eşleşme yaşam döngüsü.</summary>
public sealed class DeviceIntegrationDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();
    private const string Prefix = "vtb_abcdefgh";

    private static DeviceBridge NewBridge()
        => DeviceBridge.Create(Guid.NewGuid(), Guid.NewGuid(), " Röntgen odası ", Prefix, new byte[DeviceBridge.SecretHashLength], UserId, Now).Value!;

    private static DeviceResult.RawContent Raw()
        => new("t/c/2026/12/blob", "application/hl7-v2", 120, new string('a', DeviceResult.Sha256HexLength));

    private static DeviceResult NewLab(DeviceBridge bridge, bool parsed = true, params string[] codes)
        => DeviceResult.CreateLab(
            bridge, "Hasvet VH3", "hl7-mllp", "dedup-1", Now, Raw(),
            parsed ? new DeviceResult.LabContent("Hemogram", Now, "{\"lines\":[]}") : null,
            codes, "100008", null, Now).Value!;

    [Theory]
    [InlineData(10000, "100008")]
    [InlineData(10001, "100016")]
    [InlineData(99999, "999995")]
    public void Format_Should_Append_Luhn_Check_Digit(int sequence, string expected)
        => DeviceMatchCode.Format(sequence).Should().Be(expected);

    [Theory]
    [InlineData("100008", true)]
    [InlineData(" 100 008 ", true)]
    [InlineData("100009", false)]
    [InlineData("000000", false)]
    [InlineData("1", false)]
    [InlineData("10000", false)]
    [InlineData("1000080", false)]
    [InlineData("10000a", false)]
    [InlineData(null, false)]
    [InlineData("00100008", true)]
    [InlineData("00000223", false)]
    public void TryNormalize_Should_Accept_Only_Valid_Codes(string? candidate, bool expected)
    {
        DeviceMatchCode.TryNormalize(candidate, out var code).Should().Be(expected);
        if (expected)
            code.Should().Be("100008");
    }

    /// <summary>Hasvet VH3 numune numarasını her ölçümde bir artırır; girilen numaranın bir fazlası başka hastaya gitmemeli.</summary>
    [Fact]
    public void TryNormalize_Should_Reject_The_Next_Number_After_Any_Code()
    {
        for (var sequence = DeviceMatchCode.FirstSequence; sequence <= DeviceMatchCode.LastSequence; sequence++)
        {
            var next = (int.Parse(DeviceMatchCode.Format(sequence)) + 1).ToString();
            if (DeviceMatchCode.TryNormalize(next, out _))
                Assert.Fail($"{DeviceMatchCode.Format(sequence)} sonrası {next} geçerli sayıldı");
        }
    }

    [Fact]
    public void TryNormalize_Should_Accept_Every_Formatted_Code_And_Reject_Single_Digit_Typos()
    {
        foreach (var sequence in new[] { 10000, 12345, 54321, 99999 })
        {
            var code = DeviceMatchCode.Format(sequence);
            DeviceMatchCode.TryNormalize(code, out _).Should().BeTrue();
            for (var i = 0; i < code.Length; i++)
            {
                var typo = code[..i] + (char)('0' + (code[i] - '0' + 1) % 10) + code[(i + 1)..];
                DeviceMatchCode.TryNormalize(typo, out _).Should().BeFalse($"{typo} tek hane hatalı");
            }
        }
    }

    [Fact]
    public void Create_Code_Should_Fail_When_Sequence_Is_Exhausted()
    {
        var result = DeviceMatchCode.Create(Guid.NewGuid(), DeviceMatchCode.LastSequence + 1, Guid.NewGuid(), null, UserId, Now);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("DeviceMatchCodes.Exhausted");
    }

    [Fact]
    public void Bridge_Should_Trim_Name_And_Reject_Bad_Key()
    {
        NewBridge().Name.Should().Be("Röntgen odası");

        DeviceBridge.Create(Guid.NewGuid(), Guid.NewGuid(), "K", "vtb_short", new byte[32], UserId, Now).IsSuccess.Should().BeFalse();
        DeviceBridge.Create(Guid.NewGuid(), Guid.NewGuid(), "K", Prefix, new byte[16], UserId, Now).IsSuccess.Should().BeFalse();
        DeviceBridge.Create(Guid.NewGuid(), Guid.NewGuid(), "  ", Prefix, new byte[32], UserId, Now).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Revoked_Bridge_Should_Refuse_Rotation_And_Be_Offline()
    {
        var bridge = NewBridge();
        bridge.ReportStatus("1.0.0", "KLINIK-PC", 3, null, null, "[]", Now);
        bridge.IsOnline(Now.AddMinutes(2)).Should().BeTrue();

        bridge.Revoke(UserId, Now).IsSuccess.Should().BeTrue();

        bridge.IsOnline(Now).Should().BeFalse();
        bridge.RotateKey("vtb_zzzzzzzz", new byte[32], Now).Error.Code.Should().Be("DeviceBridges.Revoked");
        bridge.Revoke(UserId, Now).IsSuccess.Should().BeFalse("iptal geri alınmaz ve tekrarlanmaz");
    }

    [Fact]
    public void Bridge_Should_Go_Offline_After_Three_Minutes_And_Write_Last_Seen_Sparsely()
    {
        var bridge = NewBridge();
        bridge.MarkSeen(Now).Should().BeTrue();
        bridge.MarkSeen(Now.AddSeconds(30)).Should().BeFalse("dakikada bir yazılır");
        bridge.MarkSeen(Now.AddMinutes(1)).Should().BeTrue();

        bridge.IsOnline(Now.AddMinutes(4)).Should().BeTrue();
        bridge.IsOnline(Now.AddMinutes(4).AddSeconds(1)).Should().BeFalse();
    }

    [Fact]
    public void ReportStatus_Should_Clip_Texts_And_Drop_Oversized_Listeners()
    {
        var bridge = NewBridge();
        bridge.ReportStatus(new string('v', 80), "PC", -2, new string('e', 2000), null, new string('x', 9000), Now);

        bridge.BridgeVersion.Should().HaveLength(DeviceBridge.MaxVersionLength);
        bridge.QueueLength.Should().Be(0);
        bridge.LastError.Should().HaveLength(DeviceBridge.MaxErrorLength);
        bridge.LastErrorAtUtc.Should().Be(Now);
        bridge.ListenersJson.Should().BeNull();
    }

    [Fact]
    public void Lab_Result_Should_Keep_Unique_Candidate_Codes()
    {
        var result = NewLab(NewBridge(), true, "100008", "100008", "ABC 1", " ");

        result.Status.Should().Be(DeviceResultStatus.Unmatched);
        result.CandidateCodeList.Should().Equal("100008");
    }

    [Fact]
    public void Unparsed_Result_Should_Not_Be_Linkable_But_Can_Be_Dismissed()
    {
        var result = NewLab(NewBridge(), parsed: false);

        result.EnsureLinkable().Error.Code.Should().Be("DeviceResults.NotParsed");
        result.Dismiss(UserId, "Deneme ölçümü", Now).IsSuccess.Should().BeTrue();
        result.Status.Should().Be(DeviceResultStatus.Dismissed);
        result.Dismiss(UserId, null, Now).Error.Code.Should().Be("DeviceResults.NotUnmatched");
    }

    [Fact]
    public void MarkMatched_Should_Require_Target_Record_And_Happen_Once()
    {
        var result = NewLab(NewBridge());
        var petId = Guid.NewGuid();

        result.MarkMatched(petId, null, null, null, "100008", null, Now).IsSuccess.Should().BeFalse("lab sonucu kaydı zorunlu");
        result.MarkMatched(petId, Guid.NewGuid(), null, null, "100008", null, Now).IsSuccess.Should().BeTrue();

        result.Status.Should().Be(DeviceResultStatus.Matched);
        result.MatchedByUserId.Should().BeNull("otomatik eşleşme");
        result.MarkMatched(petId, Guid.NewGuid(), null, null, null, UserId, Now).Error.Code.Should().Be("DeviceResults.NotUnmatched");
    }

    [Fact]
    public void Image_Result_Should_Use_Sop_Uid_As_Dedup_Key()
    {
        var image = new DeviceResult.ImageContent("1.2.3", "1.2.3.4", "CR", ImagingModality.XRay, Now, Raw());

        var result = DeviceResult.CreateImage(NewBridge(), "Regius Σ II", Now, Raw(), image, null, "P1", null, Now).Value!;

        result.DedupKey.Should().Be("1.2.3.4");
        result.Protocol.Should().Be("dicom");
        result.HasPreview.Should().BeTrue();
        result.ImagingModality.Should().Be(ImagingModality.XRay);
    }

    [Fact]
    public void Results_From_Revoked_Bridge_Should_Be_Refused()
    {
        var bridge = NewBridge();
        bridge.Revoke(UserId, Now);

        DeviceResult.CreateLab(bridge, "VH3", "hl7-mllp", "d", Now, Raw(), null, null, null, null, Now)
            .Error.Code.Should().Be("DeviceBridges.Revoked");
    }
}
