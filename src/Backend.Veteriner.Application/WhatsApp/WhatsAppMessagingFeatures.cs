using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.WhatsApp;
using Mediator;

namespace Backend.Veteriner.Application.WhatsApp;

// ===== Şablonlar (WHATSAPP_API_CONTRACT.md §3) =====

/// <param name="Status">Meta durumu (APPROVED, PENDING, REJECTED, PAUSED, DISABLED) ya da Meta'da yoksa <c>NOT_FOUND</c>.</param>
/// <param name="BodyText">Meta'da elle oluşturmak için kopyalanacak gövde metni.</param>
public sealed record WhatsAppTemplateStatusDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppMessageKind Kind,
    string Name,
    string Language,
    string Status,
    string? RejectedReason,
    string Category,
    string BodyText,
    IReadOnlyList<string> ExampleParameters);

public sealed record GetWhatsAppTemplatesQuery(Guid ClinicId) : IRequest<Result<IReadOnlyList<WhatsAppTemplateStatusDto>>>;

/// <summary>Meta'da olmayan Vetinity şablonlarını onaya gönderir (var olanlara dokunmaz).</summary>
public sealed record SubmitWhatsAppTemplatesCommand(Guid ClinicId) : IRequest<Result<IReadOnlyList<WhatsAppTemplateStatusDto>>>, IAuditableRequest
{
    public string AuditAction => "Clinic.WhatsAppTemplates.Submit";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

// ===== Deneme iletisi ve geçmiş (§4, §5) =====

public enum WhatsAppTestTemplate
{
    /// <summary>Meta'nın hazır örnek şablonu (onay beklemez).</summary>
    HelloWorld = 0,
    AppointmentReminder = 1,
    VaccinationReminder = 2,
}

public sealed record WhatsAppMessageDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppMessageKind Kind,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppMessageStatus Status,
    string RecipientPhone,
    Guid? ClientId,
    Guid? SourceEntityId,
    string? PetName,
    string? ScheduleText,
    string TemplateName,
    int Attempts,
    DateTime? NextAttemptAtUtc,
    string? ErrorCode,
    string? ErrorMessage,
    DateTime CreatedAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? DeliveredAtUtc,
    DateTime? ReadAtUtc,
    DateTime? FailedAtUtc);

public sealed record WhatsAppMessagesPageDto(IReadOnlyList<WhatsAppMessageDto> Items, int TotalCount, int Page, int PageSize);

public sealed record SendWhatsAppTestMessageCommand(Guid ClinicId, string? RecipientPhone, WhatsAppTestTemplate Template)
    : IRequest<Result<WhatsAppMessageDto>>, IAuditableRequest
{
    public string AuditAction => "Clinic.WhatsAppTestMessage.Send";
    public string? AuditTarget => $"ClinicId={ClinicId};Template={Template}";
}

public sealed record GetWhatsAppMessagesQuery(Guid ClinicId, WhatsAppMessageStatus? Status, int Page, int PageSize)
    : IRequest<Result<WhatsAppMessagesPageDto>>
{
    public const int MaxPageSize = 100;
}

public static class WhatsAppMessageMapping
{
    public static WhatsAppMessageDto ToDto(this WhatsAppMessage m)
    {
        var parameters = m.Kind == WhatsAppMessageKind.Test ? [] : WhatsAppTemplateCatalog.Deserialize(m.ParametersJson);
        return new WhatsAppMessageDto(
            m.Id,
            m.Kind,
            m.Status,
            m.RecipientPhone,
            m.ClientId,
            m.SourceEntityId,
            parameters.Count > 0 ? parameters[0] : null,
            parameters.Count > 1 ? parameters[1] : null,
            m.TemplateName,
            m.Attempts,
            m.NextAttemptAtUtc,
            m.LastErrorCode,
            m.LastErrorMessage,
            m.CreatedAtUtc,
            m.AcceptedAtUtc,
            m.DeliveredAtUtc,
            m.ReadAtUtc,
            m.FailedAtUtc);
    }
}

