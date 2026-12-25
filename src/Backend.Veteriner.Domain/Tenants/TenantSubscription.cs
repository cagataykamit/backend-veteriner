using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Tenants;

/// <summary>
/// Kiracı başına tek abonelik kaydı (1:1 TenantId). Ödeme sağlayıcısı yok; Faz 1 plan + trial omurgası.
/// </summary>
public sealed class TenantSubscription : AggregateRoot, ITenantOwned
{
    public Guid TenantId { get; private set; }
    public SubscriptionPlanCode PlanCode { get; private set; }
    public TenantSubscriptionStatus Status { get; private set; }
    public DateTime? TrialStartsAtUtc { get; private set; }
    public DateTime? TrialEndsAtUtc { get; private set; }
    public DateTime? ActivatedAtUtc { get; private set; }

    /// <summary>Ücretli dönem türü (BILL-001); dönem <see cref="ActivatedAtUtc"/> ile başlar, <see cref="PaidPeriodEndUtc"/> ile biter.</summary>
    public BillingPeriodKind BillingPeriod { get; private set; } = BillingPeriodKind.Monthly;

    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>
    /// Ödeme alınmadan verilen etkin dönemin bitişi (kurucu klinik, <see cref="GrantComplimentaryMonths"/>); doluyken
    /// <see cref="PaidPeriodEndUtc"/> budur. İlk ödemeyle başlayan dönemde boşalır.
    /// </summary>
    public DateTime? ComplimentaryUntilUtc { get; private set; }

    /// <summary>Paket fiyatlarının sabit kaldığı son an (kurucu klinik, <see cref="LockPrices"/>); abonelik kesilince boşalır.</summary>
    public DateTime? PriceLockUntilUtc { get; private set; }

    /// <summary>Kilit anındaki aylık fiyatlar (kuruş, KDV hariç), "Basic=89000;Pro=179000" biçiminde; okuma <see cref="LockedMonthlyPriceMinor"/>.</summary>
    public string? LockedMonthlyPrices { get; private set; }

    /// <summary>
    /// "Kesintisiz" sayılan yenileme payı: otomatik yenileme olmadığı (BILL-001) ve aynı paket dönem bitmeden yenilenemediği için
    /// dönem sonundan sonra bu kadar gün içinde ödenen yenileme kesinti sayılmaz. Çalışma varsayımı (2026-11-30).
    /// </summary>
    public const int ContinuityGraceDays = 7;

    private TenantSubscription() { }

    /// <summary>Yeni kiracı için deneme süreci ile başlatır (varsayılan plan Basic).</summary>
    public static TenantSubscription StartTrial(
        Guid tenantId,
        SubscriptionPlanCode planCode,
        DateTime utcNow,
        int trialDays)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (trialDays < 0)
            throw new ArgumentException("trialDays negatif olamaz.", nameof(trialDays));

        var start = NormalizeUtc(utcNow);
        var end = start.AddDays(trialDays);

