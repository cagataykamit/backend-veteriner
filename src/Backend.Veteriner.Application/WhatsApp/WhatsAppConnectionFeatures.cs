using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.WhatsApp;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.WhatsApp;

// ===== Sözleşme (WHATSAPP_API_CONTRACT.md §2–§4) =====

public sealed record WhatsAppConnectionDto(
    Guid ClinicId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppConnectionStatus Status,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppConnectionMethod Method,
    string? PhoneNumberId,
    string? BusinessAccountId,
    string? DisplayPhoneNumber,
    string? VerifiedName,
    string? QualityRating,
    int? DailyRecipientLimit,
    string? AccessTokenMasked,
    bool HasAppSecret,
    bool SendingEnabled,
    bool CanSendReminders,
    string OptInDeclarationText,
    string OptInDeclarationVersion,
    bool OptInDeclarationCurrent,
    DateTime? OptInDeclaredAtUtc,
    string? SendingBlockedReason,
    DateTime? SendingBlockedAtUtc,
    string AppointmentTemplateName,
    string VaccinationTemplateName,
    string TemplateLanguage,
    string? WebhookUrl,
    string? WebhookVerifyToken,
    DateTime? WebhookVerifiedAtUtc,
    DateTime? LastWebhookAtUtc,
    DateTime? ConnectedAtUtc,
    DateTime? LastVerifiedAtUtc,
    bool? LastVerificationOk,
    string? LastVerificationMessage,
    bool ClinicPhoneMissing);

public sealed record GetWhatsAppConnectionQuery(Guid ClinicId) : IRequest<Result<WhatsAppConnectionDto>>;

