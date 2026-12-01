using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clients.Queries.GetWhatsAppLink;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Domain.WhatsApp;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Reminders.WhatsApp;

// ---------------------------------------------------------------- Sözleşme (docs/WHATSAPP_REMINDERS_API_CONTRACT.md)

/// <summary>Satırın gönderilemez olma nedeni; düğme pasif olur ve neden yazılır.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WhatsAppReminderBlock
{
    /// <summary>Müşteri kaydında geçerli Türkiye cep telefonu yok.</summary>
    PhoneMissing = 0,

    /// <summary>Müşteri hatırlatma istemiyor (<c>Client.RemindersOptedOut</c>).</summary>
    RemindersOptedOut = 1,

    /// <summary>Bu hatırlatma WhatsApp'tan otomatik gönderildi ya da sırada (ADR-057); elle ikinci kez gönderilmez.</summary>
    AutoSent = 2,
}

/// <summary>Son WhatsApp hatırlatması: kim, ne zaman.</summary>
public sealed record WhatsAppReminderSentDto(DateTime SentAtUtc, string SentByName);

/// <summary>
/// Otomatik (Meta Cloud API) hatırlatmanın durumu (ADR-057): <see cref="AtUtc"/> Meta'nın kabul ettiği an, kabul yoksa iletinin yazıldığı an.
/// Başarısızsa <see cref="ErrorMessage"/> Türkçe nedendir ve satır elle gönderime açıktır.
/// </summary>
public sealed record WhatsAppReminderAutoSentDto(
    DateTime AtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppMessageStatus Status,
    string? ErrorMessage);

/// <summary>
/// Hatırlatma satırı. <see cref="AtUtc"/>: randevuda başlangıç, aşıda vade. <see cref="Title"/>: aşıda aşı adı; randevuda boş
/// (<see cref="AppointmentType"/> gösterilir). <see cref="IsOverdue"/> yalnız aşıda (ADR-028).
/// </summary>
public sealed record WhatsAppReminderItemDto(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppReminderTarget TargetType,
    Guid TargetId,
    DateTime AtUtc,
    bool IsOverdue,
    Guid ClientId,
    string ClientName,
    Guid PetId,
    string PetName,
    string? Title,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AppointmentType? AppointmentType,
    WhatsAppReminderBlock? Blocked,
    WhatsAppReminderSentDto? LastSent,
    WhatsAppReminderAutoSentDto? AutoSent = null);

/// <summary>Bölüm, kullanıcının o kayıt türünü okuma izni yoksa <c>null</c>.</summary>
public sealed record WhatsAppReminderListDto(
    DateOnly AppointmentDate,
    DateOnly VaccinationsFrom,
    DateOnly VaccinationsTo,
    IReadOnlyList<WhatsAppReminderItemDto>? Appointments,
    IReadOnlyList<WhatsAppReminderItemDto>? Vaccinations,
    bool Truncated);

/// <summary>Gönderim sonucu: WhatsApp'ı hazır metinle açan bağlantı ve kaydedilen gönderim.</summary>
public sealed record WhatsAppReminderSendResultDto(string Url, string Text, string PhoneE164, WhatsAppReminderSentDto Sent);

/// <summary>Kural tek yer: satırın gönderilebilirliği (bağlantı ucu da aynı nedenle reddeder).</summary>
public static class WhatsAppReminderRules
{
    /// <summary>Liste en çok bu kadar satır döner (bölüm başına); fazlası için <c>truncated</c>.</summary>
    public const int MaxItemsPerSection = 500;

    /// <summary>Aşı aralığı en çok bu kadar gün (bugün dahil).</summary>
    public const int MaxVaccinationDays = 31;

    public const int DefaultVaccinationDays = 7;

    public static WhatsAppReminderBlock? BlockOf(string? phone, bool remindersOptedOut, WhatsAppMessage? autoMessage = null)
        => !TurkishMobilePhone.TryNormalize(phone, out var digits) || digits is null ? WhatsAppReminderBlock.PhoneMissing
            : remindersOptedOut ? WhatsAppReminderBlock.RemindersOptedOut
            : autoMessage?.CoversReminder == true ? WhatsAppReminderBlock.AutoSent
            : null;

    public const string AutoSentCode = "Reminders.WhatsAppAutoSent";

