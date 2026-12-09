using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Products;

/// <summary>Kiracı katalog kartı (tenant-wide); stok miktarı <see cref="ProductStock"/> üzerinden klinik bazlı tutulur.</summary>
public sealed class Product : AggregateRoot, ITenantOwned
{
    public const int ManufacturerMaxLength = 200;
    public const int BarcodeMaxLength = 100;
    public const int PurchasePriceDecimals = 2;
    public const string ValidationCode = "Products.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }

    /// <summary>Ürün grubu (opsiyonel).</summary>
    public Guid? ProductCategoryId { get; private set; }

    public string Name { get; private set; } = default!;
    public string? Sku { get; private set; }

    /// <summary>Kiracı içinde benzersiz (pasif ürün dahil), boş bırakılabilir; arama tam eşleşmeyle yapılır (TIER-006).</summary>
    public string? Barcode { get; private set; }
    public string? Description { get; private set; }

    /// <summary>Birim açıklaması (örn. Adet, Kutu).</summary>
    public string Unit { get; private set; } = default!;

    public decimal UnitPrice { get; private set; }

    /// <summary>ISO 4217 alpha-3.</summary>
    public string Currency { get; private set; } = default!;

    public bool IsActive { get; private set; }

    /// <summary>Ürün sınıfı; varsayılan <see cref="ProductKind.Other"/>.</summary>
    public ProductKind Kind { get; private set; }

    /// <summary>Kontrollü sınıf; varsayılan <see cref="ControlledSubstanceClass.None"/>.</summary>
    public ControlledSubstanceClass ControlledClass { get; private set; }

    /// <summary>Farmakolojik şekil (ör. enjeksiyonluk çözelti).</summary>
    public string? PharmacologicalForm { get; private set; }

    /// <summary>Takdim şekli (ör. flakon).</summary>
    public string? PresentationForm { get; private set; }

    /// <summary>Ambalaj (ör. 10 ml flakon).</summary>
    public string? Packaging { get; private set; }

    /// <summary>Üretici firma (RECORD-005); tedarikçiden (parti girişindeki firma) ayrıdır.</summary>
    public string? Manufacturer { get; private set; }

    /// <summary>Ürünün KDV oranı (%); <c>null</c> = klinik varsayılanı. Üründen oluşan ücrete aynen geçer; sonraki değişiklik oluşmuş ücreti değiştirmez.</summary>
    public decimal? VatRate { get; private set; }

    /// <summary>Birim alış fiyatı (TL), yalnız bilgi: stok değeri, maliyet raporu ve ücret hesabı bu alanı okumaz.</summary>
    public decimal? PurchasePrice { get; private set; }

    /// <summary>
    /// İsteğe bağlı ilaç rehberi bağı (REF-001 Dilim 2, ADR-049 K4): etken madde ve hedef tür bu kayıttan okunur, karta
    /// kopyalanmaz. Bağsız ürün (hizmet, mama, ithal ürün) olduğu gibi çalışır.
    /// </summary>
    public Guid? LicensedProductId { get; private set; }

    /// <summary>Hizmet dışındaki ürünler stok takiplidir; stok düşen/giren her yüzey bu kuralı kullanır.</summary>
    public bool IsStockTracked => Kind != ProductKind.Service;

    /// <summary>Aşı ve kontrollü ürünlerde stok girişinde seri/lot no ve son kullanma tarihi zorunludur.</summary>
    public bool RequiresLotAndExpiry => Kind == ProductKind.Vaccine || ControlledClass != ControlledSubstanceClass.None;

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public ProductCategory? Category { get; private set; }
    public ICollection<ProductStock> Stocks { get; private set; } = new List<ProductStock>();
    public ICollection<StockMovement> Movements { get; private set; } = new List<StockMovement>();
    public ICollection<StockBatch> StockBatches { get; private set; } = new List<StockBatch>();

    private Product() { }

