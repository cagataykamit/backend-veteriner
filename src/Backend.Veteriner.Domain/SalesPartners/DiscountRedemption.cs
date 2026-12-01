using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Domain.SalesPartners;

/// <summary>
/// Bir kiracının indirim kodu kullanımı (ADR-037). Kiracı başına tek kayıt (tek kod). Yüzdeler kullanım anında koddan kopyalanır.
/// İndirim ve komisyonun ne zaman uygulanacağı kuralı yalnız burada yaşar:
/// <list type="bullet">
/// <item>Pencere (<see cref="DiscountMonths"/>, varsayılan 12 ay) ilk gerçek tahsilatın ücretli döneminin başlangıcında açılır (deneme
/// ve ücretsiz dönem sayılmaz).</item>
/// <item>Aylık: dönem başlangıcı pencere içindeyse indirim tam.</item>
/// <item>Yıllık ve yükseltme farkı: ödenen sürenin pencere içinde kalan oranı kadar (ADR-037 2026-12-01 eki; 12 aylık kodda ilk
/// yıllık tam, ikinci yıllık indirimsiz kalır).</item>
/// <item>Komisyon yalnız gerçek tahsilatta, net (KDV hariç, indirim sonrası) tutar üzerinden, tahsilatın paketinin oranıyla; süresi
/// indirimden bağımsız <see cref="CommissionMonths"/> aydır, yıllıkta tutarın tamamına (ADR-037 2026-12-01 ikinci eki); iade/iptalde
/// geri alınır.</item>
/// </list>
/// </summary>
public sealed class DiscountRedemption : AggregateRoot, ITenantOwned
{
    public static readonly Error InvalidCode = new("DiscountCodes.Invalid", "Ortak kodu geçersiz.");

    /// <summary>Komisyon süresi, ay: pencere başlangıcından itibaren; indirim süresinden bağımsız (ADR-037 2026-12-01 ikinci eki).</summary>
    public const int CommissionMonths = 12;

    private readonly List<DiscountRedemptionCollection> _collections = [];

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid DiscountCodeId { get; private set; }
    public Guid SalesPartnerId { get; private set; }
    public string Code { get; private set; } = default!;
    public decimal DiscountPercent { get; private set; }
    public decimal BasicCommissionPercent { get; private set; }
    public decimal ProCommissionPercent { get; private set; }
    public decimal PremiumCommissionPercent { get; private set; }

    /// <summary>Koddan kullanım anında kopyalanan paket başına komisyon yüzdeleri.</summary>
    public PlanCommissionRates CommissionRates => new(BasicCommissionPercent, ProCommissionPercent, PremiumCommissionPercent);

    /// <summary>Koddan kopyalanan ücretsiz ay (kurucu klinik); aboneliğe kullanım anında bir kez işlenir.</summary>
    public int FreeMonths { get; private set; }

    /// <summary>Koddan kopyalanan fiyat kilidi süresi (ay); aboneliğe kullanım anında bir kez işlenir.</summary>
    public int PriceLockMonths { get; private set; }

    /// <summary>Koddan kopyalanan indirim süresi, ay (pencere uzunluğu; ADR-037 2026-12-01 eki).</summary>
    public int DiscountMonths { get; private set; } = DiscountCode.DefaultDiscountMonths;

    public DateTime RedeemedAtUtc { get; private set; }
    public DateTime? WindowStartsAtUtc { get; private set; }
    public DateTime? WindowEndsAtUtc { get; private set; }

    public IReadOnlyCollection<DiscountRedemptionCollection> Collections => _collections.AsReadOnly();

    private DiscountRedemption() { }

