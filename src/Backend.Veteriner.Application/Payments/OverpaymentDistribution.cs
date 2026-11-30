using Backend.Veteriner.Application.Payments.Contracts.Dtos;
using Backend.Veteriner.Domain.Charges;

namespace Backend.Veteriner.Application.Payments;

/// <summary>
/// Fazla ödemenin dağılımı (kullanıcı kararı 2026-11-30, süreç denetimi 31; CLIENT_CREDIT_API_CONTRACT.md §3.1): seçilen ücretlere
/// tahsisten artan tutar önce müşterinin aynı klinikteki diğer açık ücretlerine, <b>en eskisinden başlayarak</b> sayılır; ancak
/// kalanı müşteri kredisine yazılır. Ödeme oluşturma ve ekrandaki önizleme bu tek kuraldan beslenir.
/// Avans (hiçbir ücrete tahsis olmayan ödeme) bilinçli peşin ödemedir; dağıtılmaz.
/// </summary>
public static class OverpaymentDistribution
{
    /// <param name="Allocations">Son tahsis satırları (seçilenler + eklenenler, ücret başına tek satır).</param>
    /// <param name="Added">Fazladan açık ücretlere sayılan kısımlar (ekranda ayrıca gösterilir).</param>
    /// <param name="CreditAmount">Krediye kalan.</param>
    public sealed record Plan(IReadOnlyList<PaymentAllocationLineDto> Allocations, IReadOnlyList<PaymentAllocationLineDto> Added, decimal CreditAmount);

    /// <param name="clientCharges">Müşterinin ödemenin klinikteki iptal edilmemiş ücretleri (sıra önemsiz; burada sıralanır).</param>
    public static Plan Apply(IReadOnlyList<PaymentAllocationLineDto> requested, decimal creditAmount, IEnumerable<Charge> clientCharges)
    {
        if (creditAmount <= 0m || requested.Count == 0)
            return new Plan(requested, [], creditAmount);

        var requestedByCharge = requested.GroupBy(l => l.ChargeId).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        var remaining = creditAmount;
        var added = new List<PaymentAllocationLineDto>();
        foreach (var charge in clientCharges.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id))
        {
            if (remaining <= 0m)
                break;

            var open = charge.OutstandingAmount - requestedByCharge.GetValueOrDefault(charge.Id);
            if (open <= 0m)
                continue;

            var take = Math.Min(open, remaining);
            added.Add(new PaymentAllocationLineDto(charge.Id, take));
            remaining -= take;
        }

        if (added.Count == 0)
            return new Plan(requested, [], creditAmount);

        var merged = requested
            .Concat(added)
            .GroupBy(l => l.ChargeId)
            .Select(g => new PaymentAllocationLineDto(g.Key, g.Sum(l => l.Amount)))
            .ToList();
        return new Plan(merged, added, remaining);
    }
}
