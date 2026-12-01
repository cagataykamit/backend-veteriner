namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>WhatsApp Cloud API sunucu ayarları (<c>WhatsApp</c> bölümü). Gizli değer yoktur: belirteç kliniğe aittir, bağlantıda şifreli.</summary>
public sealed class WhatsAppOptions
{
    public const string SectionName = "WhatsApp";

    public string GraphBaseUrl { get; set; } = "https://graph.facebook.com";

    /// <summary>Graph API sürümü; Meta eski sürümleri yaklaşık iki yıl sonra kaldırır, yükseltilmesi gerekir.</summary>
    public string GraphApiVersion { get; set; } = "v23.0";

    public int TimeoutSeconds { get; set; } = 20;

    /// <summary>API'nin dışarıdan erişilen adresi (ör. https://api.vetinity.com); webhook adresi bundan kurulur. Boşsa panel adresi gösteremez.</summary>
    public string? WebhookBaseUrl { get; set; }

    public WhatsAppProcessorOptions Processor { get; set; } = new();

    public string? WebhookUrl(string webhookKey)
        => string.IsNullOrWhiteSpace(WebhookBaseUrl) ? null : $"{WebhookBaseUrl.TrimEnd('/')}/api/whatsapp/webhooks/{webhookKey}";
}

public sealed class WhatsAppProcessorOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 60;
    public int BatchSize { get; set; } = 100;

    /// <summary>"Gönderiliyor"da bu süreden uzun kalan ileti başarısız sayılır (yeniden gönderilmez).</summary>
    public int StuckSendingMinutes { get; set; } = 15;
}
