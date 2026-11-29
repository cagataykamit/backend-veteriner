using Backend.Veteriner.Domain.Shared;
namespace Backend.Veteriner.Domain.Products;

/// <summary>Klinik bazlı operasyonel stok snapshot (<c>TenantId + ClinicId + ProductId</c> tek satır).</summary>
public sealed class ProductStock : IClinicScoped, ITenantOwned
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ProductId { get; private set; }

    public decimal QuantityOnHand { get; private set; }
    public decimal MinimumStockLevel { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// Stoktan fazla uygulama kaydedildiğinde işaretlenir (ADR-056 K6): eldeki miktar fiziksel sayımla doğrulanmalıdır. Miktar eksiye
    /// düşmüş olabilir. Bu ürünü kapsayan sayım oturumu tamamlanınca temizlenir (<see cref="MarkCounted"/>).
    /// </summary>
    public DateTime? CountRequiredSinceUtc { get; private set; }

    public bool CountRequired => CountRequiredSinceUtc.HasValue;

    /// <summary>SQL Server rowversion — eşzamanlı güncelleme için.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    public Product? Product { get; private set; }

    private ProductStock() { }

    public ProductStock(
        Guid tenantId,
        Guid clinicId,
        Guid productId,
        decimal quantityOnHand,
        decimal minimumStockLevel,
        DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (productId == Guid.Empty)
            throw new ArgumentException("ProductId geçersiz.", nameof(productId));
        if (quantityOnHand < 0)
            throw new ArgumentOutOfRangeException(nameof(quantityOnHand), "Miktar negatif olamaz.");
        if (minimumStockLevel < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumStockLevel), "Minimum seviye negatif olamaz.");

        TenantId = tenantId;
        ClinicId = clinicId;
        ProductId = productId;
        QuantityOnHand = quantityOnHand;
        MinimumStockLevel = minimumStockLevel;
        UpdatedAtUtc = utcNow;
    }

    public void IncreaseQuantity(decimal amount, DateTime utcNow)
    {
        if (amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Artış miktarı sıfırdan büyük olmalıdır.");

        QuantityOnHand += amount;
        UpdatedAtUtc = utcNow;
    }

    public void DecreaseQuantity(decimal amount, DateTime utcNow)
    {
        if (amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Azalış miktarı sıfırdan büyük olmalıdır.");
        if (QuantityOnHand < amount)
            throw new InvalidOperationException("Stok miktarı yetersiz.");

        QuantityOnHand -= amount;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Stoktan fazla tüketim (ADR-056 K6, yalnız uygulama kaydı): miktarın tamamı düşülür, eldeki miktar eksiye inebilir. Eldeki
    /// (eksi değilse) miktarı aşan kısım döner ve ürün "sayım gerekli" olarak işaretlenir.
    /// </summary>
    public decimal ConsumeAllowingShortage(decimal amount, DateTime utcNow)
    {
        if (amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Azalış miktarı sıfırdan büyük olmalıdır.");

        var shortage = amount - Math.Max(0, QuantityOnHand);
        QuantityOnHand -= amount;
        UpdatedAtUtc = utcNow;
        if (shortage <= 0)
            return 0;

        CountRequiredSinceUtc ??= utcNow;
        return shortage;
    }

    /// <summary>Parti sayımı farkı (ADR-056 K7): toplam farkla değişir; eksi stoklu üründe sonuç geçici olarak eksi kalabilir.</summary>
    public void AdjustBy(decimal delta, DateTime utcNow)
    {
        QuantityOnHand += delta;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Sayım oturumu ürünün tüm satırlarını saydı: "sayım gerekli" işareti kalkar.</summary>
    public void MarkCounted(DateTime utcNow)
    {
        CountRequiredSinceUtc = null;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Sayım düzeltmesi: eldeki miktarı doğrudan ayarlar (<c>&gt;= 0</c>).</summary>
    public void SetAbsoluteQuantity(decimal targetQuantityOnHand, DateTime utcNow)
    {
        if (targetQuantityOnHand < 0)
            throw new ArgumentOutOfRangeException(nameof(targetQuantityOnHand), "Stok miktarı negatif olamaz.");

        QuantityOnHand = targetQuantityOnHand;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Minimum stok eşiği (<c>&gt;= 0</c>); eldeki miktarı değiştirmez.</summary>
    public void SetMinimumStockLevel(decimal minimumStockLevel, DateTime utcNow)
    {
        if (minimumStockLevel < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumStockLevel), "Minimum seviye negatif olamaz.");

        MinimumStockLevel = minimumStockLevel;
        UpdatedAtUtc = utcNow;
    }
}
