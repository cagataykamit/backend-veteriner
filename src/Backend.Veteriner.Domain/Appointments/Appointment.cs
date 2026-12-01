using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Appointments;

/// <summary>
/// Klinik ve hayvana bağlı randevu kaydı.
/// </summary>
public sealed class Appointment : AggregateRoot, IClinicScoped, ITenantOwned, IChangeTracked
{
    public const int MinDurationMinutes = 5;
    public const int MaxDurationMinutes = 240;
    public const int DefaultDurationMinutes = 30;
    public const int MaxNotesLength = 2000;
    public const int MinNoShowRevertReasonLength = 5;
    public const int MaxNoShowReasonLength = 500;

    /// <summary>Sahip hatırlatma bağlantısıyla iptal ettiğinde iptal nedeni (TIER-019).</summary>
    public const string OwnerLinkCancellationReason = "sahip e-postadan iptal etti";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid PetId { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public DateTime ScheduledAtUtc { get; private set; }
    /// <summary>Randevu süresi (dakika). Kalıcı alan; bitiş <see cref="ScheduledEndUtc"/> ile türetilir.</summary>
    public int DurationMinutes { get; private set; }
    public AppointmentType AppointmentType { get; private set; }
    public AppointmentStatus Status { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>Randevu nedeni (ADR-042 K2); isteğe bağlı. Süre nedenden önerilir; randevuda kalıcı olan <see cref="DurationMinutes"/>'dır.</summary>
    public Guid? ReasonId { get; private set; }

    /// <summary>Randevunun hekimi (ADR-042 K3); isteğe bağlı. Hekim bazlı çakışma ve müsaitlik bu alana göre hesaplanır.</summary>
    public Guid? VeterinarianUserId { get; private set; }

    /// <summary>Randevunun odası (ADR-053 K3); isteğe bağlı. Kaynağın türü ve kapasitesi uygulama katmanında denetlenir.</summary>
    public Guid? RoomResourceId { get; private set; }

    /// <summary>Randevunun cihazı (ADR-053 K3); isteğe bağlı.</summary>
    public Guid? EquipmentResourceId { get; private set; }

    /// <summary>Oda ve cihaz birlikte (çakışma kuralı ve okuma tek değerle taşır).</summary>
    public AppointmentResourceIds Resources => new(RoomResourceId, EquipmentResourceId);

    /// <summary>
    /// Sahip hatırlatma bağlantısıyla geleceğini onayladı (TIER-019). Durumu değiştirmez; randevu saati değişince temizlenir
    /// (onay eski saat içindir).
    /// </summary>
    public DateTime? OwnerConfirmedAtUtc { get; private set; }

    /// <summary>
    /// Kaydı oluşturan içe aktarma partisi (ADR-048 T5); günlük girişte boştur. Partinin hatırlatmaları serbest bırakılana
    /// kadar randevu hatırlatma adaylarından dışlanır (ADR-019 K3).
    /// </summary>
    public Guid? ImportBatchId { get; private set; }

    /// <summary>
    /// Yetkili kullanıcının gerekçeyle aştığı planlama kuralları (süreç denetimi bulgu 5/52); takvimde işaretli görünür. Yalnız
    /// <see cref="ApplyScheduleOverride"/> ile değişir; randevu kurallara uyan bir saate taşınınca temizlenir.
    /// </summary>
    public AppointmentRuleOverrides OverriddenRules { get; private set; }

    /// <summary>Aşma gerekçesi; yalnız <see cref="OverriddenRules"/> boş değilken dolu.</summary>
    public string? OverrideReason { get; private set; }

    public Guid? OverriddenByUserId { get; private set; }
    public DateTime? OverriddenAtUtc { get; private set; }

    public const int OverrideReasonMinLength = 5;
    public const int OverrideReasonMaxLength = 500;

    /// <summary>
    /// Başarılı domain mutasyon sayacı; optimistic concurrency token.
    /// Yeni kayıt 0 ile başlar; ilk başarılı mutasyon 1 üretir.
    /// </summary>
    public long MutationSequence { get; private set; }

    /// <summary>UTC bitiş zamanı; <see cref="ScheduledAtUtc"/> + <see cref="DurationMinutes"/>.</summary>
    public DateTime ScheduledEndUtc => ScheduledAtUtc.AddMinutes(DurationMinutes);

    private Appointment() { }

    public static bool IsValidDurationMinutes(int value)
        => value >= MinDurationMinutes && value <= MaxDurationMinutes;

    /// <summary>
    /// Planlama denetiminin sonucunu yazar: aşılan kural yoksa iz temizlenir; varsa gerekçe zorunludur. Aynı kurallar aynı
    /// gerekçeyle yeniden yazılırsa kim/ne zaman değişmez (düzenlemede taşınan aşma).
    /// </summary>
    public Result ApplyScheduleOverride(AppointmentRuleOverrides rules, string? reason, Guid? userId, DateTime utcNow)
    {
        if (rules == AppointmentRuleOverrides.None)
        {
            OverriddenRules = AppointmentRuleOverrides.None;
            OverrideReason = null;
            OverriddenByUserId = null;
            OverriddenAtUtc = null;
            return Result.Success();
        }

        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < OverrideReasonMinLength || text.Length > OverrideReasonMaxLength)
        {
            return Result.Failure(
                "Appointments.Validation",
                $"Kuralı aşma gerekçesi {OverrideReasonMinLength}-{OverrideReasonMaxLength} karakter olmalıdır.");
        }

        if (OverriddenRules == rules && OverrideReason == text)
            return Result.Success();

        OverriddenRules = rules;
        OverrideReason = text;
        OverriddenByUserId = userId;
        OverriddenAtUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        return Result.Success();
    }

    /// <summary>Yeni randevu; <paramref name="initialStatus"/> verilmezse <see cref="AppointmentStatus.Scheduled"/>.</summary>
    public Appointment(
        Guid tenantId,
        Guid clinicId,
        Guid petId,
        DateTime scheduledAtUtc,
        int durationMinutes = DefaultDurationMinutes,
        AppointmentType appointmentType = AppointmentType.Other,
        AppointmentStatus? initialStatus = null,
        string? notes = null,
        Guid? reasonId = null,
        Guid? veterinarianUserId = null,
        AppointmentResourceIds resources = default)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (petId == Guid.Empty)
            throw new ArgumentException("PetId geçersiz.", nameof(petId));
        if (!IsValidDurationMinutes(durationMinutes))
            throw new ArgumentOutOfRangeException(nameof(durationMinutes), "Randevu süresi 5-240 dakika arasında olmalıdır.");
        if (!Enum.IsDefined(appointmentType))
            throw new ArgumentOutOfRangeException(nameof(appointmentType));
        if (reasonId == Guid.Empty)
            throw new ArgumentException("ReasonId geçersiz.", nameof(reasonId));
        if (veterinarianUserId == Guid.Empty)
            throw new ArgumentException("VeterinarianUserId geçersiz.", nameof(veterinarianUserId));
        if (!resources.IsValid)
            throw new ArgumentException("Kaynak kimliği geçersiz.", nameof(resources));

        var status = initialStatus ?? AppointmentStatus.Scheduled;
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(initialStatus));

