using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Vetinity.Bridge.Queue;
using Vetinity.Bridge.Upload;

namespace Vetinity.Bridge.Tests;

/// <summary>ADR-059 K3/K9: dosya kuyruğu, sıralı gönderim, geri çekilme, kalıcı hata klasörü, anahtar/paket engeli.</summary>
public sealed class QueueAndUploadTests : IDisposable
{
    private readonly BridgeSandbox _box = new();
    private readonly FakeServer _server = new();

    public void Dispose() => _box.Dispose();

    private UploadWorker Worker() => new(_box.Queue, new BridgeApiClient(_server.Client(), _box.Keys), _box.State, _box.Time, TestLog.For<UploadWorker>());

    private Task<string> EnqueueLabAsync(string text)
        => _box.Queue.EnqueueAsync(
            new QueueItem(QueueItemKind.LabMessage, "Hasvet VH3", "hl7-mllp", _box.Time.GetUtcNow().UtcDateTime, "application/hl7-v2",
                new LabUpload("Hemogram", null, ["100008"], "100008", null, [new LabLine("WBC", "WBC", "12.5", "10^9/L", "6-17", "N")], null)),
            Encoding.ASCII.GetBytes(text), CancellationToken.None);

    [Fact]
    public async Task Queue_Should_Keep_Order_And_Move_Sent_And_Failed_Items()
    {
        var first = await EnqueueLabAsync("bir");
        _box.Time.Advance(TimeSpan.FromMilliseconds(5));
        var second = await EnqueueLabAsync("iki");

        var entries = _box.Queue.List();
        entries.Select(e => e.Id).Should().Equal(first, second);
        _box.Queue.Read(entries[0]).Parsed!.CandidateCodes.Should().Equal("100008");

        _box.Queue.MarkSent(entries[0]);
        _box.Queue.MarkFailed(entries[1], "bozuk");

        _box.Queue.Count.Should().Be(0);
        File.Exists(Path.Combine(_box.DataDirectory, "gonderildi", "20261204", first + ".bin")).Should().BeTrue();
        File.ReadAllText(Path.Combine(_box.Queue.FailedDirectory, second + ".hata.txt")).Should().Contain("bozuk");
    }

    [Fact]
    public async Task Incomplete_Items_Should_Be_Dropped_And_Old_Sent_Days_Purged()
    {
        File.WriteAllText(Path.Combine(_box.Queue.PendingDirectory, "yarim.bin"), "x");
        File.WriteAllText(Path.Combine(_box.Queue.PendingDirectory, "yazilirken.json.tmp"), "x");
        var reopened = new FileQueue(_box.DataDirectory, _box.Time);
        Directory.EnumerateFiles(reopened.PendingDirectory).Should().BeEmpty();

        await EnqueueLabAsync("eski");
        reopened.MarkSent(reopened.List()[0]);
        _box.Time.Advance(TimeSpan.FromDays(8));

        reopened.PurgeSent().Should().Be(1);
    }

    [Fact]
    public async Task Upload_Should_Send_Key_Raw_And_Parsed_Content()
    {
        var key = BridgeSandbox.NewKey();
        _box.Keys.Save(key);
        await EnqueueLabAsync("MSH|ham");

        (await Worker().RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Sent);

        var (request, body) = _server.Requests.Single();
        request.RequestUri!.AbsolutePath.Should().Be("/api/v1/bridge/lab-messages");
        request.Headers.GetValues(BridgeApiClient.HeaderName).Single().Should().Be(key);
        using var json = JsonDocument.Parse(body);
        Encoding.ASCII.GetString(Convert.FromBase64String(json.RootElement.GetProperty("rawBase64").GetString()!)).Should().Be("MSH|ham");
        json.RootElement.GetProperty("parsed").GetProperty("candidateCodes")[0].GetString().Should().Be("100008");
        json.RootElement.GetProperty("protocol").GetString().Should().Be("hl7-mllp");
        _box.Queue.Count.Should().Be(0);
    }

    [Fact]
    public async Task Server_Error_Should_Keep_Item_And_Back_Off_Exponentially()
    {
        _box.Keys.Save(BridgeSandbox.NewKey());
        await EnqueueLabAsync("bekle");
        _server.Enqueue(HttpStatusCode.ServiceUnavailable, HttpStatusCode.InternalServerError);
        var worker = Worker();

        (await worker.RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Transient);
        worker.Backoff.Should().Be(UploadWorker.MinBackoff);
        (await worker.RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Transient);
        worker.Backoff.Should().Be(UploadWorker.MinBackoff * 2);
        _box.Queue.Count.Should().Be(1);
        _box.State.LastError.Message.Should().Contain("Reddedildi");

        (await worker.RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Sent);
        worker.Backoff.Should().Be(TimeSpan.Zero);
        _box.State.LastError.Message.Should().BeNull();
    }