    /// <summary>Hedefin şimdiki zamanına (randevu saati / aşı vadesi) yazılmış otomatik iletiler; yeniden zamanlanınca eskisi sayılmaz.</summary>
    public static WhatsAppMessageKind KindOf(WhatsAppReminderTarget target)
        => target == WhatsAppReminderTarget.Appointment ? WhatsAppMessageKind.AppointmentReminder : WhatsAppMessageKind.VaccinationReminder;

    public static WhatsAppReminderAutoSentDto? AutoSentOf(WhatsAppMessage? message)
        => message is null || message.Status == WhatsAppMessageStatus.Skipped
            ? null
            : new WhatsAppReminderAutoSentDto(message.AcceptedAtUtc ?? message.CreatedAtUtc, message.Status,
                message.Status == WhatsAppMessageStatus.Failed ? message.LastErrorMessage : null);
}

// ---------------------------------------------------------------- Gönderim

/// <summary>
/// POST /api/v1/clients/{clientId}/whatsapp-reminders: hatırlatma metniyle WhatsApp bağlantısı üretir (kural ve metin
/// <see cref="GetClientWhatsAppLinkQuery"/>) ve gönderimi kaydeder (kim, ne zaman). Personel mesajı kendi WhatsApp'ından yollar.
/// </summary>
public sealed record SendWhatsAppReminderCommand(Guid ClientId, WhatsAppReminderTarget TargetType, Guid TargetId)
    : IRequest<Result<WhatsAppReminderSendResultDto>>, IAuditableRequest
{
    public string AuditAction => "Reminders.WhatsAppSent";
    public string? AuditTarget => $"ClientId={ClientId};TargetType={TargetType};TargetId={TargetId}";
}

public sealed class SendWhatsAppReminderCommandValidator : AbstractValidator<SendWhatsAppReminderCommand>
{
    public SendWhatsAppReminderCommandValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.TargetType).IsInEnum();
        RuleFor(x => x.TargetId).NotEmpty();
    }
}

public sealed class SendWhatsAppReminderCommandHandler : IRequestHandler<SendWhatsAppReminderCommand, Result<WhatsAppReminderSendResultDto>>
{
    private readonly IMediator _mediator;
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<User> _users;
    private readonly IRepository<WhatsAppReminderSend> _sends;
    private readonly IReadRepository<WhatsAppMessage> _autoMessages;
    private readonly TimeProvider _timeProvider;

