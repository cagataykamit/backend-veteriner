using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>İstekle gelen dosya; akış konumlanabilir olmalıdır (çok parçalı form dosyası).</summary>
public sealed record MessageAttachmentInput(string? FileName, long Length, Stream Content);

/// <summary>
/// Ekler mesaj kaydından önce, mesajın kimliğiyle yazılır: tarama ve disk yazımı konuşma kilidini tutmaz. Mesaj yazılamazsa ya da aynı
/// istek daha önce yazılmışsa ekler geri silinir. Mesajı olmayan ek hiçbir uçtan okunamaz (okuma mesaj kaydından başlar).
/// </summary>
public sealed class MessageAttachmentStore(StoredFileWriter writer)
{
    /// <summary>Bütün ekleri yazar; biri reddedilirse öncekiler geri silinir ve hata döner.</summary>
    public async Task<Result<IReadOnlyList<StoredFile>>> WriteAllAsync<TRequest>(
        Guid tenantId, Guid clinicId, Guid messageId, Guid uploadedById, IReadOnlyList<MessageAttachmentInput> inputs, TRequest request, CancellationToken ct)
        where TRequest : IAuditableRequest
    {
        if (inputs.Count > ConversationEntry.MaxAttachments)
        {
            return Result<IReadOnlyList<StoredFile>>.Failure(
                Conversation.ValidationCode, $"Bir mesaja en çok {ConversationEntry.MaxAttachments} dosya eklenebilir.");
        }

        var target = new StoredFileTarget(tenantId, clinicId, StoredFileOwnerType.ConversationMessage, messageId, uploadedById);
        var written = new List<StoredFile>(inputs.Count);
        foreach (var input in inputs)
        {
            var file = await writer.WriteAsync(target, input.FileName, input.Length, input.Content, request, ct);
            if (!file.IsSuccess)
            {
                await DiscardAsync(written, uploadedById);
                return Result<IReadOnlyList<StoredFile>>.Failure(file.Error);
            }

            written.Add(file.Value!);
        }

        return Result<IReadOnlyList<StoredFile>>.Success(written);
    }

    public async Task DiscardAsync(IReadOnlyList<StoredFile> files, Guid deletedById)
    {
        foreach (var file in files)
            await writer.DiscardAsync(file, deletedById);
    }
}
