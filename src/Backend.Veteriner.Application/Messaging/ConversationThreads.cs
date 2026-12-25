using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>
/// Konuşmanın yazma tarafı (tek yer): müşteri başına kilit, yeni mesajın hangi konuşmaya yazılacağı, tekrar koruması ve kayıt. İki
/// tarafın mesajı, kapatma ve devir aynı kilitten geçtiği için sıra numarası ve "tek açık konuşma" kuralı yarışta bozulmaz; benzersiz
/// indeksler son güvencedir. Çağıran komut <see cref="ITransactionalRequest"/> olmalıdır.
/// </summary>
public sealed class ConversationThreads(
    IRepository<Conversation> conversations,
    IRepository<ConversationEntry> entries,
    ITransactionLock locks)
{
    public Task LockAsync(Guid clinicId, Guid clientId, CancellationToken ct)
        => locks.AcquireAsync($"messaging:{clinicId:N}:{clientId:N}", ct);

    /// <summary>Kapsamdaki konuşmayı kilitleyip güncel hâliyle okur; yoksa <c>null</c>.</summary>
    /// <param name="clientId">Verilirse konuşma bu müşterinin olmalıdır (portal).</param>
    public async Task<Conversation?> LoadLockedAsync(Guid tenantId, Guid clinicId, Guid conversationId, Guid? clientId, CancellationToken ct)
    {
        var owner = await conversations.FirstOrDefaultAsync(new ConversationClientSpec(tenantId, clinicId, conversationId), ct);
        if (owner is not { } ownerId || (clientId is { } expected && ownerId != expected))
            return null;

        await LockAsync(clinicId, ownerId, ct);
        return await conversations.FirstOrDefaultAsync(new ConversationByIdSpec(tenantId, clinicId, conversationId), ct);
    }

    /// <summary>
    /// Yeni mesajın konuşması: açık olan; yoksa son 7 günde kapatılmış en yenisi (mesaj yeniden açar); o da yoksa yeni konuşma. Kilit
    /// alınmış olmalıdır.
    /// </summary>
    public async Task<Conversation> ResolveForMessageAsync(
        Guid tenantId, Guid clinicId, Guid clientId, Guid? petId, DateTime utcNow, CancellationToken ct)
    {
        var latest = await conversations.FirstOrDefaultAsync(new LatestConversationOfTopicSpec(tenantId, clinicId, clientId, petId), ct);
        if (latest is not null && latest.CanContinueAt(utcNow))
            return latest;

        var started = Conversation.Start(tenantId, clinicId, clientId, petId, utcNow);
        await conversations.AddAsync(started, ct);
        return started;
    }

    public Task<bool> HasOtherOpenAsync(Conversation conversation, Guid? petId, CancellationToken ct)
        => conversations.AnyAsync(
            new OtherOpenConversationOfTopicSpec(conversation.TenantId, conversation.ClinicId, conversation.ClientId, petId, conversation.Id), ct);

    /// <summary>Aynı istek kimliğiyle daha önce yazılmış mesaj.</summary>
    public Task<ConversationEntry?> FindByRequestIdAsync(Guid tenantId, Guid requestId, CancellationToken ct)
        => entries.FirstOrDefaultAsync(new ConversationEntryByRequestIdSpec(tenantId, requestId), ct);

    public Task<bool> HasRelatedAsync(Guid tenantId, Guid conversationId, ConversationEntryKind kind, Guid relatedId, CancellationToken ct)
        => entries.AnyAsync(new ConversationEntryByRelatedSpec(tenantId, conversationId, kind, relatedId), ct);

    /// <summary>Kayıtları ve konuşmayı (ve aynı birimdeki bildirimleri) tek seferde yazar.</summary>
    public async Task<Result> SaveAsync(IReadOnlyList<ConversationEntry> added, CancellationToken ct)
    {
        foreach (var entry in added)
            await entries.AddAsync(entry, ct);

        try
        {
            await conversations.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(MessagingErrors.ConcurrencyConflict);
        }
    }
}

public sealed class ConversationByIdSpec : Specification<Conversation>, ISingleResultSpecification<Conversation>
{
    public ConversationByIdSpec(Guid tenantId, Guid clinicId, Guid id)
        => Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId && c.Id == id);
}

public sealed class ConversationClientSpec : Specification<Conversation, Guid?>
{
    public ConversationClientSpec(Guid tenantId, Guid clinicId, Guid id)
    {
        Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId && c.Id == id);
        Query.Select(c => (Guid?)c.ClientId);
    }
}

/// <summary>Konunun (hasta ya da genel konu) yazışmaya devam edilecek adayı: önce açık olan, sonra en son kapatılan.</summary>
public sealed class LatestConversationOfTopicSpec : Specification<Conversation>
{
    public LatestConversationOfTopicSpec(Guid tenantId, Guid clinicId, Guid clientId, Guid? petId)
    {
        Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId && c.ClientId == clientId && c.PetId == petId);
        Query.OrderBy(c => c.Status).ThenByDescending(c => c.ClosedAtUtc);
    }
}

public sealed class OtherOpenConversationOfTopicSpec : Specification<Conversation>
{
    public OtherOpenConversationOfTopicSpec(Guid tenantId, Guid clinicId, Guid clientId, Guid? petId, Guid exceptId)
        => Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId && c.ClientId == clientId && c.PetId == petId
                            && c.Status == ConversationStatus.Open && c.Id != exceptId);
}

public sealed class ConversationEntryByRequestIdSpec : Specification<ConversationEntry>
{
    public ConversationEntryByRequestIdSpec(Guid tenantId, Guid requestId)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == tenantId && e.RequestId == requestId);
    }
}

public sealed class ConversationEntryByRelatedSpec : Specification<ConversationEntry>
{
    public ConversationEntryByRelatedSpec(Guid tenantId, Guid conversationId, ConversationEntryKind kind, Guid relatedId)
        => Query.Where(e => e.TenantId == tenantId && e.ConversationId == conversationId && e.Kind == kind && e.RelatedId == relatedId);
}

public sealed class ConversationMessageByIdSpec : Specification<ConversationEntry>
{
    public ConversationMessageByIdSpec(Guid tenantId, Guid id)
    {
        Query.AsNoTracking();
        Query.Where(e => e.TenantId == tenantId && e.Id == id);
    }
}

/// <summary>Müşterinin bütün konuşmaları (silme ve anonimleştirme; klinik kapsamından bağımsız).</summary>
public sealed class ConversationsOfClientSpec : Specification<Conversation>
{
    public ConversationsOfClientSpec(Guid tenantId, Guid clientId, bool onlyOpen)
    {
        Query.Where(c => c.TenantId == tenantId && c.ClientId == clientId);
        if (onlyOpen)
            Query.Where(c => c.Status == ConversationStatus.Open);
    }
}

public sealed class EntriesOfConversationsSpec : Specification<ConversationEntry>
{
    public EntriesOfConversationsSpec(Guid tenantId, IReadOnlyCollection<Guid> conversationIds)
        => Query.Where(e => e.TenantId == tenantId && conversationIds.Contains(e.ConversationId));
}
