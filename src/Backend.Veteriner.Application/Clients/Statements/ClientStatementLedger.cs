using Backend.Veteriner.Application.Reports.Payments;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.ClientCredits;
using Backend.Veteriner.Domain.Payments;

namespace Backend.Veteriner.Application.Clients.Statements;

/// <summary>Ekstreye giren tek hareket; tutar her zaman pozitiftir, yönü türden gelir.</summary>
internal sealed record ClientStatementEntry(
    Guid ReferenceId,
    ClientStatementLineKind Kind,
    DateTime OccurredAtUtc,
    string Description,
    string? PetName,
    decimal Amount,
    bool IsImported,
    DateOnly? DueDate = null);

/// <summary>Açılış, dönem satırları (yürüyen bakiyeli) ve kapanış.</summary>
internal sealed record ClientStatementLedgerResult(
    decimal OpeningBalance,
    decimal DebitTotal,
    decimal CreditTotal,
    decimal ClosingBalance,
    IReadOnlyList<ClientStatementLineDto> Lines);

/// <summary>
/// Müşteri hesap ekstresi kuralı (M4), tek yer. Bakiye = ücretler − tahsilatlar − devir alacakları + kredi iadeleri; artı borç,
/// eksi alacaktır. İptal edilmiş ücret ve ödeme sorgu filtresiyle dışarıdadır (hiç yazılmamış sayılır). Krediden mahsup para
/// hareketi değildir, bakiyeyi değiştirmez ve satır üretmez; fazla ödeme ve avansın kredisi zaten tahsilat satırındadır.
/// Yalnız TRY. Eski program hareketleri (<c>ImportedAccountEntry</c>) buraya girmez. Sonuç, bakiye ucundaki
/// <c>outstandingAmount − creditBalance − unallocatedPayments.totalAmount</c> ile aynıdır.
/// </summary>
internal static class ClientStatementLedger
{
    public const string OpeningCreditDescription = "Devir alacağı (eski program)";

    public static IReadOnlyList<ClientStatementEntry> Entries(
        IEnumerable<Charge> charges,
        IEnumerable<Payment> payments,
        IEnumerable<ClientCredit> credits,
        IReadOnlyDictionary<Guid, string> petNames)
    {
        var entries = new List<ClientStatementEntry>();

        foreach (var charge in charges.Where(c => !c.IsVoided))
        {
            entries.Add(new ClientStatementEntry(
                charge.Id, ClientStatementLineKind.Charge, charge.CreatedAtUtc, charge.Description,
                charge.PetId is { } petId ? petNames.GetValueOrDefault(petId) : null, charge.Amount, charge.IsImported, charge.DueDate));
        }

        foreach (var payment in payments.Where(p => !p.IsVoided && IsStatementCurrency(p.Currency)))
        {
            entries.Add(new ClientStatementEntry(
                payment.Id, ClientStatementLineKind.Payment, payment.PaidAtUtc,
                $"Tahsilat ({PaymentMethodTurkishDisplay.ToLabel(payment.Method)})",
                payment.PetId is { } petId ? petNames.GetValueOrDefault(petId) : null, payment.Amount, IsImported: false));
        }

        foreach (var credit in credits.Where(c => IsStatementCurrency(c.Currency)))
        {
            if (credit.Source == ClientCreditSource.OpeningBalance && !credit.IsVoided)
            {
                entries.Add(new ClientStatementEntry(
                    credit.Id, ClientStatementLineKind.Credit, credit.CreatedAtUtc, OpeningCreditDescription, null, credit.Amount,
                    IsImported: true));
            }

            if (credit.RefundedAtUtc is { } refundedAt)
            {
                var method = credit.RefundMethod is { } m ? $" ({PaymentMethodTurkishDisplay.ToLabel(m)})" : string.Empty;
                entries.Add(new ClientStatementEntry(
                    credit.Id, ClientStatementLineKind.Refund, refundedAt, $"Kredi iadesi{method}", null,
                    credit.RefundedAmount ?? credit.Amount - credit.UsedAmount, credit.IsImported));
            }
        }

        return entries;
    }

    /// <summary>
    /// <paramref name="fromUtc"/> öncesi açılışa, <c>[fromUtc, toUtcExclusive)</c> satırlara girer; sonrası yok sayılır.
    /// <paramref name="fromUtc"/> null ise açılış 0'dır (ilk hareketten itibaren).
    /// </summary>
    public static ClientStatementLedgerResult Build(IEnumerable<ClientStatementEntry> entries, DateTime? fromUtc, DateTime toUtcExclusive)
    {
        var ordered = entries
            .Where(e => e.OccurredAtUtc < toUtcExclusive)
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => KindOrder(e.Kind))
            .ThenBy(e => e.ReferenceId)
            .ToList();

        var opening = ordered.Where(e => fromUtc is { } f && e.OccurredAtUtc < f).Sum(Signed);
        var balance = opening;
        var lines = new List<ClientStatementLineDto>();
        foreach (var entry in ordered.Where(e => fromUtc is not { } f || e.OccurredAtUtc >= f))
        {
            balance += Signed(entry);
            var isDebit = IsDebit(entry.Kind);
            lines.Add(new ClientStatementLineDto(
                entry.ReferenceId, entry.Kind, entry.OccurredAtUtc, entry.Description, entry.PetName,
                isDebit ? entry.Amount : 0m, isDebit ? 0m : entry.Amount, balance, entry.IsImported, entry.DueDate));
        }

        return new ClientStatementLedgerResult(opening, lines.Sum(l => l.Debit), lines.Sum(l => l.Credit), balance, lines);
    }

    public static string KindLabel(ClientStatementLineKind kind)
        => kind switch
        {
            ClientStatementLineKind.Charge => "Ücret",
            ClientStatementLineKind.Payment => "Tahsilat",
            ClientStatementLineKind.Credit => "Kredi",
            _ => "İade",
        };

    private static bool IsDebit(ClientStatementLineKind kind) => kind is ClientStatementLineKind.Charge or ClientStatementLineKind.Refund;

    private static decimal Signed(ClientStatementEntry entry) => IsDebit(entry.Kind) ? entry.Amount : -entry.Amount;

    /// <summary>Aynı anda: önce borç doğar, sonra kapanır (ücret, kredi, tahsilat, iade).</summary>
    private static int KindOrder(ClientStatementLineKind kind)
        => kind switch
        {
            ClientStatementLineKind.Charge => 0,
            ClientStatementLineKind.Credit => 1,
            ClientStatementLineKind.Payment => 2,
            _ => 3,
        };

    private static bool IsStatementCurrency(string? currency)
        => string.Equals(currency?.Trim(), Charge.DefaultCurrency, StringComparison.OrdinalIgnoreCase);
}
