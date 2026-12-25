using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Messaging;
using Backend.Veteriner.Domain.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Persistence.Repositories.Messaging;

/// <summary>
/// Konuşma okumaları komut veritabanındandır: yazan taraf mesajını aynı istekte geri görür. Müşteri ve hasta adı güncel karttan gelir.
/// </summary>
public sealed class ConversationReader(AppDbContext db) : IConversationReader
{
    public async Task<ConversationSummaryRow> SummarizeAsync(
        Guid tenantId, Guid clinicId, Guid userId, DateTime closedFromUtc, CancellationToken ct)
    {
        var scoped = OfClinic(tenantId, clinicId);
        var open = scoped.Where(c => c.Status == ConversationStatus.Open);
        var counts = await open
            .GroupBy(_ => 1)
            .Select(g => new
            {
                AwaitingClinic = g.Count(c => c.Turn == ConversationTurn.Clinic),
                AwaitingOwner = g.Count(c => c.Turn == ConversationTurn.Owner),
                Mine = g.Count(c => c.AssignedUserId == userId),
                WithoutPet = g.Count(c => c.PetId == null),
                Oldest = g.Min(c => c.Turn == ConversationTurn.Clinic ? c.AwaitingSinceUtc : null),
            })
            .FirstOrDefaultAsync(ct);
        var veterinarian = await AssignedToVeterinarian(open).CountAsync(ct);
        var closed = await scoped.CountAsync(c => c.Status == ConversationStatus.Closed && c.ClosedAtUtc >= closedFromUtc, ct);

        return new ConversationSummaryRow(
            counts?.AwaitingClinic ?? 0, counts?.AwaitingOwner ?? 0, counts?.Mine ?? 0, veterinarian, counts?.WithoutPet ?? 0, closed, counts?.Oldest);
    }

    public async Task<(int Total, IReadOnlyList<ConversationRow> Rows)> ListAsync(ConversationListCriteria criteria, CancellationToken ct)
    {
        var query = OfClinic(criteria.TenantId, criteria.ClinicId).Where(c => c.Status == criteria.Status);
        query = criteria.Filter switch
        {
            ConversationFilter.Mine => query.Where(c => c.AssignedUserId == criteria.UserId),
            ConversationFilter.Veterinarian => AssignedToVeterinarian(query),
            ConversationFilter.WithoutPet => query.Where(c => c.PetId == null),
            _ => query,
        };
        if (criteria.SearchPattern is { } pattern)
        {
            query = query.Where(c =>
                db.Clients.Any(x => x.Id == c.ClientId && EF.Functions.Like(x.FullName, pattern))
                || db.Pets.Any(p => p.Id == c.PetId && EF.Functions.Like(p.Name, pattern))
                || db.ConversationEntries.Any(e => e.ConversationId == c.Id && e.Text != null && EF.Functions.Like(e.Text, pattern)));
        }

        // Açık: önce sıra bizde (en uzun bekleyen üstte), sonra hasta sahibini bekleyenler (son mesaj üstte). Kapalı: son kapatılan üstte.
        var ordered = criteria.Status == ConversationStatus.Closed
            ? query.OrderByDescending(c => c.ClosedAtUtc).ThenBy(c => c.Id)
            : query.OrderBy(c => c.Turn)
                .ThenBy(c => c.Turn == ConversationTurn.Clinic ? c.AwaitingSinceUtc : null)
                .ThenByDescending(c => c.LastMessageAtUtc)
                .ThenBy(c => c.Id);
        return await PageAsync(query, ordered, criteria.Skip, criteria.Take, ct);
    }

    public Task<(int Total, IReadOnlyList<ConversationRow> Rows)> ListByClientAsync(
        Guid tenantId, Guid clinicId, Guid clientId, int skip, int take, CancellationToken ct)
    {
        var query = OfClinic(tenantId, clinicId).Where(c => c.ClientId == clientId);
        return PageAsync(query, query.OrderByDescending(c => c.LastMessageAtUtc).ThenBy(c => c.Id), skip, take, ct);
    }