/// <summary>Kliniğin kendi Meta hesabındaki kimlik bilgileri (ADR-057 K1). Belirteç ve gizli anahtar yanıtta dönmez, denetimde maskelenir.</summary>
public sealed record ConnectWhatsAppCommand(
    Guid ClinicId, string? PhoneNumberId, string? BusinessAccountId, string? AccessToken, string? AppSecret)
    : IRequest<Result<WhatsAppConnectionDto>>, IAuditableRequest
{
    public const int MaxTokenLength = 1000;

    public string AuditAction => "Clinic.WhatsAppConnection.Connect";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

public sealed record VerifyWhatsAppConnectionCommand(Guid ClinicId) : IRequest<Result<WhatsAppConnectionDto>>;

public sealed record DisconnectWhatsAppCommand(Guid ClinicId) : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "Clinic.WhatsAppConnection.Disconnect";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

public sealed record UpdateWhatsAppSettingsCommand(
    Guid ClinicId,
    bool SendingEnabled,
    bool OptInDeclarationAccepted,
    string? AppointmentTemplateName,
    string? VaccinationTemplateName,
    string? TemplateLanguage)
    : IRequest<Result<WhatsAppConnectionDto>>, IAuditableRequest
{
    public string AuditAction => "Clinic.WhatsAppSettings.Update";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

// ===== Ortak parçalar =====

/// <summary>Bağlantı yüzeyinin ortak parçaları: erişim, DTO üretimi ve Meta ile sınama.</summary>
public sealed class WhatsAppConnectionService
{
    private readonly ClinicDefinitionAccess _access;
    private readonly IClientContext _clientContext;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IWhatsAppCloudApi _api;
    private readonly WhatsAppCredentials _credentials;
    private readonly WhatsAppOptions _options;
    private readonly TimeProvider _timeProvider;

    public WhatsAppConnectionService(
        ClinicDefinitionAccess access,
        IClientContext clientContext,
        IReadRepository<Clinic> clinics,
        IWhatsAppCloudApi api,
        WhatsAppCredentials credentials,
        IOptions<WhatsAppOptions> options,
        TimeProvider timeProvider)
    {
        _access = access;
        _clientContext = clientContext;
        _clinics = clinics;
        _api = api;
        _credentials = credentials;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    /// <summary>Okuma: klinik bu kiracıda ve kullanıcıya atanmış (izin uçta, <c>Clinics.Read</c>).</summary>
    public Task<Result<Guid>> ReadAccessAsync(Guid clinicId, CancellationToken ct) => _access.EnsureReadAccessAsync(clinicId, ct);

    /// <summary>Yazma: ek olarak <c>Clinics.Update</c>.</summary>
    public Task<Result<Guid>> WriteAccessAsync(Guid clinicId, CancellationToken ct) => _access.EnsureWriteAccessAsync(clinicId, ct);

    public Guid? UserId => _clientContext.UserId;

    public DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<WhatsAppConnectionDto> ToDtoAsync(Guid tenantId, Guid clinicId, WhatsAppConnection? connection, CancellationToken ct)
    {
        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct);
        var phoneMissing = string.IsNullOrWhiteSpace(clinic?.Phone);
        // Kayıt yokken webhook değerleri gösterilmez: anahtar ve belirteç ilk bağlantıda üretilir ve sonra değişmez.
        var stored = connection is not null;
        connection ??= WhatsAppConnection.Create(
            tenantId, clinicId, WhatsAppTemplateCatalog.DefaultAppointmentTemplateName, WhatsAppTemplateCatalog.DefaultVaccinationTemplateName, Now());

        return new WhatsAppConnectionDto(
            clinicId,
            connection.Status,
            connection.Method,
            connection.PhoneNumberId,
            connection.BusinessAccountId,
            connection.DisplayPhoneNumber,
            connection.VerifiedName,
            connection.QualityRating,
            connection.DailyRecipientLimit,
            connection.AccessTokenLast4 is { } last4 ? $"••••{last4}" : null,
            connection.ProtectedAppSecret is not null,
            connection.SendingEnabled,
            connection.CanSendReminders,
            WhatsAppConnection.OptInDeclarationText,
            WhatsAppConnection.CurrentOptInDeclarationVersion,
            connection.HasCurrentOptInDeclaration,
            connection.OptInDeclaredAtUtc,
            connection.SendingBlockedReason,
            connection.SendingBlockedAtUtc,
            connection.AppointmentTemplateName,
            connection.VaccinationTemplateName,
            connection.TemplateLanguage,
            stored ? _options.WebhookUrl(connection.WebhookKey) : null,
            stored ? connection.WebhookVerifyToken : null,
            connection.WebhookVerifiedAtUtc,
            connection.LastWebhookAtUtc,
            connection.ConnectedAtUtc,
            connection.LastVerifiedAtUtc,
            connection.LastVerificationOk,
            connection.LastVerificationMessage,
            phoneMissing);
    }

    /// <summary>Numarayı Meta'dan okur ve sonucu bağlantıya yazar (kayıt çağıranda). Yetki hatası bağlantıyı yeniden kurulmaya düşürür.</summary>
    public async Task<WhatsAppApiResult<WhatsAppPhoneNumberInfo>> VerifyAsync(WhatsAppConnection connection, CancellationToken ct)
    {
        var token = _credentials.AccessToken(connection);
        if (token is null || connection.PhoneNumberId is null || connection.BusinessAccountId is null)
        {
            var missing = new WhatsAppApiError(WhatsAppErrorKind.Authorization, null, WhatsAppErrorCatalog.AuthorizationMessage);
            if (connection.Status == WhatsAppConnectionStatus.Connected)
                connection.RequireReauthorization(missing.Message, Now());
            return WhatsAppApiResult<WhatsAppPhoneNumberInfo>.Failure(missing);
        }

        var result = await _api.GetPhoneNumberAsync(token, connection.BusinessAccountId, connection.PhoneNumberId, ct);
        if (result.IsSuccess)
        {
            var info = result.Value!;
            connection.RecordVerification(true, "Bağlantı çalışıyor.", info.DisplayPhoneNumber, info.VerifiedName, info.QualityRating, info.DailyRecipientLimit, Now());
        }
        else if (result.Error!.Kind == WhatsAppErrorKind.Authorization)
        {
            connection.RequireReauthorization(result.Error.Message, Now());
        }
        else
        {
            connection.RecordVerification(false, result.Error.Message, null, null, null, null, Now());
        }

        return result;
    }

    /// <summary>Meta hatasını uç sonucuna çevirir: kullanıcı verisi hatası 400, Meta erişilemez 503, Meta reddi 502.</summary>
    public static Error ToError(WhatsAppApiError error) => error.Kind switch
    {
        WhatsAppErrorKind.Authorization or WhatsAppErrorKind.InvalidRequest => new Error("WhatsApp.Validation", error.Message),
        WhatsAppErrorKind.Transient or WhatsAppErrorKind.RateLimited => new Error("WhatsApp.ProviderUnavailable", error.Message),
        _ => new Error("WhatsApp.ProviderRejected", error.Message),
    };
}

// ===== İşleyiciler =====

public sealed class GetWhatsAppConnectionQueryHandler : IRequestHandler<GetWhatsAppConnectionQuery, Result<WhatsAppConnectionDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IReadRepository<WhatsAppConnection> _connections;

    public GetWhatsAppConnectionQueryHandler(WhatsAppConnectionService service, IReadRepository<WhatsAppConnection> connections)
    {
        _service = service;
        _connections = connections;
    }

    public async ValueTask<Result<WhatsAppConnectionDto>> Handle(GetWhatsAppConnectionQuery request, CancellationToken ct)
    {
        var access = await _service.ReadAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId), ct);
        return Result<WhatsAppConnectionDto>.Success(await _service.ToDtoAsync(access.Value, request.ClinicId, connection, ct));
    }
}

