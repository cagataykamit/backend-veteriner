using System.Text;
using AwesomeAssertions;
using Vetinity.Bridge.Hl7;
using Vetinity.Bridge.Simulator;

namespace Vetinity.Bridge.Tests;

/// <summary>ADR-059 K4/K12: kendi HL7 v2 ayrıştırıcımız, eşleştirme adayları, değer satırları, ACK ve MLLP çerçevesi.</summary>
public sealed class Hl7Tests
{
    private static Hl7Message Parse(byte[] raw)
    {
        Hl7Message.TryParse(Hl7Message.Decode(raw), out var message).Should().BeTrue();
        return message;
    }

    [Fact]
    public void Oru_Should_Produce_Candidates_Lines_And_Notes()
    {
        var upload = Hl7OruParser.Parse(Parse(SampleMessages.Hl7Oru("100008")))!;

        upload.CandidateCodes.Should().Equal("100008", "S-1001");
        upload.PatientId.Should().Be("100008");
        upload.PatientName.Should().Be("Deneme Pati");
        upload.TestName.Should().Be("Hemogram");
        upload.Text.Should().Be("Deneme notu");
        upload.ResultAtUtc.Should().Be(new DateTime(2026, 12, 4, 9, 28, 0, DateTimeKind.Local).ToUniversalTime());

        upload.Lines.Select(l => l.Name).Should().Equal("WBC", "RBC", "HGB", "HCT", "PLT", "Morfoloji");
        var wbc = upload.Lines[0];
        (wbc.Value, wbc.Unit, wbc.ReferenceRange, wbc.Flag).Should().Be(("12.5", "10^9/L", "6.0-17.0", "N"));
        upload.Lines.Single(l => l.Name == "PLT").Flag.Should().Be("H");
        upload.Lines.Single(l => l.Name == "Morfoloji").Value.Should().Be("Anizositoz +");
    }

    [Fact]
    public void Non_Result_Message_Should_Not_Be_Parsed()
    {
        var adt = Encoding.ASCII.GetBytes("MSH|^~\\&|X|Y|Z|W|20261204||ADT^A01|1|P|2.5\rPID|1||100008\r");

        Hl7OruParser.Parse(Parse(adt)).Should().BeNull();
        Hl7Message.TryParse("bu bir HL7 mesajı değil", out _).Should().BeFalse();
    }

    [Fact]
    public void Custom_Separators_And_Repetitions_Should_Be_Read()
    {
        var raw = Encoding.ASCII.GetBytes("MSH#$~!&#A#B#C#D#20261204##ORU$R01#9#P#2.4\rPID#1#200001#X1~100008$$$V#ABC\rOBR#1#P-1#F-1#T$Test\r");

        var upload = Hl7OruParser.Parse(Parse(raw))!;

        upload.CandidateCodes.Should().Equal("X1", "100008", "200001", "ABC", "F-1", "P-1");
        upload.TestName.Should().Be("Test");
    }

    [Theory]
    [InlineData("20261204093000+0300", 2026, 12, 4, 6, 30)]
    [InlineData("202612040930-0100", 2026, 12, 4, 10, 30)]
    public void Timestamp_With_Offset_Should_Convert_To_Utc(string value, int y, int mo, int d, int h, int mi)
        => Hl7OruParser.ParseTimestamp(value).Should().Be(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc));

    [Fact]
    public void Ack_Should_Echo_Control_Id()
    {
        var ack = Encoding.ASCII.GetString(Hl7Ack.Create(Parse(SampleMessages.Hl7Oru("100008", "K-42")), true, new DateTime(2026, 12, 4, 9, 0, 0)));

        ack.Should().Contain("MSA|AA|K-42").And.Contain("ACK^R01");
        Encoding.ASCII.GetString(Hl7Ack.Create(null, false, DateTime.Now)).Should().Contain("MSA|AE|");
    }

    [Fact]
    public async Task Mllp_Reader_Should_Split_Joined_And_Fragmented_Frames()
    {
        var a = Encoding.ASCII.GetBytes("MSH|A");
        var b = Encoding.ASCII.GetBytes("MSH|B");
        var bytes = new byte[] { 0x20, 0x0A }.Concat(Mllp.Frame(a)).Concat(Mllp.Frame(b)).ToArray();

        var reader = new MllpReader(new TrickleStream(bytes));

        (await reader.ReadAsync(CancellationToken.None)).Should().Equal(a);
        (await reader.ReadAsync(CancellationToken.None)).Should().Equal(b);
        (await reader.ReadAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Mllp_Reader_Should_Reject_Oversized_Message()
    {
        var huge = Mllp.Frame(new byte[Mllp.MaxMessageBytes + 10]);

        var act = () => new MllpReader(new MemoryStream(huge)).ReadAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
    }

    /// <summary>Her okumada tek bayt döner (ağdan parça parça gelen paket).</summary>
    private sealed class TrickleStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
}