    public SendWhatsAppReminderCommandHandler(
        IMediator mediator,
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Appointment> appointments,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<User> users,
        IRepository<WhatsAppReminderSend> sends,
        IReadRepository<WhatsAppMessage> autoMessages,
        TimeProvider timeProvider)
    {
        _mediator = mediator;
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _clinicScopeResolver = clinicScopeResolver;
        _appointments = appointments;
        _vaccinations = vaccinations;
        _users = users;
        _sends = sends;
        _autoMessages = autoMessages;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<WhatsAppReminderSendResultDto>> Handle(SendWhatsAppReminderCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<WhatsAppReminderSendResultDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        // Metin, telefon, hatırlatma izni ve hedefin müşteriye ait olması: bağlantı ucunun kuralı (tek yer).
        var link = await _mediator.Send(
            new GetClientWhatsAppLinkQuery(
                request.ClientId,
                request.TargetType == WhatsAppReminderTarget.Appointment ? WhatsAppLinkKind.AppointmentReminder : WhatsAppLinkKind.VaccinationReminder,
                request.TargetId),
            ct);
        if (!link.IsSuccess)
            return Result<WhatsAppReminderSendResultDto>.Failure(link.Error);

        var clinicId = request.TargetType == WhatsAppReminderTarget.Appointment
            ? (await _appointments.FirstOrDefaultAsync(new WhatsAppReminderAppointmentClinicSpec(request.TargetId), ct))
            : (await _vaccinations.FirstOrDefaultAsync(new WhatsAppReminderVaccinationClinicSpec(request.TargetId), ct));
        if (clinicId is not { } targetClinicId || targetClinicId == Guid.Empty)
            return Result<WhatsAppReminderSendResultDto>.Failure("Clients.WhatsAppTargetNotFound", "Hatırlatılacak kayıt bulunamadı.");

        // Liste klinik kapsamlıdır; gönderim de yalnız erişilebilir kliniğin kaydına yazılır.
        var scope = await _clinicScopeResolver.ResolveAsync(tenantId, targetClinicId, ct);
        if (!scope.IsSuccess)
            return Result<WhatsAppReminderSendResultDto>.Failure(scope.Error);

        // ADR-057: otomatik hatırlatma gitti ya da sıradaysa personel aynı hatırlatmayı ikinci kez göndermez.
        var at = request.TargetType == WhatsAppReminderTarget.Appointment
            ? await _appointments.FirstOrDefaultAsync(new WhatsAppReminderAppointmentTimeSpec(request.TargetId), ct)
            : await _vaccinations.FirstOrDefaultAsync(new WhatsAppReminderVaccinationTimeSpec(request.TargetId), ct);
        var auto = (await _autoMessages.ListAsync(
                new WhatsAppAutoRemindersByTargetsSpec(tenantId, WhatsAppReminderRules.KindOf(request.TargetType), [request.TargetId]), ct))
            .FirstOrDefault(m => m.ExpiresAtUtc == at && m.CoversReminder);
        if (auto is not null)
        {
            return Result<WhatsAppReminderSendResultDto>.Failure(
                WhatsAppReminderRules.AutoSentCode, "Bu hatırlatma WhatsApp'tan otomatik gönderildi; ikinci kez gönderilmez.");
        }

        var userId = _clientContext.UserId;
        var user = userId is { } uid ? await _users.FirstOrDefaultAsync(new WhatsAppReminderUserSpec(uid), ct) : null;
        var send = new WhatsAppReminderSend(
            tenantId, targetClinicId, request.ClientId, request.TargetType, request.TargetId, userId,
            user?.DisplayName ?? user?.Email ?? "Personel", _timeProvider.GetUtcNow().UtcDateTime);
        await _sends.AddAsync(send, ct);
        await _sends.SaveChangesAsync(ct);

        var dto = link.Value!;
        return Result<WhatsAppReminderSendResultDto>.Success(
            new WhatsAppReminderSendResultDto(dto.Url, dto.Text, dto.PhoneE164, new WhatsAppReminderSentDto(send.SentAtUtc, send.SentByName)));
    }
}

// ---------------------------------------------------------------- Liste

/// <summary>
/// GET /api/v1/reminders/whatsapp: seçilen gündeki planlı randevular (varsayılan yarın) ve yaklaşan aşılar (varsayılan bugünden 7 gün).
/// <see cref="OverdueScope"/> verilirse gecikmiş aşılar da gelir: <c>Recent</c> son 1 ay, <c>All</c> tamamı (ADR-028 eki: 1 ay sınırı
/// yalnız uyarılarda; veri gizlenmez). Vefat eden hastanınki çıkmaz. Bölümler kullanıcının okuma iznine göre gelir.
/// </summary>
public sealed record GetWhatsAppReminderListQuery(
    Guid? ClinicId = null,
    DateOnly? AppointmentDate = null,
    DateOnly? VaccinationsFrom = null,
    int? VaccinationDays = null,
    VaccinationOverdueScope? OverdueScope = null)
    : IRequest<Result<WhatsAppReminderListDto>>;

public sealed class GetWhatsAppReminderListQueryValidator : AbstractValidator<GetWhatsAppReminderListQuery>
{
    public GetWhatsAppReminderListQueryValidator()
    {
        RuleFor(x => x.VaccinationDays).InclusiveBetween(1, WhatsAppReminderRules.MaxVaccinationDays).When(x => x.VaccinationDays is not null);
        RuleFor(x => x.OverdueScope).IsInEnum().When(x => x.OverdueScope is not null);
    }
}

public sealed class GetWhatsAppReminderListQueryHandler : IRequestHandler<GetWhatsAppReminderListQuery, Result<WhatsAppReminderListDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<WhatsAppReminderSend> _sends;
    private readonly IReadRepository<WhatsAppMessage> _autoMessages;
    private readonly TimeProvider _timeProvider;

    public GetWhatsAppReminderListQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        ICurrentUserPermissionChecker permissions,
        IReadRepository<Appointment> appointments,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<WhatsAppReminderSend> sends,
        IReadRepository<WhatsAppMessage> autoMessages,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _permissions = permissions;
        _appointments = appointments;
        _vaccinations = vaccinations;
        _pets = pets;
        _clients = clients;
        _sends = sends;
        _autoMessages = autoMessages;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<WhatsAppReminderListDto>> Handle(GetWhatsAppReminderListQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<WhatsAppReminderListDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result<WhatsAppReminderListDto>.Failure(ClinicContextRule.Mismatch("Reminders"));

        if ((request.ClinicId ?? _clinicContext.ClinicId) is not { } requestedClinicId)
            return Result<WhatsAppReminderListDto>.Failure("Reminders.ClinicScopeRequired", "Klinik kapsamı gerekli: aktif klinik seçin.");

        var scope = await _clinicScopeResolver.ResolveAsync(tenantId, requestedClinicId, ct);
        if (!scope.IsSuccess)
            return Result<WhatsAppReminderListDto>.Failure(scope.Error);
        var (clinicId, accessible) = (scope.Value!.SingleClinicId, scope.Value.AccessibleClinicIds);

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var today = OperationDayBounds.ToLocalDate(nowUtc);
        var appointmentDate = request.AppointmentDate ?? today.AddDays(1);
        var vaccinationsFrom = request.VaccinationsFrom ?? today;
        var vaccinationsTo = vaccinationsFrom.AddDays((request.VaccinationDays ?? WhatsAppReminderRules.DefaultVaccinationDays) - 1);
        var truncated = false;

        List<(WhatsAppReminderTarget Type, Guid Id, DateTime At, bool Overdue, Guid PetId, string? Title, AppointmentType? Kind)>? appointmentRows = null;
        if (_permissions.HasPermission(PermissionCatalog.Appointments.Read))
        {
            var (from, to) = OperationDayBounds.ForLocalDate(appointmentDate);
            var rows = await _appointments.ListAsync(new WhatsAppReminderAppointmentsSpec(tenantId, clinicId, accessible, from, to), ct);
            truncated |= rows.Count > WhatsAppReminderRules.MaxItemsPerSection;
            appointmentRows = rows.Take(WhatsAppReminderRules.MaxItemsPerSection)
                .Select(a => (WhatsAppReminderTarget.Appointment, a.Id, a.ScheduledAtUtc, false, a.PetId, (string?)null, (AppointmentType?)a.AppointmentType))
                .ToList();
        }

        List<(WhatsAppReminderTarget Type, Guid Id, DateTime At, bool Overdue, Guid PetId, string? Title, AppointmentType? Kind)>? vaccinationRows = null;
        if (_permissions.HasPermission(PermissionCatalog.Vaccinations.Read))
        {
            var fromUtc = OperationDayBounds.ForLocalDate(vaccinationsFrom).DayStartUtc;
            var toUtc = OperationDayBounds.ForLocalDate(vaccinationsTo.AddDays(1)).DayStartUtc;
            var overdueWindow = request.OverdueScope is { } overdueScope ? VaccinationDueRule.OverdueWindow(nowUtc, overdueScope) : (VaccinationOverdueWindow?)null;
            var fulfilled = await _vaccinations.FulfilledNextDueIdsAsync(
                tenantId, clinicId, accessible, overdueWindow?.FromUtc ?? fromUtc, toUtc, ct);
            var rows = await _vaccinations.ListAsync(
                new WhatsAppReminderVaccinationsSpec(tenantId, clinicId, accessible, fromUtc, toUtc, overdueWindow, fulfilled), ct);
            truncated |= rows.Count > WhatsAppReminderRules.MaxItemsPerSection;
            vaccinationRows = rows.Take(WhatsAppReminderRules.MaxItemsPerSection)
                .Select(v => (WhatsAppReminderTarget.Vaccination, v.Id, v.DueAtUtc!.Value,
                    overdueWindow is { } w && VaccinationDueRule.IsOverdueAt(v.DueAtUtc!.Value, w), v.PetId, (string?)v.VaccineName, (AppointmentType?)null))
                .ToList();
        }

        var all = (appointmentRows ?? []).Concat(vaccinationRows ?? []).ToList();
        var pets = all.Count == 0
            ? new Dictionary<Guid, Pet>()
            : (await _pets.ListAsync(new WhatsAppReminderPetsSpec(tenantId, all.Select(r => r.PetId).Distinct().ToArray()), ct)).ToDictionary(p => p.Id);
        var clients = pets.Count == 0
            ? new Dictionary<Guid, Client>()
            : (await _clients.ListAsync(new WhatsAppReminderClientsSpec(tenantId, pets.Values.Select(p => p.ClientId).Distinct().ToArray()), ct))
                .ToDictionary(c => c.Id);
        var lastSent = all.Count == 0
            ? new Dictionary<(WhatsAppReminderTarget, Guid), WhatsAppReminderSend>()
            : (await _sends.ListAsync(new WhatsAppReminderSendsByTargetsSpec(all.Select(r => r.Id).ToArray()), ct))
                .GroupBy(s => (s.TargetType, s.TargetId))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.SentAtUtc).First());
        // Otomatik ileti hedefin şimdiki zamanına yazılmışsa sayılır (yeniden zamanlanan randevunun eski iletisi sayılmaz).
        var atOf = all.ToDictionary(r => (r.Type, r.Id), r => r.At);
        var autoSent = all.Count == 0
            ? new Dictionary<(WhatsAppReminderTarget, Guid), WhatsAppMessage>()
            : (await _autoMessages.ListAsync(new WhatsAppAutoRemindersByTargetsSpec(tenantId, null, all.Select(r => r.Id).ToArray()), ct))
                .Select(m => (Key: (m.Kind == WhatsAppMessageKind.AppointmentReminder ? WhatsAppReminderTarget.Appointment : WhatsAppReminderTarget.Vaccination,
                    m.SourceEntityId!.Value), Message: m))
                .Where(x => atOf.TryGetValue(x.Key, out var at) && x.Message.ExpiresAtUtc == at)
                .GroupBy(x => x.Key)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Message).OrderByDescending(m => m.CreatedAtUtc).First());

        List<WhatsAppReminderItemDto>? Map(List<(WhatsAppReminderTarget Type, Guid Id, DateTime At, bool Overdue, Guid PetId, string? Title, AppointmentType? Kind)>? rows)
            => rows?
                .Where(r => pets.TryGetValue(r.PetId, out var pet) && pet.IsReceivingCare && clients.ContainsKey(pet.ClientId))
                .Select(r =>
                {
                    var pet = pets[r.PetId];
                    var client = clients[pet.ClientId];
                    var sent = lastSent.GetValueOrDefault((r.Type, r.Id));
                    var auto = autoSent.GetValueOrDefault((r.Type, r.Id));
                    return new WhatsAppReminderItemDto(
                        r.Type, r.Id, r.At, r.Overdue, client.Id, client.FullName, pet.Id, pet.Name, r.Title, r.Kind,
                        WhatsAppReminderRules.BlockOf(client.Phone, client.RemindersOptedOut, auto),
                        sent is null ? null : new WhatsAppReminderSentDto(sent.SentAtUtc, sent.SentByName),
                        WhatsAppReminderRules.AutoSentOf(auto));
                })
                .ToList();

        return Result<WhatsAppReminderListDto>.Success(new WhatsAppReminderListDto(
            appointmentDate, vaccinationsFrom, vaccinationsTo, Map(appointmentRows), Map(vaccinationRows), truncated));
    }
}

