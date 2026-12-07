using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Reports.OverdueCharges;
using Backend.Veteriner.Domain.Charges;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Persistence.Repositories.Reports;

/// <summary>
/// Müşteri bazlı vadesi geçmiş borç: kapsamdaki vadesi geçmiş açık ücretleri (<see cref="Charge.OverdueOn"/>; iptal edilenler
/// <c>Charge</c> sorgu filtresiyle dışarıda) <c>ClientId</c> ile gruplar. Tutar kuralı borç raporuyla aynıdır (<c>Amount − AllocatedAmount</c>).
/// </summary>
public sealed class OverdueChargesReportReader : IOverdueChargesReportReader
{
    private readonly AppDbContext _db;

    public OverdueChargesReportReader(AppDbContext db)
        => _db = db;

    public async Task<OverdueChargesReadResult> ReadAsync(OverdueChargesReadRequest request, CancellationToken ct = default)
    {
        var charges = _db.Charges.AsNoTracking()
            .Where(c => c.TenantId == request.TenantId)
            .Where(Charge.OverdueOn(request.Today));

        if (request.ClinicId.HasValue)
        {
            var clinicId = request.ClinicId.Value;
            charges = charges.Where(c => c.ClinicId == clinicId);
        }
        else if (request.AccessibleClinicIds is { } accessible)
        {
            charges = accessible.Count == 0
                ? charges.Where(_ => false)
                : charges.Where(c => accessible.Contains(c.ClinicId));
        }

        var clients = _db.Clients.AsNoTracking().Where(c => c.TenantId == request.TenantId);
        if (request.Search is not null)
            clients = clients.WhereDailySearch(request.Search);

        var latestDueDate = request.LatestDueDate;
        var perClient =
            (from charge in charges
             join client in clients on charge.ClientId equals client.Id
             group charge by new { client.Id, client.FullName, client.Phone } into g
             select new
             {
                 ClientId = g.Key.Id,
                 ClientName = g.Key.FullName,
                 g.Key.Phone,
                 Overdue = g.Sum(c => c.Amount - c.AllocatedAmount),
                 Count = g.Count(),
                 OldestDue = g.Min(c => c.DueDate!.Value),
             })
            .Where(x => x.OldestDue <= latestDueDate);

        var totalCount = await perClient.CountAsync(ct);
        var totalOverdue = totalCount == 0 ? 0m : await perClient.SumAsync(x => x.Overdue, ct);

        var rows = await perClient
            .OrderBy(x => x.OldestDue)
            .ThenByDescending(x => x.Overdue)
            .ThenBy(x => x.ClientName)
            .ThenBy(x => x.ClientId)
            .Skip(request.Skip)
            .Take(request.Take)
            .ToListAsync(ct);

        var items = rows
            .Select(x => new OverdueChargeItemDto(
                x.ClientId, x.ClientName, x.Phone, x.Overdue, x.Count, x.OldestDue, request.Today.DayNumber - x.OldestDue.DayNumber))
            .ToList();

        return new OverdueChargesReadResult(totalCount, totalOverdue, items);
    }
}