/// <summary>
/// Kimlik bilgileriyle bağlanır: belirteçle numara Meta'dan okunur (numara verilen hesaba ait olmalı); başarısızsa mevcut bağlantı
/// değişmez. Uygulama gizli anahtarı boş geçilirse eskisi kalır (belirteci yenilerken yeniden yazılmasın diye).
/// </summary>
public sealed class ConnectWhatsAppCommandHandler : IRequestHandler<ConnectWhatsAppCommand, Result<WhatsAppConnectionDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IWhatsAppCloudApi _api;
    private readonly ClinicOwnedTokenCredentialSource _tokens;
    private readonly IUnitOfWork _uow;

    public ConnectWhatsAppCommandHandler(
        WhatsAppConnectionService service,
        IRepository<WhatsAppConnection> connections,
        IWhatsAppCloudApi api,
        ClinicOwnedTokenCredentialSource tokens,
        IUnitOfWork uow)
    {
        _service = service;
        _connections = connections;
        _api = api;
        _tokens = tokens;
        _uow = uow;
    }

    public async ValueTask<Result<WhatsAppConnectionDto>> Handle(ConnectWhatsAppCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(access.Error);
        if (_service.UserId is not { } userId)
            return Result<WhatsAppConnectionDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");
        var tenantId = access.Value;

        var phoneNumberId = Digits(request.PhoneNumberId);
        var businessAccountId = Digits(request.BusinessAccountId);
        var token = request.AccessToken?.Trim();
        var appSecret = request.AppSecret?.Trim();
        if (phoneNumberId is null)
            return Validation("Numara kimliği (Phone Number ID) yalnız rakamlardan oluşmalı.");
        if (businessAccountId is null)
            return Validation("WhatsApp hesap kimliği (WABA ID) yalnız rakamlardan oluşmalı.");
        if (string.IsNullOrEmpty(token))
            return Validation("Kalıcı erişim belirteci girilmelidir.");
        if (token.Length > ConnectWhatsAppCommand.MaxTokenLength || (appSecret?.Length ?? 0) > ConnectWhatsAppCommand.MaxTokenLength)
            return Validation("Belirteç çok uzun; yeniden kopyalayın.");

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(tenantId, request.ClinicId, tracked: true), ct);
        if (string.IsNullOrEmpty(appSecret) && connection?.ProtectedAppSecret is null)
            return Validation("Uygulama gizli anahtarı (App Secret) girilmelidir; teslim durumları bununla doğrulanır.");

        var checkedNumber = await _api.GetPhoneNumberAsync(token, businessAccountId, phoneNumberId, ct);
        if (!checkedNumber.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(WhatsAppConnectionService.ToError(checkedNumber.Error!));

        var now = _service.Now();
        var isNew = connection is null;
        connection ??= WhatsAppConnection.Create(
            tenantId, request.ClinicId, WhatsAppTemplateCatalog.DefaultAppointmentTemplateName, WhatsAppTemplateCatalog.DefaultVaccinationTemplateName, now);
        connection.Connect(
            WhatsAppConnectionMethod.ClinicOwnedToken,
            phoneNumberId,
            businessAccountId,
            _tokens.ProtectAccessToken(token),
            token[^Math.Min(4, token.Length)..],
            string.IsNullOrEmpty(appSecret) ? null : _tokens.ProtectAppSecret(appSecret),
            userId,
            now);
        var info = checkedNumber.Value!;
        connection.RecordVerification(true, "Bağlantı çalışıyor.", info.DisplayPhoneNumber, info.VerifiedName, info.QualityRating, info.DailyRecipientLimit, now);

        try
        {
            if (isNew)
                await _connections.AddAsync(connection, ct);
            await _uow.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<WhatsAppConnectionDto>.Failure("WhatsApp.ConcurrencyConflict", "Bağlantı aynı anda değiştirildi; sayfayı yenileyip yeniden deneyin.");
        }

        return Result<WhatsAppConnectionDto>.Success(await _service.ToDtoAsync(tenantId, request.ClinicId, connection, ct));
    }

    private static string? Digits(string? value)
    {
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text) && text.Length <= WhatsAppConnection.MaxIdLength && text.All(char.IsAsciiDigit) ? text : null;
    }

    private static Result<WhatsAppConnectionDto> Validation(string message) => Result<WhatsAppConnectionDto>.Failure("WhatsApp.Validation", message);
}

