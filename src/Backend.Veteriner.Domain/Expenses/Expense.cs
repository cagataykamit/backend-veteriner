using Backend.Veteriner.Domain.CashCounts;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Suppliers;

namespace Backend.Veteriner.Domain.Expenses;

/// <summary>
/// Kliniğin yaptığı ödeme (M1): kira, maaş, fatura, malzeme. Türü kasanın gelir/gider türü listesinden gelir (ikinci liste yok).
/// Giderin hesap çıkışı (nakitte kasa; Profesyonel ve üstünde kartta POS, havalede banka hesabı, M3) aynı işlemde ayrı bir
/// <see cref="CashRegisters.CashMovement"/> olarak yazılır ve gidere bağlıdır.
/// Tutar sonradan değişmez; düzeltme gerekçeli iptal ve yeni kayıttır. İptal edilen gider hiç olmamış sayılır, kaydı kalır.
/// Tedarikçi seçilen gider tedarikçiye ödemedir (M5): tedarikçinin borcunu kapatır; iptali borcu geri açar.
/// </summary>
public sealed class Expense : ITenantOwned, IClinicScoped
{
    public const decimal MaxAmount = CashCount.MaxAmount;
    public const int AmountDecimals = CashCount.AmountDecimals;
    public const int MaxDescriptionLength = 500;
    public const int MaxDocumentNumberLength = 50;
    public const string ValidationCode = "Expenses.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }

    /// <summary>Giderin günü (İstanbul takvim günü).</summary>
    public DateOnly ExpenseDate { get; private set; }

    /// <summary>Gelir/gider türü (kasa türleriyle aynı liste).</summary>
    public Guid CategoryId { get; private set; }

    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = CashCount.DefaultCurrency;
    public PaymentMethod Method { get; private set; }
    public string? Description { get; private set; }

    /// <summary>Fatura, fiş ya da makbuz numarası.</summary>
    public string? DocumentNumber { get; private set; }

    /// <summary>Ödenen tedarikçi (M5); doluysa gider tedarikçi borcunu kapatır. Kayıttan sonra değişmez.</summary>
    public Guid? SupplierId { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? VoidedAtUtc { get; private set; }
    public Guid? VoidedByUserId { get; private set; }
    public string? VoidReason { get; private set; }
    public bool IsVoided => VoidedAtUtc.HasValue;

    /// <summary>Başarılı mutasyon sayacı; optimistic concurrency token. İptal 1 artırır.</summary>
    public long MutationSequence { get; private set; }

    private Expense() { }

    /// <param name="today">İstanbul'a göre bugün; ileri tarihli gider girilemez.</param>
    /// <param name="supplier">Tedarikçiye ödemede tedarikçi (aynı kiracı, aktif); borç tutarı sınırı uygulama katmanındadır.</param>
    public static Result<Expense> Create(
        Guid tenantId,
        Guid clinicId,
        DateOnly expenseDate,
        DateOnly today,
        Guid categoryId,
        decimal amount,
        PaymentMethod method,
        string? description,
        string? documentNumber,
        Guid createdByUserId,
        DateTime nowUtc,
        Supplier? supplier = null)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            return Invalid("Kiracı ve klinik belirlenmelidir.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Kaydeden kullanıcı geçersiz.");
        if (categoryId == Guid.Empty)
            return Invalid("Gider türü seçilmelidir.");
        if (!Enum.IsDefined(method))
            return Invalid("Ödeme yöntemi geçersiz.");
        if (expenseDate > today)
            return Invalid("İleri tarihli gider girilemez.");
        if (amount <= 0 || amount > MaxAmount || decimal.Round(amount, AmountDecimals) != amount)
            return Invalid($"Tutar 0'dan büyük, en çok {MaxAmount:0} ve en fazla {AmountDecimals} ondalıklı olmalıdır.");

        var text = Normalize(description);
        if (text?.Length > MaxDescriptionLength)
            return Invalid($"Açıklama en fazla {MaxDescriptionLength} karakter olabilir.");

        var document = Normalize(documentNumber);
        if (document?.Length > MaxDocumentNumberLength)
            return Invalid($"Belge numarası en fazla {MaxDocumentNumberLength} karakter olabilir.");

        if (supplier is not null)
        {
            if (supplier.TenantId != tenantId)
                return Invalid("Tedarikçi bu işletmeye ait değil.");
            var active = supplier.EnsureActive();
            if (!active.IsSuccess)
                return Result<Expense>.Failure(active.Error);
        }

        return Result<Expense>.Success(new Expense
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            ExpenseDate = expenseDate,
            CategoryId = categoryId,
            Amount = amount,
            Method = method,
            Description = text,
            DocumentNumber = document,
            SupplierId = supplier?.Id,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        });
    }

    public Result Void(Guid voidedByUserId, string? reason, DateTime nowUtc)
    {
        if (IsVoided)
            return Result.Failure("Expenses.AlreadyVoided", "Gider zaten iptal edilmiş.");
        if (voidedByUserId == Guid.Empty)
            return Result.Failure(ValidationCode, "İptal eden kullanıcı geçersiz.");

        var reasonCheck = CorrectionReason.Validate(reason, ValidationCode);
        if (!reasonCheck.IsSuccess)
            return reasonCheck;

        VoidedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        VoidedByUserId = voidedByUserId;
        VoidReason = reason!.Trim();
        MutationSequence++;
        return Result.Success();
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result<Expense> Invalid(string message) => Result<Expense>.Failure(ValidationCode, message);
}
