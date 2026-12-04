namespace Vetinity.Bridge.Hl7;

/// <summary>MLLP çerçevesi: 0x0B + mesaj + 0x1C 0x0D.</summary>
public static class Mllp
{
    public const byte StartBlock = 0x0B;
    public const byte EndBlock = 0x1C;
    public const byte CarriageReturn = 0x0D;

    /// <summary>Tek mesaj sınırı; aşan mesaj bağlantıyı kapatır (sunucu sınırı 1 MB, ADR-059 K3).</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    public static byte[] Frame(byte[] payload)
    {
        var framed = new byte[payload.Length + 3];
        framed[0] = StartBlock;
        payload.CopyTo(framed, 1);
        framed[^2] = EndBlock;
        framed[^1] = CarriageReturn;
        return framed;
    }
}

/// <summary>Akıştan MLLP mesajlarını okur; parçalı ve birleşik gelen paketleri doğru böler. Başlangıç baytından önceki çöp atlanır.</summary>
public sealed class MllpReader
{
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[8192];
    private int _offset;
    private int _count;

    public MllpReader(Stream stream) => _stream = stream;

    /// <summary>Sonraki mesajın içeriği; bağlantı kapandıysa <c>null</c>.</summary>
    public async Task<byte[]?> ReadAsync(CancellationToken ct)
    {
        using var message = new MemoryStream();
        var inMessage = false;
        while (true)
        {
            if (_offset >= _count)
            {
                _count = await _stream.ReadAsync(_buffer, ct);
                _offset = 0;
                if (_count == 0)
                    return null;
            }

            var b = _buffer[_offset++];
            if (!inMessage)
            {
                inMessage = b == Mllp.StartBlock;
                continue;
            }

            if (b == Mllp.EndBlock)
            {
                // Ardından gelen CR tüketilir (bir sonraki okumada gelebilir).
                if (_offset >= _count)
                {
                    _count = await _stream.ReadAsync(_buffer, ct);
                    _offset = 0;
                }

                if (_offset < _count && _buffer[_offset] == Mllp.CarriageReturn)
                    _offset++;
                return message.ToArray();
            }

            if (message.Length >= Mllp.MaxMessageBytes)
                throw new InvalidDataException($"HL7 mesajı {Mllp.MaxMessageBytes / 1024} KB sınırını aştı.");
            message.WriteByte(b);
        }
    }
}
