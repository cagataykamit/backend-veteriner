using System.Text.Json;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence.Repositories.Reports;

/// <summary>Birleşik mali olay satırı (UNION ALL şekli; her kol tüm alanları doldurur).</summary>
internal sealed class FinanceEvent
{
    public DailyTransactionKind Kind { get; init; }
    public DateTime AtUtc { get; init; }

    /// <summary>Ücret veya ödeme kimliği.</summary>
    public Guid ReferenceId { get; init; }

    public Guid ClinicId { get; init; }
    public Guid ClientId { get; init; }
    public Guid? PetId { get; init; }
    public decimal? Amount { get; init; }
    public PaymentMethod? Method { get; init; }
    public string? Description { get; init; }
    public bool IsDirectSale { get; init; }

    /// <summary>Kaydın şu anki durumu iptal.</summary>
    public bool IsVoided { get; init; }

    public Guid? PerformedByUserId { get; init; }

    /// <summary>Ödeme kollarında tahsilatı alan (ilk tahsisi yapan; tahsissiz avansta krediyi oluşturan, FIN-005); eski ödemede null.</summary>
    public Guid? CollectedByUserId { get; init; }

    /// <summary>Ödeme ve kredi iadesi kollarında hesap (TIER-008, M3); nakitte boşsa Ana kasa, kart/havalede boşsa hesapsız.</summary>
    public Guid? CashRegisterId { get; init; }

    public DateTime? PaidAtUtc { get; init; }
    public string? Reason { get; init; }

    /// <summary>Yalnız düzeltme kolları: denetim kaydı gövdesi (gerekçe sayfa kümesinde ayrıştırılır).</summary>
    public string? Payload { get; init; }
}

/// <summary>
/// Gün sonu raporlarının tek mali olay kaynağı: ücret oluşumu/iptali, ödeme alımı/iptali ve denetim kaydından düzeltme
/// tek sorguda birleşir. Döküm ve kasa özeti aynı kaynaktan beslenir (sözleşme bölüm 7). İptaller global sorgu filtresinin
/// atlanmasıyla okunur; kiracı ve klinik süzgeci her kolda elle uygulanır.
/// </summary>
internal static class FinanceEvents
{
    private const string ChargeCorrectAction = "Charge.Correct";
    private const string PaymentUpdateAction = "Payment.Update";

    public static IQueryable<FinanceEvent> Query(
        AppDbContext db, FinanceEventFilter f, IReadOnlyCollection<DailyTransactionKind> kinds)
    {
        var branches = new List<IQueryable<FinanceEvent>>();
        void Add(DailyTransactionKind kind, Func<IQueryable<FinanceEvent>> branch)
        {
            if (kinds.Contains(kind) && (f.Kind is null || f.Kind == kind))
                branches.Add(branch());
        }

        Add(DailyTransactionKind.Charge, () => ChargeCreated(db, f));
        Add(DailyTransactionKind.ChargeVoid, () => ChargeVoided(db, f));
        Add(DailyTransactionKind.ChargeCorrection, () => ChargeCorrected(db, f));
        Add(DailyTransactionKind.Payment, () => PaymentReceived(db, f));
        Add(DailyTransactionKind.PaymentVoid, () => PaymentVoided(db, f));
        Add(DailyTransactionKind.PaymentCorrection, () => PaymentCorrected(db, f));
        Add(DailyTransactionKind.CreditRefund, () => CreditRefunded(db, f));

        var events = branches.Count == 0
            ? ChargeCreated(db, f).Where(_ => false)
            : branches.Aggregate((all, next) => all.Concat(next));

        if (f.PaymentMethod is { } method)
            events = events.Where(e => e.Method == method);
        if (f.PerformedByUserId is { } userId)
            events = events.Where(e => e.PerformedByUserId == userId);
        if (f.CashRegister is { } register)
            events = InCashRegister(events, register);

        return events;
    }