        return new TenantSubscription
        {
            TenantId = tenantId,
            PlanCode = planCode,
            Status = TenantSubscriptionStatus.Trialing,
            TrialStartsAtUtc = start,
            TrialEndsAtUtc = end,
            ActivatedAtUtc = null,
            CancelledAtUtc = null,
            CreatedAtUtc = start,
            UpdatedAtUtc = null,
        };
    }

    /// <summary>
    /// Deneme (trial) döneminde plan seçimi/yükseltme: 14 gün ücretsiz vaadi gereği ödeme farkı
    /// hesaplanmaz ve checkout başlatılmaz (Model A). Seçilen plan doğrudan aktif plan olarak
    /// yazılır; trial status, trial tarihleri ve billing period anchor'ı DEĞİŞMEZ. Ücretli akış
    /// yalnızca trial bittiğinde (ör. ActivatePaidPlan ile) devreye girer.
    /// </summary>
    public void ChangePlanDuringTrial(SubscriptionPlanCode targetPlanCode, DateTime utcNow)
    {
        var now = NormalizeUtc(utcNow);
        // Ücretsiz dönemde ödeme alınmışsa yükseltme ödemelidir (ödenen dönemin farkı).
        if (Status != TenantSubscriptionStatus.Trialing && !(IsInComplimentaryPeriod(now) && !HasPaidAfterComplimentary))
        {
            throw new InvalidOperationException(
                "ChangePlanDuringTrial yalnızca deneme ya da ücretsiz dönemdeki abonelikler için kullanılabilir.");
        }

        PlanCode = targetPlanCode;
        UpdatedAtUtc = now;
    }

    /// <summary>
    /// Ücretli (ya da ücretsiz verilmiş) etkin dönemin bitişi; hiç etkinleşmediyse <c>null</c>. Ücretsiz dönem sürerken ödeme
    /// alınmadıysa ücretsiz dönemin sonu; ödeme alındıysa ödenen dönem ücretsiz dönemin bitişinde başlar ve türüne göre biter.
    /// </summary>
    public DateTime? PaidPeriodEndUtc
        => ActivatedAtUtc is not { } start
            ? null
            : ComplimentaryUntilUtc is { } freeUntil && start < freeUntil
                ? freeUntil
                : BillingPeriods.EndOf(start, BillingPeriod);

    /// <summary>Erişimin bittiği (ya da biteceği) an: denemede deneme sonu, etkin abonelikte dönem sonu (ücretsiz dönem dahil).</summary>
    public DateTime? AccessEndUtc => Status == TenantSubscriptionStatus.Trialing ? TrialEndsAtUtc : PaidPeriodEndUtc;

    /// <summary>Ödeme alınmadan verilen etkin dönem sürüyor mu (ödeme önceden alınmış olsa da ücretsiz günler sürer).</summary>
    public bool IsInComplimentaryPeriod(DateTime utcNow)
        => Status == TenantSubscriptionStatus.Active && ComplimentaryUntilUtc is { } until && NormalizeUtc(utcNow) < until;

    /// <summary>
    /// Ücretsiz dönem sürerken ödeme alındı mı (2026-11-29 kullanıcı kararı): ödenen dönem ücretsiz dönemin bittiği gün başlar,
    /// bu yüzden dönem başlangıcı (<see cref="ActivatedAtUtc"/>) ücretsiz dönemin sonudur.
    /// </summary>
    public bool HasPaidAfterComplimentary
        => ComplimentaryUntilUtc is { } freeUntil && ActivatedAtUtc is { } start && start >= freeUntil;

    /// <summary>
    /// Kurucu klinik (2026-11-30): ödemesiz etkin dönem verir. Denemenin kalanı korunur, ay sayısı deneme bitişinin üstüne eklenir;
    /// dönem deneme kısıtı taşımaz (durum <see cref="TenantSubscriptionStatus.Active"/>). Yalnız hiç etkinleşmemiş (ödeme
    /// alınmamış) abonelikte; sonra ilk ödeme <see cref="ActivatePaidPlan(SubscriptionPlanCode, BillingPeriodKind, DateTime)"/> ile.
    /// </summary>
    public void GrantComplimentaryMonths(int months, DateTime utcNow)
    {
        if (months <= 0)
            throw new ArgumentOutOfRangeException(nameof(months), "Ücretsiz ay pozitif olmalı.");
        if (ActivatedAtUtc.HasValue || Status != TenantSubscriptionStatus.Trialing)
            throw new InvalidOperationException("Ücretsiz dönem yalnız hiç etkinleşmemiş (deneme) abonelikte verilir.");

        var now = NormalizeUtc(utcNow);
        var start = TrialEndsAtUtc is { } trialEnd && trialEnd > now ? trialEnd : now;

        Status = TenantSubscriptionStatus.Active;
        BillingPeriod = BillingPeriodKind.Monthly;
        ActivatedAtUtc = now;
        ComplimentaryUntilUtc = start.AddMonths(months);
        UpdatedAtUtc = now;
    }

    /// <summary>
    /// Kurucu klinik (2026-11-30): verilen aylık fiyatları <paramref name="months"/> ay sabitler. Abonelik kesintisiz sürdükçe
    /// (<see cref="ContinuityGraceDays"/>) fiyat hesabı katalog fiyatı ile kilitli fiyatın küçüğünü kullanır.
    /// </summary>
    public void LockPrices(IReadOnlyDictionary<SubscriptionPlanCode, long> monthlyPricesMinor, int months, DateTime utcNow)
    {
        if (months <= 0)
            throw new ArgumentOutOfRangeException(nameof(months), "Fiyat kilidi süresi pozitif olmalı.");

        var prices = monthlyPricesMinor.Where(p => p.Value > 0).OrderBy(p => p.Key).ToList();
        if (prices.Count == 0)
            return;

        var now = NormalizeUtc(utcNow);
        PriceLockUntilUtc = now.AddMonths(months);
        LockedMonthlyPrices = string.Join(';', prices.Select(p => $"{p.Key}={p.Value}"));
        UpdatedAtUtc = now;
    }

    /// <summary>Fiyat kilidi şu an geçerli mi: süresi dolmamış ve abonelik kesilmemiş.</summary>
    public bool HasActivePriceLock(DateTime utcNow)
    {
        var now = NormalizeUtc(utcNow);
        return PriceLockUntilUtc is { } until && now < until && !HasLapsed(now);
    }

    /// <summary>Paketin kilitli aylık fiyatı (kuruş); kilit geçerli değilse ya da pakette kilit yoksa <c>null</c>.</summary>
    public long? LockedMonthlyPriceMinor(SubscriptionPlanCode plan, DateTime utcNow)
    {
        if (!HasActivePriceLock(utcNow) || string.IsNullOrEmpty(LockedMonthlyPrices))
            return null;

        foreach (var part in LockedMonthlyPrices.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && Enum.TryParse<SubscriptionPlanCode>(pair[0], out var code) && code == plan
                && long.TryParse(pair[1], out var minor) && minor > 0)
            {
                return minor;
            }
        }

        return null;
    }

    /// <summary>
    /// Abonelik kesildi mi: iptal ya da erişimin bitişinden (deneme sonu, etkin dönem sonu) <see cref="ContinuityGraceDays"/> gün
    /// geçmiş ve yenilenmemiş. Kesintide fiyat kilidi düşer (<see cref="ActivatePaidPlan(SubscriptionPlanCode, BillingPeriodKind, DateTime)"/>).
    /// </summary>
    private bool HasLapsed(DateTime now)
    {
        if (Status == TenantSubscriptionStatus.Cancelled || CancelledAtUtc.HasValue)
            return true;

        return AccessEndUtc is { } end && now >= end.AddDays(ContinuityGraceDays);
    }

    /// <summary>
    /// Planlı düşürmeyi dönem sonunda uygular: yalnız paket değişir; durum, dönem türü ve tarihler değişmez. Otomatik yenileme
    /// yoktur (BILL-001): yeni dönem ödemeyle (<see cref="ActivatePaidPlan(SubscriptionPlanCode, BillingPeriodKind, DateTime)"/>)
    /// başlar, ödeme yoksa abonelik salt okunur kalır.
    /// </summary>
    public void ApplyScheduledDowngrade(SubscriptionPlanCode targetPlanCode, DateTime utcNow)
    {
        PlanCode = targetPlanCode;
        UpdatedAtUtc = NormalizeUtc(utcNow);
    }

    /// <summary>
    /// Biten dönemin kalan günleri için ödenmiş yükseltme: yalnız paket değişir, dönem tarihleri değişmez. Yeni dönem yenileme
    /// ödemesiyle (<see cref="ActivatePaidPlan(SubscriptionPlanCode, BillingPeriodKind, DateTime)"/>) başlar.
    /// </summary>
    public void ApplyUpgradeOfEndedPeriod(SubscriptionPlanCode targetPlanCode, DateTime utcNow)
    {
        PlanCode = targetPlanCode;
        UpdatedAtUtc = NormalizeUtc(utcNow);
    }

    /// <summary>Mevcut dönem türünü koruyarak planı etkinleştirir (ödemeyle yükseltme ve yenileme).</summary>
    public void ActivatePaidPlan(SubscriptionPlanCode targetPlanCode, DateTime utcNow)
        => ActivatePaidPlan(targetPlanCode, BillingPeriod, utcNow);

    public void ActivatePaidPlan(SubscriptionPlanCode targetPlanCode, BillingPeriodKind period, DateTime utcNow)
    {
        var now = NormalizeUtc(utcNow);

        // Kurucu klinik (kullanıcı kararı: "Ücretsiz dönemde isterse ödeme yapsın insanlar"): ücretsiz dönemdeki her ödemede
        // (ilk ödeme, yükseltme, aylıktan yıllığa) ödenen dönem ücretsiz dönemin bittiği gün başlar; kalan ücretsiz günler korunur.
        if (IsInComplimentaryPeriod(now))
        {
            PlanCode = targetPlanCode;
            BillingPeriod = period;
            ActivatedAtUtc = ComplimentaryUntilUtc;
            CancelledAtUtc = null;
            UpdatedAtUtc = now;
            return;
        }

        var anchor = ActivatedAtUtc;
        var currentPeriodExpired = PaidPeriodEndUtc is { } end && end <= now;
        var periodChanged = period != BillingPeriod;

        if (Status == TenantSubscriptionStatus.Active && PlanCode == targetPlanCode && !periodChanged && !currentPeriodExpired)
        {
            UpdatedAtUtc = now;
            return;
        }

        // Kesintiden sonra (pay süresi geçmiş yenileme) fiyat kilidi düşer; kural HasLapsed'da.
        if (HasLapsed(now))
        {
            PriceLockUntilUtc = null;
            LockedMonthlyPrices = null;
        }

        // Billing cycle anchor korunur: süresi dolmamış aktif abonelikte plan geçişi (upgrade) anchor'ı
        // reset etmez. Önceki dönem dolmuşsa (renewal) ya da dönem türü değiştiyse (aylıktan yıllığa;
        // kalan günler tahsilattan düşülmüştür) yeni dönem ödeme anında başlar.
        var startsNewPeriod = currentPeriodExpired || periodChanged || anchor is null;
        PlanCode = targetPlanCode;
        BillingPeriod = period;
        Status = TenantSubscriptionStatus.Active;
        ActivatedAtUtc = startsNewPeriod ? now : anchor!.Value;
        CancelledAtUtc = null;
        UpdatedAtUtc = now;
    }

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
