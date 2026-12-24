using Backend.Veteriner.Application.EDocuments.Providers;
using Backend.Veteriner.Domain.EDocuments;

namespace Backend.Veteriner.Application.EDocuments.Connections;

/// <summary>
/// Bağlantı yüzeyinin ortak parçaları: DTO üretimi ve bağlantı sınaması.
/// </summary>
public sealed class EDocumentConnectionService
{
    private readonly IEDocumentProviderResolver _providers;
    private readonly EDocumentProviderGateway _gateway;
    private readonly TimeProvider _timeProvider;

    public EDocumentConnectionService(
        IEDocumentProviderResolver providers,
        EDocumentProviderGateway gateway,
        TimeProvider timeProvider)
    {
        _providers = providers;
        _gateway = gateway;
        _timeProvider = timeProvider;
    }

    public async Task<EDocumentConnectionDto> ToDtoAsync(Guid clinicId, EDocumentConnection? connection, CancellationToken ct)
    {
        // Yalnız sunulan (yapılandırılmış ve açık) entegratörler listelenir; kapalı olan soluk da gösterilmez.
        var available = _providers.All
            .Where(p => p.IsConfigured)
            .Select(p => new EDocumentProviderOptionDto(p.ProviderCode, p.DisplayName, p.IsConfigured, "Credentials"))
            .ToList();

        if (connection is null || connection.Status == EDocumentConnectionStatus.NotConnected)
        {
            return new EDocumentConnectionDto(
                clinicId, connection?.ProviderCode, ProviderName(connection?.ProviderCode), null,
                EDocumentConnectionStatus.NotConnected, null, null, null, null, null, null, available);
        }

        return new EDocumentConnectionDto(
            clinicId,
            connection.ProviderCode,
            ProviderName(connection.ProviderCode),
            connection.Environment,
            connection.Status,
            connection.AccountId,
            connection.AccountName,
            connection.ConnectedAtUtc,
            connection.LastVerifiedAtUtc,
            connection.LastVerificationOk,
            connection.LastVerificationMessage,
            available);
    }

    /// <summary>Bağlantıyı sınar ve sonucu bağlantıya yazar (kayıt çağıranda).</summary>
    public async Task VerifyAsync(EDocumentConnection connection, CancellationToken ct)
    {
        var opened = _gateway.Open(connection);
        if (!opened.IsSuccess)
        {
            if (connection.Status == EDocumentConnectionStatus.Connected)
                connection.RecordVerification(false, opened.Error.Message, null, Now());
            return;
        }

        var session = opened.Value!;
        var result = await session.Provider.VerifyAsync(session.Account, ct);
        _gateway.Absorb(connection, result);
        if (!result.IsSuccess)
        {
            if (connection.Status == EDocumentConnectionStatus.Connected)
                connection.RecordVerification(false, result.Error!.Message, null, Now());
            return;
        }

        var check = result.Value!;
        var message = check.EDocumentsEnabled == false
            ? "Bağlantı çalışıyor; ancak hesapta e-belge kullanımı açık görünmüyor. Entegratör ekranından e-belgeyi etkinleştirin."
            : "Bağlantı çalışıyor.";
        connection.RecordVerification(true, message, check.AccountName, Now());
    }

    public string? ProviderName(string? providerCode)
        => providerCode is null ? null : _providers.Find(providerCode)?.DisplayName ?? providerCode;

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;
}
