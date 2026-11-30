using System.Globalization;
using Backend.Veteriner.Application.Appointments.Calendar;
using Backend.Veteriner.Application.Appointments.OwnerLinks;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.OwnerPortal.MarketingOptOut;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Application.Vaccinations.Specs;
using Ardalis.Specification.EntityFrameworkCore;
using Backend.Veteriner.Infrastructure.Persistence.Repositories;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Infrastructure.Reminders;

public sealed partial class ReminderProcessorService
{
    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;
    private readonly IReminderEmailOutboxEnqueuer _reminderEmailOutboxEnqueuer;
    private readonly AppointmentOwnerLinkIssuer _ownerLinks;
    private readonly MarketingOptOutLinkIssuer _optOutLinks;
    private readonly ReminderProcessorOptions _options;
    private readonly ILogger<ReminderProcessorService> _logger;
    private readonly TimeProvider _timeProvider;

    public ReminderProcessorService(
        AppDbContext db,
        ITenantScope tenantScope,
        IReminderEmailOutboxEnqueuer reminderEmailOutboxEnqueuer,
        AppointmentOwnerLinkIssuer ownerLinks,
        MarketingOptOutLinkIssuer optOutLinks,
        IOptions<ReminderProcessorOptions> options,
        ILogger<ReminderProcessorService> logger,
        TimeProvider timeProvider)
    {
        _db = db;
        _tenantScope = tenantScope;
        _reminderEmailOutboxEnqueuer = reminderEmailOutboxEnqueuer;
        _ownerLinks = ownerLinks;
        _optOutLinks = optOutLinks;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task ProcessOnceAsync(CancellationToken ct)
    {
        if (!_options.Enabled)
            return;

        var batchSize = Math.Clamp(_options.BatchSize, 1, 500);
        var legacyReconcileAfterMinutes = Math.Clamp(_options.LegacyEnqueuedReconcileAfterMinutes, 5, 24 * 60);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        // Hatırlatması açık kiracıları bulmak kiracılar arasıdır (ADR-040); her kiracının işi kendi kapsamında döner.
        List<TenantReminderSettings> settingsRows;
        List<ClinicReminderRule> ruleRows;
        HashSet<Guid> emailDisabledTenantIds;
        List<Guid> activeTenantIds;
        Guid[] tenantIds;
        Dictionary<Guid, TenantSubscription> subscriptionsByTenant;
        using (_tenantScope.AsSystem())
        {
            settingsRows = await _db.TenantReminderSettings
                .AsNoTracking()
                .Where(x => x.EmailChannelEnabled && (x.AppointmentRemindersEnabled || x.VaccinationRemindersEnabled))
                .ToListAsync(ct);

            // Otomatik hatırlatıcı (TIER-003): kural kliniğe bağlıdır, randevu/aşı anahtarından bağımsızdır; e-posta kanalı kiracı ayarıdır (kayıt yoksa açık).
            ruleRows = await _db.ClinicReminderRules.AsNoTracking().Where(r => r.IsEnabled).ToListAsync(ct);
            emailDisabledTenantIds = (await _db.TenantReminderSettings
                    .AsNoTracking()
                    .Where(x => !x.EmailChannelEnabled)
                    .Select(x => x.TenantId)
                    .ToListAsync(ct))
                .ToHashSet();

            tenantIds = settingsRows.Select(x => x.TenantId).Concat(ruleRows.Select(r => r.TenantId)).Distinct().ToArray();
            activeTenantIds = await _db.Tenants
                .AsNoTracking()
                .Where(t => tenantIds.Contains(t.Id) && t.IsActive)
                .Select(t => t.Id)
                .ToListAsync(ct);

            var subscriptions = await _db.TenantSubscriptions
                .AsNoTracking()
                .Where(s => activeTenantIds.Contains(s.TenantId))
                .ToListAsync(ct);
            subscriptionsByTenant = subscriptions.ToDictionary(x => x.TenantId);
        }

        foreach (var tenantId in tenantIds)
        {
            using var tenant = _tenantScope.UseTenant(tenantId);
            if (!activeTenantIds.Contains(tenantId))
                continue;

            if (!subscriptionsByTenant.TryGetValue(tenantId, out var sub))
                continue;

            var effective = TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus(sub, nowUtc);
            if (!TenantSubscriptionEffectiveWriteEvaluator.WriteAllowed(effective))
                continue;

            // Deneme kiracısında günlük e-posta tavanı (TRIAL-004); randevu, aşı ve otomatik hatırlatıcı aynı bütçeyi paylaşır.
            var dailyBudget = await LoadDailyEmailBudgetAsync(tenantId, sub, nowUtc, ct);

            var settings = settingsRows.FirstOrDefault(x => x.TenantId == tenantId);
            if (settings is { AppointmentRemindersEnabled: true })
            {
                await ProcessAppointmentRemindersAsync(
                    settings.TenantId,
                    settings.AppointmentReminderHoursBefore,
                    nowUtc,
                    batchSize,
                    dailyBudget,
                    ct);
            }

            if (settings is { VaccinationRemindersEnabled: true })
            {
                await ProcessVaccinationRemindersAsync(
                    settings.TenantId,
                    settings.VaccinationReminderDaysBefore,
                    nowUtc,
                    batchSize,
                    dailyBudget,
                    ct);
            }

            // Paket düşünce kurallar silinmez, yalnız çalışmaz (PLAN_FEATURES_API_CONTRACT.md §4).
            if (!emailDisabledTenantIds.Contains(tenantId) && TenantPlanFeatureEvaluator.IsEnabled(sub, PlanFeature.AutomatedReminders))
            {
                foreach (var rule in ruleRows.Where(r => r.TenantId == tenantId))
                    await ProcessAutomatedRuleAsync(rule, nowUtc, batchSize, dailyBudget, ct);
            }
        }

        // Gönderim günlüğü uzlaştırması outbox durumuna göre tüm kiracıların günlüklerini tarar.
        using (_tenantScope.AsSystem())
        {
            await SyncEnqueuedDispatchLogsWithOutboxStatusAsync(batchSize, nowUtc, ct);
            await ReconcileLegacyEnqueuedLogsWithoutOutboxIdAsync(batchSize, nowUtc, legacyReconcileAfterMinutes, ct);
        }
    }

    private async Task ProcessAppointmentRemindersAsync(
        Guid tenantId,
        int hoursBefore,
        DateTime nowUtc,
        int batchSize,
        DailyEmailBudget dailyBudget,
        CancellationToken ct)
    {
        // Reminder due = ScheduledAtUtc - hoursBefore. Include "missed window": reminder time may be in the past
        // as long as the appointment is still in the future and within the lookahead (ScheduledAtUtc <= now + hoursBefore).
        var maxScheduledUtc = nowUtc.AddHours(hoursBefore);
        var dedupeSuffix = AppointmentDedupeSuffix(hoursBefore);
        var eligiblePetIds = ReminderEligiblePetIds(tenantId);

        // Günlüğü yazılmış aday tur sınırına (batchSize) sayılmaz: aksi halde pencerede batchSize'dan fazla aday varken
        // aynı ilk adaylar her turda yeniden seçilir ve kalanlar hiç değerlendirilmez.
        // Tekrar engeli randevu saatine de bağlıdır: yeniden zamanlanan randevuya yeni saat için bir hatırlatma (yeni bağlantılarla)
        // gider; eski saatin günlüğü kalır. Saat anahtara eklenmeden önce yazılmış günlükler ScheduledForUtc ile eşleşir.
        var candidates = await _db.Appointments
            .AsNoTracking()
            .Where(a => a.TenantId == tenantId
                && a.Status == AppointmentStatus.Scheduled
                && a.ScheduledAtUtc > nowUtc
                && a.ScheduledAtUtc <= maxScheduledUtc
                && eligiblePetIds.Contains(a.PetId)
                && (a.ImportBatchId == null
                    || _db.ImportBatches.Any(b => b.Id == a.ImportBatchId && b.RemindersReleasedAtUtc != null))
                && !_db.ReminderDispatchLogs.Any(l => l.TenantId == tenantId
                    && l.SourceEntityType == ReminderSourceEntityType.Appointment
                    && l.SourceEntityId == a.Id
                    && l.ScheduledForUtc == a.ScheduledAtUtc
                    && l.DedupeKey.EndsWith(dedupeSuffix)))
            .OrderBy(a => a.ScheduledAtUtc)
            .Select(a => new AppointmentReminderCandidateRow(a.Id, a.ClinicId, a.PetId, a.ScheduledAtUtc, a.DurationMinutes, a.AppointmentType))
            .Take(batchSize)
            .ToListAsync(ct);

        if (candidates.Count == 0)
            return;

        var petIds = candidates.Select(x => x.PetId).Distinct().ToArray();
        var petRows = await _db.Pets
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId && petIds.Contains(p.Id))
            .Select(p => new PetClientRow(p.Id, p.ClientId, p.Name))
            .ToListAsync(ct);
        var petById = petRows.ToDictionary(x => x.PetId);

        var clientIds = petRows.Select(x => x.ClientId).Distinct().ToArray();
        var clientRows = await _db.Clients
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && clientIds.Contains(c.Id))
            .Select(c => new ClientRecipientRow(c.Id, c.FullName, c.Email))
            .ToListAsync(ct);
        var clientById = clientRows.ToDictionary(x => x.ClientId);

