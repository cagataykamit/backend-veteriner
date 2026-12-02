using Backend.Veteriner.Application.Imports.Reading;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Imports;

/// <summary>Yapılacak aşının aktarma kuralı (IMPORT_API_CONTRACT.md §15.5; E-vet ve Kolayvet ortak). Değerler uydurmadır.</summary>
public sealed class ImportVaccineScheduleTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0);

    private sealed class Applied(string vaccine, string day) : IImportAppliedVaccine
    {
        public string PetKey => "H1";
        public string Vaccine { get; } = vaccine;
        public DateTime Start { get; } = DateTime.Parse(day);
        public DateTime? DueAt { get; set; }
    }

    private static ImportPlannedVaccine<string> Plan(string vaccine, string day) => new($"{vaccine} {day}", "H1", vaccine, DateTime.Parse(day).AddHours(10));

    private static ImportVaccineScheduleResult<string> Resolve(IReadOnlyList<Applied> applied, params ImportPlannedVaccine<string>[] planned)
        => ImportVaccineSchedule.Resolve(applied, planned, Now);

    [Fact]
    public void Plan_Left_From_Older_Application_Should_Be_Skipped_For_Last_Applications_Own_Plan()
    {
        // Aynı aşı iki kez yapılmış; ikisinin de 12 ay sonrası açık. 2028 artık yıl: eskisinin aralığı 365, sonuncununki 366 gün.
        var older = new Applied("Kuduz Aşısı", "2027-02-15");
        var last = new Applied("Kuduz Aşısı", "2027-07-25");

        var result = Resolve([older, last], Plan("Kuduz Aşısı", "2028-02-15"), Plan("Kuduz Aşısı", "2028-07-25"));

        last.DueAt.Should().Be(new DateTime(2028, 7, 25, 10, 0, 0));
        older.DueAt.Should().BeNull();
        result.NotTransferred.Should().ContainSingle().Which.Should().Be((Plan("Kuduz Aşısı", "2028-02-15"), ImportPlannedVaccineSkip.OlderApplicationPlan));
    }

    [Fact]
    public void Regular_Repeat_Chain_Should_Keep_Earliest_Plan()
    {
        // Parazit: uygulamalar 61 gün arayla, planlar da öyle. En erken plan eski uygulama + 122 gün olsa da son uygulamanın tekrarıdır.
        var last = new Applied("İç - Dış Parazit", "2026-03-03");

        var result = Resolve([new Applied("İç - Dış Parazit", "2026-01-01"), last],
            Plan("İç - Dış Parazit", "2026-05-03"), Plan("İç - Dış Parazit", "2026-07-03"));

        last.DueAt.Should().Be(new DateTime(2026, 5, 3, 10, 0, 0));
        result.Count(ImportPlannedVaccineSkip.AfterNextDue).Should().Be(1);
        result.Count(ImportPlannedVaccineSkip.OlderApplicationPlan).Should().Be(0);
    }

    [Fact]
    public void Monthly_Repeat_Chain_Should_Keep_Earliest_Plan_Despite_Month_Lengths()
    {
        // Gerçek E-vet yedeğindeki desen (2026-12-02): 3 ayda bir; uygulamalar 92 gün, sonraki plan 89 gün arayla. En erken plan eski
        // uygulama + 181 gün, sonraki plan son uygulama + 181 gün olsa da eski uygulamanın planı değil, son uygulamanın tekrarıdır.
        var last = new Applied("Nexgard Spectra", "2025-02-01");

        var result = Resolve([new Applied("Nexgard Spectra", "2024-11-01"), last],
            Plan("Nexgard Spectra", "2025-05-01"), Plan("Nexgard Spectra", "2025-08-01"), Plan("Nexgard Spectra", "2025-11-01"));

        last.DueAt.Should().Be(new DateTime(2025, 5, 1, 10, 0, 0));
        result.Count(ImportPlannedVaccineSkip.OlderApplicationPlan).Should().Be(0);
    }

    [Fact]
    public void Earliest_Plan_Should_Stay_When_No_Later_Plan_Has_The_Same_Interval()
    {
        var last = new Applied("Kuduz Aşısı", "2026-07-25");

        Resolve([new Applied("Kuduz Aşısı", "2026-02-28"), last], Plan("Kuduz Aşısı", "2027-02-28"), Plan("Kuduz Aşısı", "2027-06-01"));

        last.DueAt.Should().Be(new DateTime(2027, 2, 28, 10, 0, 0));
    }

    [Fact]
    public void Next_Dose_Should_Be_Preferred_Over_Earlier_Repeat_Of_Same_Dose()
    {
        var last = new Applied("Karma 1 Aşısı", "2026-09-09");

        var result = Resolve([last], Plan("Karma 1 Aşısı", "2026-09-30"), Plan("Karma 2 Aşısı", "2026-10-05"));

        last.DueAt.Should().Be(new DateTime(2026, 10, 5, 10, 0, 0));
        result.NotTransferred.Should().ContainSingle().Which.Reason.Should().Be(ImportPlannedVaccineSkip.AfterNextDue);
    }

    [Fact]
    public void Missed_Repeat_Chain_Should_Keep_Overdue_Due_Date_And_First_Future_Plan_As_Appointment()
    {
        // Gerçek pilot dosyasındaki desen (2026-12-02): parazit 2 ayda bir planlanmış, son uygulamadan sonra hiçbiri yapılmamış. Gecikmiş
        // sonraki tarih tek başına kalırsa ileride hatırlatma olmaz; gelecekteki ilk plan randevu olur, aradaki geçmiş planlar aktarılmaz.
        var last = new Applied("İç - Dış Parazit", "2026-02-24");

        var result = Resolve([last],
            Plan("İç - Dış Parazit", "2026-04-24"), Plan("İç - Dış Parazit", "2026-06-24"), Plan("İç - Dış Parazit", "2026-08-24"),
            Plan("İç - Dış Parazit", "2026-10-24"), Plan("İç - Dış Parazit", "2026-12-24"), Plan("İç - Dış Parazit", "2027-02-24"));

        last.DueAt.Should().Be(new DateTime(2026, 4, 24, 10, 0, 0));
        result.Appointments.Should().ContainSingle().Which.Source.Should().Be("İç - Dış Parazit 2026-12-24");
        result.Count(ImportPlannedVaccineSkip.AfterNextDue).Should().Be(4);
    }

    [Fact]
    public void Future_Due_Date_Should_Not_Add_Appointment()
    {
        var last = new Applied("İç - Dış Parazit", "2026-10-24");

        var result = Resolve([last], Plan("İç - Dış Parazit", "2026-12-24"), Plan("İç - Dış Parazit", "2027-02-24"));

        last.DueAt.Should().Be(new DateTime(2026, 12, 24, 10, 0, 0));
        result.Appointments.Should().BeEmpty();
        result.Count(ImportPlannedVaccineSkip.AfterNextDue).Should().Be(1);
    }

    [Fact]
    public void Without_Applied_Series_Each_Dose_Should_Get_Its_Future_Plan_And_Later_Past_Dose_Should_Wait()
    {
        var result = Resolve([],
            Plan("Lösemi 1 Aşısı", "2026-12-05"), Plan("Lösemi 2 Aşısı", "2026-12-26"),
            Plan("Corona 1", "2026-03-01"), Plan("Corona 2", "2026-03-22"), Plan("Corona 2", "2026-12-20"));

        result.Appointments.Select(p => p.Source).Should().BeEquivalentTo("Lösemi 1 Aşısı 2026-12-05", "Lösemi 2 Aşısı 2026-12-26", "Corona 2 2026-12-20");
        result.Overdue.Should().ContainSingle().Which.Source.Should().Be("Corona 1 2026-03-01");
        result.NotTransferred.Should().ContainSingle()
            .Which.Should().Be((Plan("Corona 2", "2026-03-22"), ImportPlannedVaccineSkip.PrecedingDoseNotApplied));
    }

    [Fact]
    public void Numberless_Name_Should_Count_As_First_Dose()
    {
        // "Karma Aşısı" ve "Karma 1 Aşısı" aynı doz: ikinci geçmiş kayıt fazla plan, önceki doz eksik sayılmaz.
        var result = Resolve([], Plan("Karma Aşısı", "2026-01-10"), Plan("Karma 1 Aşısı", "2026-02-10"));

        result.Overdue.Should().ContainSingle().Which.Source.Should().Be("Karma Aşısı 2026-01-10");
        result.NotTransferred.Should().ContainSingle().Which.Reason.Should().Be(ImportPlannedVaccineSkip.ExtraPlanned);
    }
}
