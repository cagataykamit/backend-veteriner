using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.EDocuments.Connections;

/// <param name="ConnectionMethod"><c>Credentials</c>: klinik entegratörde ürettiği anahtarı girer.</param>
public sealed record EDocumentProviderOptionDto(string Provider, string ProviderName, bool Configured, string ConnectionMethod);

/// <summary>Klinik e-belge bağlantısı (E_DOCUMENTS_API_CONTRACT §3.1). Kimlik bilgisi hiçbir zaman dönmez.</summary>
public sealed record EDocumentConnectionDto(
    Guid ClinicId,
    string? Provider,
    string? ProviderName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] EDocumentEnvironment? Environment,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] EDocumentConnectionStatus Status,
    string? AccountId,
    string? AccountName,
    DateTime? ConnectedAtUtc,
    DateTime? LastVerifiedAtUtc,
    bool? LastVerificationOk,
    string? LastVerificationMessage,
    IReadOnlyList<EDocumentProviderOptionDto> AvailableProviders);

/// <summary>GET /clinics/{clinicId}/e-document-connection. <c>Clinics.Read</c>.</summary>
public sealed record GetEDocumentConnectionQuery(Guid ClinicId) : IRequest<Result<EDocumentConnectionDto>>;

/// <summary>
/// POST /clinics/{clinicId}/e-document-connection/credentials. <c>Clinics.Update</c>. API anahtarıyla bağlanan sağlayıcı;
/// <see cref="ApiKey"/> denetim kaydında maskelenir, günlüğe ve yanıta yazılmaz.
/// </summary>
public sealed record ConnectEDocumentWithCredentialsCommand(Guid ClinicId, string? Provider, string? ApiKey)
    : IRequest<Result<EDocumentConnectionDto>>, IAuditableRequest
{
    public const int MaxApiKeyLength = 500;

    public string AuditAction => "Clinic.EDocumentConnection.Connect";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

/// <summary>POST /clinics/{clinicId}/e-document-connection/verify. <c>Clinics.Update</c>.</summary>
public sealed record VerifyEDocumentConnectionCommand(Guid ClinicId)
    : IRequest<Result<EDocumentConnectionDto>>, IAuditableRequest
{
    public string AuditAction => "Clinic.EDocumentConnection.Verify";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

/// <summary>DELETE /clinics/{clinicId}/e-document-connection. <c>Clinics.Update</c>.</summary>
public sealed record DisconnectEDocumentConnectionCommand(Guid ClinicId) : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "Clinic.EDocumentConnection.Disconnect";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}