// ===== İşleyiciler =====

public sealed class GetWhatsAppTemplatesQueryHandler : IRequestHandler<GetWhatsAppTemplatesQuery, Result<IReadOnlyList<WhatsAppTemplateStatusDto>>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IReadRepository<WhatsAppConnection> _connections;
    private readonly IWhatsAppCloudApi _api;
    private readonly WhatsAppCredentials _credentials;

    public GetWhatsAppTemplatesQueryHandler(
        WhatsAppConnectionService service, IReadRepository<WhatsAppConnection> connections, IWhatsAppCloudApi api, WhatsAppCredentials credentials)
    {
        _service = service;
        _connections = connections;
        _api = api;
        _credentials = credentials;
    }

    public async ValueTask<Result<IReadOnlyList<WhatsAppTemplateStatusDto>>> Handle(GetWhatsAppTemplatesQuery request, CancellationToken ct)
    {
        var access = await _service.ReadAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId), ct);
        if (connection is null || !connection.IsUsable)
            return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure("WhatsApp.NotConnected", "WhatsApp hesabı bağlı değil.");

        var listed = await WhatsAppTemplateStatus.ListAsync(_api, _credentials, connection, ct);
        return listed.IsSuccess
            ? Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Success(WhatsAppTemplateStatus.Merge(connection, listed.Value!))
            : Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure(WhatsAppConnectionService.ToError(listed.Error!));
    }
}

public sealed class SubmitWhatsAppTemplatesCommandHandler
    : IRequestHandler<SubmitWhatsAppTemplatesCommand, Result<IReadOnlyList<WhatsAppTemplateStatusDto>>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IReadRepository<WhatsAppConnection> _connections;
    private readonly IWhatsAppCloudApi _api;
    private readonly WhatsAppCredentials _credentials;

    public SubmitWhatsAppTemplatesCommandHandler(
        WhatsAppConnectionService service, IReadRepository<WhatsAppConnection> connections, IWhatsAppCloudApi api, WhatsAppCredentials credentials)
    {
        _service = service;
        _connections = connections;
        _api = api;
        _credentials = credentials;
    }

    public async ValueTask<Result<IReadOnlyList<WhatsAppTemplateStatusDto>>> Handle(SubmitWhatsAppTemplatesCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure(access.Error);

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(access.Value, request.ClinicId), ct);
        if (connection is null || !connection.IsUsable || _credentials.AccessToken(connection) is not { } token)
            return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure("WhatsApp.NotConnected", "WhatsApp hesabı bağlı değil.");

        var listed = await WhatsAppTemplateStatus.ListAsync(_api, _credentials, connection, ct);
        if (!listed.IsSuccess)
            return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure(WhatsAppConnectionService.ToError(listed.Error!));

        var existing = listed.Value!.ToList();
        foreach (var definition in WhatsAppTemplateCatalog.Definitions(connection))
        {
            if (existing.Any(t => WhatsAppTemplateStatus.Matches(t, definition.Name, definition.Language)))
                continue;

            var created = await _api.CreateTemplateAsync(token, connection.BusinessAccountId!, definition, ct);
            if (!created.IsSuccess)
                return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Failure(WhatsAppConnectionService.ToError(created.Error!));
            existing.Add(created.Value!);
        }

        return Result<IReadOnlyList<WhatsAppTemplateStatusDto>>.Success(WhatsAppTemplateStatus.Merge(connection, existing));
    }
}

/// <summary>Vetinity şablonlarının Meta'daki durumu (iki işleyicinin ortak parçası).</summary>
internal static class WhatsAppTemplateStatus
{
    public const string NotFound = "NOT_FOUND";

