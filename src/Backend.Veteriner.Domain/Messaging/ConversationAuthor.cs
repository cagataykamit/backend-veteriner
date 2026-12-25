namespace Backend.Veteriner.Domain.Messaging;

/// <summary>Klinik tarafında işlemi yapan kullanıcı; ad ve görev yazıldığı andaki hâliyle saklanır (hasta sahibi bunları görür).</summary>
public sealed record ConversationAuthor(Guid UserId, string Name, string? Title);