    public Product(
        Guid tenantId,
        string name,
        string unit,
        decimal unitPrice,
        string currency,
        DateTime utcNow,
        Guid? productCategoryId = null,
        string? sku = null,
        string? barcode = null,
        string? description = null,
        ProductKind kind = ProductKind.Other,
        ControlledSubstanceClass controlledClass = ControlledSubstanceClass.None,
        string? pharmacologicalForm = null,
        string? presentationForm = null,
        string? packaging = null,
        string? manufacturer = null,
        decimal? vatRate = null,
        decimal? purchasePrice = null)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Ürün adı boş olamaz.", nameof(name));
        if (string.IsNullOrWhiteSpace(unit))
            throw new ArgumentException("Birim boş olamaz.", nameof(unit));
        if (unitPrice < 0)
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "Birim fiyat negatif olamaz.");
        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Para birimi boş olamaz.", nameof(currency));

        if (kind == ProductKind.Service && controlledClass != ControlledSubstanceClass.None)
            throw new ArgumentException("Hizmet kontrollü sınıfta olamaz.", nameof(controlledClass));
        EnsureValid(ValidateTaxAndPurchasePrice(vatRate, purchasePrice));

        TenantId = tenantId;
        ProductCategoryId = productCategoryId == Guid.Empty ? null : productCategoryId;
        Name = name.Trim();
        Unit = unit.Trim();
        UnitPrice = unitPrice;
        Currency = currency.Trim().ToUpperInvariant();
        Sku = NormalizeOptional(sku);
        Barcode = NormalizeBarcode(barcode);
        Description = NormalizeOptional(description);
        Kind = kind;
        ControlledClass = controlledClass;
        PharmacologicalForm = NormalizeOptional(pharmacologicalForm);
        PresentationForm = NormalizeOptional(presentationForm);
        Packaging = NormalizeOptional(packaging);
        Manufacturer = NormalizeOptional(manufacturer);
        VatRate = vatRate;
        PurchasePrice = purchasePrice;
        IsActive = true;
        CreatedAtUtc = utcNow;
        UpdatedAtUtc = null;
    }

    /// <summary>Rehber bağını kurar ya da (<c>null</c>) kaldırır; kaydın varlığı çağıranın denetimidir.</summary>
    public void LinkLicensedProduct(Guid? licensedProductId, DateTime utcNow)
    {
        if (licensedProductId == Guid.Empty)
            throw new ArgumentException("Ruhsatlı ürün kimliği geçersiz.", nameof(licensedProductId));

        LicensedProductId = licensedProductId;
        UpdatedAtUtc = utcNow;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// KDV oranı <see cref="TaxRatePercent"/> kuralına uyar; alış fiyatı ≥ 0 ve en çok <see cref="PurchasePriceDecimals"/> ondalıklıdır
    /// (BATCH_STOCK_API_CONTRACT.md §2.1). Kural yalnızca burada yaşar; kurucu ve <see cref="Update"/> ihlalde istisna atar.
    /// </summary>
    public static Result ValidateTaxAndPurchasePrice(decimal? vatRate, decimal? purchasePrice)
    {
        if (!TaxRatePercent.IsValidOptional(vatRate))
            return Result.Failure(ValidationCode, $"KDV oranı geçersiz. {TaxRatePercent.InvalidMessage}");
        if (purchasePrice is { } price && (price < 0 || decimal.Round(price, PurchasePriceDecimals) != price))
            return Result.Failure(ValidationCode, "Alış fiyatı negatif olamaz ve en çok 2 ondalıklı olmalıdır.");
        return Result.Success();
    }

    private static void EnsureValid(Result result)
    {
        if (!result.IsSuccess)
            throw new ArgumentException(result.Error.Message);
    }

    /// <summary>Kayıt, benzersizlik denetimi ve barkodla arama aynı biçimi kullanır: kenar boşlukları atılır, boş değer yok sayılır.</summary>
    public static string? NormalizeBarcode(string? value) => NormalizeOptional(value);

    public void Update(
        Guid? productCategoryId,
        string name,
        string unit,
        decimal unitPrice,
        string currency,
        DateTime utcNow,
        string? sku = null,
        string? barcode = null,
        string? description = null,
        ProductKind kind = ProductKind.Other,
        ControlledSubstanceClass controlledClass = ControlledSubstanceClass.None,
        string? pharmacologicalForm = null,
        string? presentationForm = null,
        string? packaging = null,
        string? manufacturer = null,
        decimal? vatRate = null,
        decimal? purchasePrice = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Ürün adı boş olamaz.", nameof(name));
        if (string.IsNullOrWhiteSpace(unit))
            throw new ArgumentException("Birim boş olamaz.", nameof(unit));
        if (unitPrice < 0)
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "Birim fiyat negatif olamaz.");
        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Para birimi boş olamaz.", nameof(currency));
        if (kind == ProductKind.Service && controlledClass != ControlledSubstanceClass.None)
            throw new ArgumentException("Hizmet kontrollü sınıfta olamaz.", nameof(controlledClass));
        EnsureValid(ValidateTaxAndPurchasePrice(vatRate, purchasePrice));

        ProductCategoryId = productCategoryId == Guid.Empty ? null : productCategoryId;
        Name = name.Trim();
        Unit = unit.Trim();
        UnitPrice = unitPrice;
        Currency = currency.Trim().ToUpperInvariant();
        Sku = NormalizeOptional(sku);
        Barcode = NormalizeBarcode(barcode);
        Description = NormalizeOptional(description);
        Kind = kind;
        ControlledClass = controlledClass;
        PharmacologicalForm = NormalizeOptional(pharmacologicalForm);
        PresentationForm = NormalizeOptional(presentationForm);
        Packaging = NormalizeOptional(packaging);
        Manufacturer = NormalizeOptional(manufacturer);
        VatRate = vatRate;
        PurchasePrice = purchasePrice;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Yalnız adı değiştirir (kayıtlı adın yazım onarımı, DbMigrator <c>fix-product-names</c>); diğer alanlar aynen kalır.</summary>
    public void Rename(string name, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Ürün adı boş olamaz.", nameof(name));

        Name = name.Trim();
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Yalnız satış fiyatını değiştirir (toplu fiyat güncellemesi); oluşmuş ücret, satış ve reçete satırları etkilenmez.</summary>
    public void ChangeUnitPrice(decimal unitPrice, DateTime utcNow)
    {
        if (unitPrice < 0)
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "Birim fiyat negatif olamaz.");

        UnitPrice = unitPrice;
        UpdatedAtUtc = utcNow;
    }

    public void Activate(DateTime utcNow)
    {
        IsActive = true;
        UpdatedAtUtc = utcNow;
    }

    public void Deactivate(DateTime utcNow)
    {
        IsActive = false;
        UpdatedAtUtc = utcNow;
    }
}