    public static async Task<WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>> ListAsync(
        IWhatsAppCloudApi api, WhatsAppCredentials credentials, WhatsAppConnection connection, CancellationToken ct)
    {
        var token = credentials.AccessToken(connection);
        if (token is null)
        {
            return WhatsAppApiResult<IReadOnlyList<WhatsAppTemplateInfo>>.Failure(
                new WhatsAppApiError(WhatsAppErrorKind.Authorization, null, WhatsAppErrorCatalog.AuthorizationMessage));
        }

        return await api.ListTemplatesAsync(token, connection.BusinessAccountId!, ct);
    }

    public static bool Matches(WhatsAppTemplateInfo template, string name, string language)
        => string.Equals(template.Name, name, StringComparison.Ordinal) && string.Equals(template.Language, language, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<WhatsAppTemplateStatusDto> Merge(WhatsAppConnection connection, IReadOnlyList<WhatsAppTemplateInfo> templates)
    {
        var definitions = WhatsAppTemplateCatalog.Definitions(connection);
        var kinds = new[] { WhatsAppMessageKind.AppointmentReminder, WhatsAppMessageKind.VaccinationReminder };
        return definitions.Select((d, i) =>
        {
            var found = templates.FirstOrDefault(t => Matches(t, d.Name, d.Language));
            return new WhatsAppTemplateStatusDto(
                kinds[i], d.Name, d.Language, found?.Status ?? NotFound, found?.RejectedReason, found?.Category ?? "UTILITY", d.BodyText, d.ExampleParameters);
        }).ToList();
    }
}

/// <summary>
/// Deneme iletisi: Meta'nın örnek şablonu ya da Vetinity şablonu örnek değerlerle, hemen gönderilir ve geçmişe yazılır (teslim durumu
/// webhook'la gelir). Alıcı Türkiye cep numarası ya da ülke koduyla uluslararası numara (Meta test numarası için).
/// </summary>
public sealed class SendWhatsAppTestMessageCommandHandler : IRequestHandler<SendWhatsAppTestMessageCommand, Result<WhatsAppMessageDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IRepository<WhatsAppConnection> _connections;
    private readonly IRepository<WhatsAppMessage> _messages;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly WhatsAppMessageSender _sender;
    private readonly IUnitOfWork _uow;

    public SendWhatsAppTestMessageCommandHandler(
        WhatsAppConnectionService service,
        IRepository<WhatsAppConnection> connections,
        IRepository<WhatsAppMessage> messages,
        IReadRepository<Clinic> clinics,
        WhatsAppMessageSender sender,
        IUnitOfWork uow)
    {
        _service = service;
        _connections = connections;
        _messages = messages;
        _clinics = clinics;
        _sender = sender;
        _uow = uow;
    }

