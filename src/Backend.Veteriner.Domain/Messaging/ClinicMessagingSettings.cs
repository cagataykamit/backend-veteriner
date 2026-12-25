using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Messaging;

/// <summary>
/// Kliniğin mesajlaşma ayarı (ADR-060 K1). Kayıt yoksa mesajlaşma kapalı (<see cref="IsOpen"/>), mesai notu açıktır
/// (<see cref="ShowsAfterHoursNotice"/>). Kapatınca yazışmalar silinmez; iki taraf da eski yazışmayı okur.
/// </summary>
public sealed class ClinicMessagingSettings : ITenantOwned
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public bool IsEnabled { get; private set; }
    public bool AfterHoursNoticeEnabled { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedByUserId { get; private set; }

    private ClinicMessagingSettings() { }

    public static ClinicMessagingSettings Create(Guid tenantId, Guid clinicId, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));

        return new ClinicMessagingSettings { TenantId = tenantId, ClinicId = clinicId, CreatedAtUtc = utcNow };
    }

    public static bool IsOpen(ClinicMessagingSettings? settings) => settings?.IsEnabled == true;

    public static bool ShowsAfterHoursNotice(ClinicMessagingSettings? settings) => settings?.AfterHoursNoticeEnabled ?? true;

    public void Update(bool isEnabled, bool afterHoursNoticeEnabled, Guid userId, DateTime utcNow)
    {
        IsEnabled = isEnabled;
        AfterHoursNoticeEnabled = afterHoursNoticeEnabled;
        UpdatedAtUtc = utcNow;
        UpdatedByUserId = userId;
    }
}
