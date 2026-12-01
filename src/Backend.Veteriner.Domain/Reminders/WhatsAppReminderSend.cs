using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Reminders;

/// <summary>WhatsApp hatırlatmasının konusu. Sayısal değerler stabildir.</summary>
public enum WhatsAppReminderTarget
{
    Appointment = 0,
    Vaccination = 1,
}

/// <summary>
/// Personelin kendi WhatsApp'ından gönderdiği hatırlatmanın kaydı (WHATSAPP_REMINDERS_API_CONTRACT.md): hatırlatma listesinde
/// "WhatsApp'tan gönder" ile hazır mesaj açıldığında yazılır; aynı kişiye iki kez gönderilmesin diye satırda kim ve ne zaman gösterilir.
/// Sistem mesajı göndermez ve teslim durumu bilmez. Gönderenin adı kayıt anındaki görünen addır (kullanıcı sonradan silinse de kalır).
/// </summary>
public sealed class WhatsAppReminderSend : ITenantOwned
{
    public const int MaxSentByNameLength = 200;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ClientId { get; private set; }
    public WhatsAppReminderTarget TargetType { get; private set; }

    /// <summary>Randevu ya da aşı kaydının kimliği.</summary>
    public Guid TargetId { get; private set; }

    public Guid? SentByUserId { get; private set; }
    public string SentByName { get; private set; } = default!;
    public DateTime SentAtUtc { get; private set; }

    private WhatsAppReminderSend() { }

    public WhatsAppReminderSend(
        Guid tenantId, Guid clinicId, Guid clientId, WhatsAppReminderTarget targetType, Guid targetId, Guid? sentByUserId, string sentByName,
        DateTime sentAtUtc)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty || clientId == Guid.Empty || targetId == Guid.Empty)
            throw new ArgumentException("Kiracı, klinik, müşteri ve hedef kimliği zorunludur.");

        TenantId = tenantId;
        ClinicId = clinicId;
        ClientId = clientId;
        TargetType = targetType;
        TargetId = targetId;
        SentByUserId = sentByUserId;
        var name = string.IsNullOrWhiteSpace(sentByName) ? "Personel" : sentByName.Trim();
        SentByName = name.Length > MaxSentByNameLength ? name[..MaxSentByNameLength] : name;
        SentAtUtc = sentAtUtc;
    }
}
