using Backend.Veteriner.Application.Reports.Payments;
using Backend.Veteriner.Domain.Expenses;
using Backend.Veteriner.Domain.Suppliers;

namespace Backend.Veteriner.Application.Suppliers;

/// <summary>Tedarikçi hesabına giren tek hareket; tutar her zaman pozitiftir, yönü türden gelir.</summary>
internal sealed record SupplierLedgerEntry(
    Guid ReferenceId,
    Guid SupplierId,
    Guid ClinicId,
    SupplierStatementLineKind Kind,
    DateOnly Date,
    DateTime CreatedAtUtc,
    string Description,
    string? DocumentNumber,
    decimal Amount,
    DateOnly? DueDate);

/// <summary>Bir tedarikçinin anlık borç durumu (okuma kapsamındaki kliniklerde).</summary>
/// <param name="Balance">Alışlar − ödemeler; artı tedarikçiye borcumuzdur.</param>
/// <param name="OverdueAmount">Vadesi bugünden önce olan alışların ödenmemiş kısmı (ödemeler en eski alıştan kapatır).</param>
/// <param name="OldestOverdueDueDate">Ödenmemiş kısmı olan, vadesi geçmiş en eski alışın vadesi.</param>
/// <param name="NextDueDate">Ödenmemiş kısmı olan ve vadesi bugün ya da sonra olan en yakın vade.</param>
internal sealed record SupplierPosition(
    decimal Balance,
    decimal OverdueAmount,
    DateOnly? OldestOverdueDueDate,
    DateOnly? NextDueDate,
    DateOnly? LastMovementDate)
{
    public static readonly SupplierPosition Empty = new(0m, 0m, null, null, null);
}

/// <summary>Açılış, dönem satırları (yürüyen bakiyeli) ve kapanış.</summary>
internal sealed record SupplierLedgerResult(
    decimal OpeningBalance,
    decimal PurchaseTotal,
    decimal PaymentTotal,
    decimal ClosingBalance,
    IReadOnlyList<SupplierStatementLineDto> Lines);

/// <summary>
/// Tedarikçi cari kuralı (M5), tek yer. Bakiye = alışlar − tedarikçiye ödemeler (tedarikçi seçilmiş giderler); artı tedarikçiye
/// borcumuzdur. İptal edilmiş alış ve gider hiç yazılmamış sayılır. Ödeme bir alışa bağlanmaz: en eski alıştan başlayarak kapatır
/// (alış günü, kayıt zamanı, kimlik sırası); vadesi geçen tutar ve en yakın vade bu dağıtımdan çıkar. Yalnız TRY.
/// Bakiye, liste, kart, ekstre, borç raporu ve muhasebeci dökümü bu sınıftan geçer.
/// </summary>
internal static class SupplierLedger
{
    public const string GoodsReceiptDescription = "Mal kabul";
    public const string ManualPurchaseDescription = "Alış";

    public static IReadOnlyList<SupplierLedgerEntry> Entries(IEnumerable<SupplierBill> bills, IEnumerable<Expense> payments)
    {
        var entries = new List<SupplierLedgerEntry>();
        foreach (var bill in bills.Where(b => !b.IsVoided))
        {
            entries.Add(new SupplierLedgerEntry(
                bill.Id, bill.SupplierId, bill.ClinicId, SupplierStatementLineKind.Purchase, bill.BillDate, bill.CreatedAtUtc,
                PurchaseDescription(bill), bill.DocumentNumber, bill.Amount, bill.DueDate));
        }

        foreach (var payment in payments.Where(p => !p.IsVoided && p.SupplierId.HasValue))
        {
            entries.Add(new SupplierLedgerEntry(
                payment.Id, payment.SupplierId!.Value, payment.ClinicId, SupplierStatementLineKind.Payment, payment.ExpenseDate,
                payment.CreatedAtUtc, PaymentDescription(payment), payment.DocumentNumber, payment.Amount, null));
        }

        return entries;
    }

    public static string PurchaseDescription(SupplierBill bill)
        => bill.Description ?? (bill.Source == SupplierBillSource.GoodsReceipt ? GoodsReceiptDescription : ManualPurchaseDescription);

    public static string PaymentDescription(Expense payment)
    {
        var label = $"Ödeme ({PaymentMethodTurkishDisplay.ToLabel(payment.Method)})";
        return payment.Description is { } text ? $"{label} · {text}" : label;
    }

