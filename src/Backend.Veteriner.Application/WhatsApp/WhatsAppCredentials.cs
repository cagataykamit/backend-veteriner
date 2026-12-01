using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.WhatsApp;

namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>
/// Bir bağlantının Meta kimlik bilgilerini veren kaynak (ADR-057 K2): belirtecin nasıl alındığı (<see cref="WhatsAppConnectionMethod"/>)
/// yalnız burada bilinir; gönderim, sınama ve webhook kodu yalnız bu arayüzü kullanır. Bugün <see cref="ClinicOwnedTokenCredentialSource"/>
/// (klinik kendi Meta hesabında ürettiği kalıcı belirteci girer); Vetinity Tech Provider olunca Embedded Signup kaynağı eklenir
/// (belirteç iş belirteci, webhook imzası Vetinity uygulamasının gizli anahtarı).
/// </summary>
public interface IWhatsAppCredentialSource
{
    WhatsAppConnectionMethod Method { get; }

    /// <summary>Gönderim belirteci; çözülemezse <c>null</c> (bağlantı yeniden kurulmalı).</summary>
    string? AccessToken(WhatsAppConnection connection);

    /// <summary>Webhook imzasını doğrulayan uygulama gizli anahtarı; yoksa <c>null</c> (webhook kabul edilmez).</summary>
    string? WebhookSecret(WhatsAppConnection connection);
}

/// <summary>Bağlantının yöntemine göre kaynağı seçer.</summary>
public sealed class WhatsAppCredentials
{
    private readonly IReadOnlyList<IWhatsAppCredentialSource> _sources;

    public WhatsAppCredentials(IEnumerable<IWhatsAppCredentialSource> sources) => _sources = sources.ToList();

    public string? AccessToken(WhatsAppConnection connection) => Source(connection)?.AccessToken(connection);

    public string? WebhookSecret(WhatsAppConnection connection) => Source(connection)?.WebhookSecret(connection);

    private IWhatsAppCredentialSource? Source(WhatsAppConnection connection)
        => _sources.FirstOrDefault(s => s.Method == connection.Method);
}

/// <summary>Kliniğin girdiği kalıcı belirteç ve uygulama gizli anahtarı (Data Protection ile şifreli, bağlantıda).</summary>
public sealed class ClinicOwnedTokenCredentialSource : IWhatsAppCredentialSource
{
    public const string AccessTokenPurpose = "WhatsApp.AccessToken.v1";
    public const string AppSecretPurpose = "WhatsApp.AppSecret.v1";

    private readonly ISecretProtector _protector;

    public ClinicOwnedTokenCredentialSource(ISecretProtector protector) => _protector = protector;

    public WhatsAppConnectionMethod Method => WhatsAppConnectionMethod.ClinicOwnedToken;

    public string? AccessToken(WhatsAppConnection connection)
        => connection.ProtectedAccessToken is { } value ? _protector.Unprotect(AccessTokenPurpose, value) : null;

    public string? WebhookSecret(WhatsAppConnection connection)
        => connection.ProtectedAppSecret is { } value ? _protector.Unprotect(AppSecretPurpose, value) : null;

    public string ProtectAccessToken(string token) => _protector.Protect(AccessTokenPurpose, token);

    public string ProtectAppSecret(string secret) => _protector.Protect(AppSecretPurpose, secret);
}
