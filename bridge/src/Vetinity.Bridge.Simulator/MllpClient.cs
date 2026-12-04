using System.Text;

namespace Vetinity.Bridge.Simulator;

/// <summary>Cihaz tarafı MLLP: mesajı çerçeveleyip gönderir, ACK'i okur.</summary>
public static class MllpClient
{
    public static async Task<string> SendAsync(Stream stream, byte[] message, CancellationToken ct)
    {
        var framed = new byte[message.Length + 3];
        framed[0] = 0x0B;
        message.CopyTo(framed, 1);
        framed[^2] = 0x1C;
        framed[^1] = 0x0D;
        await stream.WriteAsync(framed, ct);
        await stream.FlushAsync(ct);

        using var ack = new MemoryStream();
        var buffer = new byte[1];
        while (await stream.ReadAsync(buffer, ct) == 1)
        {
            if (buffer[0] == 0x1C)
                break;
            if (buffer[0] != 0x0B)
                ack.WriteByte(buffer[0]);
        }

        return Encoding.ASCII.GetString(ack.ToArray());
    }
}