    public static decimal Balance(IEnumerable<SupplierLedgerEntry> entries) => entries.Sum(Signed);

    /// <summary>Tek tedarikçinin girdilerinden anlık durum; <paramref name="today"/> İstanbul günüdür.</summary>
    public static SupplierPosition Position(IReadOnlyCollection<SupplierLedgerEntry> entries, DateOnly today)
    {
        if (entries.Count == 0)
            return SupplierPosition.Empty;

        var open = OpenAmounts(entries);
        var purchases = entries.Where(e => e.Kind == SupplierStatementLineKind.Purchase).ToList();
        var overdue = purchases.Where(p => p.DueDate is { } due && due < today && open[p.ReferenceId] > 0m).ToList();
        var upcoming = purchases.Where(p => p.DueDate is { } due && due >= today && open[p.ReferenceId] > 0m).ToList();
        return new SupplierPosition(
            Balance(entries),
            overdue.Sum(p => open[p.ReferenceId]),
            overdue.Count == 0 ? null : overdue.Min(p => p.DueDate),
            upcoming.Count == 0 ? null : upcoming.Min(p => p.DueDate),
            entries.Max(e => e.Date));
    }

    /// <summary>Alış başına ödenmemiş tutar: ödemelerin toplamı en eski alıştan başlayarak düşülür.</summary>
    public static IReadOnlyDictionary<Guid, decimal> OpenAmounts(IEnumerable<SupplierLedgerEntry> entries)
    {
        var list = entries.ToList();
        var paid = list.Where(e => e.Kind == SupplierStatementLineKind.Payment).Sum(e => e.Amount);
        var result = new Dictionary<Guid, decimal>();
        foreach (var purchase in Ordered(list.Where(e => e.Kind == SupplierStatementLineKind.Purchase)))
        {
            var covered = Math.Min(paid, purchase.Amount);
            paid -= covered;
            result[purchase.ReferenceId] = purchase.Amount - covered;
        }

        return result;
    }

    /// <summary>
    /// <paramref name="from"/> öncesi açılışa, <c>[from, to]</c> satırlara girer; sonrası yok sayılır. <paramref name="from"/> null ise
    /// açılış 0'dır. Alış satırının kalan tutarı (<c>openAmount</c>) dönemden bağımsız, bugünkü durumdur.
    /// </summary>
    public static SupplierLedgerResult Build(IReadOnlyCollection<SupplierLedgerEntry> entries, DateOnly? from, DateOnly to)
    {
        var open = OpenAmounts(entries);
        var ordered = Ordered(entries.Where(e => e.Date <= to)).ToList();

        var opening = ordered.Where(e => from is { } f && e.Date < f).Sum(Signed);
        var balance = opening;
        var lines = new List<SupplierStatementLineDto>();
        foreach (var entry in ordered.Where(e => from is not { } f || e.Date >= f))
        {
            balance += Signed(entry);
            var isPurchase = entry.Kind == SupplierStatementLineKind.Purchase;
            lines.Add(new SupplierStatementLineDto(
                entry.ReferenceId, entry.Kind, entry.Date, entry.Description, entry.DocumentNumber, entry.DueDate,
                isPurchase ? entry.Amount : 0m, isPurchase ? 0m : entry.Amount, balance,
                isPurchase ? open.GetValueOrDefault(entry.ReferenceId) : null));
        }

        return new SupplierLedgerResult(
            opening, lines.Sum(l => l.PurchaseAmount), lines.Sum(l => l.PaymentAmount), balance, lines);
    }

    public static string KindLabel(SupplierStatementLineKind kind) => kind == SupplierStatementLineKind.Purchase ? "Alış" : "Ödeme";

    private static IEnumerable<SupplierLedgerEntry> Ordered(IEnumerable<SupplierLedgerEntry> entries)
        => entries
            .OrderBy(e => e.Date)
            .ThenBy(e => e.Kind == SupplierStatementLineKind.Purchase ? 0 : 1)
            .ThenBy(e => e.CreatedAtUtc)
            .ThenBy(e => e.ReferenceId);

    private static decimal Signed(SupplierLedgerEntry entry)
        => entry.Kind == SupplierStatementLineKind.Purchase ? entry.Amount : -entry.Amount;
}
