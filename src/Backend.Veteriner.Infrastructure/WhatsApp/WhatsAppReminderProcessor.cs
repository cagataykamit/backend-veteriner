using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.WhatsApp;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.WhatsApp;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Infrastructure.WhatsApp;

/// <summary>
/// WhatsApp hatırlatma işi (ADR-057 K5). Gönderimi açık her bağlantı için: kiracının hatırlatma ayarındaki zamanla (randevudan N saat,
/// aşıdan N gün önce; e-postayla aynı) adaylar ortak kuraldan (<see cref="ReminderCandidates"/>) seçilir, her aday için tek ileti
/// kaydı yazılır (Tenant + DedupeKey benzersiz: aynı hatırlatma iki kez yazılamaz), sonra vakti gelen iletiler
/// <see cref="WhatsAppMessageSender"/> ile gönderilir. E-posta kanalı ayrı anahtardır; ikisi açıksa ikisi de gider. Yalnız WhatsApp izni
/// olan müşteriye gider (<see cref="Client.AcceptsWhatsAppReminders"/>, ADR-057 K7); izin bekleyen ileti gönderilmeden kapanırsa atlanır.
/// </summary>
public sealed class WhatsAppReminderProcessor
{
    public const string InvalidPhoneReason = "Müşterinin geçerli bir cep telefonu yok; WhatsApp gönderilmedi.";
    public const string NoConsentReason = "Müşterinin WhatsApp'tan hatırlatma izni yok; gönderilmedi.";
    public const string StuckReason = "Gönderim sonucu doğrulanamadı; ileti iki kez gitmesin diye yeniden gönderilmedi.";

    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;
    private readonly WhatsAppMessageSender _sender;
    private readonly WhatsAppOptions _options;
    private readonly ILogger<WhatsAppReminderProcessor> _logger;
    private readonly TimeProvider _timeProvider;

    public WhatsAppReminderProcessor(
        AppDbContext db,
        ITenantScope tenantScope,
        WhatsAppMessageSender sender,
        IOptions<WhatsAppOptions> options,
        ILogger<WhatsAppReminderProcessor> logger,
        TimeProvider timeProvider)
    {
        _db = db;
        _tenantScope = tenantScope;
        _sender = sender;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task ProcessOnceAsync(CancellationToken ct)
    {
        if (!_options.Processor.Enabled)
            return;

        var now = Now();
        var batchSize = Math.Clamp(_options.Processor.BatchSize, 1, 500);

        // Gönderimi açık bağlantıları ve kiracı durumunu bulmak kiracılar arasıdır (ADR-040); iş kiracının kendi kapsamında döner.
        List<(Guid TenantId, Guid ClinicId)> targets;
        Dictionary<Guid, TenantSubscription> subscriptions;
        using (_tenantScope.AsSystem())
        {
            await FailStuckSendingAsync(now, ct);

            targets = await _db.WhatsAppConnections
                .AsNoTracking()
                .Where(c => c.Status == WhatsAppConnectionStatus.Connected && c.SendingEnabled && c.SendingBlockedReason == null
                    && c.ProtectedAccessToken != null)
                .Select(c => new ValueTuple<Guid, Guid>(c.TenantId, c.ClinicId))
                .ToListAsync(ct);
            var tenantIds = targets.Select(t => t.TenantId).Distinct().ToArray();
            var activeTenantIds = await _db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct);
            subscriptions = await _db.TenantSubscriptions.AsNoTracking().Where(s => activeTenantIds.Contains(s.TenantId)).ToDictionaryAsync(s => s.TenantId, ct);
        }

        foreach (var (tenantId, clinicId) in targets)
        {
            if (!subscriptions.TryGetValue(tenantId, out var subscription)
                || !TenantSubscriptionEffectiveWriteEvaluator.WriteAllowed(TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus(subscription, now)))
            {
                continue;
            }

            using var tenant = _tenantScope.UseTenant(tenantId);
            try
            {
                await ProcessClinicAsync(tenantId, clinicId, now, batchSize, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "WhatsApp hatırlatma turu başarısız. Tenant={TenantId} Clinic={ClinicId}", tenantId, clinicId);
                _db.ChangeTracker.Clear();
            }
        }
    }

    private async Task ProcessClinicAsync(Guid tenantId, Guid clinicId, DateTime now, int batchSize, CancellationToken ct)
    {
        var connection = await _db.WhatsAppConnections.FirstOrDefaultAsync(c => c.TenantId == tenantId && c.ClinicId == clinicId, ct);
        if (connection is null || !connection.CanSendReminders)
            return;

        var clinic = await _db.Clinics.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.Id == clinicId)
            .Select(c => new { c.Name, c.Phone })
            .FirstOrDefaultAsync(ct);
        // Şablon klinik telefonunu taşır; telefon yoksa ileti yazılmaz (panel "klinik telefonu eksik" der), eklenince adaylar gelir.
        if (clinic is null || string.IsNullOrWhiteSpace(clinic.Phone))
            return;

