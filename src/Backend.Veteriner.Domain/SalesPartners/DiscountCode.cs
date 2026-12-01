using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.SalesPartners;

/// <summary>
/// Satış ortağının indirim kodu (ADR-037 madde 1-2): müşteriye indirim yüzdesi kod başına girilir; ortağa komisyon yüzdesi paket
/// başınadır (<see cref="PlanCommissionRates"/>, varsayılanlı; 2026-12-01). Geçerlilik penceresi ve kullanım limiti isteğe
/// bağlıdır. Kod metni oluşturulduktan sonra değişmez; yüzde değişikliği var olan kullanımları etkilemez
/// (kullanım, yüzdeleri kullanım anında kopyalar).
/// </summary>
public sealed class DiscountCode : AggregateRoot
{
    /// <summary>İndirim tam yüzde olamaz (çekilecek tutar sıfıra inmesin).</summary>
    public const decimal MaxDiscountPercentExclusive = 100m;

    /// <summary>Ücretsiz ay üst sınırı (kurucu klinik teklifi, 2026-11-30: 3 ay).</summary>
    public const int MaxFreeMonths = 12;

    /// <summary>Fiyat kilidi üst sınırı (kurucu klinik teklifi, 2026-11-30: 24 ay).</summary>
    public const int MaxPriceLockMonths = 60;

    /// <summary>İndirim süresi varsayılanı (ADR-037 madde 3: ilk 12 ay); mevcut kodlar bu değerdedir.</summary>
    public const int DefaultDiscountMonths = 12;

    /// <summary>İndirim süresi üst sınırı (kurucu klinik, 2026-12-01: 24 ay).</summary>
    public const int MaxDiscountMonths = 36;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SalesPartnerId { get; private set; }
    public string Code { get; private set; } = default!;
    public string NormalizedCode { get; private set; } = default!;
    public decimal DiscountPercent { get; private set; }
    public decimal BasicCommissionPercent { get; private set; }
    public decimal ProCommissionPercent { get; private set; }
    public decimal PremiumCommissionPercent { get; private set; }

    /// <summary>Paket başına komisyon yüzdeleri (Temel, Profesyonel, Kurumsal).</summary>
    public PlanCommissionRates CommissionRates => new(BasicCommissionPercent, ProCommissionPercent, PremiumCommissionPercent);

    public DateTime? ValidFromUtc { get; private set; }
    public DateTime? ValidUntilUtc { get; private set; }
    public int? MaxRedemptions { get; private set; }

    /// <summary>
    /// Kodla kayıt olan kiracıya ödeme alınmadan verilen ay sayısı (0 = yok). Deneme süresinin üstüne eklenir ve kısıtsız etkin
    /// dönemdir (<see cref="Tenants.TenantSubscription.GrantComplimentaryMonths"/>).
    /// </summary>
    public int FreeMonths { get; private set; }

    /// <summary>Kod kullanıldığı andaki paket fiyatlarının sabit kalacağı ay sayısı (0 = yok; <see cref="Tenants.TenantSubscription.LockPrices"/>).</summary>
    public int PriceLockMonths { get; private set; }

    /// <summary>
    /// İndirim ve komisyon penceresinin süresi, ay (ADR-037 2026-12-01 eki; 1–36, varsayılan 12). Pencere ilk tahsilatın ücretli
    /// döneminin başlangıcında açılır (<see cref="DiscountRedemption.DiscountShare"/>).
    /// </summary>
    public int DiscountMonths { get; private set; } = DefaultDiscountMonths;

    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? DeactivatedAtUtc { get; private set; }

    private DiscountCode() { }

    public static Result<DiscountCode> Create(
        Guid salesPartnerId,
        string code,
        decimal discountPercent,
        PlanCommissionRates commissionRates,
        DateTime? validFromUtc,
        DateTime? validUntilUtc,
        int? maxRedemptions,
        DateTime utcNow,
        int freeMonths = 0,
        int priceLockMonths = 0,
        int discountMonths = DefaultDiscountMonths)
    {
        if (salesPartnerId == Guid.Empty)
            throw new ArgumentException("SalesPartnerId geçersiz.", nameof(salesPartnerId));

        var normalized = DiscountCodeText.Normalize(code);
        if (normalized is null)
        {
            return Result<DiscountCode>.Failure(
                "DiscountCodes.Validation",
                $"Kod {DiscountCodeText.MinLength}-{DiscountCodeText.MaxLength} karakter olmalı; harf, rakam ve tire içerebilir.");
        }

        var discountCode = new DiscountCode
        {
            SalesPartnerId = salesPartnerId,
            Code = normalized,
            NormalizedCode = normalized,
            IsActive = true,
            CreatedAtUtc = DiscountTime.ToUtc(utcNow),
        };

        var terms = discountCode.ApplyTerms(discountPercent, commissionRates, validFromUtc, validUntilUtc, maxRedemptions, freeMonths, priceLockMonths, discountMonths);
        return terms.IsSuccess ? Result<DiscountCode>.Success(discountCode) : Result<DiscountCode>.Failure(terms.Error);
    }

