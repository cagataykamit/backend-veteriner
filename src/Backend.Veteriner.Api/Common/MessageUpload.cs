using Backend.Veteriner.Application.Messaging;

namespace Backend.Veteriner.Api.Common;

/// <summary>
/// Mesaj formundaki dosyalar (MESSAGING_API_CONTRACT.md §2). Akışlar istek boyunca açık kalır, kapatmak çağıranın işidir. Dosya başına
/// tür, boyut ve tarama kuralı uygulama katmanındadır.
/// </summary>
public sealed class MessageUpload : IAsyncDisposable
{
    /// <summary>Mesaj gövdesinin tavanı: beş ek, birlikte 50 MB; tek dosya sınırı ayrıca denetlenir.</summary>
    public const long MaxRequestBytes = 51L * 1024 * 1024;

    private MessageUpload(IReadOnlyList<MessageAttachmentInput> files) => Files = files;

    public IReadOnlyList<MessageAttachmentInput> Files { get; }

    public static MessageUpload Open(IReadOnlyList<IFormFile>? files)
        => new((files ?? []).Select(f => new MessageAttachmentInput(f.FileName, f.Length, f.OpenReadStream())).ToArray());

    public async ValueTask DisposeAsync()
    {
        foreach (var file in Files)
            await file.Content.DisposeAsync();
    }
}
