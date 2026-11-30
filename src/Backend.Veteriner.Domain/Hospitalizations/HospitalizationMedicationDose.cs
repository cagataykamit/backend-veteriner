using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Hospitalizations;

public enum HospitalizationMedicationDoseStatus
{
    Administered = 1,
    Skipped = 2,
}

/// <summary>
/// Talimatın planlı bir dozunda ne yapıldığı (süreç denetimi bulgu 38): uygulandı (saat ve uygulayan kişi; ürünlü talimatta bağlı
/// uygulama kaydı) ya da gerekçeyle atlandı. Bir planlı doza en çok bir geçerli kayıt düşer (<see cref="OrderId"/> +
/// <see cref="ScheduledAtUtc"/> geçerli kayıtta benzersiz). Yanlış kayıt gerekçeyle geri alınır (<see cref="Void"/>); doz yeniden
/// planlı görünür, bağlı uygulama aynı işlemde iptal edilir (stok geri gelir).
/// </summary>
public sealed class HospitalizationMedicationDose : ITenantOwned, IClinicScoped
{
    public const int ReasonMinLength = 5;
    public const int ReasonMaxLength = 500;
    public const int NoteMaxLength = 500;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid HospitalizationId { get; private set; }
    public Guid OrderId { get; private set; }
    public DateTime ScheduledAtUtc { get; private set; }
    public HospitalizationMedicationDoseStatus Status { get; private set; }

    /// <summary>Uygulama anı (uygulandıysa) ya da kaydın girildiği an (atlandıysa).</summary>
    public DateTime PerformedAtUtc { get; private set; }
    public Guid PerformedByUserId { get; private set; }
    public string? SkipReason { get; private set; }
    public string? Note { get; private set; }

    /// <summary>Ürünlü talimatta stok düşen uygulama kaydı.</summary>
    public Guid? AdministrationId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? VoidedAtUtc { get; private set; }
    public Guid? VoidedByUserId { get; private set; }
    public string? VoidReason { get; private set; }

    public bool IsVoided => VoidedAtUtc.HasValue;

    private HospitalizationMedicationDose() { }

    public static Result<HospitalizationMedicationDose> Administer(
        HospitalizationMedicationOrder order,
        Hospitalization hospitalization,
        DateTime scheduledAtUtc,
        DateTime administeredAtUtc,
        Guid? administrationId,
        string? note,
        Guid userId,
        DateTime utcNow)
    {
        var check = EnsureRecordable(order, hospitalization, scheduledAtUtc);
        if (!check.IsSuccess)
            return Result<HospitalizationMedicationDose>.Failure(check.Error);
        if (order.ProductId is not null && administrationId is null)
            throw new InvalidOperationException("Ürünlü talimatın dozu uygulama kaydıyla yazılır.");
        var administered = Utc(administeredAtUtc);
        if (administered > Utc(utcNow).AddMinutes(5))
            return Invalid("Uygulama zamanı gelecekte olamaz.");
        if (administered < hospitalization.AdmittedAtUtc)
            return Invalid("Uygulama zamanı yatıştan önce olamaz.");
        if (note?.Trim() is { Length: > NoteMaxLength })
            return Invalid($"Not en çok {NoteMaxLength} karakter olabilir.");

        return Result<HospitalizationMedicationDose>.Success(New(order, scheduledAtUtc, HospitalizationMedicationDoseStatus.Administered,
            administered, null, note, administrationId, userId, utcNow));
    }

    public static Result<HospitalizationMedicationDose> Skip(
        HospitalizationMedicationOrder order,
        Hospitalization hospitalization,
        DateTime scheduledAtUtc,
        string? reason,
        Guid userId,
        DateTime utcNow)
    {
        var check = EnsureRecordable(order, hospitalization, scheduledAtUtc);
        if (!check.IsSuccess)
            return Result<HospitalizationMedicationDose>.Failure(check.Error);
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < ReasonMinLength || text.Length > ReasonMaxLength)
            return Invalid($"Atlama gerekçesi {ReasonMinLength}-{ReasonMaxLength} karakter olmalıdır.");

        return Result<HospitalizationMedicationDose>.Success(New(order, scheduledAtUtc, HospitalizationMedicationDoseStatus.Skipped,
            Utc(utcNow), text, null, null, userId, utcNow));
    }

    public Result Void(string? reason, Guid userId, DateTime utcNow)
    {
        if (IsVoided)
            return Result.Failure("Hospitalizations.MedicationDoseVoided", "Doz kaydı zaten geri alınmış.");
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < ReasonMinLength || text.Length > ReasonMaxLength)
            return Result.Failure("Hospitalizations.Validation", $"Geri alma gerekçesi {ReasonMinLength}-{ReasonMaxLength} karakter olmalıdır.");

        VoidedAtUtc = Utc(utcNow);
        VoidedByUserId = userId;
        VoidReason = text;
        return Result.Success();
    }

    /// <summary>Doz yalnız aktif yatışta ve talimatın planlı anına yazılır (uygulama kaydından önce de denetlenir).</summary>
    public static Result EnsureRecordable(HospitalizationMedicationOrder order, Hospitalization hospitalization, DateTime scheduledAtUtc)
    {
        if (order.HospitalizationId != hospitalization.Id)
            throw new ArgumentException("Talimat bu yatışa ait değil.", nameof(order));
        if (!hospitalization.IsActive)
            return Result.Failure("Hospitalizations.NotActive", "Taburcu edilmiş ya da iptal edilmiş yatışa doz kaydı girilemez.");
        if (!order.IsScheduledAt(scheduledAtUtc, null))
            return Result.Failure("Hospitalizations.MedicationDoseNotScheduled", "Bu saat talimatın planlı dozu değil.");
        return Result.Success();
    }

    private static HospitalizationMedicationDose New(
        HospitalizationMedicationOrder order,
        DateTime scheduledAtUtc,
        HospitalizationMedicationDoseStatus status,
        DateTime performedAtUtc,
        string? skipReason,
        string? note,
        Guid? administrationId,
        Guid userId,
        DateTime utcNow)
        => new()
        {
            TenantId = order.TenantId,
            ClinicId = order.ClinicId,
            HospitalizationId = order.HospitalizationId,
            OrderId = order.Id,
            ScheduledAtUtc = Utc(scheduledAtUtc),
            Status = status,
            PerformedAtUtc = performedAtUtc,
            PerformedByUserId = userId,
            SkipReason = skipReason,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            AdministrationId = administrationId,
            CreatedAtUtc = Utc(utcNow),
        };

    private static Result<HospitalizationMedicationDose> Invalid(string message)
        => Result<HospitalizationMedicationDose>.Failure("Hospitalizations.Validation", message);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
