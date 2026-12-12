using System.Globalization;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Domain.AppointmentRequests;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.DataExports;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.OwnerPortal;

namespace Backend.Veteriner.Application.Notifications;

/// <summary>Kiracıda izni olan ve kliniğe erişen (atanmış ya da kiracı geneli rol) kullanıcılar.</summary>
public interface IUserNotificationRecipientReader
{
    Task<IReadOnlyList<Guid>> ListAsync(
        Guid tenantId,
        Guid clinicId,
        string permissionCode,
        IReadOnlyCollection<string> tenantWideClaimNames,
        CancellationToken ct);
}

/// <summary>Olay → kullanıcı bildirimi (APPT-015, UX-008). Kayıtlar izlenir; kaydı çağıran iş kaydıyla birlikte yapar.</summary>
public interface IUserNotificationPublisher
{
    /// <summary>Yeni talep: kliniğin talep kuyruğu yetkisi olan kullanıcılarına.</summary>
    Task AppointmentRequestCreatedAsync(AppointmentRequest request, CancellationToken ct);

    /// <summary>Sahip talebi iptal etti: kuyruk yetkisi olanlara.</summary>
    Task AppointmentRequestCancelledAsync(AppointmentRequest request, CancellationToken ct);

    /// <summary>Kişiye atanan iş: randevu hekime atandı; işlemi yapan hekimin kendisiyse bildirim yok.</summary>
    Task AppointmentAssignedAsync(
        Guid tenantId,
        Guid clinicId,
        Guid appointmentId,
        Guid veterinarianUserId,
        DateTime startUtc,
        Guid? actorUserId,
        CancellationToken ct);

    /// <summary>Portaldan KVKK veri talebi geldi (PORTAL-007/009): kliniğe erişen portal yönetim yetkisi olanlara.</summary>
    Task PortalDataRequestCreatedAsync(OwnerDataRequest request, string clientName, CancellationToken ct);

    /// <summary>Sahip randevuyu hatırlatma bağlantısından iptal etti (TIER-019): kliniğe erişen randevu iptal yetkisi olanlara.</summary>
    Task AppointmentCancelledByOwnerAsync(Appointment appointment, string petName, CancellationToken ct);

    /// <summary>Sahip bekleme listesi teklifini kabul etti, randevu oluştu (TIER-018): kliniğe erişen randevu oluşturma yetkililere.</summary>
    Task WaitlistOfferAcceptedAsync(Appointment appointment, string petName, CancellationToken ct);

    /// <summary>Tüm veri dışa aktarma işi hazır ya da başarısız sonlandı: yalnız talep edene.</summary>
    Task DataExportFinishedAsync(DataExportJob job, CancellationToken ct);

    /// <summary>Gün sonu e-belge özeti (ADR-036 AK-4 hatırlatma): kliniğe erişen belge kesme izni olanlara.</summary>
    Task EDocumentsDailySummaryAsync(Guid tenantId, Guid clinicId, int issued, int failed, int undocumented, CancellationToken ct);

    /// <summary>Otomatik e-belge kalıcı bir sağlayıcı sorunuyla durdu: kliniğe erişen ve klinik ayarını değiştirebilenlere (sürdürebilenler).</summary>
    Task EDocumentsAutoIssuePausedAsync(Guid tenantId, Guid clinicId, string reason, CancellationToken ct);

    /// <summary>Belgesi kesilmiş ücretin ödemesi iptal edildi: belge iptal yetkisi olanlara, belge başına bir bildirim.</summary>
    Task EDocumentPaymentVoidedAsync(Guid tenantId, Guid clinicId, Guid documentId, string? documentNumber, CancellationToken ct);

    /// <summary>Ticari e-Fatura alıcı tarafından reddedildi: kliniğe erişen belge kesme izni olanlara.</summary>
    Task EDocumentRejectedByBuyerAsync(Guid tenantId, Guid clinicId, Guid documentId, string? documentNumber, string? reason, CancellationToken ct);

