using Backend.Veteriner.Application.Messaging;
using Backend.Veteriner.Application.Users.Common;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Persistence.Repositories.Messaging;

public sealed class MessagingStaffReader(AppDbContext db) : IMessagingStaffReader
{
    public async Task<IReadOnlyList<MessagingStaffMember>> ListAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0)
            return [];

        var rows = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.DisplayName,
                u.Email,
                Roles = db.UserOperationClaims.Where(x => x.UserId == u.Id).Select(x => x.OperationClaim!.Name).ToList(),
            })
            .ToListAsync(ct);

        return rows
            .Select(u => new MessagingStaffMember(u.Id, UserDisplayName.Resolve(u.DisplayName, u.Email) ?? string.Empty, u.Roles))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.UserId)
            .ToList();
    }
}
