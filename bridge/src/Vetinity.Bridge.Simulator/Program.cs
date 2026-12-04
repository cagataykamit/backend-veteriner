using System.Net;
using System.Net.Sockets;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Vetinity.Bridge.Simulator;

// Vetinity Köprü simülatörü: gerçek cihaz olmadan köprüye örnek veri gönderir (yalnız sentetik veri).
//   hl7        [--host 127.0.0.1] [--port 2575] [--kod 100008]   Cihaz istemci: köprüye MLLP ile ORU gönderir.
//   hl7-cihaz  [--port 2576] [--kod 100008]                     Cihaz sunucu: köprü bağlanınca ORU gönderir.
//   dicom      [--host 127.0.0.1] [--port 104] [--ae VETINITY] [--hasta 100008]
//   ham        [--host 127.0.0.1] [--port 5100] [--kod 100008]
//   http       [--host 127.0.0.1] [--port 5101] [--kod 100008]
var command = args.FirstOrDefault();
string Option(string name, string fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

var host = Option("--host", "127.0.0.1");
var code = Option("--kod", Option("--hasta", "100008"));
switch (command)
{
    case "hl7":
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, int.Parse(Option("--port", "2575")));
        var ack = await MllpClient.SendAsync(client.GetStream(), SampleMessages.Hl7Oru(code), CancellationToken.None);
        Console.WriteLine($"ACK: {ack.Replace('\r', '\n')}");
        break;
    }
    case "hl7-cihaz":
    {
        var listener = new TcpListener(IPAddress.Any, int.Parse(Option("--port", "2576")));
        listener.Start();
        Console.WriteLine("Köprünün bağlanması bekleniyor…");
        using var client = await listener.AcceptTcpClientAsync();
        var ack = await MllpClient.SendAsync(client.GetStream(), SampleMessages.Hl7Oru(code), CancellationToken.None);
        Console.WriteLine($"ACK: {ack.Replace('\r', '\n')}");
        listener.Stop();
        break;
    }
    case "dicom":
    {
        var file = await SampleMessages.CrImageAsync(code);
        var client = DicomClientFactory.Create(host, int.Parse(Option("--port", "104")), false, "SIMULATOR", Option("--ae", "VETINITY"));
        DicomStatus? status = null;
        var request = new DicomCStoreRequest(file) { OnResponseReceived = (_, response) => status = response.Status };
        await client.AddRequestAsync(request);
        await client.SendAsync();
        Console.WriteLine($"C-STORE: {status}");
        break;
    }
    case "ham":
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, int.Parse(Option("--port", "5100")));
        await client.GetStream().WriteAsync(SampleMessages.RawChemistry(code));
        client.Client.Shutdown(SocketShutdown.Send);
        Console.WriteLine("Ham içerik gönderildi.");
        break;
    }
    case "http":
    {
        using var http = new HttpClient();
        var response = await http.PostAsync($"http://{host}:{Option("--port", "5101")}/sonuc", new ByteArrayContent(SampleMessages.RawChemistry(code)));
        Console.WriteLine($"HTTP: {(int)response.StatusCode}");
        break;
    }
    default:
        Console.WriteLine("Kullanım: VetinityKopruSimulator hl7|hl7-cihaz|dicom|ham|http [seçenekler]");
        return 1;
}

return 0;