    /// <summary>Kliniğin AI kredisi %80'e ulaştı ya da bitti (ADR-044 madde 7): kliniğe erişen ve klinik ayarını değiştirebilenlere.</summary>
    Task AiQuotaWarningAsync(Guid tenantId, Guid clinicId, bool exhausted, DateTime resetsAtUtc, CancellationToken ct);
}

public sealed class UserNotificationPublisher : IUserNotificationPublisher
{
    public const string AppointmentRequestTarget = "AppointmentRequest";
    public const string AppointmentTarget = "Appointment";
    public const string PortalDataRequestTarget = "PortalDataRequest";
    public const string DataExportTarget = "DataExport";
    public const string EDocumentsTarget = "EDocuments";
    public const string EDocumentSettingsTarget = "EDocumentSettings";
    public const string EDocumentTarget = "EDocument";
    public const string AiUsageTarget = "AiUsage";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IUserNotificationRecipientReader _recipients;
    private readonly IRepository<UserNotification> _notifications;
    private readonly TimeProvider _timeProvider;

    public UserNotificationPublisher(
        IUserNotificationRecipientReader recipients,
        IRepository<UserNotification> notifications,
        TimeProvider timeProvider)
    {
        _recipients = recipients;
        _notifications = notifications;
        _timeProvider = timeProvider;
    }

    public Task AppointmentRequestCreatedAsync(AppointmentRequest request, CancellationToken ct)
        => ToQueueManagersAsync(
            request,
            UserNotificationType.AppointmentRequestCreated,
            $"Yeni randevu talebi: {request.ContactName}",
            ct);

    public Task AppointmentRequestCancelledAsync(AppointmentRequest request, CancellationToken ct)
        => ToQueueManagersAsync(
            request,
            UserNotificationType.AppointmentRequestCancelled,
            $"Randevu talebi iptal edildi: {request.ContactName}",
            ct);

    public async Task AppointmentAssignedAsync(
        Guid tenantId,
        Guid clinicId,
        Guid appointmentId,
        Guid veterinarianUserId,
        DateTime startUtc,
        Guid? actorUserId,
        CancellationToken ct)
    {
        if (veterinarianUserId == actorUserId)
            return;

        await _notifications.AddAsync(UserNotification.Create(
            tenantId,
            clinicId,
            veterinarianUserId,
            UserNotificationType.AppointmentAssigned,
            "Size randevu atandı",
            FormatLocal(startUtc),
            AppointmentTarget,
            appointmentId,
            _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    public async Task PortalDataRequestCreatedAsync(OwnerDataRequest request, string clientName, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(
            request.TenantId,
            request.ClinicId,
            PermissionCatalog.OwnerPortal.Manage,
            TenantWideClaimNames.All,
            ct);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                request.TenantId,
                request.ClinicId,
                userId,
                UserNotificationType.PortalDataRequestCreated,
                $"Yeni KVKK veri talebi: {clientName}",
                $"{OwnerPortal.OwnerPortalEmails.DataRequestTypeLabel(request.Type)} · son yanıt {FormatLocal(request.DueAtUtc)}",
                PortalDataRequestTarget,
                request.Id,
                utcNow), ct);
        }
    }