    /// <summary>
    /// Kodu kiracı için kullanır. Kod kullanılamıyorsa ya da kullanan ortağın kendisiyse tek tip <see cref="InvalidCode"/> döner
    /// (numaralandırma ve ortak kimliği sızmasın). Kiracının zaten kodu olup olmadığı kalıcılık katmanında (benzersiz kiracı) denetlenir.
    /// </summary>
    public static Result<DiscountRedemption> Redeem(
        Guid tenantId,
        string? redeemerEmail,
        DiscountCode code,
        SalesPartner partner,
        int redemptionCount,
        DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (code.SalesPartnerId != partner.Id)
            throw new ArgumentException("Kod bu ortağa ait değil.", nameof(partner));

        if (!code.IsRedeemable(partner.IsActive, redemptionCount, utcNow) || partner.IsSelf(tenantId, redeemerEmail))
            return Result<DiscountRedemption>.Failure(InvalidCode);

        return Result<DiscountRedemption>.Success(new DiscountRedemption
        {
            TenantId = tenantId,
            DiscountCodeId = code.Id,
            SalesPartnerId = partner.Id,
            Code = code.Code,
            DiscountPercent = code.DiscountPercent,
            BasicCommissionPercent = code.BasicCommissionPercent,
            ProCommissionPercent = code.ProCommissionPercent,
            PremiumCommissionPercent = code.PremiumCommissionPercent,
            FreeMonths = code.FreeMonths,
            PriceLockMonths = code.PriceLockMonths,
            DiscountMonths = code.DiscountMonths,
            RedeemedAtUtc = DiscountTime.ToUtc(utcNow),
        });
    }

    /// <summary>Etkin (iptal edilmemiş) tahsilatı var mı: müşteri "ücretli" sayılır.</summary>
    public bool HasActiveCollection => _collections.Any(c => c.IsActive);

    /// <summary>
    /// Ödenen sürenin indirim penceresine düşen payı (0–1); kural tek yerde. Pencere açılmadıysa ödenen sürenin başında açılır.
    /// Aylık: dönem başlangıcı pencere içindeyse 1. Yıllık ve yükseltme farkı (dönemin kalanı): pencere içinde kalan süre oranı.
    /// </summary>
    public decimal DiscountShare(ChargeSpan span)
    {
        var start = DiscountTime.ToUtc(span.StartUtc);
        var end = DiscountTime.ToUtc(span.EndUtc);
        var windowStart = WindowStartsAtUtc ?? start;
        var windowEnd = WindowEndsAtUtc ?? windowStart.AddMonths(DiscountMonths);

        if (span.Period == BillingPeriodKind.Monthly)
            return start >= windowStart && start < windowEnd ? 1m : 0m;

        if (end <= start)
            return 0m;

        var overlapStart = start > windowStart ? start : windowStart;
        var overlapEnd = end < windowEnd ? end : windowEnd;
        if (overlapEnd <= overlapStart)
            return 0m;

        return Math.Min(1m, (decimal)(overlapEnd - overlapStart).Ticks / (end - start).Ticks);
    }

    /// <summary>Ödenen süre indirim penceresiyle örtüşüyor mu: indirim uygulanır.</summary>
    public bool IsEligible(ChargeSpan span) => DiscountShare(span) > 0m;

    /// <summary>
    /// Tahsilat komisyon süresinde mi: ödenen dönem, pencere başlangıcından itibaren <see cref="CommissionMonths"/> ay içinde başlıyor.
    /// Pencere açılmadıysa ödenen dönemin başında açılır. Yıllıkta oranlama yok: dönem süre içinde başlıyorsa tutarın tamamı.
    /// </summary>
    public bool IsCommissionEligible(ChargeSpan span)
    {
        var start = DiscountTime.ToUtc(span.StartUtc);
        var windowStart = WindowStartsAtUtc ?? start;
        return start >= windowStart && start < windowStart.AddMonths(CommissionMonths);
    }

    /// <summary>Brüt tutara uygulanacak indirim (kuruş): yüzde × pencere payı; uygun değilse 0. Çekilecek tutar en az 1 kuruş kalır.</summary>
    public long CalculateDiscountMinor(long grossAmountMinor, ChargeSpan span)
    {
        if (grossAmountMinor <= 0)
            return 0;

        var share = DiscountShare(span);
        if (share <= 0m)
            return 0;

        var discount = (long)Math.Round(grossAmountMinor * DiscountPercent / 100m * share, MidpointRounding.AwayFromZero);
        return Math.Min(discount, grossAmountMinor - 1);
    }