    public async ValueTask<Result<WhatsAppMessageDto>> Handle(SendWhatsAppTestMessageCommand request, CancellationToken ct)
    {
        var access = await _service.WriteAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppMessageDto>.Failure(access.Error);
        var tenantId = access.Value;

        var phone = WhatsAppRecipient.Normalize(request.RecipientPhone);
        if (phone is null)
            return Result<WhatsAppMessageDto>.Failure("WhatsApp.Validation", "Telefon numarası geçersiz (ör. 0532 000 00 00 ya da +90 532 000 00 00).");

        var connection = await _connections.FirstOrDefaultAsync(new WhatsAppConnectionByClinicSpec(tenantId, request.ClinicId, tracked: true), ct);
        if (connection is null || !connection.IsUsable)
            return Result<WhatsAppMessageDto>.Failure("WhatsApp.NotConnected", "WhatsApp hesabı bağlı değil.");

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, request.ClinicId), ct);
        var clinicName = clinic?.Name ?? "Kliniğimiz";
        var clinicPhone = string.IsNullOrWhiteSpace(clinic?.Phone) ? WhatsAppTemplateCatalog.AppointmentExample[3] : clinic!.Phone!;
        var (templateName, language, parameters) = request.Template switch
        {
            WhatsAppTestTemplate.AppointmentReminder => (connection.AppointmentTemplateName, connection.TemplateLanguage,
                WhatsAppTemplateCatalog.AppointmentParameters("Deneme", WhatsAppTime.ToLocalText(_service.Now().AddDays(1)), clinicName, clinicPhone)),
            WhatsAppTestTemplate.VaccinationReminder => (connection.VaccinationTemplateName, connection.TemplateLanguage,
                WhatsAppTemplateCatalog.VaccinationParameters("Deneme", WhatsAppTime.ToLocalDateText(_service.Now().AddDays(7)), clinicName, clinicPhone)),
            _ => (WhatsAppTemplateCatalog.HelloWorldTemplateName, WhatsAppTemplateCatalog.HelloWorldLanguage, (IReadOnlyList<string>)[]),
        };

        var now = _service.Now();
        var message = WhatsAppMessage.Create(
            tenantId,
            request.ClinicId,
            WhatsAppMessageKind.Test,
            null,
            null,
            phone,
            templateName,
            language,
            WhatsAppTemplateCatalog.Serialize(parameters),
            $"test:{Guid.NewGuid():N}",
            null,
            _service.UserId,
            now);
        await _messages.AddAsync(message, ct);
        await _sender.SendAsync(connection, message, ct);

        // Deneme iletisi yeniden denenmez, sonuç hemen gösterilir: geçici hata da başarısız yazılır ve kullanıcıya döner.
        if (message.Status == WhatsAppMessageStatus.Pending)
            message.MarkFailed(message.LastErrorCode, message.LastErrorMessage ?? "İleti gönderilemedi.", _service.Now());
        await _uow.SaveChangesAsync(ct);

        return message.Status is WhatsAppMessageStatus.Accepted
            ? Result<WhatsAppMessageDto>.Success(message.ToDto())
            : Result<WhatsAppMessageDto>.Failure("WhatsApp.ProviderRejected", message.LastErrorMessage ?? "İleti gönderilemedi.");
    }
}

public sealed class GetWhatsAppMessagesQueryHandler : IRequestHandler<GetWhatsAppMessagesQuery, Result<WhatsAppMessagesPageDto>>
{
    private readonly WhatsAppConnectionService _service;
    private readonly IReadRepository<WhatsAppMessage> _messages;

    public GetWhatsAppMessagesQueryHandler(WhatsAppConnectionService service, IReadRepository<WhatsAppMessage> messages)
    {
        _service = service;
        _messages = messages;
    }

    public async ValueTask<Result<WhatsAppMessagesPageDto>> Handle(GetWhatsAppMessagesQuery request, CancellationToken ct)
    {
        var access = await _service.ReadAccessAsync(request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<WhatsAppMessagesPageDto>.Failure(access.Error);

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, GetWhatsAppMessagesQuery.MaxPageSize);
        var items = await _messages.ListAsync(
            new WhatsAppMessagesPageSpec(access.Value, request.ClinicId, request.Status, (page - 1) * pageSize, pageSize), ct);
        var total = await _messages.CountAsync(new WhatsAppMessagesCountSpec(access.Value, request.ClinicId, request.Status), ct);
        return Result<WhatsAppMessagesPageDto>.Success(new WhatsAppMessagesPageDto(items.Select(m => m.ToDto()).ToList(), total, page, pageSize));
    }
}

/// <summary>Alıcı numarası: ülke koduyla yalnız rakam (Meta biçimi). Türkiye cep numarası 90 ile tamamlanır.</summary>
public static class WhatsAppRecipient
{
    public static string? Normalize(string? input)
    {
        if (TurkishMobilePhone.TryNormalize(input, out var turkish) && turkish is not null)
            return turkish;

        var trimmed = input?.Trim() ?? string.Empty;
        if (!trimmed.StartsWith('+') && !trimmed.StartsWith("00", StringComparison.Ordinal))
            return null;
        var digits = new string(trimmed.Where(char.IsAsciiDigit).ToArray());
        if (trimmed.StartsWith("00", StringComparison.Ordinal))
            digits = digits[2..];
        return digits.Length is >= 8 and <= 15 && digits[0] != '0' ? digits : null;
    }
}