    public Task<ConversationRow?> FindAsync(Guid tenantId, Guid clinicId, Guid conversationId, CancellationToken ct)
        => ToRows(OfClinic(tenantId, clinicId).Where(c => c.Id == conversationId)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ConversationEntry>> ListEntriesAsync(
        Guid tenantId, Guid conversationId, int? before, int take, IReadOnlyCollection<ConversationEntryKind>? kinds, CancellationToken ct)
    {
        var query = db.ConversationEntries.AsNoTracking().Where(e => e.TenantId == tenantId && e.ConversationId == conversationId);
        if (before is { } sequence)
            query = query.Where(e => e.Sequence < sequence);
        if (kinds is not null)
            query = query.Where(e => kinds.Contains(e.Kind));

        var rows = await query.OrderByDescending(e => e.Sequence).Take(take).ToListAsync(ct);
        rows.Reverse();
        return rows;
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConversationEntry>>> ListRecentMessagesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, int take, CancellationToken ct)
    {
        if (conversationIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<ConversationEntry>>();

        var rows = await db.ConversationEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && conversationIds.Contains(e.ConversationId))
            .Where(e => e.Kind == ConversationEntryKind.OwnerMessage || e.Kind == ConversationEntryKind.ClinicMessage)
            .Where(e => db.ConversationEntries.Count(later =>
                later.ConversationId == e.ConversationId
                && later.Sequence > e.Sequence
                && (later.Kind == ConversationEntryKind.OwnerMessage || later.Kind == ConversationEntryKind.ClinicMessage)) < take)
            .OrderBy(e => e.Sequence)
            .ToListAsync(ct);
        return rows.GroupBy(e => e.ConversationId).ToDictionary(g => g.Key, g => (IReadOnlyList<ConversationEntry>)g.ToList());
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> ListReplierNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken ct)
    {
        if (conversationIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<string>>();

        var rows = await db.ConversationEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && conversationIds.Contains(e.ConversationId)
                        && e.Kind == ConversationEntryKind.ClinicMessage && e.AuthorName != null)
            .GroupBy(e => new { e.ConversationId, e.AuthorName })
            .Select(g => new { g.Key.ConversationId, g.Key.AuthorName, First = g.Min(e => e.Sequence) })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.ConversationId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderBy(r => r.First).Select(r => r.AuthorName!).ToList());
    }

    public async Task<OwnerConversationCounts> CountForOwnerAsync(Guid tenantId, Guid clinicId, Guid clientId, CancellationToken ct)
        => await OfClinic(tenantId, clinicId).Where(c => c.ClientId == clientId)
               .GroupBy(_ => 1)
               .Select(g => new OwnerConversationCounts(g.Count(), g.Count(c => c.LastClinicMessageSequence > c.OwnerLastReadSequence)))
               .FirstOrDefaultAsync(ct)
           ?? new OwnerConversationCounts(0, 0);

    public Task<int> CountOwnerMessagesSinceAsync(Guid tenantId, Guid clinicId, Guid clientId, DateTime sinceUtc, CancellationToken ct)
        => (from e in db.ConversationEntries.AsNoTracking()
            join c in OfClinic(tenantId, clinicId) on e.ConversationId equals c.Id
            where c.ClientId == clientId && e.Kind == ConversationEntryKind.OwnerMessage && e.CreatedAtUtc >= sinceUtc
            select e.Id).CountAsync(ct);

    private IQueryable<Conversation> OfClinic(Guid tenantId, Guid clinicId)
        => db.Conversations.AsNoTracking().Where(c => c.TenantId == tenantId && c.ClinicId == clinicId);

    private IQueryable<Conversation> AssignedToVeterinarian(IQueryable<Conversation> query)
        => query.Where(c => db.UserOperationClaims.Any(x =>
            x.UserId == c.AssignedUserId && x.OperationClaim!.Name == ClinicVeterinarianRules.ClaimName));

    private async Task<(int Total, IReadOnlyList<ConversationRow> Rows)> PageAsync(
        IQueryable<Conversation> query, IQueryable<Conversation> ordered, int skip, int take, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        return total <= skip ? (total, []) : (total, await ToRows(ordered.Skip(skip).Take(take)).ToListAsync(ct));
    }

    private IQueryable<ConversationRow> ToRows(IQueryable<Conversation> query)
        => from c in query
           join client in db.Clients.AsNoTracking() on c.ClientId equals client.Id
           join p in db.Pets.AsNoTracking() on c.PetId equals (Guid?)p.Id into pets
           from pet in pets.DefaultIfEmpty()
           join u in db.Users.AsNoTracking() on c.AssignedUserId equals (Guid?)u.Id into users
           from user in users.DefaultIfEmpty()
           join m in db.ConversationEntries.AsNoTracking()
               on new { ConversationId = c.Id, Sequence = c.LastMessageSequence } equals new { m.ConversationId, m.Sequence } into messages
           from last in messages.DefaultIfEmpty()
           select new ConversationRow(
               c.Id,
               c.Status,
               c.Turn,
               c.ClientId,
               client.FullName,
               client.Phone,
               c.PetId,
               pet != null ? pet.Name : null,
               pet != null && pet.Species != null ? pet.Species.Name : null,
               pet != null ? pet.Breed : null,
               pet != null ? pet.BirthDate : null,
               c.AssignedUserId,
               user != null ? user.DisplayName : null,
               user != null ? user.Email : null,
               c.AwaitingSinceUtc,
               c.LastMessageAtUtc,
               last != null ? last.Kind : null,
               last != null ? last.Text : null,
               last != null ? last.AuthorName : null,
               last != null ? last.AttachmentCount : 0,
               c.MessageCount,
               c.ClosedAtUtc,
               c.LastSequence,
               c.LastClinicMessageSequence,
               c.OwnerLastReadSequence);
}