    /// <summary>Düzeltme gerekçesi: denetim gövdesindeki <c>reason</c> alanı; gövde ayrıştırılamazsa null (Debug log).</summary>
    public static string? ReasonOf(FinanceEvent e, ILogger logger)
    {
        if (e.Reason is not null || e.Payload is null)
            return e.Reason;

        try
        {
            using var doc = JsonDocument.Parse(e.Payload);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.NameEquals("reason") || string.Equals(property.Name, "reason", StringComparison.OrdinalIgnoreCase))
                    return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            }
        }
        catch (JsonException ex)
        {
            // Gövde içeriği kişisel veri taşıyabilir; yalnız olay kimliği loglanır.
            logger.LogDebug(ex,
                "Düzeltme denetim gövdesi ayrıştırılamadı; gerekçe boş döner. Kind={Kind} ReferenceId={ReferenceId}",
                e.Kind, e.ReferenceId);
        }

        return null;
    }

    /// <summary>
    /// Hesap filtresinin tek yeri (<see cref="CashRegisterScope"/>): hesaba yazılan olaylar (yöntem-tür uyumu yazarken denetlenir);
    /// kasası boş nakit Ana kasanındır, kasası boş kart/havale hiçbir hesabın değildir.
    /// </summary>
    private static IQueryable<FinanceEvent> InCashRegister(IQueryable<FinanceEvent> events, CashRegisterScope register)
    {
        var cash = PaymentMethod.Cash;
        if (register.IsAllAccounts)
            return events.Where(e => e.CashRegisterId != null || e.Method == cash);
        if (register.CashRegisterId is not { } registerId)
            return events.Where(e => e.Method == cash && e.CashRegisterId == null);

        return register.IncludesUnassigned
            ? events.Where(e => e.CashRegisterId == registerId || (e.Method == cash && e.CashRegisterId == null))
            : events.Where(e => e.CashRegisterId == registerId);
    }

    private static IQueryable<T> InScope<T>(IQueryable<T> q, FinanceEventFilter f) where T : class
    {
        var tenantId = f.TenantId;
        q = q.Where(x => EF.Property<Guid>(x, "TenantId") == tenantId);
        if (f.ClinicId is { } clinicId)
            return q.Where(x => EF.Property<Guid>(x, "ClinicId") == clinicId);
        if (f.AccessibleClinicIds is { } accessible)
        {
            var ids = accessible.ToList();
            return ids.Count == 0 ? q.Where(_ => false) : q.Where(x => ids.Contains(EF.Property<Guid>(x, "ClinicId")));
        }

        return q;
    }

    /// <summary>
    /// Ciro ve gün sonu ücret kaynağı (tek yer). İçe aktarılan devir bakiyesi (<c>ImportBatchId</c> dolu; ADR-048 T3) eski
    /// dönemin cirosudur, faturası eski programda kesildi: oluşma, iptal ve düzeltme olaylarına girmez. Tahsilatı ödeme
    /// olayıdır ve kasada görünür. Bakiye, borç raporu ve portal bakiyesi bu kaynaktan geçmez; devir orada görünür.
    /// </summary>
    private static IQueryable<Domain.Charges.Charge> Charges(AppDbContext db, FinanceEventFilter f)
        => InScope(db.Charges.IgnoreQueryFilters(QueryFilterNames.Ignorable).AsNoTracking().Where(c => c.ImportBatchId == null), f);

    private static IQueryable<Domain.Payments.Payment> Payments(AppDbContext db, FinanceEventFilter f)
        => InScope(db.Payments.IgnoreQueryFilters(QueryFilterNames.Ignorable).AsNoTracking(), f);

    private static IQueryable<FinanceEvent> ChargeCreated(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        return Charges(db, f)
            .Where(c => c.CreatedAtUtc >= fromUtc && c.CreatedAtUtc < toUtc)
            .Select(c => new FinanceEvent
            {
                Kind = DailyTransactionKind.Charge,
                AtUtc = c.CreatedAtUtc,
                ReferenceId = c.Id,
                ClinicId = c.ClinicId,
                ClientId = c.ClientId,
                PetId = c.PetId,
                Amount = c.Amount,
                Method = null,
                Description = c.Description,
                IsDirectSale = db.Sales.Any(s => s.ChargeId == c.Id),
                IsVoided = c.VoidedAtUtc != null,
                PerformedByUserId = c.CreatedByUserId,
                CollectedByUserId = null,
                CashRegisterId = null,
                PaidAtUtc = null,
                Reason = null,
                Payload = null,
            });
    }

    private static IQueryable<FinanceEvent> ChargeVoided(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        return Charges(db, f)
            .Where(c => c.VoidedAtUtc != null && c.VoidedAtUtc >= fromUtc && c.VoidedAtUtc < toUtc)
            .Select(c => new FinanceEvent
            {
                Kind = DailyTransactionKind.ChargeVoid,
                AtUtc = c.VoidedAtUtc!.Value,
                ReferenceId = c.Id,
                ClinicId = c.ClinicId,
                ClientId = c.ClientId,
                PetId = c.PetId,
                Amount = c.Amount,
                Method = null,
                Description = c.Description,
                IsDirectSale = db.Sales.Any(s => s.ChargeId == c.Id),
                IsVoided = true,
                PerformedByUserId = c.VoidedByUserId,
                CollectedByUserId = null,
                CashRegisterId = null,
                PaidAtUtc = null,
                Reason = c.VoidReason,
                Payload = null,
            });
    }

    private static IQueryable<FinanceEvent> ChargeCorrected(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        return
            from a in db.AuditLogs.AsNoTracking()
            where a.Action == ChargeCorrectAction && a.Success && a.OccurredAtUtc >= fromUtc && a.OccurredAtUtc < toUtc
            join c in Charges(db, f) on a.TargetId equals "ChargeId=" + c.Id.ToString()
            select new FinanceEvent
            {
                Kind = DailyTransactionKind.ChargeCorrection,
                AtUtc = a.OccurredAtUtc,
                ReferenceId = c.Id,
                ClinicId = c.ClinicId,
                ClientId = c.ClientId,
                PetId = c.PetId,
                Amount = null,
                Method = null,
                Description = c.Description,
                IsDirectSale = db.Sales.Any(s => s.ChargeId == c.Id),
                IsVoided = c.VoidedAtUtc != null,
                PerformedByUserId = a.ActorUserId,
                CollectedByUserId = null,
                CashRegisterId = null,
                PaidAtUtc = null,
                Reason = null,
                Payload = a.RequestPayload,
            };
    }

    private static IQueryable<FinanceEvent> PaymentReceived(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        var allocations = db.PaymentAllocations.IgnoreQueryFilters(QueryFilterNames.Ignorable);
        var credits = db.ClientCredits.AsNoTracking();
        return Payments(db, f)
            .Where(p => p.PaidAtUtc >= fromUtc && p.PaidAtUtc < toUtc)
            .Select(p => new { Payment = p, Collector = allocations.Where(a => a.PaymentId == p.Id).OrderBy(a => a.CreatedAtUtc).Select(a => (Guid?)a.CreatedByUserId).FirstOrDefault() ?? credits.Where(c => c.SourcePaymentId == p.Id).Select(c => (Guid?)c.CreatedByUserId).FirstOrDefault() })
            .Select(x => new FinanceEvent
            {
                Kind = DailyTransactionKind.Payment,
                AtUtc = x.Payment.PaidAtUtc,
                ReferenceId = x.Payment.Id,
                ClinicId = x.Payment.ClinicId,
                ClientId = x.Payment.ClientId,
                PetId = x.Payment.PetId,
                Amount = x.Payment.Amount,
                Method = x.Payment.Method,
                Description = x.Payment.Notes,
                IsDirectSale = db.Sales.Any(s => s.PaymentId == x.Payment.Id),
                IsVoided = x.Payment.VoidedAtUtc != null,
                PerformedByUserId = x.Collector,
                CollectedByUserId = x.Collector,
                CashRegisterId = x.Payment.CashRegisterId,
                PaidAtUtc = x.Payment.PaidAtUtc,
                Reason = null,
                Payload = null,
            });
    }

    private static IQueryable<FinanceEvent> PaymentVoided(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        var allocations = db.PaymentAllocations.IgnoreQueryFilters(QueryFilterNames.Ignorable);
        var credits = db.ClientCredits.AsNoTracking();
        return Payments(db, f)
            .Where(p => p.VoidedAtUtc != null && p.VoidedAtUtc >= fromUtc && p.VoidedAtUtc < toUtc)
            .Select(p => new { Payment = p, Collector = allocations.Where(a => a.PaymentId == p.Id).OrderBy(a => a.CreatedAtUtc).Select(a => (Guid?)a.CreatedByUserId).FirstOrDefault() ?? credits.Where(c => c.SourcePaymentId == p.Id).Select(c => (Guid?)c.CreatedByUserId).FirstOrDefault() })
            .Select(x => new FinanceEvent
            {
                Kind = DailyTransactionKind.PaymentVoid,
                AtUtc = x.Payment.VoidedAtUtc!.Value,
                ReferenceId = x.Payment.Id,
                ClinicId = x.Payment.ClinicId,
                ClientId = x.Payment.ClientId,
                PetId = x.Payment.PetId,
                Amount = x.Payment.Amount,
                Method = x.Payment.Method,
                Description = x.Payment.Notes,
                IsDirectSale = db.Sales.Any(s => s.PaymentId == x.Payment.Id),
                IsVoided = true,
                PerformedByUserId = x.Payment.VoidedByUserId,
                CollectedByUserId = x.Collector,
                CashRegisterId = x.Payment.CashRegisterId,
                PaidAtUtc = x.Payment.PaidAtUtc,
                Reason = x.Payment.VoidReason,
                Payload = null,
            });
    }

    /// <summary>Müşteri kredisi iadesi (FIN-005 K6): kasadan çıkış olayı; tutar iade edilen kalan, yöntem iade yöntemi.</summary>
    private static IQueryable<FinanceEvent> CreditRefunded(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        return InScope(db.ClientCredits.AsNoTracking(), f)
            .Where(c => c.RefundedAtUtc != null && c.RefundedAtUtc >= fromUtc && c.RefundedAtUtc < toUtc)
            .Select(c => new FinanceEvent
            {
                Kind = DailyTransactionKind.CreditRefund,
                AtUtc = c.RefundedAtUtc!.Value,
                ReferenceId = c.Id,
                ClinicId = c.ClinicId,
                ClientId = c.ClientId,
                PetId = null,
                Amount = c.RefundedAmount,
                Method = c.RefundMethod,
                Description = null,
                IsDirectSale = false,
                IsVoided = false,
                PerformedByUserId = c.RefundedByUserId,
                CollectedByUserId = null,
                CashRegisterId = c.RefundCashRegisterId,
                PaidAtUtc = null,
                Reason = c.RefundReason,
                Payload = null,
            });
    }

    /// <summary>Gerekçeli <c>Payment.Update</c> denetim kaydı düzeltmedir; gerekçesiz güncelleme (not vb.) döküme girmez.</summary>
    private static IQueryable<FinanceEvent> PaymentCorrected(AppDbContext db, FinanceEventFilter f)
    {
        var fromUtc = f.FromUtc;
        var toUtc = f.ToUtcExclusive;
        return
            from a in db.AuditLogs.AsNoTracking()
            where a.Action == PaymentUpdateAction && a.Success && a.OccurredAtUtc >= fromUtc && a.OccurredAtUtc < toUtc
                  && a.RequestPayload != null && a.RequestPayload.Contains("\"reason\":\"")
            join p in Payments(db, f) on a.TargetId equals "PaymentId=" + p.Id.ToString()
            select new FinanceEvent
            {
                Kind = DailyTransactionKind.PaymentCorrection,
                AtUtc = a.OccurredAtUtc,
                ReferenceId = p.Id,
                ClinicId = p.ClinicId,
                ClientId = p.ClientId,
                PetId = p.PetId,
                Amount = null,
                Method = p.Method,
                Description = p.Notes,
                IsDirectSale = db.Sales.Any(s => s.PaymentId == p.Id),
                IsVoided = p.VoidedAtUtc != null,
                PerformedByUserId = a.ActorUserId,
                CollectedByUserId = null,
                CashRegisterId = p.CashRegisterId,
                PaidAtUtc = p.PaidAtUtc,
                Reason = null,
                Payload = a.RequestPayload,
            };
    }

    /// <summary>Sayfa kümesindeki müşteri, hayvan ve kullanıcı adları (üç toplu sorgu; N+1 yok).</summary>
    public static async Task<FinanceEventNames> LoadNamesAsync(AppDbContext db, IReadOnlyCollection<FinanceEvent> events, CancellationToken ct)
    {
        var clientIds = events.Select(e => e.ClientId).Distinct().ToList();
        var petIds = events.Where(e => e.PetId.HasValue).Select(e => e.PetId!.Value).Distinct().ToList();
        var userIds = events.SelectMany(e => new[] { e.PerformedByUserId, e.CollectedByUserId })
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();

        var clients = clientIds.Count == 0
            ? []
            : await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName, ct);
        var pets = petIds.Count == 0
            ? []
            : await db.Pets.AsNoTracking().Where(p => petIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var users = userIds.Count == 0
            ? []
            : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.DisplayName, u.Email })
                .ToDictionaryAsync(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email), ct);

        return new FinanceEventNames(clients, pets, users);
    }
}

internal sealed record FinanceEventNames(
    IReadOnlyDictionary<Guid, string> Clients,
    IReadOnlyDictionary<Guid, string> Pets,
    IReadOnlyDictionary<Guid, string?> Users)
{
    public string Client(Guid id) => Clients.GetValueOrDefault(id, string.Empty);
    public string? Pet(Guid? id) => id is { } v ? Pets.GetValueOrDefault(v) : null;
    public string? User(Guid? id) => id is { } v ? Users.GetValueOrDefault(v) : null;
}