    [Fact]
    public async Task Rejected_Item_Should_Go_To_Failed_Folder_And_Queue_Should_Continue()
    {
        _box.Keys.Save(BridgeSandbox.NewKey());
        await EnqueueLabAsync("bozuk");
        _box.Time.Advance(TimeSpan.FromMilliseconds(5));
        await EnqueueLabAsync("saglam");
        _server.Enqueue(HttpStatusCode.BadRequest, HttpStatusCode.OK);

        (await Worker().RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Sent);

        _server.Requests.Should().HaveCount(2);
        Directory.EnumerateFiles(_box.Queue.FailedDirectory, "*.json").Should().ContainSingle();
        _box.Queue.Count.Should().Be(0);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Invalid_Key_Or_Closed_Plan_Should_Block_And_Keep_Queue(HttpStatusCode status)
    {
        _box.Keys.Save(BridgeSandbox.NewKey());
        await EnqueueLabAsync("bekle");
        _server.Enqueue(status);

        (await Worker().RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Blocked);

        _box.State.BlockedReason.Should().NotBeNull();
        _box.Queue.Count.Should().Be(1);
    }

    [Fact]
    public async Task Without_Pairing_Nothing_Should_Be_Sent()
    {
        await EnqueueLabAsync("bekle");

        (await Worker().RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Blocked);

        _server.Requests.Should().BeEmpty();
        _box.State.BlockedReason.Should().Contain("eşleştirilmedi");
    }

    [Fact]
    public async Task Dicom_Should_Be_Sent_As_Multipart_File()
    {
        _box.Keys.Save(BridgeSandbox.NewKey());
        await _box.Queue.EnqueueAsync(
            new QueueItem(QueueItemKind.DicomInstance, "Regius", "dicom", _box.Time.GetUtcNow().UtcDateTime, "application/dicom"),
            new byte[] { 1, 2, 3 }, CancellationToken.None);

        (await Worker().RunPassAsync(CancellationToken.None)).Should().Be(UploadResultKind.Sent);

        var (request, body) = _server.Requests.Single();
        request.RequestUri!.AbsolutePath.Should().Be("/api/v1/bridge/dicom-instances");
        body.Should().Contain("name=file").And.Contain("name=deviceName").And.Contain("Regius");
    }

    [Fact]
    public async Task Heartbeat_Should_Report_Status_And_Follow_Server_Decision()
    {
        _box.Keys.Save(BridgeSandbox.NewKey());
        await EnqueueLabAsync("bekle");
        _box.State.SetListener(new ListenerInfo("hl7-mllp", 2575, "Hasvet VH3", "listening", Mode: "listen"));
        _server.ResponseJson = "{\"serverTimeUtc\":\"2026-12-04T09:00:00Z\",\"uploadsAllowed\":false,\"uploadsBlockedReason\":\"Paket kapalı\"}";
        var heartbeat = new HeartbeatWorker(new BridgeApiClient(_server.Client(), _box.Keys), _box.Queue, _box.State, _box.Time, TestLog.For<HeartbeatWorker>());

        await heartbeat.BeatAsync(CancellationToken.None);

        _box.State.BlockedReason.Should().Be("Paket kapalı");
        using var json = JsonDocument.Parse(_server.Requests.Single().Body);
        json.RootElement.GetProperty("queueLength").GetInt32().Should().Be(1);
        json.RootElement.GetProperty("listeners")[0].GetProperty("kind").GetString().Should().Be("hl7-mllp");

        _server.ResponseJson = "{\"serverTimeUtc\":\"2026-12-04T09:01:00Z\",\"uploadsAllowed\":true}";
        await heartbeat.BeatAsync(CancellationToken.None);
        _box.State.BlockedReason.Should().BeNull();
    }

    [Fact]
    public void Key_Store_Should_Encrypt_And_Validate_Format()
    {
        var key = BridgeSandbox.NewKey();
        BridgeKeyStore.IsWellFormed(key).Should().BeTrue();
        BridgeKeyStore.IsWellFormed("vtk_" + key[4..]).Should().BeFalse();

        _box.Keys.Save(key);

        File.ReadAllText(Path.Combine(_box.DataDirectory, "anahtar.dat")).Should().NotContain(key[..12]);
        _box.Keys.TryLoad().Should().Be(key);
    }
}