        TenantId = tenantId;
        ClinicId = clinicId;
        PetId = petId;
        ScheduledAtUtc = NormalizeUtc(scheduledAtUtc);
        DurationMinutes = durationMinutes;
        AppointmentType = appointmentType;
        Status = status;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ReasonId = reasonId;
        VeterinarianUserId = veterinarianUserId;
        RoomResourceId = resources.RoomResourceId;
        EquipmentResourceId = resources.EquipmentResourceId;
    }

    /// <summary>
    /// Eski programdan gelen gelecek randevu (ADR-048 T5): planlı durumda, partinin kliniğinde. Saat çakışması ve çalışma
    /// saati içe aktarmada engel değildir (eski program zaten planlamıştı); bu kurallar oluşturma komutundadır, burada değil.
    /// </summary>
    public static Appointment CreateImported(
        Guid tenantId,
        Guid clinicId,
        Guid petId,
        DateTime scheduledAtUtc,
        int durationMinutes,
        AppointmentType appointmentType,
        string? notes,
        Guid? reasonId,
        Guid? veterinarianUserId,
        Guid importBatchId)
    {
        if (importBatchId == Guid.Empty)
            throw new ArgumentException("ImportBatchId geçersiz.", nameof(importBatchId));

        return new Appointment(
            tenantId, clinicId, petId, scheduledAtUtc, durationMinutes, appointmentType, AppointmentStatus.Scheduled, notes,
            reasonId, veterinarianUserId)
        {
            ImportBatchId = importBatchId,
        };
    }

    /// <summary>Başarılı domain mutasyonundan sonra tam bir kez çağrılır.</summary>
    public long AdvanceMutationSequence()
    {
        checked
        {
            MutationSequence++;
        }

        return MutationSequence;
    }

    /// <summary>Yalnızca <see cref="AppointmentStatus.Scheduled"/> iken iptal.</summary>
    public Result Cancel(string? cancellationReason = null)
    {
        if (Status != AppointmentStatus.Scheduled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca planlanmış randevu iptal edilebilir.");
        }

        Status = AppointmentStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(cancellationReason))
        {
            var line = $"{CancellationNotePrefix}{cancellationReason.Trim()}";
            Notes = string.IsNullOrWhiteSpace(Notes) ? line : $"{Notes}\n{line}";
        }

        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>İptalden sonra istemcinin "Geri al" gösterdiği süre (kullanıcı dostu denetim B2; kural tek yer).</summary>
    public static readonly TimeSpan CancellationUndoWindow = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Sunucunun geri almayı kabul ettiği son an: pencere + ağ payı. Bekleme listesi de boşalan saati ancak bu süre geçince
    /// kesinleşmiş sayar (otomatik teklif geri alınabilecek iptale gitmez).
    /// </summary>
    public static readonly TimeSpan CancellationUndoLimit = CancellationUndoWindow + TimeSpan.FromSeconds(5);

    private const string CancellationNotePrefix = "İptal: ";

    /// <summary>
    /// İptali kısa süre içinde geri alır (<c>Cancelled → Scheduled</c>). İptal anı <see cref="ChangedAtUtc"/>'dir: iptal edilen randevu
    /// başka bir işlemle değiştirilemez. İptalin eklediği "İptal: …" not satırı kaldırılır; iz denetim kaydındadır.
    /// </summary>
    public Result RevertCancellation(DateTime nowUtc)
    {
        if (Status != AppointmentStatus.Cancelled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca iptal edilmiş randevunun iptali geri alınabilir.");
        }

        if (NormalizeUtc(nowUtc) > NormalizeUtc(ChangedAtUtc) + CancellationUndoLimit)
        {
            return Result.Failure(
                "Appointments.CancellationUndoExpired",
                "Geri alma süresi doldu. Randevuyu yeniden oluşturun.");
        }

        Status = AppointmentStatus.Scheduled;
        Notes = WithoutCancellationNote(Notes);
        AdvanceMutationSequence();
        return Result.Success();
    }

    private static string? WithoutCancellationNote(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
            return notes;

        if (notes.StartsWith(CancellationNotePrefix, StringComparison.Ordinal))
            return null;

        var at = notes.LastIndexOf("\n" + CancellationNotePrefix, StringComparison.Ordinal);
        return at < 0 ? notes : notes[..at];
    }

    /// <summary>Sahip bağlantıyla yanıt verebilir: randevu planlı ve saati gelmemiş (TIER-019; kural tek yer).</summary>
    public bool CanOwnerRespond(DateTime nowUtc) => CanOwnerRespond(Status, ScheduledAtUtc, nowUtc);

    /// <summary>Aynı kural, okuma projeksiyonları için (portal "takvime ekle", TIER-020).</summary>
    public static bool CanOwnerRespond(AppointmentStatus status, DateTime scheduledAtUtc, DateTime nowUtc)
        => status == AppointmentStatus.Scheduled && NormalizeUtc(scheduledAtUtc) > NormalizeUtc(nowUtc);

    /// <summary>Sahip geleceğini onayladı (TIER-019). Durum değişmez. Zaten onaylıysa değişiklik olmadan başarı (idempotent).</summary>
    public Result ConfirmByOwner(DateTime nowUtc)
    {
        if (!CanOwnerRespond(nowUtc))
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca saati gelmemiş planlanmış randevu onaylanabilir.");
        }

        if (OwnerConfirmedAtUtc is not null)
            return Result.Success();

        OwnerConfirmedAtUtc = NormalizeUtc(nowUtc);
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>
    /// Randevulu hasta gelmedi: yalnızca saati geçmiş <see cref="AppointmentStatus.Scheduled"/> randevu.
    /// Zaten <see cref="AppointmentStatus.NoShow"/> ise değişiklik olmadan başarı (idempotent).
    /// </summary>
    public Result MarkNoShow(DateTime nowUtc, string? reason = null)
    {
        if (Status == AppointmentStatus.NoShow)
            return Result.Success();

        if (Status != AppointmentStatus.Scheduled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca planlanmış randevu gelmedi olarak işaretlenebilir.");
        }

        if (ScheduledAtUtc > NormalizeUtc(nowUtc))
        {
            return Result.Failure(
                "Appointments.NoShowNotYetDue",
                "Randevu saati henüz gelmedi; gelecek randevu gelmedi olarak işaretlenemez.");
        }

        Status = AppointmentStatus.NoShow;
        AppendNote("Gelmedi", reason);
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>Gelmedi işaretini gerekçeyle geri alır (<c>NoShow → Scheduled</c>). Gerekçe zorunludur.</summary>
    public Result RevertNoShow(string? reason)
    {
        if (Status != AppointmentStatus.NoShow)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca gelmedi işaretli randevu geri alınabilir.");
        }

        var length = reason?.Trim().Length ?? 0;
        if (length < MinNoShowRevertReasonLength || length > MaxNoShowReasonLength)
        {
            return Result.Failure(
                "Appointments.Validation",
                $"Gerekçe {MinNoShowRevertReasonLength}-{MaxNoShowReasonLength} karakter olmalıdır.");
        }

        Status = AppointmentStatus.Scheduled;
        AppendNote("Gelmedi geri alındı", reason);
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>Hasta gelmedi işaretinden sonra geldi: işaret gerekçesiz kaldırılır; iz geliş (Visit) kaydıdır.</summary>
    public Result RevertNoShowOnArrival()
    {
        if (Status != AppointmentStatus.NoShow)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca gelmedi işaretli randevu için geçerlidir.");
        }

        Status = AppointmentStatus.Scheduled;
        AppendNote("Gelmedi kaldırıldı", "hasta geç geldi");
        AdvanceMutationSequence();
        return Result.Success();
    }

    private void AppendNote(string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var line = $"{label}: {text.Trim()}";
        Notes = string.IsNullOrWhiteSpace(Notes) ? line : $"{Notes}\n{line}";
    }

    /// <summary>Yalnızca <see cref="AppointmentStatus.Scheduled"/> iken tamamlandı.</summary>
    public Result Complete()
    {
        if (Status != AppointmentStatus.Scheduled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca planlanmış randevu tamamlanabilir.");
        }

        Status = AppointmentStatus.Completed;
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>Yalnızca <see cref="AppointmentStatus.Scheduled"/> iken yeni zaman (uygulama katmanı çakışma kontrolü yapar).</summary>
    public Result RescheduleTo(DateTime scheduledAtUtc)
    {
        if (Status != AppointmentStatus.Scheduled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca planlanmış randevu yeniden zamanlanabilir.");
        }

        SetScheduledAt(scheduledAtUtc);
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>
    /// Yalnızca <see cref="AppointmentStatus.Scheduled"/> durumunda randevu detaylarını günceller.
    /// </summary>
    public Result UpdateDetails(
        Guid clinicId,
        Guid petId,
        DateTime scheduledAtUtc,
        int durationMinutes,
        AppointmentType appointmentType,
        string? notes,
        Guid? reasonId = null,
        Guid? veterinarianUserId = null,
        AppointmentResourceIds resources = default)
    {
        if (Status != AppointmentStatus.Scheduled)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Yalnızca planlanmış randevu güncellenebilir.");
        }

        if (clinicId == Guid.Empty)
            return Result.Failure("Appointments.Validation", "ClinicId geçersiz.");
        if (petId == Guid.Empty)
            return Result.Failure("Appointments.Validation", "PetId geçersiz.");
        if (!IsValidDurationMinutes(durationMinutes))
            return Result.Failure(
                "Appointments.Validation",
                "Randevu süresi 5-240 dakika arasında olmalıdır.");
        if (!Enum.IsDefined(appointmentType))
            return Result.Failure("Appointments.Validation", "Randevu türü geçersiz.");
        if (reasonId == Guid.Empty)
            return Result.Failure("Appointments.Validation", "ReasonId geçersiz.");
        if (veterinarianUserId == Guid.Empty)
            return Result.Failure("Appointments.Validation", "VeterinarianUserId geçersiz.");
        if (!resources.IsValid)
            return Result.Failure("Appointments.Validation", "Kaynak kimliği geçersiz.");

        ClinicId = clinicId;
        PetId = petId;
        SetScheduledAt(scheduledAtUtc);
        DurationMinutes = durationMinutes;
        AppointmentType = appointmentType;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ReasonId = reasonId;
        VeterinarianUserId = veterinarianUserId;
        RoomResourceId = resources.RoomResourceId;
        EquipmentResourceId = resources.EquipmentResourceId;
        AdvanceMutationSequence();
        return Result.Success();
    }

    /// <summary>
    /// Update/Write akışında istenen durumun mevcut durumla aynı olup olmadığını
    /// scheduling/working-hours doğrulamalarından <em>önce</em> kontrol etmek için ön-kontrol.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>Enum tanımsızsa <c>Appointments.Validation</c>.</description></item>
    /// <item><description>İstenen durum mevcut durumdan farklıysa <c>Appointments.InvalidStatusTransition</c>:
    /// durum geçişleri yalnızca kendi izinli uçlarıyla (iptal, tamamlama, gelmedi) yapılır; Update/Create ile yapılamaz.</description></item>
    /// <item><description>Aksi halde başarı; gerçek mutasyon <see cref="ApplyWriteUpdate"/> içinde yapılır.</description></item>
    /// </list>
    /// </remarks>
    public Result EnsureCanApplyStatus(AppointmentStatus requestedStatus)
    {
        if (!Enum.IsDefined(requestedStatus))
            return Result.Failure("Appointments.Validation", "Randevu durumu geçersiz.");

        if (requestedStatus != Status)
        {
            return Result.Failure(
                "Appointments.InvalidStatusTransition",
                "Randevu durumu bu işlemle değiştirilemez; iptal, tamamlama ve gelmedi için ilgili uçları kullanın.");
        }

        return Result.Success();
    }

    /// <summary>
    /// Create/Update write sözleşmesi: durum + zaman/tür alanları.
    /// Durum değiştirilemez (yalnızca aynı durum kabul edilir); tamamlama, iptal ve gelmedi kendi uçlarıyla yapılır.
    /// Planlanmış olmayan kayıtta değişiklik yapılmadan başarı döner.
    /// </summary>
    public Result ApplyWriteUpdate(
        AppointmentStatus requestedStatus,
        Guid clinicId,
        Guid petId,
        DateTime scheduledAtUtc,
        int durationMinutes,
        AppointmentType appointmentType,
        string? notes,
        Guid? reasonId = null,
        Guid? veterinarianUserId = null,
        AppointmentResourceIds resources = default)
    {
        if (!Enum.IsDefined(requestedStatus))
            return Result.Failure("Appointments.Validation", "Randevu durumu geçersiz.");

        var statusGuard = EnsureCanApplyStatus(requestedStatus);
        if (!statusGuard.IsSuccess)
            return statusGuard;

        if (Status != AppointmentStatus.Scheduled)
            return Result.Success();

        return UpdateDetails(clinicId, petId, scheduledAtUtc, durationMinutes, appointmentType, notes, reasonId, veterinarianUserId, resources);
    }

    /// <summary>Saat değişirse sahibin onayı eski saat içindir ve kalkar.</summary>
    private void SetScheduledAt(DateTime scheduledAtUtc)
    {
        var normalized = NormalizeUtc(scheduledAtUtc);
        if (normalized != ScheduledAtUtc)
            OwnerConfirmedAtUtc = null;
        ScheduledAtUtc = normalized;
    }

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
