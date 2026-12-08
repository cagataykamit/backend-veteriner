using Backend.Veteriner.Domain.CashCounts;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Suppliers;

/// <summary>Tedarikçi borcunun kaynağı.</summary>
public enum SupplierBillSource
{
    /// <summary>Tedarikçi kartından elle girilen alış (hizmet, stoğa girmeyen malzeme ya da devir borcu).</summary>
    Manual = 0,

    /// <summary>Mal kabulde tedarikçi seçilince yazılan alış; <see cref="SupplierBill.RequestId"/> mal kabulün istek kimliğidir.</summary>
    GoodsReceipt = 1,
}

/// <summary>
/// Tedarikçiye borç yazan alış (M5): mal kabul tutarı ya da elle girilen alış faturası. Tutar sonradan değişmez; düzeltme gerekçeli
/// iptal ve yeni kayıttır. Borcu tedarikçiye ödeme (tedarikçi seçilmiş gider, <c>Expense.SupplierId</c>) kapatır; ödeme bir alışa
/// bağlanmaz, en eski alıştan başlayarak kapatır (bakiye ve vade hesabı tek yerde, uygulama katmanındaki <c>SupplierLedger</c>).
/// </summary>
public sealed class SupplierBill : ITenantOwned, IClinicScoped
{
    public const decimal MaxAmount = CashCount.MaxAmount;
    public const int AmountDecimals = CashCount.AmountDecimals;
    public const int MaxDocumentNumberLength = 50;
    public const int MaxDescriptionLength = 500;
    public const string ValidationCode = "SupplierBills.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid SupplierId { get; private set; }

    /// <summary>Alışın (fatura ya da teslim) günü, İstanbul takvim günü.</summary>
    public DateOnly BillDate { get; private set; }

    /// <summary>Ödeme vadesi; yoksa vadesiz (gecikmiş sayılmaz). Alış gününden önce olamaz.</summary>
    public DateOnly? DueDate { get; private set; }

    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = CashCount.DefaultCurrency;

    /// <summary>Fatura ya da irsaliye numarası.</summary>
    public string? DocumentNumber { get; private set; }

    public string? Description { get; private set; }
    public SupplierBillSource Source { get; private set; }

    /// <summary>Mal kabulden gelen alışta mal kabulün <c>requestId</c>'si (tekrar istek ikinci borç yazmaz); elle girişte boş.</summary>
    public Guid? RequestId { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? VoidedAtUtc { get; private set; }
    public Guid? VoidedByUserId { get; private set; }
    public string? VoidReason { get; private set; }
    public bool IsVoided => VoidedAtUtc.HasValue;

    /// <summary>Başarılı mutasyon sayacı; optimistic concurrency token. İptal 1 artırır.</summary>
    public long MutationSequence { get; private set; }

    private SupplierBill() { }

    /// <param name="today">İstanbul'a göre bugün; ileri tarihli alış girilemez.</param>
    public static Result<SupplierBill> Create(
        Supplier supplier,
        Guid clinicId,
        DateOnly billDate,
        DateOnly today,
        DateOnly? dueDate,
        decimal amount,
        string? documentNumber,
        string? description,
        SupplierBillSource source,
        Guid? requestId,
        Guid createdByUserId,
        DateTime nowUtc)
    {
        if (clinicId == Guid.Empty)
            return Invalid("Klinik belirlenmelidir.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Kaydeden kullanıcı geçersiz.");
        if (!Enum.IsDefined(source))
            return Invalid("Alış kaynağı geçersiz.");
        if (source == SupplierBillSource.GoodsReceipt && requestId is null)
            return Invalid("Mal kabulden gelen alışın istek kimliği olmalıdır.");

        var active = supplier.EnsureActive();
        if (!active.IsSuccess)
            return Result<SupplierBill>.Failure(active.Error);

        if (billDate > today)
            return Invalid("İleri tarihli alış girilemez.");
        if (dueDate is { } due && due < billDate)
            return Invalid("Vade alış gününden önce olamaz.");
        if (amount <= 0 || amount > MaxAmount || decimal.Round(amount, AmountDecimals) != amount)
            return Invalid($"Tutar 0'dan büyük, en çok {MaxAmount:0} ve en fazla {AmountDecimals} ondalıklı olmalıdır.");

        var document = Normalize(documentNumber);
        if (document?.Length > MaxDocumentNumberLength)
            return Invalid($"Belge numarası en fazla {MaxDocumentNumberLength} karakter olabilir.");

        var text = Normalize(description);
        if (text?.Length > MaxDescriptionLength)
            return Invalid($"Açıklama en fazla {MaxDescriptionLength} karakter olabilir.");

        return Result<SupplierBill>.Success(new SupplierBill
        {
            TenantId = supplier.TenantId,
            ClinicId = clinicId,
            SupplierId = supplier.Id,
            BillDate = billDate,
            DueDate = dueDate,
            Amount = amount,
            DocumentNumber = document,
            Description = text,
            Source = source,
            RequestId = requestId,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        });
    }

    public Result Void(Guid voidedByUserId, string? reason, DateTime nowUtc)
    {
        if (IsVoided)
            return Result.Failure("SupplierBills.AlreadyVoided", "Alış zaten iptal edilmiş.");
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

    private static Result<SupplierBill> Invalid(string message) => Result<SupplierBill>.Failure(ValidationCode, message);
}