    public async Task AppointmentCancelledByOwnerAsync(Appointment appointment, string petName, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(
            appointment.TenantId,
            appointment.ClinicId,
            PermissionCatalog.Appointments.Cancel,
            TenantWideClaimNames.All,
            ct);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                appointment.TenantId,
                appointment.ClinicId,
                userId,
                UserNotificationType.AppointmentCancelledByOwner,
                $"Sahip randevuyu iptal etti: {petName}",
                $"{FormatLocal(appointment.ScheduledAtUtc)} · e-postadaki bağlantıdan",
                AppointmentTarget,
                appointment.Id,
                utcNow), ct);
        }
    }

    public async Task WaitlistOfferAcceptedAsync(Appointment appointment, string petName, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(
            appointment.TenantId,
            appointment.ClinicId,
            PermissionCatalog.Appointments.Create,
            TenantWideClaimNames.All,
            ct);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                appointment.TenantId,
                appointment.ClinicId,
                userId,
                UserNotificationType.WaitlistOfferAccepted,
                $"Bekleme listesinden randevu: {petName}",
                $"{FormatLocal(appointment.ScheduledAtUtc)} · sahip teklifi kabul etti",
                AppointmentTarget,
                appointment.Id,
                utcNow), ct);
        }
    }

    public async Task DataExportFinishedAsync(DataExportJob job, CancellationToken ct)
    {
        var ready = job.Status == DataExportJobStatus.Ready;
        if (!ready && job.Status != DataExportJobStatus.Failed)
            return;

        await _notifications.AddAsync(UserNotification.Create(
            job.TenantId,
            null,
            job.RequestedByUserId,
            ready ? UserNotificationType.DataExportReady : UserNotificationType.DataExportFailed,
            ready ? "Veri dışa aktarma paketi hazır" : "Veri dışa aktarma paketi hazırlanamadı",
            ready && job.ExpiresAtUtc is { } expires
                ? $"Ayarlar › Verimi dışa aktar sayfasından indirin · son gün {FormatLocal(expires)}"
                : "Yeniden deneyebilirsiniz; sorun sürerse destekle iletişime geçin.",
            DataExportTarget,
            job.Id,
            _timeProvider.GetUtcNow().UtcDateTime), ct);
    }

    public async Task EDocumentsDailySummaryAsync(Guid tenantId, Guid clinicId, int issued, int failed, int undocumented, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(tenantId, clinicId, PermissionCatalog.EDocuments.Issue, TenantWideClaimNames.All, ct);
        var parts = new List<string>();
        if (issued > 0)
            parts.Add($"{issued} belge otomatik kesildi");
        if (failed > 0)
            parts.Add($"{failed} belge kesilemedi");
        if (undocumented > 0)
            parts.Add($"{undocumented} ödenmiş ücretin belgesi yok");
        var body = string.Join(" · ", parts);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await SupersedeEDocumentsDailySummariesAsync(tenantId, clinicId, userId, utcNow, ct);
            await _notifications.AddAsync(UserNotification.Create(
                tenantId,
                clinicId,
                userId,
                UserNotificationType.EDocumentsDailySummary,
                failed > 0 || undocumented > 0 ? "Belgesi kesilmemiş ücretler var" : "Gün sonu e-belge özeti",
                body,
                EDocumentsTarget,
                clinicId,
                utcNow), ct);
        }
    }

    /// <summary>
    /// Gün sonu özeti aynı sayfayı gösteren günlük bir durum özetidir: yenisi gelince aynı kliniğin okunmamış eski özetleri
    /// okundu sayılır, zil her gün birikmez (2026-12-12 kullanıcı kararı).
    /// </summary>
    private async Task SupersedeEDocumentsDailySummariesAsync(Guid tenantId, Guid clinicId, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        var unread = await _notifications.ListAsync(
            new UserNotificationsSpec(tenantId, userId, UserNotificationType.EDocumentsDailySummary, unreadOnly: true), ct);
        foreach (var row in unread.Where(n => n.ClinicId == clinicId))
            row.MarkRead(utcNow);
    }

    public async Task EDocumentsAutoIssuePausedAsync(Guid tenantId, Guid clinicId, string reason, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(tenantId, clinicId, PermissionCatalog.Clinics.Update, TenantWideClaimNames.All, ct);
        var body = $"{reason} Sorunu giderip Ayarlar › e-Belge'de otomatik kesmeyi sürdürün.";
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                tenantId,
                clinicId,
                userId,
                UserNotificationType.EDocumentsAutoIssuePaused,
                "Otomatik e-belge durduruldu",
                body.Length > UserNotification.BodyMaxLength ? body[..UserNotification.BodyMaxLength] : body,
                EDocumentSettingsTarget,
                clinicId,
                utcNow), ct);
        }
    }

    public async Task EDocumentPaymentVoidedAsync(Guid tenantId, Guid clinicId, Guid documentId, string? documentNumber, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(tenantId, clinicId, PermissionCatalog.EDocuments.Cancel, TenantWideClaimNames.All, ct);
        var label = string.IsNullOrWhiteSpace(documentNumber) ? "Belgenin" : $"{documentNumber} numaralı belgenin";
        var body = $"{label} kapsadığı ödeme iptal edildi; belge iptal edilmedi. Tahsilat gerçekten geri verildiyse belgeyi iptal edin.";
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                tenantId,
                clinicId,
                userId,
                UserNotificationType.EDocumentPaymentVoided,
                "Ödemesi iptal edilen e-belge",
                body,
                EDocumentTarget,
                documentId,
                utcNow), ct);
        }
    }

    public async Task EDocumentRejectedByBuyerAsync(
        Guid tenantId, Guid clinicId, Guid documentId, string? documentNumber, string? reason, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(tenantId, clinicId, PermissionCatalog.EDocuments.Issue, TenantWideClaimNames.All, ct);
        var label = string.IsNullOrWhiteSpace(documentNumber) ? "e-Fatura" : $"{documentNumber} numaralı e-Fatura";
        var body = $"{label} alıcı tarafından reddedildi{(string.IsNullOrWhiteSpace(reason) ? "" : $": {reason.Trim()}")}. "
                   + "Ücretler yeniden belgelenebilir; düzeltip yeni belge kesin.";
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                tenantId,
                clinicId,
                userId,
                UserNotificationType.EDocumentRejectedByBuyer,
                "Alıcı e-Faturayı reddetti",
                body.Length > UserNotification.BodyMaxLength ? body[..UserNotification.BodyMaxLength] : body,
                EDocumentTarget,
                documentId,
                utcNow), ct);
        }
    }

    public async Task AiQuotaWarningAsync(Guid tenantId, Guid clinicId, bool exhausted, DateTime resetsAtUtc, CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(tenantId, clinicId, PermissionCatalog.Clinics.Update, TenantWideClaimNames.All, ct);
        var resetsOn = OperationDayBounds.ToLocal(resetsAtUtc).ToString("d MMMM", Turkish);
        var (type, title, body) = exhausted
            ? (UserNotificationType.AiQuotaExhausted,
                "Yapay zekâ kredisi bitti",
                $"Yapay zekâ özellikleri kredi {resetsOn} tarihinde yenilenene kadar kullanılamaz. Klinik işleri etkilenmez.")
            : (UserNotificationType.AiQuotaNearlyUsed,
                "Yapay zekâ kredisinin %80'i kullanıldı",
                $"Bu ayın kredisi {resetsOn} tarihinde yenilenir. Kredi bitince yalnız yapay zekâ özellikleri durur.");
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                tenantId, clinicId, userId, type, title, body, AiUsageTarget, clinicId, utcNow), ct);
        }
    }

    private async Task ToQueueManagersAsync(
        AppointmentRequest request,
        UserNotificationType type,
        string title,
        CancellationToken ct)
    {
        var userIds = await _recipients.ListAsync(
            request.TenantId,
            request.ClinicId,
            PermissionCatalog.AppointmentRequests.Manage,
            TenantWideClaimNames.All,
            ct);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var body = $"{request.ReasonName} · {FormatLocal(request.RequestedStartUtc)}";

        foreach (var userId in userIds)
        {
            await _notifications.AddAsync(UserNotification.Create(
                request.TenantId, request.ClinicId, userId, type, title, body, AppointmentRequestTarget, request.Id, utcNow), ct);
        }
    }

    private static string FormatLocal(DateTime utc) => OperationDayBounds.ToLocal(utc).ToString("d MMMM yyyy HH:mm", Turkish);
}
