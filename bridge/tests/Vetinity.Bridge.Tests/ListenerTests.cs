using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.DependencyInjection;
using Vetinity.Bridge.Dicom;
using Vetinity.Bridge.Hl7;
using Vetinity.Bridge.Queue;
using Vetinity.Bridge.Raw;
using Vetinity.Bridge.Simulator;
using Vetinity.Bridge.Upload;

namespace Vetinity.Bridge.Tests;

/// <summary>
/// Gerçek yerel soketlerle dinleyiciler (ADR-059 K1): simülatör cihaz gibi gönderir, köprü kuyruğa yazar ve gerekiyorsa yanıtlar.
/// Sonda HL7 kaydının sunucuya giden gövdesi de denetlenir (cihaz → köprü → sunucu zinciri, sunucu taklit).
/// </summary>
public sealed class ListenerTests : IDisposable
{
    private readonly BridgeSandbox _box = new();

    public void Dispose() => _box.Dispose();

    [Fact]
    public async Task Hl7_Listener_Should_Ack_Queue_And_Upload_With_Candidates()
    {
        var service = new Hl7Service(
            _box.Options(o => { o.Hl7.Enabled = true; o.Hl7.Port = 0; o.Hl7.BindAddress = "127.0.0.1"; }),
            _box.Queue, _box.State, _box.Time, TestLog.For<Hl7Service>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(cts.Token);
        var port = await service.Host.BoundPort;

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            var ack = await MllpClient.SendAsync(client.GetStream(), SampleMessages.Hl7Oru("100008", "T-1"), cts.Token);
            ack.Should().Contain("MSA|AA|T-1");
        }

        var entry = (await _box.WaitForQueueAsync(1)).Single();
        var item = _box.Queue.Read(entry);
        item.Protocol.Should().Be("hl7-mllp");
        item.DeviceName.Should().Be("Hasvet VH3");
        item.Parsed!.CandidateCodes.Should().Contain("100008");
        _box.State.Listeners.Single().Status.Should().Be("listening");

        var server = new FakeServer();
        _box.Keys.Save(BridgeSandbox.NewKey());
        var worker = new UploadWorker(_box.Queue, new BridgeApiClient(server.Client(), _box.Keys), _box.State, _box.Time, TestLog.For<UploadWorker>());
        (await worker.RunPassAsync(cts.Token)).Should().Be(UploadResultKind.Sent);
        server.Requests.Single().Body.Should().Contain("\"candidateCodes\":[\"100008\",\"S-1001\"]");

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Hl7_Connect_Mode_Should_Read_From_Device_Server()
    {
        var device = new TcpListener(IPAddress.Loopback, 0);
        device.Start();
        var devicePort = ((IPEndPoint)device.LocalEndpoint).Port;
        var service = new Hl7Service(
            _box.Options(o =>
            {
                o.Hl7.Enabled = true;
                o.Hl7.Mode = Hl7Mode.Connect;
                o.Hl7.DeviceHost = "127.0.0.1";
                o.Hl7.DevicePort = devicePort;
            }),
            _box.Queue, _box.State, TimeProvider.System, TestLog.For<Hl7Service>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(cts.Token);

        using (var bridgeSide = await device.AcceptTcpClientAsync(cts.Token))
        {
            var ack = await MllpClient.SendAsync(bridgeSide.GetStream(), SampleMessages.Hl7Oru("100016", "C-1"), cts.Token);
            ack.Should().Contain("MSA|AA|C-1");
        }

        (await _box.WaitForQueueAsync(1)).Should().ContainSingle();
        _box.State.Listeners.Single().Mode.Should().StartWith("connect");
        await service.StopAsync(CancellationToken.None);
        device.Stop();
    }

    [Fact]
    public async Task Raw_Tcp_Should_Store_Unparsed_Message()
    {
        var service = new RawTcpService(
            _box.Options(o => { o.RawTcp.Enabled = true; o.RawTcp.Port = 0; o.RawTcp.BindAddress = "127.0.0.1"; }),
            _box.Queue, _box.State, TimeProvider.System, TestLog.For<RawTcpService>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(cts.Token);
        var port = await service.Host.BoundPort;

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            await client.GetStream().WriteAsync(SampleMessages.RawChemistry("100008"), cts.Token);
            client.Client.Shutdown(SocketShutdown.Send);
        }

        var entry = (await _box.WaitForQueueAsync(1)).Single();
        _box.Queue.Read(entry).Parsed.Should().BeNull("biçim bilinmiyor; sunucuda ham saklanır");
        File.ReadAllText(entry.PayloadPath).Should().Contain("ALT=45");
        await service.StopAsync(CancellationToken.None);
    }

    /// <summary>MNCHIP Pointcare V3 "Bağlan" ile bağlantıyı açık tutar; sonuçlar aynı bağlantıdan aralıklı gelir.</summary>
    [Fact]
    public async Task Raw_Tcp_Should_Split_Messages_On_A_Long_Lived_Connection()
    {
        var service = new RawTcpService(
            _box.Options(o => { o.RawTcp.Enabled = true; o.RawTcp.Port = 0; o.RawTcp.BindAddress = "127.0.0.1"; }),
            _box.Queue, _box.State, TimeProvider.System, TestLog.For<RawTcpService>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(cts.Token);
        var port = await service.Host.BoundPort;

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(SampleMessages.RawChemistry("100008"), cts.Token);
        (await _box.WaitForQueueAsync(1)).Should().ContainSingle("bağlantı açıkken sessizlik mesajı bitirir");

        await stream.WriteAsync(SampleMessages.RawChemistry("100016"), cts.Token);
        var entries = await _box.WaitForQueueAsync(2);
        entries.Should().HaveCount(2);
        entries.Select(e => File.ReadAllText(e.PayloadPath)).Should().ContainSingle(t => t.Contains("100016"));
        client.Connected.Should().BeTrue("köprü bağlantıyı kapatmaz; cihaz bağlı kalır");
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Http_Post_Should_Store_Body_And_Reject_Other_Methods()
    {
        var port = BridgeSandbox.FreePort();
        var service = new HttpPostService(
            _box.Options(o => { o.HttpPost.Enabled = true; o.HttpPost.Port = port; o.HttpPost.BindAddress = "localhost"; }),
            _box.Queue, _box.State, TimeProvider.System, TestLog.For<HttpPostService>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(cts.Token);
        await service.Started.Task;

        using var http = new HttpClient();
        (await http.PostAsync($"http://localhost:{port}/sonuc", new StringContent("ALT=45", Encoding.UTF8, "text/plain"), cts.Token))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await http.GetAsync($"http://localhost:{port}/", cts.Token)).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        var entry = (await _box.WaitForQueueAsync(1)).Single();
        _box.Queue.Read(entry).ContentType.Should().StartWith("text/plain");
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Dicom_Scp_Should_Answer_Echo_Store_Image_And_Check_Called_Ae()
    {
        var services = new ServiceCollection().AddLogging().AddFellowOakDicom().BuildServiceProvider();
        DicomSetupBuilder.UseServiceProvider(services);
        var port = BridgeSandbox.FreePort();
        var scp = new DicomScpService(
            _box.Options(o => { o.Dicom.Enabled = true; o.Dicom.Port = port; o.Dicom.BindAddress = "127.0.0.1"; }),
            services.GetRequiredService<IDicomServerFactory>(), _box.Queue, _box.State, TimeProvider.System, TestLog.For<DicomScpService>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await scp.StartAsync(cts.Token);
        await scp.Started.Task;

        var file = await SampleMessages.CrImageAsync("100008");
        var client = DicomClientFactory.Create("127.0.0.1", port, false, "SIMULATOR", "VETINITY");
        DicomStatus? echo = null, store = null;
        await client.AddRequestAsync(new DicomCEchoRequest { OnResponseReceived = (_, r) => echo = r.Status });
        await client.AddRequestAsync(new DicomCStoreRequest(file) { OnResponseReceived = (_, r) => store = r.Status });
        await client.SendAsync(cts.Token);

        echo.Should().Be(DicomStatus.Success);
        store.Should().Be(DicomStatus.Success);
        var entry = (await _box.WaitForQueueAsync(1)).Single();
        _box.Queue.Read(entry).Kind.Should().Be(QueueItemKind.DicomInstance);
        var stored = await DicomFile.OpenAsync(entry.PayloadPath);
        stored.Dataset.GetString(DicomTag.SOPInstanceUID).Should().Be(file.Dataset.GetString(DicomTag.SOPInstanceUID));
        stored.Dataset.GetString(DicomTag.PatientID).Should().Be("100008");

        var wrongAe = DicomClientFactory.Create("127.0.0.1", port, false, "SIMULATOR", "BASKA");
        await wrongAe.AddRequestAsync(new DicomCEchoRequest());
        var act = () => wrongAe.SendAsync(cts.Token);
        await act.Should().ThrowAsync<DicomAssociationRejectedException>();

        await scp.StopAsync(CancellationToken.None);
    }
}