    /// <summary>
    /// Gerçek tahsilatı (ödeme sağlayıcısının doğruladığı) kaydeder ve komisyonu tahsilatın paketinin (<paramref name="plan"/>)
    /// oranıyla hesaplar. Ödenen süre (<paramref name="span"/>) ne indirim penceresinde ne komisyon süresindeyse ya da aynı checkout
    /// oturumu zaten yazılmışsa <c>null</c> (idempotent). Komisyon süresi dışındaki satırın oranı ve komisyonu 0'dır. İlk kayıt
    /// pencereyi ödenen dönemin başlangıcında açar (ücretsiz dönemde ödenen dönem ücretsiz dönem bitince başlar).
    /// </summary>
    public DiscountRedemptionCollection? RecordCollection(
        Guid checkoutSessionId,
        BillingPeriodKind period,
        SubscriptionPlanCode plan,
        long grossAmountMinor,
        long discountAmountMinor,
        ChargeSpan span,
        DateTime collectedAtUtc)
    {
        if (checkoutSessionId == Guid.Empty)
            throw new ArgumentException("CheckoutSessionId geçersiz.", nameof(checkoutSessionId));
        if (grossAmountMinor <= 0)
            throw new ArgumentOutOfRangeException(nameof(grossAmountMinor), "Brüt tutar pozitif olmalı.");
        if (discountAmountMinor < 0 || discountAmountMinor >= grossAmountMinor)
            throw new ArgumentOutOfRangeException(nameof(discountAmountMinor), "İndirim 0 ile brüt tutar arasında olmalı.");

        var commissionEligible = IsCommissionEligible(span);
        if (_collections.Any(c => c.CheckoutSessionId == checkoutSessionId) || (!IsEligible(span) && !commissionEligible))
            return null;

        var collectedAt = DiscountTime.ToUtc(collectedAtUtc);
        if (WindowStartsAtUtc is null)
        {
            WindowStartsAtUtc = DiscountTime.ToUtc(span.StartUtc);
            WindowEndsAtUtc = WindowStartsAtUtc.Value.AddMonths(DiscountMonths);
        }

        var net = grossAmountMinor - discountAmountMinor;
        var commissionPercent = commissionEligible ? CommissionRates.For(plan) : 0m;
        var collection = new DiscountRedemptionCollection(
            Id,
            checkoutSessionId,
            period,
            plan,
            commissionPercent,
            collectedAt,
            grossAmountMinor,
            discountAmountMinor,
            PercentOf(net, commissionPercent));

        _collections.Add(collection);
        return collection;
    }

    /// <summary>Tahsilat iade/iptal edildi: komisyon hak edişten düşer; ödenmişse geri alınacak olarak kalır.</summary>
    public Result<DiscountRedemptionCollection> CancelCollection(Guid collectionId, string reason, DateTime utcNow)
    {
        var collection = Find(collectionId);
        if (collection is null)
            return Result<DiscountRedemptionCollection>.Failure(CollectionNotFound);

        var result = collection.Cancel(utcNow, reason);
        return result.IsSuccess
            ? Result<DiscountRedemptionCollection>.Success(collection)
            : Result<DiscountRedemptionCollection>.Failure(result.Error);
    }

    public Result MarkCommissionPaid(Guid collectionId, DateTime paidAtUtc, string? note)
    {
        var collection = Find(collectionId);
        return collection is null ? Result.Failure(CollectionNotFound) : collection.MarkPaid(paidAtUtc, note);
    }

    public static readonly Error CollectionNotFound = new("DiscountRedemptions.CollectionNotFound", "Tahsilat satırı bulunamadı.");

    private DiscountRedemptionCollection? Find(Guid collectionId) => _collections.FirstOrDefault(c => c.Id == collectionId);

    private static long PercentOf(long amountMinor, decimal percent)
        => (long)Math.Round(amountMinor * percent / 100m, MidpointRounding.AwayFromZero);
}
