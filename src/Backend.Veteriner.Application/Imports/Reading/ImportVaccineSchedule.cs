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

    /// <summary>Serinin son uygulamasının sonraki aşı tarihi başka bir kayıttan alındı (sıradaki doz ya da en erken kayıt).</summary>
    AfterNextDue,

    /// <summary>Seride uygulama yok; aynı aşı ve doz için gecikmiş planlı aşıya ya da randevuya dönüşen daha erken kayıt var.</summary>
    ExtraPlanned,

    /// <summary>Seride uygulama yok; serinin önceki dozu da yapılmamış ve bu sonraki dozun tarihi geçmiş (1. doz yapılınca 2. doz planlanır).</summary>
    PrecedingDoseNotApplied,

    /// <summary>Daha eski bir uygulamanın kendi sonraki tarihi; son uygulamanınki aynı aralıkla ayrıca var ve o alındı.</summary>
    OlderApplicationPlan,
}

/// <param name="DueDates">Sonraki aşı tarihi yapılacak kayıttan alınan uygulama sayısı.</param>
/// <param name="Appointments">Gelecekteki ilk kayıt (randevu olur): seride uygulama yoksa her doz için; varsa sonraki aşı tarihi geçmişte kaldığında.</param>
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
/// Yapılacak aşı → aynı hastanın aynı aşı serisindeki (<see cref="ImportValueResolver.VaccineSeriesKey"/>) son uygulamasından sonraki
/// kayıtlardan biri o uygulamanın sonraki aşı tarihi olur (geçmişte kalmışsa da: gecikmiş aşı): önce sıradaki doz, eski bir uygulamadan
/// kalan plan atlanır, yoksa en erken kayıt; bu tarih geçmişte kaldıysa gelecekteki ilk kayıt da randevu olur. Seride uygulama yoksa planlar seri + doz numarasıyla gruplanır: en küçük dozun tarihi geçmiş
/// ilk kaydı gecikmiş planlı aşı, her dozun gelecekteki ilk kaydı randevu olur; önceki dozu yapılmamış sonraki dozun geçmiş kaydı
/// aktarılmaz. Kalan kayıtlar nedeniyle döner; dönüştürücü onları atlanacak satır olarak verir (IMPORT_API_CONTRACT.md §13.2, §15.4,
/// §15.5). Kural tek yer: E-vet ve Kolayvet dönüştürücüleri.
/// </summary>
internal static class ImportVaccineSchedule
{
    /// <summary>Eski uygulamanın planı sayılan aralık farkı (12 ay artık yılda 366 gün).</summary>
    internal const int IntervalToleranceDays = 1;

    /// <summary>
    /// Düzenli tekrar sayılan aralık farkı: ay sayısıyla kurulan tekrarlar gün olarak değişir (3 ay 89–92 gün; gerçek E-vet yedeğinde
    /// 92 gün arayla uygulanan, 89–90 gün arayla planlanan Nexgard). Geniş tutulur; tekrar sayılan seride en erken kayıt kalır.
    /// </summary>
    internal const int RepeatToleranceDays = 3;