        var settings = await _db.TenantReminderSettings.AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenantId, ct);
        if (settings is { AppointmentRemindersEnabled: true })
            await ScheduleAppointmentsAsync(connection, clinic.Name, clinic.Phone, settings.AppointmentReminderHoursBefore, now, batchSize, ct);
        if (settings is { VaccinationRemindersEnabled: true })
            await ScheduleVaccinationsAsync(connection, clinic.Name, clinic.Phone, settings.VaccinationReminderDaysBefore, now, batchSize, ct);

        await SendDueAsync(connection, now, batchSize, ct);
    }

    private async Task ScheduleAppointmentsAsync(
        WhatsAppConnection connection, string clinicName, string clinicPhone, int hoursBefore, DateTime now, int batchSize, CancellationToken ct)
    {
        if (!OwnerNotificationChannelPolicy.ShouldSend(OwnerNotificationType.AppointmentReminder, OwnerNotificationChannel.WhatsApp, false, true))
            return;

        var tenantId = connection.TenantId;
        var consentedPetIds = ConsentedPetIds(tenantId);
        var candidates = await ReminderCandidates.DueAppointments(_db, tenantId, now, hoursBefore)
            .Where(a => a.ClinicId == connection.ClinicId
                && consentedPetIds.Contains(a.PetId)
                && !_db.WhatsAppMessages.Any(m => m.TenantId == tenantId
                    && m.Kind == WhatsAppMessageKind.AppointmentReminder
                    && m.SourceEntityId == a.Id
                    && m.ExpiresAtUtc == a.ScheduledAtUtc))
            .OrderBy(a => a.ScheduledAtUtc)
            .Select(a => new Candidate(a.Id, a.PetId, a.ScheduledAtUtc))
            .Take(batchSize)
            .ToListAsync(ct);

        await WriteMessagesAsync(
            connection,
            WhatsAppMessageKind.AppointmentReminder,
            candidates,
            c => $"wa:appointment:{c.SourceId:D}:at:{c.AtUtc:yyyyMMddHHmmssfffffff}",
            (c, pet) => WhatsAppTemplateCatalog.AppointmentParameters(pet, WhatsAppTime.ToLocalText(c.AtUtc), clinicName, clinicPhone),
            connection.AppointmentTemplateName,
            now,
            ct);
    }

    private async Task ScheduleVaccinationsAsync(
        WhatsAppConnection connection, string clinicName, string clinicPhone, int daysBefore, DateTime now, int batchSize, CancellationToken ct)
    {
        if (!OwnerNotificationChannelPolicy.ShouldSend(OwnerNotificationType.VaccinationReminder, OwnerNotificationChannel.WhatsApp, false, true))
            return;

        var tenantId = connection.TenantId;
        var excluded = await ReminderCandidates.NextDueIdsWithoutReminderAsync(_db, tenantId, now, daysBefore, ct);
        var consentedPetIds = ConsentedPetIds(tenantId);
        var candidates = await ReminderCandidates.DueVaccinations(_db, tenantId, now, daysBefore, excluded)
            .Where(v => v.ClinicId == connection.ClinicId
                && consentedPetIds.Contains(v.PetId)
                && !_db.WhatsAppMessages.Any(m => m.TenantId == tenantId
                    && m.Kind == WhatsAppMessageKind.VaccinationReminder
                    && m.SourceEntityId == v.Id
                    && m.ExpiresAtUtc == v.DueAtUtc))
            .OrderBy(v => v.DueAtUtc)
            .Select(v => new Candidate(v.Id, v.PetId, v.DueAtUtc!.Value))
            .Take(batchSize)
            .ToListAsync(ct);

        await WriteMessagesAsync(
            connection,
            WhatsAppMessageKind.VaccinationReminder,
            candidates,
            c => $"wa:vaccination:{c.SourceId:D}:due:{c.AtUtc:yyyyMMddHHmmssfffffff}",
            (c, pet) => WhatsAppTemplateCatalog.VaccinationParameters(pet, WhatsAppTime.ToLocalDateText(c.AtUtc), clinicName, clinicPhone),
            connection.VaccinationTemplateName,
            now,
            ct);
    }

    /// <summary>
    /// Her aday için ileti kaydı: geçerli cep telefonu yoksa "atlandı" (nedeniyle geçmişte görünür, yeniden denenmez); süresi hatırlatılan
    /// anda biter (randevu saati / aşı vadesi). Aynı anahtar başka bir turda yazıldıysa benzersiz dizin kaydı reddeder, atlanır.
    /// </summary>
    private async Task WriteMessagesAsync(
        WhatsAppConnection connection,
        WhatsAppMessageKind kind,
        IReadOnlyList<Candidate> candidates,
        Func<Candidate, string> dedupeKey,
        Func<Candidate, string, IReadOnlyList<string>> parameters,
        string templateName,
        DateTime now,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
            return;

        var petIds = candidates.Select(c => c.PetId).Distinct().ToArray();
        var pets = await _db.Pets.AsNoTracking()
            .Where(p => p.TenantId == connection.TenantId && petIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.ClientId })
            .ToDictionaryAsync(p => p.Id, ct);
        var clientIds = pets.Values.Select(p => p.ClientId).Distinct().ToArray();
        var phones = await _db.Clients.AsNoTracking()
            .Where(c => c.TenantId == connection.TenantId && clientIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Phone })
            .ToDictionaryAsync(c => c.Id, c => c.Phone, ct);

        foreach (var candidate in candidates)
        {
            if (!pets.TryGetValue(candidate.PetId, out var pet))
                continue;
            phones.TryGetValue(pet.ClientId, out var rawPhone);
            var phone = TurkishMobilePhone.TryNormalize(rawPhone, out var normalized) ? normalized : null;

            var message = WhatsAppMessage.Create(
                connection.TenantId,
                connection.ClinicId,
                kind,
                candidate.SourceId,
                pet.ClientId,
                phone ?? string.Empty,
                templateName,
                connection.TemplateLanguage,
                WhatsAppTemplateCatalog.Serialize(phone is null ? [] : parameters(candidate, pet.Name)),
                dedupeKey(candidate),
                candidate.AtUtc,
                null,
                now);
            if (phone is null)
                message.MarkSkipped(InvalidPhoneReason, now);

            _db.WhatsAppMessages.Add(message);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Tekrar engeli (Tenant + DedupeKey): başka tur aynı hatırlatmayı yazmış.
                _db.Entry(message).State = EntityState.Detached;
            }
        }
    }

    private async Task SendDueAsync(WhatsAppConnection connection, DateTime now, int batchSize, CancellationToken ct)
    {
        var due = await _db.WhatsAppMessages
            .Where(m => m.TenantId == connection.TenantId && m.ClinicId == connection.ClinicId
                && m.Kind != WhatsAppMessageKind.Test
                && m.Status == WhatsAppMessageStatus.Pending
                && (m.NextAttemptAtUtc == null || m.NextAttemptAtUtc <= now))
            .OrderBy(m => m.NextAttemptAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);
        if (due.Count == 0)
            return;

        // İzin, ileti yazıldıktan sonra kapanmış olabilir (personel, portal ya da "İPTAL" yanıtı): o ileti gönderilmez.
        var clientIds = due.Where(m => m.ClientId.HasValue).Select(m => m.ClientId!.Value).Distinct().ToArray();
        var consented = await _db.Clients.AsNoTracking()
            .Where(c => c.TenantId == connection.TenantId && clientIds.Contains(c.Id))
            .Where(Client.AcceptsWhatsAppReminders)
            .Select(c => c.Id)
            .ToListAsync(ct);

        foreach (var message in due)
        {
            // Hesap düzeyinde sorun çıkınca (yetki, ödeme) kalan iletiler bu turda denenmez.
            if (!connection.CanSendReminders)
                break;
            if (message.ClientId is not { } clientId || !consented.Contains(clientId))
            {
                message.MarkSkipped(NoConsentReason, now);
                await _db.SaveChangesAsync(ct);
                continue;
            }

            await _sender.SendAsync(connection, message, ct);
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>"Gönderiliyor"da takılan ileti Meta'ya ulaşmış olabilir: yeniden gönderilmez, başarısız sayılır.</summary>
    private async Task FailStuckSendingAsync(DateTime now, CancellationToken ct)
    {
        var cutoff = now.AddMinutes(-Math.Max(5, _options.Processor.StuckSendingMinutes));
        var stuck = await _db.WhatsAppMessages
            .Where(m => m.Status == WhatsAppMessageStatus.Sending && m.SendingStartedAtUtc < cutoff)
            .Take(500)
            .ToListAsync(ct);
        if (stuck.Count == 0)
            return;

        foreach (var message in stuck)
            message.MarkFailed("Stuck", StuckReason, now);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>WhatsApp izni olan müşterilerin hayvanları; aday sorgusunun içindedir (izinsiz kayıt tur sınırına sayılmaz, ileti yazılmaz).</summary>
    private IQueryable<Guid> ConsentedPetIds(Guid tenantId)
    {
        var consentedClientIds = _db.Clients
            .Where(c => c.TenantId == tenantId)
            .Where(Client.AcceptsWhatsAppReminders)
            .Select(c => c.Id);
        return _db.Pets
            .Where(p => p.TenantId == tenantId && consentedClientIds.Contains(p.ClientId))
            .Select(p => p.Id);
    }

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;

    private sealed record Candidate(Guid SourceId, Guid PetId, DateTime AtUtc);
}
