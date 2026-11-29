using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Clinics;

/// <summary>
/// Kliniğin muayene ücreti kuralı (ADR-056 K4, süreç denetimi 29) — tek yer. Muayene türü randevu nedenidir: nedenin ücret hizmeti varsa o,
/// yoksa kliniğin varsayılan muayene ücreti hizmeti. Kayıt yoksa ücret yok (bugünkü davranış). Ücret hizmet kataloğundaki (stoksuz) üründür;
/// fiyatı katalogdan gelir, bedelsiz hizmet kalem doğurmaz (ADR-018 K4).
/// </summary>
public sealed class ClinicChargeSettings : ITenantOwned
{
    public const int MaxReasonFees = 100;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }

    /// <summary>Randevusuz ya da ücreti tanımsız nedenli muayenenin ücret hizmeti; boşsa ücret önerilmez.</summary>
    public Guid? DefaultExaminationFeeProductId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }

    private readonly List<ReasonExaminationFee> _reasonFees = [];

    /// <summary>Randevu nedenine göre muayene ücreti hizmeti (neden başına en çok bir).</summary>
    public IReadOnlyCollection<ReasonExaminationFee> ReasonFees => _reasonFees.AsReadOnly();

    private ClinicChargeSettings() { }

    public static ClinicChargeSettings Create(Guid tenantId, Guid clinicId, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));

        return new ClinicChargeSettings { TenantId = tenantId, ClinicId = clinicId, CreatedAtUtc = utcNow };
    }

    /// <summary>Muayene ücreti hizmeti: nedenin kuralı, yoksa klinik varsayılanı; ikisi de yoksa <c>null</c>.</summary>
    public Guid? ExaminationFeeProductIdFor(Guid? appointmentReasonId)
        => appointmentReasonId is { } reasonId && _reasonFees.FirstOrDefault(f => f.AppointmentReasonId == reasonId) is { } rule
            ? rule.ProductId
            : DefaultExaminationFeeProductId;

    /// <summary>Ayarın tamamını yeniler (varsayılan ve neden kuralları); ürün ve nedenlerin geçerliliğini çağıran denetler.</summary>
    public Result Replace(Guid? defaultProductId, IReadOnlyCollection<(Guid ReasonId, Guid ProductId)> reasonFees, Guid userId, DateTime utcNow)
    {
        if (defaultProductId == Guid.Empty || reasonFees.Any(f => f.ReasonId == Guid.Empty || f.ProductId == Guid.Empty))
            return Result.Failure("ClinicChargeSettings.Validation", "Ücret hizmeti ve randevu nedeni geçerli olmalıdır.");
        if (reasonFees.Count > MaxReasonFees)
            return Result.Failure("ClinicChargeSettings.Validation", $"En çok {MaxReasonFees} neden için ücret tanımlanabilir.");
        if (reasonFees.Select(f => f.ReasonId).Distinct().Count() != reasonFees.Count)
            return Result.Failure("ClinicChargeSettings.Validation", "Bir randevu nedeni için tek ücret tanımlanabilir.");

        DefaultExaminationFeeProductId = defaultProductId;
        _reasonFees.RemoveAll(f => !reasonFees.Any(r => r.ReasonId == f.AppointmentReasonId));
        foreach (var (reasonId, productId) in reasonFees)
        {
            if (_reasonFees.FirstOrDefault(f => f.AppointmentReasonId == reasonId) is { } existing)
                existing.ChangeProduct(productId);
            else
                _reasonFees.Add(new ReasonExaminationFee(reasonId, productId));
        }

        UpdatedAtUtc = utcNow;
        UpdatedByUserId = userId;
        return Result.Success();
    }
}

/// <summary>Randevu nedeninin muayene ücreti hizmeti (<see cref="ClinicChargeSettings"/> sahipliğinde).</summary>
public sealed class ReasonExaminationFee
{
    public Guid AppointmentReasonId { get; private set; }
    public Guid ProductId { get; private set; }

    private ReasonExaminationFee() { }

    internal ReasonExaminationFee(Guid appointmentReasonId, Guid productId)
    {
        AppointmentReasonId = appointmentReasonId;
        ProductId = productId;
    }

    internal void ChangeProduct(Guid productId) => ProductId = productId;
}