public sealed class VerifyWhatsAppConnectionCommandHandler : IRequestHandler<VerifyWhatsAppConnectionCommand, Result<WhatsAppConnectionDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IUnitOfWork _uow;

    public VerifyWhatsAppConnectionCommandHandler(WhatsAppConnectionService service, IRepository<WhatsAppConnection> connections, IUnitOfWork uow)
    {
        _service = service;
        _connections = connections;
        _uow = uow;
    }

    public async ValueTask<Result<WhatsAppConnectionDto>> Handle(VerifyWhatsAppConnectionCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId, tracked: true), ct);
        if (connection is null || connection.Status == WhatsAppConnectionStatus.NotConnected)
            return Result<WhatsAppConnectionDto>.Failure("WhatsApp.NotConnected", "WhatsApp hesabı bağlı değil.");

        await _service.VerifyAsync(connection, ct);
        await _uow.SaveChangesAsync(ct);
        return Result<WhatsAppConnectionDto>.Success(await _service.ToDtoAsync(access.Value, request.ClinicId, connection, ct));
    }
}

public sealed class DisconnectWhatsAppCommandHandler : IRequestHandler<DisconnectWhatsAppCommand, Result>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IUnitOfWork _uow;

    public DisconnectWhatsAppCommandHandler(WhatsAppConnectionService service, IRepository<WhatsAppConnection> connections, IUnitOfWork uow)
    {
        _service = service;
        _connections = connections;
        _uow = uow;
    }

    public async ValueTask<Result> Handle(DisconnectWhatsAppCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId, tracked: true), ct);
        if (connection is null || connection.Status == WhatsAppConnectionStatus.NotConnected)
            return Result.Success();

        connection.Disconnect(_service.Now());
        await _uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class UpdateWhatsAppSettingsCommandHandler : IRequestHandler<UpdateWhatsAppSettingsCommand, Result<WhatsAppConnectionDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IUnitOfWork _uow;

    public UpdateWhatsAppSettingsCommandHandler(WhatsAppConnectionService service, IRepository<WhatsAppConnection> connections, IUnitOfWork uow)
    {
        _service = service;
        _connections = connections;
        _uow = uow;
    }

    public async ValueTask<Result<WhatsAppConnectionDto>> Handle(UpdateWhatsAppSettingsCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId, tracked: true), ct);
        if (connection is null)
            return Result<WhatsAppConnectionDto>.Failure("WhatsApp.NotConnected", "Gönderimi açmak için önce WhatsApp hesabını bağlayın.");

        if (_service.UserId is not { } userId)
            return Result<WhatsAppConnectionDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");

        var updated = connection.UpdateSettings(
            request.SendingEnabled,
            request.OptInDeclarationAccepted,
            request.AppointmentTemplateName ?? connection.AppointmentTemplateName,
            request.VaccinationTemplateName ?? connection.VaccinationTemplateName,
            request.TemplateLanguage ?? connection.TemplateLanguage,
            userId,
            _service.Now());
        if (!updated.IsSuccess)
            return Result<WhatsAppConnectionDto>.Failure(updated.Error);

        try
        {
            await _uow.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<WhatsAppConnectionDto>.Failure("WhatsApp.ConcurrencyConflict", "Ayar aynı anda değiştirildi; sayfayı yenileyip yeniden deneyin.");
        }

        return Result<WhatsAppConnectionDto>.Success(await _service.ToDtoAsync(access.Value, request.ClinicId, connection, ct));
    }
}
