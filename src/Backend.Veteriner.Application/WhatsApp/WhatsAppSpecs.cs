using Ardalis.Specification;
using Backend.Veteriner.Domain.WhatsApp;

namespace Backend.Veteriner.Application.WhatsApp;

public sealed class WhatsAppConnectionByClinicSpec : Specification<WhatsAppConnection>
{
    public WhatsAppConnectionByClinicSpec(Guid tenantId, Guid clinicId, bool tracked = false)
    {
        if (!tracked)
            Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.ClinicId == clinicId);
    }
}

/// <summary>Webhook adresindeki anahtarla bağlantı (kiracılar arası; çağıran sistem kapsamındadır).</summary>
public sealed class WhatsAppConnectionByWebhookKeySpec : Specification<WhatsAppConnection>
{
    public WhatsAppConnectionByWebhookKeySpec(string webhookKey)
    {
        Query.Where(c => c.WebhookKey == webhookKey);
    }
}

/// <summary>Son 24 saatte Meta'nın kabul ettiği iletilerin alıcıları (günlük farklı kişi sınırı).</summary>
public sealed class WhatsAppRecipientsSinceSpec : Specification<WhatsAppMessage, string>
{
    public WhatsAppRecipientsSinceSpec(Guid tenantId, Guid clinicId, DateTime sinceUtc)
    {
        Query.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.ClinicId == clinicId && m.AcceptedAtUtc != null && m.AcceptedAtUtc >= sinceUtc);
        Query.Select(m => m.RecipientPhone);
    }
}

/// <summary>Sınır penceresindeki en eski kabul (sınır dolunca ertelemenin bitişi).</summary>
public sealed class WhatsAppOldestAcceptedSinceSpec : Specification<WhatsAppMessage, DateTime?>
{
    public WhatsAppOldestAcceptedSinceSpec(Guid tenantId, Guid clinicId, DateTime sinceUtc)
    {
        Query.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.ClinicId == clinicId && m.AcceptedAtUtc != null && m.AcceptedAtUtc >= sinceUtc)
            .OrderBy(m => m.AcceptedAtUtc);
        Query.Select(m => m.AcceptedAtUtc);
    }
}

public sealed class WhatsAppMessageByProviderIdSpec : Specification<WhatsAppMessage>
{
    public WhatsAppMessageByProviderIdSpec(Guid tenantId, string providerMessageId)
    {
        Query.Where(m => m.TenantId == tenantId && m.ProviderMessageId == providerMessageId);
    }
}

/// <summary>Gönderim geçmişi (en yeni önce); <paramref name="status"/> verilirse yalnız o durum.</summary>
public sealed class WhatsAppMessagesPageSpec : Specification<WhatsAppMessage>
{
    public WhatsAppMessagesPageSpec(Guid tenantId, Guid clinicId, WhatsAppMessageStatus? status, int skip, int take)
    {
        Query.AsNoTracking().Where(m => m.TenantId == tenantId && m.ClinicId == clinicId);
        if (status is { } s)
            Query.Where(m => m.Status == s);
        Query.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id).Skip(skip).Take(take);
    }
}

public sealed class WhatsAppMessagesCountSpec : Specification<WhatsAppMessage>
{
    public WhatsAppMessagesCountSpec(Guid tenantId, Guid clinicId, WhatsAppMessageStatus? status)
    {
        Query.AsNoTracking().Where(m => m.TenantId == tenantId && m.ClinicId == clinicId);
        if (status is { } s)
            Query.Where(m => m.Status == s);
    }
}