    public static ImportVaccineScheduleResult<T> Resolve<T>(
        IEnumerable<IImportAppliedVaccine> applied,
        IEnumerable<ImportPlannedVaccine<T>> planned,
        DateTime nowLocal)
    {
        // Serinin uygulamaları, sonuncusu başta: en geç gün; aynı gün birden çoksa en büyük doz (Lösemi 1 ve 2 → 2), o da aynıysa dosyada
        // ilk gelen (aynı satırın tekrarı doğrulamada atlanır; sonraki tarih aktarılan satırda kalmalı).
        var appliedBySeries = applied
            .GroupBy(a => SeriesKey(a.PetKey, a.Vaccine), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(a => a.Start).ThenByDescending(a => ImportValueResolver.VaccineDoseNumber(a.Vaccine) ?? 0).ToList(),
                StringComparer.Ordinal);
        var appointments = new List<ImportPlannedVaccine<T>>();
        var overdue = new List<ImportPlannedVaccine<T>>();
        var notTransferred = new List<(ImportPlannedVaccine<T>, ImportPlannedVaccineSkip)>();
        var dueDates = 0;

        foreach (var group in planned.GroupBy(p => SeriesKey(p.PetKey, p.Vaccine), StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(p => p.Start).ToList();
            if (appliedBySeries.TryGetValue(group.Key, out var series))
            {
                var last = series[0];
                var after = ordered.Where(p => p.Start.Date > last.Start.Date).ToList();
                var (due, olderPlan) = NextDue(series, after);
                ImportPlannedVaccine<T>? upcoming = null;
                if (due is { } next)
                {
                    last.DueAt = next.Start;
                    dueDates++;
                    // Sonraki tarih geçmişte kaldıysa (yapılmamış tekrar zinciri) gelecekteki ilk kayıt da randevu olur; yoksa ileride hatırlatma kalmaz.
                    if (next.Start <= nowLocal)
                        upcoming = after.Where(p => p.Start > nowLocal).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault();
                    if (upcoming is { } future)
                        appointments.Add(future);
                }

                foreach (var p in ordered.Where(p => (due is not { } d || !p.Equals(d)) && !p.Equals(upcoming)))
                {
                    notTransferred.Add((p, p.Start.Date <= last.Start.Date ? ImportPlannedVaccineSkip.CoveredByApplied
                        : olderPlan is { } older && p.Equals(older) ? ImportPlannedVaccineSkip.OlderApplicationPlan
                        : ImportPlannedVaccineSkip.AfterNextDue));
                }

                continue;
            }

            // Uygulaması olmayan seri: her doz ayrı plan (Lösemi 1 ≠ Lösemi 2); numarasız ad 1. doz sayılır.
            var doses = ordered.GroupBy(p => DoseOf(p.Vaccine)).OrderBy(g => g.Key).ToList();
            for (var i = 0; i < doses.Count; i++)
            {
                var dose = doses[i].ToList();
                // Önceki doz yapılmamışken sonraki dozun geçmiş tarihi gecikmiş aşı olmaz: 1. doz yapılınca 2. doz planlanır.
                var firstPast = i == 0 ? dose.Where(p => p.Start <= nowLocal).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault() : null;
                var firstFuture = dose.Where(p => p.Start > nowLocal).Cast<ImportPlannedVaccine<T>?>().FirstOrDefault();
                if (firstPast is { } past)
                    overdue.Add(past);
                if (firstFuture is { } future)
                    appointments.Add(future);

                foreach (var p in dose.Where(p => !p.Equals(firstPast) && !p.Equals(firstFuture)))
                {
                    notTransferred.Add((p, i > 0 && p.Start <= nowLocal
                        ? ImportPlannedVaccineSkip.PrecedingDoseNotApplied
                        : ImportPlannedVaccineSkip.ExtraPlanned));
                }
            }
        }

        return new ImportVaccineScheduleResult<T>(dueDates, appointments, overdue, notTransferred);
    }

    /// <summary>
    /// Son uygulamanın (<paramref name="series"/>[0]) sonraki aşı tarihi, ondan sonraki kayıtlardan (<paramref name="after"/>, tarih sırasıyla):
    /// (1) sıradaki doz (Karma 1 yapılmış → en erken Karma 2); (2) en erken kayıt daha eski bir uygulamanın kendi tarihiyse (eski uygulama +
    /// d gün) ve son uygulama + d gün tarihli kayıt da varsa o (aynı aşı iki kez yapılmış, iki planı da açık kalmış: eskisi atlanır);
    /// (3) en erken kayıt (önceden oluşturulmuş parazit tekrarları).
    /// </summary>
    /// <returns>Seçilen kayıt ve (2)'de atlanan eski uygulamanın planı.</returns>
    internal static (ImportPlannedVaccine<T>? Due, ImportPlannedVaccine<T>? OlderPlan) NextDue<T>(
        IReadOnlyList<IImportAppliedVaccine> series, IReadOnlyList<ImportPlannedVaccine<T>> after)
    {
        if (after.Count == 0)
            return (null, null);

        var last = series[0];
        if (ImportValueResolver.VaccineDoseNumber(last.Vaccine) is { } dose)
        {
            foreach (var p in after)
            {
                if (ImportValueResolver.VaccineDoseNumber(p.Vaccine) == dose + 1)
                    return (p, null);
            }
        }

        var earliest = after[0];
        var lastDay = last.Start.Date;
        foreach (var older in series.Where(a => a.Start.Date < lastDay))
        {
            var spacing = (lastDay - older.Start.Date).Days;
            // Düzenli tekrar zinciri (eski → son → en erken aynı aralıkla): en erken kayıt son uygulamanın kendi tekrarıdır.
            if (Math.Abs((earliest.Start.Date - lastDay).Days - spacing) <= RepeatToleranceDays)
                continue;

            var interval = (earliest.Start.Date - older.Start.Date).Days;
            foreach (var p in after.Skip(1))
            {
                if (SameInterval((p.Start.Date - lastDay).Days, interval))
                    return (p, earliest);
            }
        }

        return (earliest, null);
    }

    /// <summary>Aktarılmayan yapılacak aşının satırda gösterilen nedeni (tek yer).</summary>
    public static string Reason(ImportPlannedVaccineSkip reason) => reason switch
    {
        ImportPlannedVaccineSkip.CoveredByApplied => "Bu tarihte ya da sonrasında aynı aşı yapılmış; plan karşılanmış, aktarılmadı.",
        ImportPlannedVaccineSkip.AfterNextDue => "Aynı aşının sonraki tarihi başka bir yapılacak kayıttan alındı; bu plan aktarılmadı.",
        ImportPlannedVaccineSkip.PrecedingDoseNotApplied =>
            "Serinin önceki dozu henüz yapılmamış; önceki doz yapılınca bu doz planlanır (1. doz yapılınca 2. doz gibi). Tarihi geçmiş bu plan ayrıca aktarılmadı.",
        ImportPlannedVaccineSkip.OlderApplicationPlan =>
            "Aynı aşının daha eski bir uygulamasından kalan plan; sonraki tarih son uygulamanın planından alındı, bu plan aktarılmadı.",
        _ => "Aynı aşı için daha erken bir yapılacak kayıt aktarıldı (gecikmiş aşı ya da randevu); bu kayıt aktarılmadı.",
    };

    private static bool SameInterval(int days, int other) => Math.Abs(days - other) <= IntervalToleranceDays;

    private static int DoseOf(string vaccine) => ImportValueResolver.VaccineDoseNumber(vaccine) ?? 1;

    private static string SeriesKey(string petKey, string vaccine) => $"{petKey}\u001f{ImportValueResolver.VaccineSeriesKey(vaccine)}";
}
