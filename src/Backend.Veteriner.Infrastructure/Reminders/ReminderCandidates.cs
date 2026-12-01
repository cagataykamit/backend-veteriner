using Ardalis.Specification.EntityFrameworkCore;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Application.Vaccinations.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Reminders;

/// <summary>
/// Randevu ve aşı hatırlatmasının aday kuralı — kanaldan bağımsız tek yer (e-posta <see cref="ReminderProcessorService"/>, WhatsApp
/// <see cref="WhatsApp.WhatsAppReminderProcessor"/>). Kanal yalnız kendi tekrar engelini ve alıcı bilgisini ekler.
/// </summary>
internal static class ReminderCandidates
{
    /// <summary>
    /// Randevu hatırlatması: planlı, saati <c>(now, now + hoursBefore]</c> içinde ("kaçırılan pencere" dahil: hatırlatma anı geçmiş ama
    /// randevu hâlâ gelecekte), hayvan aday, içe aktarılmışsa partinin hatırlatmaları serbest bırakılmış.
    /// </summary>
    public static IQueryable<Appointment> DueAppointments(AppDbContext db, Guid tenantId, DateTime nowUtc, int hoursBefore)
    {
        var maxScheduledUtc = nowUtc.AddHours(hoursBefore);
        var eligiblePetIds = EligiblePetIds(db, tenantId);
        return db.Appointments
            .AsNoTracking()
            .Where(a => a.TenantId == tenantId
                && a.Status == AppointmentStatus.Scheduled
                && a.ScheduledAtUtc > nowUtc
                && a.ScheduledAtUtc <= maxScheduledUtc
                && eligiblePetIds.Contains(a.PetId)
                && (a.ImportBatchId == null
                    || db.ImportBatches.Any(b => b.Id == a.ImportBatchId && b.RemindersReleasedAtUtc != null)));
    }

    /// <summary>
    /// Aşı hatırlatması: vadesi <c>(now, now + daysBefore]</c> içinde planlı aşı ya da karşılanmamış sonraki doz
    /// (<paramref name="excludedNextDueIds"/>, <see cref="NextDueIdsWithoutReminderAsync"/>); ADR-019 K3: içe aktarılan aşı partisi serbest
    /// bırakılana kadar aday değildir.
    /// </summary>
    public static IQueryable<Vaccination> DueVaccinations(
        AppDbContext db, Guid tenantId, DateTime nowUtc, int daysBefore, IReadOnlyCollection<Guid> excludedNextDueIds)
    {
        var maxDueUtc = nowUtc.AddDays(daysBefore);
        var eligiblePetIds = EligiblePetIds(db, tenantId);
        return db.Vaccinations
            .AsNoTracking()
            .Where(v => v.TenantId == tenantId
                && (v.Status == VaccinationStatus.Scheduled
                    || (v.Status == VaccinationStatus.Applied && v.AppliedAtUtc != null && !excludedNextDueIds.Contains(v.Id)))
                && v.DueAtUtc.HasValue
                && v.DueAtUtc.Value > nowUtc
                && v.DueAtUtc.Value <= maxDueUtc
                && eligiblePetIds.Contains(v.PetId)
                && (v.ImportBatchId == null
                    || db.ImportBatches.Any(b => b.Id == v.ImportBatchId && b.RemindersReleasedAtUtc != null)));
    }

    /// <summary>
    /// Vadesi <c>(nowUtc, now + daysBefore]</c> içindeki sonraki tarihlerden hatırlatılmayacak olanlar: aynı aşı hayvana sonra uygulanmış
    /// ya da planlanmışsa karşılanmıştır (<see cref="VaccinationDueRule.IsNextDueFulfilled"/>; aynı aşı iki kez hatırlatılmaz, hatırlatma
    /// planlı kayıttan gider).
    /// </summary>
    public static async Task<HashSet<Guid>> NextDueIdsWithoutReminderAsync(
        AppDbContext db, Guid tenantId, DateTime nowUtc, int daysBefore, CancellationToken ct)
    {
        var maxDueUtc = nowUtc.AddDays(daysBefore);
        var sources = await db.Vaccinations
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
        var closing = await db.Vaccinations
            .WithSpecification(
                new NextDueClosingDosesForPetsSpec(tenantId, petIds, sources.Min(s => s.AtUtc)),
                TenantSafeSpecificationEvaluator.Instance)
            .ToListAsync(ct);

        return VaccinationDueRule.FulfilledNextDueIds(sources, closing);
    }

    /// <summary>
    /// ADR-020 S5 (dışlamanın tek yeri): vefat eden hayvan (<see cref="Pet.ReceivesCare"/>) ve hatırlatma istemeyen müşteri
    /// (<see cref="Client.AcceptsReminders"/>) hiçbir kanalda aday değildir. Filtre aday sorgusunun içindedir: dışlanan kayıt tur sınırına
    /// (batchSize) sayılmaz ve günlük yazılmaz; durum geri alınırsa kayıt yeniden aday olur.
    /// </summary>
    public static IQueryable<Guid> EligiblePetIds(AppDbContext db, Guid tenantId)
    {
        var acceptingClientIds = db.Clients
            .Where(c => c.TenantId == tenantId)
            .Where(Client.AcceptsReminders)
            .Select(c => c.Id);

        return db.Pets
            .Where(p => p.TenantId == tenantId && acceptingClientIds.Contains(p.ClientId))
            .Where(Pet.ReceivesCare)
            .Select(p => p.Id);
    }
}