// ---------------------------------------------------------------- Spec'ler

/// <summary>Günün planlı randevuları, saate göre; bölüm tavanından bir fazla okunur (kırpıldı bilgisi için).</summary>
public sealed class WhatsAppReminderAppointmentsSpec : Specification<Appointment>
{
    public WhatsAppReminderAppointmentsSpec(Guid tenantId, Guid? clinicId, IReadOnlyCollection<Guid>? accessible, DateTime fromUtc, DateTime toUtc)
    {
        Query.AsNoTracking();
        Query.Where(a => a.TenantId == tenantId && a.Status == AppointmentStatus.Scheduled && a.ScheduledAtUtc >= fromUtc && a.ScheduledAtUtc < toUtc);
        Query.ApplyClinicScope(clinicId, accessible);
        Query.OrderBy(a => a.ScheduledAtUtc).Take(WhatsAppReminderRules.MaxItemsPerSection + 1);
    }
}

/// <summary>
/// Vadeli aşılar (planlı ya da karşılanmamış sonraki doz, <see cref="VaccinationDueRule"/>): vadesi aralıkta olanlar; gecikmiş penceresi
/// verilirse o penceredeki gecikmişler de. Vadeye göre.
/// </summary>
public sealed class WhatsAppReminderVaccinationsSpec : Specification<Vaccination>
{
    public WhatsAppReminderVaccinationsSpec(
        Guid tenantId, Guid? clinicId, IReadOnlyCollection<Guid>? accessible, DateTime fromUtc, DateTime toUtc,
        VaccinationOverdueWindow? overdue, IReadOnlyCollection<Guid> fulfilled)
    {
        Query.AsNoTracking();
        Query.Where(v => v.TenantId == tenantId);
        Query.ApplyClinicScope(clinicId, accessible);
        Query.Where(VaccinationDueRule.IsOpenDue(fulfilled));
        if (overdue is { } w)
        {
            var overdueFrom = w.FromUtc;
            var overdueBefore = w.BeforeUtc;
            Query.Where(v => v.DueAtUtc != null
                             && ((v.DueAtUtc >= fromUtc && v.DueAtUtc < toUtc) || (v.DueAtUtc >= overdueFrom && v.DueAtUtc < overdueBefore)));
        }
        else
        {
            Query.Where(v => v.DueAtUtc != null && v.DueAtUtc >= fromUtc && v.DueAtUtc < toUtc);
        }

        Query.OrderBy(v => v.DueAtUtc).Take(WhatsAppReminderRules.MaxItemsPerSection + 1);
    }
}

