using Backend.Veteriner.Application.Imports.Mapping;

namespace Backend.Veteriner.Application.Imports.Reading;

/// <summary>Eski programın uygulanmış aşısı; sonraki aşı tarihi <see cref="ImportVaccineSchedule.Resolve{T}"/> ile atanır.</summary>
internal interface IImportAppliedVaccine
{
    /// <summary>Hasta anahtarı (kaynak hasta no ya da sahip + ad çifti); yapılacak aşıyla aynı tanım.</summary>
    string PetKey { get; }

    string Vaccine { get; }

    DateTime Start { get; }

    DateTime? DueAt { get; set; }
}

/// <summary>Eski programın yapılacak (planlı) aşısı; <typeparamref name="T"/> kaynağın kendi satır bilgisi.</summary>
internal readonly record struct ImportPlannedVaccine<T>(T Source, string PetKey, string Vaccine, DateTime Start);

/// <summary>Yapılacak aşının aktarılmama nedeni; cümlesi <see cref="ImportVaccineSchedule.Reason"/>.</summary>
internal enum ImportPlannedVaccineSkip
{
    /// <summary>Seride bu kayıttan sonra (ya da aynı gün) uygulama var: plan karşılanmış.</summary>
    CoveredByApplied,

    /// <summary>Serinin son uygulamasının sonraki aşı tarihi daha erken bir kayıttan alındı.</summary>
    AfterNextDue,

    /// <summary>Seride uygulama yok; aynı aşı için gecikmiş planlı aşıya ya da randevuya dönüşen daha erken kayıt var.</summary>
    ExtraPlanned,
}

/// <param name="DueDates">Sonraki aşı tarihi yapılacak kayıttan alınan uygulama sayısı.</param>
/// <param name="Appointments">Seride uygulama yok: gelecekteki ilk kayıt (randevu olur).</param>
/// <param name="Overdue">Seride uygulama yok: tarihi geçmiş ilk kayıt (gecikmiş planlı aşı olur).</param>
/// <param name="NotTransferred">Aktarılmayan kayıtlar nedeniyle; dönüştürücü bunları da satır olarak verir (sessizce düşmez).</param>
internal sealed record ImportVaccineScheduleResult<T>(
    int DueDates,
    IReadOnlyList<ImportPlannedVaccine<T>> Appointments,
    IReadOnlyList<ImportPlannedVaccine<T>> Overdue,
    IReadOnlyList<(ImportPlannedVaccine<T> Planned, ImportPlannedVaccineSkip Reason)> NotTransferred)
{
    public int Count(ImportPlannedVaccineSkip reason) => NotTransferred.Count(n => n.Reason == reason);
}

/// <summary>
/// Yapılacak aşı → aynı hastanın aynı aşı serisindeki (<see cref="ImportValueResolver.VaccineSeriesKey"/>) son uygulamasından sonraki en
/// erken kayıt, o uygulamanın sonraki aşı tarihi olur (geçmişte kalmışsa da: gecikmiş aşı). Seride uygulama yoksa tarihi geçmiş ilk kayıt
/// gecikmiş planlı aşı, gelecekteki ilk kayıt randevu olur. Kalan kayıtlar nedeniyle döner; dönüştürücü onları atlanacak satır olarak
/// verir (IMPORT_API_CONTRACT.md §13.2, §15.2). Kural tek yer: E-vet ve Kolayvet dönüştürücüleri.
/// </summary>
internal static class ImportVaccineSchedule
{
    public static ImportVaccineScheduleResult<T> Resolve<T>(
        IEnumerable<IImportAppliedVaccine> applied,
        IEnumerable<ImportPlannedVaccine<T>> planned,
        DateTime nowLocal)
    {
        // Serinin son uygulaması: en geç gün; aynı gün birden çoksa en büyük doz (Lösemi 1 ve 2 → 2), o da aynıysa dosyada ilk gelen
        // (aynı satırın tekrarı doğrulamada atlanır; sonraki tarih aktarılan satırda kalmalı).
        var lastApplied = applied
            .GroupBy(a => SeriesKey(a.PetKey, a.Vaccine), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(a => a.Start).ThenByDescending(a => ImportValueResolver.VaccineDoseNumber(a.Vaccine) ?? 0).First(),
                StringComparer.Ordinal);
        var appointments = new List<ImportPlannedVaccine<T>>();
        var overdue = new List<ImportPlannedVaccine<T>>();
        var notTransferred = new List<(ImportPlannedVaccine<T>, ImportPlannedVaccineSkip)>();
        var dueDates = 0;

        foreach (var group in planned.GroupBy(p => SeriesKey(p.PetKey, p.Vaccine), StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(p => p.Start).ToList();
            if (lastApplied.TryGetValue(group.Key, out var last))
            {
                var due = ordered.Where(p => p.Start.Date > last.Start.Date).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault();
                if (due is { } next)
                {
                    last.DueAt = next.Start;
                    dueDates++;
                }

                foreach (var p in ordered.Where(p => due is not { } d || !p.Equals(d)))
                    notTransferred.Add((p, p.Start.Date > last.Start.Date ? ImportPlannedVaccineSkip.AfterNextDue : ImportPlannedVaccineSkip.CoveredByApplied));
                continue;
            }

            var firstPast = ordered.Where(p => p.Start <= nowLocal).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault();
            var firstFuture = ordered.Where(p => p.Start > nowLocal).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault();
            if (firstPast is { } past)
                overdue.Add(past);
            if (firstFuture is { } future)
                appointments.Add(future);

            foreach (var p in ordered.Where(p => !p.Equals(firstPast) && !p.Equals(firstFuture)))
                notTransferred.Add((p, ImportPlannedVaccineSkip.ExtraPlanned));
        }

        return new ImportVaccineScheduleResult<T>(dueDates, appointments, overdue, notTransferred);
    }

    /// <summary>Aktarılmayan yapılacak aşının satırda gösterilen nedeni (tek yer).</summary>
    public static string Reason(ImportPlannedVaccineSkip reason) => reason switch
    {
        ImportPlannedVaccineSkip.CoveredByApplied => "Bu tarihte ya da sonrasında aynı aşı yapılmış; plan karşılanmış, aktarılmadı.",
        ImportPlannedVaccineSkip.AfterNextDue => "Aynı aşının sonraki tarihi daha erken bir yapılacak kayıttan alındı; bu sonraki plan aktarılmadı.",
        _ => "Aynı aşı için daha erken bir yapılacak kayıt aktarıldı (gecikmiş aşı ya da randevu); bu kayıt aktarılmadı.",
    };

    private static string SeriesKey(string petKey, string vaccine) => $"{petKey}\u001f{ImportValueResolver.VaccineSeriesKey(vaccine)}";
}
