using System.Security.Cryptography;

namespace Backend.Veteriner.Application.Common.Idempotency;

/// <summary>
/// Toplu isteğin alt kayıtları için sabit (deterministik) <c>requestId</c>: üst istek kimliği ve parça kimliğinden SHA-256 ile türetilir.
/// Toplu istek aynı kimlikle tekrar edilirse her alt kayıt aynı kimlikle gider ve ilk yazılanı bulur (çift kayıt olmaz).
/// </summary>
public static class DerivedRequestId
{
    public static Guid For(Guid parentRequestId, Guid partId)
    {
        Span<byte> source = stackalloc byte[32];
        parentRequestId.TryWriteBytes(source[..16]);
        partId.TryWriteBytes(source[16..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(source, hash);
        return new Guid(hash[..16]);
    }

    /// <summary>Sıra numaralı parça (ör. ücret formunun n. satırı).</summary>
    public static Guid For(Guid parentRequestId, int index) => For(parentRequestId, new Guid(index, 0, 0, new byte[8]));
}