    public Result UpdateTerms(
        decimal discountPercent,
        PlanCommissionRates commissionRates,
        DateTime? validFromUtc,
        DateTime? validUntilUtc,
        int? maxRedemptions,
        DateTime utcNow,
        int freeMonths = 0,
        int priceLockMonths = 0,
        int discountMonths = DefaultDiscountMonths)
    {
        var result = ApplyTerms(discountPercent, commissionRates, validFromUtc, validUntilUtc, maxRedemptions, freeMonths, priceLockMonths, discountMonths);
        if (result.IsSuccess)
            UpdatedAtUtc = DiscountTime.ToUtc(utcNow);
        return result;
    }

    public void Deactivate(DateTime utcNow)
    {
        if (!IsActive)
            return;

        IsActive = false;
        DeactivatedAtUtc = DiscountTime.ToUtc(utcNow);
        UpdatedAtUtc = DeactivatedAtUtc;
    }

    public void Activate(DateTime utcNow)
    {
        if (IsActive)
            return;

        IsActive = true;
        DeactivatedAtUtc = null;
        UpdatedAtUtc = DiscountTime.ToUtc(utcNow);
    }

    /// <summary>
    /// Kod şu an kullanılabilir mi (ADR-037 madde 5): kod ve ortak aktif, geçerlilik penceresi içinde, limit dolmamış.
    /// Kodun geçerliliği için tek kural budur; doğrulama ucu, kayıt ve abonelik akışı bunu kullanır.
    /// </summary>
    public bool IsRedeemable(bool partnerActive, int redemptionCount, DateTime utcNow)
    {
        var now = DiscountTime.ToUtc(utcNow);
        if (!IsActive || !partnerActive)
            return false;
        if (ValidFromUtc is { } from && now < from)
            return false;
        if (ValidUntilUtc is { } until && now >= until)
            return false;
        return MaxRedemptions is not { } max || redemptionCount < max;
    }

    private Result ApplyTerms(
        decimal discountPercent,
        PlanCommissionRates commissionRates,
        DateTime? validFromUtc,
        DateTime? validUntilUtc,
        int? maxRedemptions,
        int freeMonths,
        int priceLockMonths,
        int discountMonths)
    {
        if (discountPercent < 0 || discountPercent >= MaxDiscountPercentExclusive || decimal.Round(discountPercent, 2) != discountPercent)
            return Result.Failure("DiscountCodes.Validation", "İndirim yüzdesi 0 ile 100 arasında (100 hariç), en çok 2 ondalık olmalı.");
        var commission = commissionRates.Validate();
        if (!commission.IsSuccess)
            return commission;

        var from = DiscountTime.ToUtc(validFromUtc);
        var until = DiscountTime.ToUtc(validUntilUtc);
        if (from.HasValue && until.HasValue && until.Value <= from.Value)
            return Result.Failure("DiscountCodes.Validation", "Geçerlilik bitişi başlangıçtan sonra olmalı.");
        if (maxRedemptions is < 1)
            return Result.Failure("DiscountCodes.Validation", "Kullanım limiti en az 1 olmalı.");
        if (freeMonths is < 0 or > MaxFreeMonths)
            return Result.Failure("DiscountCodes.Validation", $"Ücretsiz ay 0 ile {MaxFreeMonths} arasında olmalı.");
        if (priceLockMonths is < 0 or > MaxPriceLockMonths)
            return Result.Failure("DiscountCodes.Validation", $"Fiyat kilidi 0 ile {MaxPriceLockMonths} ay arasında olmalı.");
        if (discountMonths is < 1 or > MaxDiscountMonths)
            return Result.Failure("DiscountCodes.Validation", $"İndirim süresi 1 ile {MaxDiscountMonths} ay arasında olmalı.");

        DiscountPercent = discountPercent;
        FreeMonths = freeMonths;
        PriceLockMonths = priceLockMonths;
        DiscountMonths = discountMonths;
        BasicCommissionPercent = commissionRates.Basic;
        ProCommissionPercent = commissionRates.Pro;
        PremiumCommissionPercent = commissionRates.Premium;
        ValidFromUtc = from;
        ValidUntilUtc = until;
        MaxRedemptions = maxRedemptions;
        return Result.Success();
    }
}