        var clinicIds = candidates.Select(x => x.ClinicId).Distinct().ToArray();
        var clinicRows = await _db.Clinics
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && clinicIds.Contains(c.Id))
            .Select(c => new ClinicContactRow(c.Id, c.Name, c.Phone, c.Address, c.District, c.City))
            .ToListAsync(ct);
        var clinicById = clinicRows.ToDictionary(x => x.ClinicId);

        // TIER-019: ayar kaydı yoksa iptal bağlantısı açıktır (ClinicAppointmentSettings.DefaultOwnerCancelLinkEnabled).
        var cancelLinkDisabledClinicIds = (await _db.ClinicAppointmentSettings
                .AsNoTracking()
                .Where(s => s.TenantId == tenantId && clinicIds.Contains(s.ClinicId) && !s.OwnerCancelLinkEnabled)
                .Select(s => s.ClinicId)
                .ToListAsync(ct))
            .ToHashSet();

        var dedupeKeys = candidates
            .Select(c => BuildAppointmentDedupeKey(c.AppointmentId, c.ScheduledAtUtc, hoursBefore))
            .Distinct()
            .ToArray();
        var existingDedupe = await _db.ReminderDispatchLogs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && dedupeKeys.Contains(x.DedupeKey))
            .Select(x => x.DedupeKey)
            .ToListAsync(ct);
        var dedupeSet = existingDedupe.ToHashSet(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var dedupeKey = BuildAppointmentDedupeKey(candidate.AppointmentId, candidate.ScheduledAtUtc, hoursBefore);
            if (dedupeSet.Contains(dedupeKey))
                continue;

            var reminderDueAtUtc = candidate.ScheduledAtUtc.AddHours(-hoursBefore);
            var pet = petById.TryGetValue(candidate.PetId, out var petRow) ? petRow : null;
            var client = pet is null
                ? null
                : clientById.TryGetValue(pet.ClientId, out var clientRow) ? clientRow : null;
            var clinic = clinicById.TryGetValue(candidate.ClinicId, out var clinicRow) ? clinicRow : null;
            var clinicName = clinic?.Name ?? "Klinik";

            var recipientEmail = client?.Email?.Trim().ToLowerInvariant() ?? string.Empty;
            var recipientName = string.IsNullOrWhiteSpace(client?.FullName) ? "Müşterimiz" : client!.FullName.Trim();
            var petName = string.IsNullOrWhiteSpace(pet?.Name) ? "Dostunuz" : pet!.Name.Trim();

            var log = new ReminderDispatchLog(
                tenantId,
                candidate.ClinicId,
                ReminderType.Appointment,
                ReminderSourceEntityType.Appointment,
                candidate.AppointmentId,
                recipientEmail,
                recipientName,
                candidate.ScheduledAtUtc,
                reminderDueAtUtc,
                ReminderDispatchStatus.Pending,
                dedupeKey,
                nowUtc);

            if (string.IsNullOrWhiteSpace(recipientEmail))
            {
                log.MarkSkipped("Recipient email is missing", nowUtc);
                if (await TryInsertLogAsync(log, ct))
                    dedupeSet.Add(dedupeKey);
                continue;
            }

            if (!dailyBudget.TryConsume())
            {
                log.MarkSkipped(TrialLimits.ReminderDailyLimitSkipReason, nowUtc);
                if (await TryInsertLogAsync(log, ct))
                    dedupeSet.Add(dedupeKey);
                continue;
            }

            // TIER-019: e-postada tek kullanımlık "onayla / iptal et" bağlantısı; TIER-020: "takvime ekle" (Google Takvim ve
            // .ics bağlantısı). Bağlantılar e-posta ve günlükle aynı kayıtta yazılır.
            var links = new List<AppointmentOwnerLink>(2);
            try
            {
                var issued = _ownerLinks.Issue(tenantId, candidate.ClinicId, candidate.AppointmentId, candidate.ScheduledAtUtc, nowUtc);
                var calendarLink = _ownerLinks.IssueCalendar(tenantId, candidate.ClinicId, candidate.AppointmentId, candidate.ScheduledAtUtc, nowUtc);
                var calendarEvent = AppointmentCalendarEvent.Create(
                    candidate.AppointmentId,
                    candidate.ScheduledAtUtc,
                    candidate.DurationMinutes,
                    clinicName,
                    clinic?.Address,
                    clinic?.District,
                    clinic?.City,
                    clinic?.Phone,
                    pet?.Name);
                var body = AppointmentReminderEmail.Body(
                    recipientName,
                    petName,
                    clinicName,
                    FormatForDisplay(candidate.ScheduledAtUtc),
                    issued,
                    cancelLinkEnabled: !cancelLinkDisabledClinicIds.Contains(candidate.ClinicId),
                    clinic?.Phone,
                    AppointmentCalendar.EmailLines(AppointmentCalendar.GoogleUrl(calendarEvent), calendarLink?.IcsUrl));

                var outboxMessageId = await _reminderEmailOutboxEnqueuer.EnqueueReminderEmailAsync(
                    recipientEmail,
                    AppointmentReminderEmail.Subject,
                    body,
                    isHtml: false,
                    ct);
                log.MarkEnqueued(nowUtc, outboxMessageId);
                links.Add(issued.Link);
                if (calendarLink is not null)
                    links.Add(calendarLink.Link);
                _db.AppointmentOwnerLinks.AddRange(links);
            }
            catch (Exception ex)
            {
                log.MarkFailed(ex.Message, nowUtc);
                _logger.LogWarning(ex, "Appointment reminder enqueue failed. Tenant={TenantId} Appointment={AppointmentId}", tenantId, candidate.AppointmentId);
            }

            if (await TryInsertLogAsync(log, ct, detachOutboxMessageIdOnConflict: log.OutboxMessageId, detachLinksOnConflict: links))
                dedupeSet.Add(dedupeKey);
        }
    }

    private async Task ProcessVaccinationRemindersAsync(
        Guid tenantId,
        int daysBefore,
        DateTime nowUtc,
        int batchSize,
        DailyEmailBudget dailyBudget,
        CancellationToken ct)
    {
        // Reminder due = DueAtUtc - daysBefore. Include "missed window": reminder time may be in the past
        // as long as DueAtUtc is still in the future and within the lookahead (DueAtUtc <= now + daysBefore).
        var maxDueUtc = nowUtc.AddDays(daysBefore);
        var dedupeSuffix = VaccinationDedupeSuffix(daysBefore);
        var eligiblePetIds = ReminderEligiblePetIds(tenantId);
        var excludedNextDueIds = await NextDueIdsWithoutReminderAsync(tenantId, nowUtc, maxDueUtc, ct);

        // ADR-019 K3 (dışlamanın tek yeri): içe aktarılan aşı, partisinin hatırlatmaları yönetici tarafından serbest
        // bırakılana kadar aday değildir; dışlanan kayıt için dispatch log da yazılmaz. Günlüğü yazılmış aday tur
        // sınırına sayılmaz (randevu ile aynı gerekçe; içe aktarılan aşıların vadesi aynı ana düşer).
        // Vadeli aşı tanımı VaccinationDueRule: planlı aşı ve karşılanmamış sonraki tarih (dışlananlar NextDueIdsWithoutReminderAsync).
        var candidates = await _db.Vaccinations
            .AsNoTracking()
            .Where(v => v.TenantId == tenantId
                && (v.Status == VaccinationStatus.Scheduled
                    || (v.Status == VaccinationStatus.Applied && v.AppliedAtUtc != null && !excludedNextDueIds.Contains(v.Id)))
                && v.DueAtUtc.HasValue
                && v.DueAtUtc.Value > nowUtc
                && v.DueAtUtc.Value <= maxDueUtc
                && eligiblePetIds.Contains(v.PetId)
                && (v.ImportBatchId == null
                    || _db.ImportBatches.Any(b => b.Id == v.ImportBatchId && b.RemindersReleasedAtUtc != null))
                && !_db.ReminderDispatchLogs.Any(l => l.TenantId == tenantId
                    && l.SourceEntityType == ReminderSourceEntityType.Vaccination
                    && l.SourceEntityId == v.Id
                    && l.DedupeKey.EndsWith(dedupeSuffix)))
            .OrderBy(v => v.DueAtUtc)
            .Select(v => new VaccinationReminderCandidateRow(
                v.Id,
                v.ClinicId,
                v.PetId,
                v.DueAtUtc!.Value,
                v.VaccineName,
                v.Status))
            .Take(batchSize)
            .ToListAsync(ct);

        if (candidates.Count == 0)
            return;

        var petIds = candidates.Select(x => x.PetId).Distinct().ToArray();
        var petRows = await _db.Pets
            .AsNoTracking()
            .Where(p => p.TenantId == tenantId && petIds.Contains(p.Id))
            .Select(p => new PetClientRow(p.Id, p.ClientId, p.Name))
            .ToListAsync(ct);
        var petById = petRows.ToDictionary(x => x.PetId);

        var clientIds = petRows.Select(x => x.ClientId).Distinct().ToArray();
        var clientRows = await _db.Clients
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && clientIds.Contains(c.Id))
            .Select(c => new ClientRecipientRow(c.Id, c.FullName, c.Email))
            .ToListAsync(ct);
        var clientById = clientRows.ToDictionary(x => x.ClientId);

        var clinicIds = candidates.Select(x => x.ClinicId).Distinct().ToArray();
        var clinicRows = await _db.Clinics
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && clinicIds.Contains(c.Id))
            .Select(c => new ClinicNameRow(c.Id, c.Name, c.Phone))
            .ToListAsync(ct);
        var clinicById = clinicRows.ToDictionary(x => x.ClinicId);
        // Online randevu açık kliniğin kendi bağlantısı (ADR-042 K1); kapalıysa e-postada yalnız telefon.
        var bookingCodeByClinic = await _db.ClinicOnlineBookingSettings
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId && clinicIds.Contains(s.ClinicId) && s.IsEnabled)
            .ToDictionaryAsync(s => s.ClinicId, s => s.BookingCode, ct);

        var dedupeKeys = candidates
            .Select(c => BuildVaccinationDedupeKey(c.VaccinationId, daysBefore))
            .Distinct()
            .ToArray();
        var existingDedupe = await _db.ReminderDispatchLogs
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && dedupeKeys.Contains(x.DedupeKey))
            .Select(x => x.DedupeKey)
            .ToListAsync(ct);
        var dedupeSet = existingDedupe.ToHashSet(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var dedupeKey = BuildVaccinationDedupeKey(candidate.VaccinationId, daysBefore);
            if (dedupeSet.Contains(dedupeKey))
                continue;

            var reminderDueAtUtc = candidate.DueAtUtc.AddDays(-daysBefore);
            var pet = petById.TryGetValue(candidate.PetId, out var petRow) ? petRow : null;
            var client = pet is null
                ? null
                : clientById.TryGetValue(pet.ClientId, out var clientRow) ? clientRow : null;
            var clinicRow = clinicById.GetValueOrDefault(candidate.ClinicId);
            var clinicName = clinicRow?.Name ?? "Klinik";

            var recipientEmail = client?.Email?.Trim().ToLowerInvariant() ?? string.Empty;
            var recipientName = string.IsNullOrWhiteSpace(client?.FullName) ? "Müşterimiz" : client!.FullName.Trim();
            var petName = string.IsNullOrWhiteSpace(pet?.Name) ? "Dostunuz" : pet!.Name.Trim();

            var log = new ReminderDispatchLog(
                tenantId,
                candidate.ClinicId,
                ReminderType.Vaccination,
                ReminderSourceEntityType.Vaccination,
                candidate.VaccinationId,
                recipientEmail,
                recipientName,
                candidate.DueAtUtc,
                reminderDueAtUtc,
                ReminderDispatchStatus.Pending,
                dedupeKey,
                nowUtc);

            if (string.IsNullOrWhiteSpace(recipientEmail))
            {
                log.MarkSkipped("Recipient email is missing", nowUtc);
                if (await TryInsertLogAsync(log, ct))
                    dedupeSet.Add(dedupeKey);
                continue;
            }

            if (!dailyBudget.TryConsume())
            {
                log.MarkSkipped(TrialLimits.ReminderDailyLimitSkipReason, nowUtc);
                if (await TryInsertLogAsync(log, ct))
                    dedupeSet.Add(dedupeKey);
                continue;
            }

            try
            {
                var subject = VaccinationReminderEmail.Subject;
                var body = VaccinationReminderEmail.Body(
                    recipientName,
                    petName,
                    candidate.VaccineName,
                    isPlanned: candidate.Status != VaccinationStatus.Applied,
                    FormatDueForDisplay(candidate.DueAtUtc),
                    clinicName,
                    clinicRow?.Phone,
                    bookingCodeByClinic.TryGetValue(candidate.ClinicId, out var bookingCode) ? _ownerLinks.OnlineBookingLink(bookingCode) : null);

                var outboxMessageId = await _reminderEmailOutboxEnqueuer.EnqueueReminderEmailAsync(
                    recipientEmail,
                    subject,
                    body,
                    isHtml: false,
                    ct);
                log.MarkEnqueued(nowUtc, outboxMessageId);
            }
            catch (Exception ex)
            {
                log.MarkFailed(ex.Message, nowUtc);
                _logger.LogWarning(ex, "Vaccination reminder enqueue failed. Tenant={TenantId} Vaccination={VaccinationId}", tenantId, candidate.VaccinationId);
            }

            if (await TryInsertLogAsync(log, ct, detachOutboxMessageIdOnConflict: log.OutboxMessageId))
                dedupeSet.Add(dedupeKey);
        }
    }

    /// <summary>
    /// Vadesi <c>(nowUtc, maxDueUtc]</c> içindeki sonraki tarihlerden hatırlatılmayacak olanlar: aynı aşı hayvana sonra uygulanmış ya da
    /// planlanmışsa karşılanmıştır (<see cref="VaccinationDueRule.IsNextDueFulfilled"/>; aynı aşı iki kez hatırlatılmaz, hatırlatma planlı
    /// kayıttan gider).
    /// </summary>
    private async Task<HashSet<Guid>> NextDueIdsWithoutReminderAsync(Guid tenantId, DateTime nowUtc, DateTime maxDueUtc, CancellationToken ct)
    {
        var sources = await _db.Vaccinations
            .AsNoTracking()
            .Where(v => v.TenantId == tenantId
                && v.Status == VaccinationStatus.Applied
                && v.AppliedAtUtc != null
                && v.DueAtUtc > nowUtc
                && v.DueAtUtc <= maxDueUtc)
            .Select(v => new VaccinationDose(v.Id, v.PetId, v.VaccineDefinitionId, v.VaccineName, v.AppliedAtUtc!.Value))
            .ToListAsync(ct);
        if (sources.Count == 0)
            return [];

        var petIds = sources.Select(s => s.PetId).Distinct().ToArray();
        var closing = await _db.Vaccinations
            .WithSpecification(
                new NextDueClosingDosesForPetsSpec(tenantId, petIds, sources.Min(s => s.AtUtc)),
                TenantSafeSpecificationEvaluator.Instance)
            .ToListAsync(ct);

        return VaccinationDueRule.FulfilledNextDueIds(sources, closing);
    }

    /// <summary>
    /// ADR-020 S5 (dışlamanın tek yeri): vefat eden hayvan (<see cref="Pet.ReceivesCare"/>) ve hatırlatma istemeyen müşteri
    /// (<see cref="Client.AcceptsReminders"/>) aday değildir. Süzgeç aday sorgusunun içindedir: dışlanan kayıt tur sınırına
    /// (batchSize) sayılmaz ve dispatch log yazılmaz; durum geri alınırsa kayıt yeniden aday olur.
    /// </summary>
    private IQueryable<Guid> ReminderEligiblePetIds(Guid tenantId)
    {
        var acceptingClientIds = _db.Clients
            .Where(c => c.TenantId == tenantId)
            .Where(Client.AcceptsReminders)
            .Select(c => c.Id);

        return _db.Pets
            .Where(p => p.TenantId == tenantId && acceptingClientIds.Contains(p.ClientId))
            .Where(Pet.ReceivesCare)
            .Select(p => p.Id);
    }

    /// <summary>
    /// TRIAL-004: deneme kiracısında UTC gün içinde kuyruğa alınmış (Skipped dışı) günlük sayısı
    /// <see cref="TrialLimits.ReminderEmailsPerDay"/>'den düşülür; ücretli kiracıda bütçe sınırsızdır.
    /// </summary>
    private async Task<DailyEmailBudget> LoadDailyEmailBudgetAsync(
        Guid tenantId,
        TenantSubscription subscription,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (!TrialLimitPolicy.IsTrial(subscription))
            return DailyEmailBudget.Unlimited;

        var dayStartUtc = nowUtc.Date;
        var dayEndUtc = dayStartUtc.AddDays(1);
        var sentToday = await _db.ReminderDispatchLogs
            .AsNoTracking()
            .CountAsync(
                l => l.TenantId == tenantId
                    && l.Status != ReminderDispatchStatus.Skipped
                    && l.CreatedAtUtc >= dayStartUtc
                    && l.CreatedAtUtc < dayEndUtc,
                ct);

        return new DailyEmailBudget(Math.Max(0, TrialLimits.ReminderEmailsPerDay - sentToday));
    }

    private async Task SyncEnqueuedDispatchLogsWithOutboxStatusAsync(int batchSize, DateTime nowUtc, CancellationToken ct)
    {
        var enqueuedLogs = await _db.ReminderDispatchLogs
            .Where(x => x.Status == ReminderDispatchStatus.Enqueued && x.OutboxMessageId != null)
            .OrderBy(x => x.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        if (enqueuedLogs.Count == 0)
            return;

        var outboxIds = enqueuedLogs
            .Select(x => x.OutboxMessageId!.Value)
            .Distinct()
            .ToArray();

        var outboxById = await _db.OutboxMessages
            .AsNoTracking()
            .Where(x => outboxIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        var hasChanges = false;
        foreach (var log in enqueuedLogs)
        {
            if (log.OutboxMessageId is null)
                continue;

            if (!outboxById.TryGetValue(log.OutboxMessageId.Value, out var outbox))
                continue;

            if (outbox.ProcessedAtUtc.HasValue)
            {
                log.MarkSent(outbox.ProcessedAtUtc.Value, nowUtc);
                hasChanges = true;
                continue;
            }

            if (outbox.DeadLetterAtUtc.HasValue)
            {
                log.MarkFailed(
                    outbox.DeadLetterAtUtc.Value,
                    BuildOutboxFailureSummary(outbox),
                    nowUtc);
                hasChanges = true;
            }
        }

        if (hasChanges)
            await SaveAsync(ct);
    }

    private async Task ReconcileLegacyEnqueuedLogsWithoutOutboxIdAsync(
        int batchSize,
        DateTime nowUtc,
        int staleAfterMinutes,
        CancellationToken ct)
    {
        var cutoffUtc = nowUtc.AddMinutes(-staleAfterMinutes);
        var legacyLogs = await _db.ReminderDispatchLogs
            .Where(x => x.Status == ReminderDispatchStatus.Enqueued
                        && x.OutboxMessageId == null
                        && x.CreatedAtUtc <= cutoffUtc)
            .OrderBy(x => x.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        if (legacyLogs.Count == 0)
            return;

        const string message = "Gönderim sonucu doğrulanamadı. Lütfen gerekirse yeniden hatırlatma oluşturun.";
        foreach (var log in legacyLogs)
            log.MarkFailed(nowUtc, message, nowUtc);

        await SaveAsync(ct);
    }

    private async Task<bool> TryInsertLogAsync(
        ReminderDispatchLog log,
        CancellationToken ct,
        Guid? detachOutboxMessageIdOnConflict = null,
        IReadOnlyCollection<object>? detachLinksOnConflict = null)
    {
        try
        {
            await _db.ReminderDispatchLogs.AddAsync(log, ct);
            await SaveAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsDedupeConflict(ex))
        {
            _db.Entry(log).State = EntityState.Detached;
            if (detachOutboxMessageIdOnConflict.HasValue)
            {
                var outboxEntry = _db.ChangeTracker.Entries<OutboxMessage>()
                    .FirstOrDefault(x => x.Entity.Id == detachOutboxMessageIdOnConflict.Value && x.State == EntityState.Added);
                if (outboxEntry is not null)
                    outboxEntry.State = EntityState.Detached;
            }

            // Aynı iletinin bağlantıları (randevu onayla/iptal ve takvim ya da ticari ileti reddi) tekrar engelinde yazılmaz.
            foreach (var link in detachLinksOnConflict ?? [])
                _db.Entry(link).State = EntityState.Detached;

            _logger.LogDebug("Reminder dedupe conflict skipped. Tenant={TenantId} DedupeKey={DedupeKey}", log.TenantId, log.DedupeKey);
            return false;
        }
    }

    private static string BuildOutboxFailureSummary(OutboxMessage outboxMessage)
    {
        if (!string.IsNullOrWhiteSpace(outboxMessage.LastError))
            return outboxMessage.LastError!;
        if (!string.IsNullOrWhiteSpace(outboxMessage.Error))
            return outboxMessage.Error!.Length > 1000 ? outboxMessage.Error[..1000] : outboxMessage.Error;
        return "Outbox message moved to dead-letter.";
    }

    /// <summary>
    /// Geçici hatada (kilitlenme vb.) aynı bağlamda yeniden kaydeder: başarısız <c>SaveChanges</c> izleyicideki kayıtları korur,
    /// outbox tamponu ilk denemede boşaltıldığından ileti iki kez eklenmez. Tekrar engeli (benzersiz anahtar) geçici sayılmaz.
    /// </summary>
    private Task<int> SaveAsync(CancellationToken ct)
        => TransientSqlRetry.ExecuteAsync(_db.SaveChangesAsync, _logger, "reminder-save", ct);

    private static bool IsDedupeConflict(DbUpdateException ex)
        => ex.InnerException?.Message.Contains("IX_ReminderDispatchLogs_TenantId_DedupeKey", StringComparison.OrdinalIgnoreCase) == true
           || ex.Message.Contains("IX_ReminderDispatchLogs_TenantId_DedupeKey", StringComparison.OrdinalIgnoreCase);

    private static string BuildAppointmentDedupeKey(Guid appointmentId, DateTime scheduledAtUtc, int hoursBefore)
        => $"appointment:{appointmentId:D}:at:{scheduledAtUtc:yyyyMMddHHmmssfffffff}{AppointmentDedupeSuffix(hoursBefore)}";

    private static string AppointmentDedupeSuffix(int hoursBefore) => $":hours-before:{hoursBefore}";

    private static string BuildVaccinationDedupeKey(Guid vaccinationId, int daysBefore)
        => $"vaccination:{vaccinationId:D}{VaccinationDedupeSuffix(daysBefore)}";

    private static string VaccinationDedupeSuffix(int daysBefore) => $":days-before:{daysBefore}";

    /// <summary>Aşı vadesi: saat gece yarısıysa yalnız gün (vade günü), değilse gün ve saat (saati belli plan).</summary>
    private static string FormatDueForDisplay(DateTime utcDateTime)
    {
        var local = OperationDayBounds.ToLocal(utcDateTime);
        return local.TimeOfDay == TimeSpan.Zero
            ? local.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatForDisplay(DateTime utcDateTime)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time");
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc), tz);
            return local.ToString("dd.MM.yyyy HH:mm");
        }
        catch
        {
            return DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc).ToString("dd.MM.yyyy HH:mm 'UTC'");
        }
    }

    private sealed record AppointmentReminderCandidateRow(
        Guid AppointmentId,
        Guid ClinicId,
        Guid PetId,
        DateTime ScheduledAtUtc,
        int DurationMinutes,
        AppointmentType AppointmentType);

    private sealed record VaccinationReminderCandidateRow(
        Guid VaccinationId,
        Guid ClinicId,
        Guid PetId,
        DateTime DueAtUtc,
        string VaccineName,
        VaccinationStatus Status);

    /// <summary>Kiracının bu turda kalan günlük e-posta hakkı; <c>null</c> kalan = sınırsız.</summary>
    private sealed class DailyEmailBudget
    {
        public static DailyEmailBudget Unlimited { get; } = new(null);

        private int? _remaining;

        public DailyEmailBudget(int? remaining) => _remaining = remaining;

        public bool TryConsume()
        {
            if (_remaining is null)
                return true;
            if (_remaining <= 0)
                return false;

            _remaining--;
            return true;
        }
    }

    private sealed record PetClientRow(Guid PetId, Guid ClientId, string Name);
    private sealed record ClientRecipientRow(Guid ClientId, string FullName, string? Email);
    private sealed record ClinicNameRow(Guid ClinicId, string Name, string? Phone);
    private sealed record ClinicContactRow(Guid ClinicId, string Name, string? Phone, string? Address, string? District, string City);
}
