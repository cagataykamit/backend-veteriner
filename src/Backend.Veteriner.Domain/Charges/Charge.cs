using System.Linq.Expressions;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Charges;

/// <summary>
/// Müşteriye yazılan ücret (borç) satırı. Tahsilattan (Payment) ayrıdır; hiçbir şeyi ödenmiş saymaz.
/// Müşteri zorunlu, Visit ve Muayene opsiyoneldir. Tutar bu aggregate'te hesaplanır; para birimi şimdilik yalnızca TRY.
/// </summary>
public sealed class Charge : AggregateRoot, IClinicScoped, ITenantOwned
{
    public const string DefaultCurrency = "TRY";
    public const int MaxDescriptionLength = 500;
    public const decimal MaxQuantity = 100_000m;
    public const decimal MaxUnitPrice = 10_000_000m;
    public const int QuantityDecimals = 3;
    public const int UnitPriceDecimals = 2;

    /// <summary>Vade verilirken bugünden en çok bu kadar gün sonrası seçilebilir (M7 K2); daha uzunu taksit planıdır (M9).</summary>
    public const int MaxDueDateDaysAhead = 365;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ClientId { get; private set; }
    public Guid? PetId { get; private set; }
    public Guid? VisitId { get; private set; }
    public Guid? ExaminationId { get; private set; }
    public string Description { get; private set; } = default!;
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }

    /// <summary><c>round(Quantity × UnitPrice, 2)</c>; tek hesap yeri <see cref="CalculateAmount"/>.</summary>
    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = DefaultCurrency;

    /// <summary>Satır türü (ADR-036); varsayılan <see cref="ChargeLineKind.Service"/>.</summary>
    public ChargeLineKind LineKind { get; private set; } = ChargeLineKind.Service;

    /// <summary>KDV oranı (%); <c>null</c> = klinik varsayılanı (etkin oran belge kesilirken çözülür, Dilim 4).</summary>
    public decimal? VatRate { get; private set; }

    /// <summary>Ödemelerden tahsis edilen toplam; <c>0 ≤ AllocatedAmount ≤ Amount</c>. Yalnızca <see cref="ApplyAllocation"/> değiştirir.</summary>
    public decimal AllocatedAmount { get; private set; }

    public decimal OutstandingAmount => Amount - AllocatedAmount;

    /// <summary>
    /// Tahsilatın (ödeme veya kredi) ücreti tamamen kapattığı an; açık tutar doğunca (tahsis geri alma, tutarı artıran düzeltme)
    /// boşalır. Otomatik e-belge "ayar açıkken ödemesi tamamlanan" ücreti bununla seçer (ADR-036, 2026-11-12). Tutarı tahsis
    /// edilmiş tutara indiren düzeltmede ücret kapanır ama an yazılmaz (düzeltme tahsilat değildir; belgesi elle kesilir).
    /// </summary>
    public DateTime? FullyPaidAtUtc { get; private set; }

    /// <summary>Ücretin bağlı olduğu geçerli e-belge (ADR-036 Dilim 3); bir ücret yalnız bir geçerli belgeye bağlanır.</summary>
    public Guid? EDocumentId { get; private set; }

    /// <summary>Başarılı mutasyon sayacı; optimistic concurrency token. Her tahsis, geri alma, düzeltme ve iptal 1 artırır.</summary>
    public long MutationSequence { get; private set; }

    /// <summary>İptal edilmiş ücret borç sayılmaz; kayıt silinmez, okuma yüzeylerinden düşer.</summary>
    public DateTime? VoidedAtUtc { get; private set; }
    public Guid? VoidedByUserId { get; private set; }
    public string? VoidReason { get; private set; }
    public bool IsVoided => VoidedAtUtc.HasValue;

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>İstemci tekrar koruması anahtarı; aynı kiracıda benzersizdir, verilmeyebilir.</summary>
    public Guid? RequestId { get; private set; }

    /// <summary>
    /// Kaydı oluşturan içe aktarma partisi (devir bakiyesi, ADR-048 T3); günlük girişte boştur. Dolu ücret ciroya, gün sonuna
    /// ve e-belgeye girmez; bakiyeye, borç raporuna ve tahsilata girer.
    /// </summary>
    public Guid? ImportBatchId { get; private set; }

    public bool IsImported => ImportBatchId.HasValue;

    /// <summary>
    /// Ödeme vadesi (İstanbul takvim günü, M7); <c>null</c> = vadesiz. Yalnızca oluşturma ve <see cref="SetDueDate"/> yazar.
    /// Vadesi geçmiş borcun tek kuralı <see cref="OverdueOn"/>.
    /// </summary>
    public DateOnly? DueDate { get; private set; }

    /// <summary>
    /// Vadesi geçmiş açık ücret (M7 K3): vade bugünden önce ve açık tutar var; vade günü gecikme sayılmaz.
    /// Sorgularda bu ifade, bellekte <see cref="IsOverdueOn"/> kullanılır (ikisi aynı kuraldır).
    /// </summary>
    public static Expression<Func<Charge, bool>> OverdueOn(DateOnly today)
        => c => c.DueDate != null && c.DueDate < today && c.Amount > c.AllocatedAmount;

    /// <summary>Bellekteki kayıt için <see cref="OverdueOn"/>.</summary>
    public bool IsOverdueOn(DateOnly today) => DueDate is { } due && due < today && OutstandingAmount > 0;

    private Charge() { }

    /// <summary>
    /// Eski programdan devreden açık bakiye (ADR-048 T3): müşteriye bağlı tek hizmet satırı (miktar 1, KDV yok), hasta/geliş/
    /// muayene yok. <paramref name="requestId"/> hazırlık satırının kimliğidir (yeniden çalıştırmada tekrar güvenli).
    /// </summary>
    public static Result<Charge> CreateOpeningBalance(
        Guid tenantId,
        Guid clinicId,
        Guid clientId,
        string description,
        decimal amount,
        Guid createdByUserId,
        DateTime createdAtUtc,
        Guid requestId,
        Guid importBatchId)
    {
        if (importBatchId == Guid.Empty)
            return Invalid("ImportBatchId geçersiz.");
        if (amount <= 0)
            return Invalid("Devir bakiyesi sıfırdan büyük olmalıdır.");

        var created = Create(
            tenantId, clinicId, clientId, petId: null, visitId: null, examinationId: null, description,
            quantity: 1, unitPrice: amount, createdByUserId, createdAtUtc, requestId);
        if (created.IsSuccess)
            created.Value!.ImportBatchId = importBatchId;
        return created;
    }

    public static Result<Charge> Create(
        Guid tenantId,
        Guid clinicId,
        Guid clientId,
        Guid? petId,
        Guid? visitId,
        Guid? examinationId,
        string? description,
        decimal quantity,
        decimal unitPrice,
        Guid createdByUserId,
        DateTime createdAtUtc,
        Guid? requestId,
        ChargeTax? tax = null,
        ChargeDueDate? dueDate = null)
    {
        if (tenantId == Guid.Empty)
            return Invalid("TenantId geçersiz.");
        if (clinicId == Guid.Empty)
            return Invalid("ClinicId geçersiz.");
        if (clientId == Guid.Empty)
            return Invalid("Müşteri seçimi zorunludur.");
        if (petId == Guid.Empty || visitId == Guid.Empty || examinationId == Guid.Empty || requestId == Guid.Empty)
            return Invalid("PetId, VisitId, ExaminationId ve RequestId verilirse geçerli bir kimlik olmalıdır.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Oluşturan kullanıcı geçersiz.");

        var details = ValidateDetails(description, quantity, unitPrice);
        if (!details.IsSuccess)
            return Result<Charge>.Failure(details.Error);

        var (text, amount) = details.Value;

        var taxDetails = tax ?? ChargeTax.Default;
        var taxCheck = taxDetails.Validate();
        if (!taxCheck.IsSuccess)
            return Result<Charge>.Failure(taxCheck.Error);

        if (dueDate is { } due)
        {
            var dueCheck = ValidateDueDate(due.Date, due.Today);
            if (!dueCheck.IsSuccess)
                return Result<Charge>.Failure(dueCheck.Error);
        }

        return Result<Charge>.Success(new Charge
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            ClientId = clientId,
            PetId = petId,
            VisitId = visitId,
            ExaminationId = examinationId,
            Description = text,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Amount = amount,
            Currency = DefaultCurrency,
            LineKind = taxDetails.LineKind,
            VatRate = taxDetails.VatRate,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = NormalizeUtc(createdAtUtc),
            RequestId = requestId,
            DueDate = dueDate?.Date,
        });
    }

    /// <summary>
    /// Açıklama, miktar ve birim fiyatı düzeltir; tutar yeniden hesaplanır (tek hesap yeri <c>ValidateDetails</c>).
    /// <paramref name="tax"/> <c>null</c> ise satır türü ve KDV oranına dokunulmaz; verilirse ikisi birlikte yazılır.
    /// Yeni tutar tahsis edilmiş tutarın altına inemez; hiçbir alan değişmiyorsa reddedilir.
    /// </summary>
    public Result Correct(string? description, decimal quantity, decimal unitPrice, string? reason, ChargeTax? tax = null)
    {
        if (IsVoided)
            return Result.Failure("Charges.AlreadyVoided", "İptal edilmiş ücret düzeltilemez.");

        if (EDocumentId.HasValue)
            return EDocumentAttached("düzeltilemez");

        var reasonCheck = CorrectionReason.Validate(reason, "Charges.Validation");
        if (!reasonCheck.IsSuccess)
            return reasonCheck;

        var details = ValidateDetails(description, quantity, unitPrice);
        if (!details.IsSuccess)
            return Result.Failure(details.Error);

        var (text, newAmount) = details.Value;

        var newTax = tax ?? new ChargeTax(LineKind, VatRate);
        var taxCheck = newTax.Validate();
        if (!taxCheck.IsSuccess)
            return taxCheck;

        if (text == Description && quantity == Quantity && unitPrice == UnitPrice
            && newTax.LineKind == LineKind && newTax.VatRate == VatRate)
            return Result.Failure("Charges.Validation", "Düzeltme için en az bir alan değişmelidir.");

        if (newAmount < AllocatedAmount)
        {
            return Result.Failure(
                "Charges.CorrectionBelowAllocated",
                $"Yeni tutar tahsis edilmiş tutarın altına inemez (ChargeId={Id}, tahsis edilen={AllocatedAmount:0.00}).");
        }

        Description = text;
        Quantity = quantity;
        UnitPrice = unitPrice;
        Amount = newAmount;
        LineKind = newTax.LineKind;
        VatRate = newTax.VatRate;
        if (OutstandingAmount > 0)
            FullyPaidAtUtc = null;
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>
    /// Vadeyi verir, değiştirir ya da kaldırır (<paramref name="dueDate"/> <c>null</c>; M7). Verirken bugün ≤ vade ≤ bugün +
    /// <see cref="MaxDueDateDaysAhead"/> ve açık tutar gerekir; kaldırma her zaman serbesttir. Aynı vade değişiklik sayılmaz.
    /// </summary>
    public Result SetDueDate(DateOnly? dueDate, DateOnly today)
    {
        if (IsVoided)
            return Result.Failure("Charges.AlreadyVoided", "İptal edilmiş ücrete vade verilemez.");

        if (dueDate == DueDate)
            return Result.Success();

        if (dueDate is { } due)
        {
            if (OutstandingAmount <= 0)
                return Result.Failure("Charges.DueDateNotOpen", "Ödenmiş ücrete vade verilemez.");

            var dueCheck = ValidateDueDate(due, today);
            if (!dueCheck.IsSuccess)
                return dueCheck;
        }

        DueDate = dueDate;
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>Ücreti iptal eder. Tahsisi olan ücret iptal edilemez: önce ilgili ödemeler iptal edilir.</summary>
    public Result Void(Guid voidedByUserId, string? reason, DateTime nowUtc)
    {
        if (IsVoided)
            return Result.Failure("Charges.AlreadyVoided", "Ücret zaten iptal edilmiş.");

        if (voidedByUserId == Guid.Empty)
            return Result.Failure("Charges.Validation", "İptal eden kullanıcı geçersiz.");

        if (EDocumentId.HasValue)
            return EDocumentAttached("iptal edilemez");

        var reasonCheck = CorrectionReason.Validate(reason, "Charges.Validation");
        if (!reasonCheck.IsSuccess)
            return reasonCheck;

        if (AllocatedAmount > 0)
        {
            return Result.Failure(
                "Charges.VoidBlockedByAllocation",
                "Ödemeyle karşılanmış ücret iptal edilemez; önce ilgili ödemeleri iptal edin.");
        }

        VoidedAtUtc = NormalizeUtc(nowUtc);
        VoidedByUserId = voidedByUserId;
        VoidReason = reason!.Trim();
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>Ücreti e-belgeye bağlar. İptal edilmiş veya başka belgeye bağlı ücret bağlanamaz.</summary>
    public Result AttachEDocument(Guid eDocumentId)
    {
        if (eDocumentId == Guid.Empty)
            throw new ArgumentException("EDocumentId geçersiz.", nameof(eDocumentId));
        if (IsVoided)
            return Result.Failure("EDocuments.ChargeVoided", "İptal edilmiş ücrete belge kesilemez.");
        if (EDocumentId == eDocumentId)
            return Result.Success();
        if (EDocumentId.HasValue)
            return Result.Failure("EDocuments.ChargeAlreadyDocumented", "Ücret başka bir geçerli belgeye bağlı.");

        EDocumentId = eDocumentId;
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>Belge iptal edildi veya belgeden vazgeçildi: ücret yeniden belgelenebilir.</summary>
    public void ReleaseEDocument(Guid eDocumentId)
    {
        if (EDocumentId != eDocumentId)
            return;

        EDocumentId = null;
        MutationSequence++;
    }

    /// <summary>Ödeme iptalinde tahsis sayacını düşürür; <c>AllocatedAmount</c> negatife inemez.</summary>
    public Result ReleaseAllocation(decimal amount)
    {
        if (amount <= 0 || amount > AllocatedAmount)
            return Result.Failure("Charges.Validation", "Geri alınacak tahsis tutarı ücretin tahsis edilmiş tutarını aşıyor.");

        AllocatedAmount -= amount;
        FullyPaidAtUtc = null;
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>Tahsis sayacını artırır; açık tutarı aşamaz. Ücreti kapatan tahsis <see cref="FullyPaidAtUtc"/>'yi yazar.</summary>
    public Result ApplyAllocation(decimal amount, DateTime nowUtc)
    {
        if (IsVoided)
            return Result.Failure("Charges.AlreadyVoided", "İptal edilmiş ücrete tahsis yapılamaz.");

        if (amount <= 0)
            return Result.Failure("Charges.Validation", "Tahsis tutarı 0'dan büyük olmalıdır.");

        if (amount > OutstandingAmount)
        {
            return Result.Failure(
                "PaymentAllocations.ExceedsOutstanding",
                $"Tahsis tutarı ücretin açık tutarını aşıyor (ChargeId={Id}, açık tutar={OutstandingAmount:0.00}).");
        }

        AllocatedAmount += amount;
        if (OutstandingAmount == 0)
            FullyPaidAtUtc = NormalizeUtc(nowUtc);
        MutationSequence++;
        return Result.Success();
    }

    /// <summary>Ücret tutarı: <c>round(miktar × birim fiyat, 2)</c>. Ücret önerisi tutar toplamı da bu kuralı kullanır.</summary>
    public static decimal CalculateAmount(decimal quantity, decimal unitPrice)
        => decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);

    /// <summary>Açıklama, miktar ve birim fiyat kuralları ile tutar hesabı için tek yer (oluşturma ve düzeltme paylaşır).</summary>
    private static Result<(string Description, decimal Amount)> ValidateDetails(
        string? description,
        decimal quantity,
        decimal unitPrice)
    {
        var text = description?.Trim();
        if (string.IsNullOrEmpty(text))
            return InvalidDetails("Açıklama zorunludur.");
        if (text.Length > MaxDescriptionLength)
            return InvalidDetails($"Açıklama en fazla {MaxDescriptionLength} karakter olabilir.");

        if (quantity <= 0 || quantity > MaxQuantity || decimal.Round(quantity, QuantityDecimals) != quantity)
            return InvalidDetails($"Miktar 0'dan büyük, en fazla {MaxQuantity:0} ve en fazla {QuantityDecimals} ondalıklı olmalıdır.");
        if (unitPrice <= 0 || unitPrice > MaxUnitPrice || decimal.Round(unitPrice, UnitPriceDecimals) != unitPrice)
            return InvalidDetails($"Birim fiyat 0'dan büyük, en fazla {MaxUnitPrice:0} ve en fazla {UnitPriceDecimals} ondalıklı olmalıdır.");

        var amount = CalculateAmount(quantity, unitPrice);
        if (amount <= 0)
            return InvalidDetails("Tutar sıfıra yuvarlanamaz; miktar ve birim fiyatı kontrol edin.");

        return Result<(string Description, decimal Amount)>.Success((text, amount));
    }

    /// <summary>Vade sınırı için tek yer (oluşturma ve sonradan verme paylaşır; M7 K2).</summary>
    private static Result ValidateDueDate(DateOnly dueDate, DateOnly today)
    {
        if (dueDate < today)
            return Result.Failure("Charges.DueDateInvalid", "Vade bugünden önce olamaz.");
        if (dueDate > today.AddDays(MaxDueDateDaysAhead))
            return Result.Failure("Charges.DueDateInvalid", $"Vade bugünden en çok {MaxDueDateDaysAhead} gün sonrası olabilir.");

        return Result.Success();
    }

    private static Result<(string Description, decimal Amount)> InvalidDetails(string message)
        => Result<(string Description, decimal Amount)>.Failure("Charges.Validation", message);

    private static Result EDocumentAttached(string action)
        => Result.Failure("Charges.EDocumentAttached", $"e-belgesi kesilmiş ücret {action}; önce belgeyi iptal edin.");

    private static Result<Charge> Invalid(string message)
        => Result<Charge>.Failure("Charges.Validation", message);

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