public sealed class WhatsAppReminderPetsSpec : Specification<Pet>
{
    public WhatsAppReminderPetsSpec(Guid tenantId, Guid[] ids)
        => Query.AsNoTracking().Where(p => p.TenantId == tenantId && ids.Contains(p.Id));
}

public sealed class WhatsAppReminderClientsSpec : Specification<Client>
{
    public WhatsAppReminderClientsSpec(Guid tenantId, Guid[] ids)
        => Query.AsNoTracking().Where(c => c.TenantId == tenantId && ids.Contains(c.Id));
}

public sealed class WhatsAppReminderSendsByTargetsSpec : Specification<WhatsAppReminderSend>
{
    public WhatsAppReminderSendsByTargetsSpec(Guid[] targetIds)
        => Query.AsNoTracking().Where(s => targetIds.Contains(s.TargetId));
}

/// <summary>Hedefe yazılmış otomatik hatırlatma iletileri (deneme iletisi hariç); <paramref name="kind"/> boşsa iki tür.</summary>
public sealed class WhatsAppAutoRemindersByTargetsSpec : Specification<WhatsAppMessage>
{
    public WhatsAppAutoRemindersByTargetsSpec(Guid tenantId, WhatsAppMessageKind? kind, Guid[] targetIds)
    {
        Query.AsNoTracking();
        Query.Where(m => m.TenantId == tenantId && m.Kind != WhatsAppMessageKind.Test && m.SourceEntityId != null
            && targetIds.Contains(m.SourceEntityId.Value));
        if (kind is { } k)
            Query.Where(m => m.Kind == k);
    }
}

public sealed class WhatsAppReminderAppointmentTimeSpec : Specification<Appointment, DateTime?>, ISingleResultSpecification<Appointment, DateTime?>
{
    public WhatsAppReminderAppointmentTimeSpec(Guid id)
    {
        Query.AsNoTracking().Where(a => a.Id == id);
        Query.Select(a => (DateTime?)a.ScheduledAtUtc);
    }
}

public sealed class WhatsAppReminderVaccinationTimeSpec : Specification<Vaccination, DateTime?>, ISingleResultSpecification<Vaccination, DateTime?>
{
    public WhatsAppReminderVaccinationTimeSpec(Guid id)
    {
        Query.AsNoTracking().Where(v => v.Id == id);
        Query.Select(v => v.DueAtUtc);
    }
}

public sealed class WhatsAppReminderAppointmentClinicSpec : Specification<Appointment, Guid?>, ISingleResultSpecification<Appointment, Guid?>
{
    public WhatsAppReminderAppointmentClinicSpec(Guid id)
    {
        Query.AsNoTracking().Where(a => a.Id == id);
        Query.Select(a => (Guid?)a.ClinicId);
    }
}

public sealed class WhatsAppReminderVaccinationClinicSpec : Specification<Vaccination, Guid?>, ISingleResultSpecification<Vaccination, Guid?>
{
    public WhatsAppReminderVaccinationClinicSpec(Guid id)
    {
        Query.AsNoTracking().Where(v => v.Id == id);
        Query.Select(v => (Guid?)v.ClinicId);
    }
}

public sealed class WhatsAppReminderUserSpec : Specification<User>, ISingleResultSpecification<User>
{
    public WhatsAppReminderUserSpec(Guid id) => Query.AsNoTracking().Where(u => u.Id == id);
}
