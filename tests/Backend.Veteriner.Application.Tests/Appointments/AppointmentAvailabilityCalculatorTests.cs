using Backend.Veteriner.Application.Appointments.Availability;
using Backend.Veteriner.Application.Clinics.Contracts.Dtos;
using Backend.Veteriner.Application.Clinics.WorkingHours;
using Backend.Veteriner.Application.Common.Time;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Appointments;

/// <summary>
/// Müsaitlik kuralı (ADR-042 K3): çalışma saati ∩ uygun hekim − çakışan randevu. Tarihler İstanbul duvar saatiyle kurulur
/// (CI UTC'dedir); 2026-11-02 Pazartesi.
/// </summary>
public sealed class AppointmentAvailabilityCalculatorTests
{
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly DateOnly Monday = new(2026, 11, 2);
    private static readonly Guid VetA = Guid.NewGuid();
    private static readonly Guid VetB = Guid.NewGuid();

    private static DateTime Local(DateOnly date, int hour, int minute = 0) => OperationDayBounds.FromLocal(date.ToDateTime(new TimeOnly(hour, minute)));

    private static AvailabilityInput Input(
        IReadOnlyList<ClinicWorkingHourDto>? week = null,
        int duration = 30,
        int interval = 15,
        bool allowOverlap = true,
        IReadOnlyCollection<Guid>? vets = null,
        IReadOnlyList<BusyInterval>? busy = null,
        int days = 1,
        DateOnly? from = null)
        => new(
            ClinicId,
            from ?? Monday,
            days,
            week ?? ClinicWorkingHoursDefaults.BuildWeek(),
            duration,
            interval,
            allowOverlap,
            vets ?? [VetA, VetB],
            busy ?? [],
            DateTime.MinValue,
            DateTime.MaxValue);

    private static IReadOnlyList<AvailableSlot> Slots(AvailabilityInput input) => AppointmentAvailabilityCalculator.Compute(input).SelectMany(d => d.Slots).ToList();

    [Fact]
    public void Default_Monday_Should_Offer_Half_Hour_Slots_From_Opening_To_Closing_In_Istanbul_Time()
    {
        var slots = Slots(Input());

        slots.First().StartUtc.Should().Be(new DateTime(2026, 11, 2, 6, 0, 0, DateTimeKind.Utc), "09:00 İstanbul = 06:00 UTC");
        slots.Last().EndUtc.Should().Be(Local(Monday, 18));
        slots.Should().HaveCount(18);
    }

    [Fact]
    public void Closed_Sunday_Should_Have_No_Slots_And_Break_Should_Be_Skipped()
    {
        Slots(Input(from: new DateOnly(2026, 11, 1))).Should().BeEmpty();

        var week = new List<ClinicWorkingHourDto>
        {
            new(DayOfWeek.Monday, false, new TimeOnly(9, 0), new TimeOnly(13, 0), new TimeOnly(11, 0), new TimeOnly(12, 0)),
        };
        Slots(Input(week)).Select(s => OperationDayBounds.ToLocal(s.StartUtc).Hour * 100 + OperationDayBounds.ToLocal(s.StartUtc).Minute)
            .Should().Equal(900, 930, 1000, 1030, 1200, 1230);
    }

    [Fact]
    public void Step_Should_Be_Duration_Rounded_Up_To_Slot_Interval()
    {
        var slots = Slots(Input(duration: 20, interval: 15));
        (slots[1].StartUtc - slots[0].StartUtc).Should().Be(TimeSpan.FromMinutes(30));
        slots.Should().OnlyContain(s => (s.EndUtc - s.StartUtc) == TimeSpan.FromMinutes(20));
    }

    [Fact]
    public void Busy_Veterinarians_Should_Reduce_Capacity_And_Unassigned_Appointments_Consume_One()
    {
        var at = Local(Monday, 10);
        var oneBusy = Slots(Input(busy: [new BusyInterval(ClinicId, VetA, at, at.AddMinutes(30))]))
            .Single(s => s.StartUtc == at);
        oneBusy.FreeVeterinarianIds.Should().Equal(VetB);

        Slots(Input(busy:
        [
            new BusyInterval(ClinicId, VetA, at, at.AddMinutes(30)),
            new BusyInterval(Guid.NewGuid(), VetB, at, at.AddMinutes(30)),
        ])).Should().NotContain(s => s.StartUtc == at, "hekimin başka klinikteki randevusu da onu meşgul eder");

        Slots(Input(busy:
        [
            new BusyInterval(ClinicId, VetA, at, at.AddMinutes(30)),
            new BusyInterval(ClinicId, null, at, at.AddMinutes(30)),
        ])).Should().NotContain(s => s.StartUtc == at, "hekimsiz randevu bir kapasite tüketir");
    }

    [Fact]
    public void Clinic_Without_Overlap_Should_Block_Only_When_Booking_Has_No_Veterinarian()
    {
        var at = Local(Monday, 11);

        // Klinikte hekim yok: saat hekimsiz randevuya gider, klinikteki her randevu doldurur.
        Slots(Input(allowOverlap: false, vets: [], busy: [new BusyInterval(ClinicId, null, at.AddMinutes(15), at.AddMinutes(45))]))
            .Should().NotContain(s => s.StartUtc == at || s.StartUtc == at.AddMinutes(30));

        Slots(Input(allowOverlap: false, vets: [], busy: [new BusyInterval(Guid.NewGuid(), null, at, at.AddMinutes(30))]))
            .Should().Contain(s => s.StartUtc == at, "başka kliniğin hekimsiz randevusu bu kliniği etkilemez");

        // Hekim varsa saat boş hekime atanır: aynı saatte farklı hekimin randevusu çakışma değildir.
        Slots(Input(allowOverlap: false, busy: [new BusyInterval(ClinicId, VetA, at, at.AddMinutes(30))]))
            .Single(s => s.StartUtc == at)
            .FreeVeterinarianIds.Should().Equal(VetB);
    }

    [Fact]
    public void Slot_Should_Say_Whether_Unassigned_Booking_Passes_The_Clinic_Conflict_Rule()
    {
        var at = Local(Monday, 9);
        var busy = new[] { new BusyInterval(ClinicId, VetA, at, at.AddMinutes(30)) };

        // Süreç denetimi 51: hekim seçilmeden listelenen saat kaydedilemiyordu; liste ile kayıt aynı kuralı kullanır.
        var blocked = Slots(Input(allowOverlap: false, busy: busy)).Single(s => s.StartUtc == at);
        blocked.FreeVeterinarianIds.Should().Equal(VetB);
        blocked.BookableWithoutVeterinarian.Should().BeFalse("hekimsiz randevu klinikteki her planlı randevuyla çakışır");

        Slots(Input(allowOverlap: false, busy: busy)).Single(s => s.StartUtc == at.AddMinutes(30)).BookableWithoutVeterinarian.Should().BeTrue();
        Slots(Input(allowOverlap: true, busy: busy)).Single(s => s.StartUtc == at).BookableWithoutVeterinarian.Should().BeTrue("üst üste binmeye açık klinik");
        Slots(Input(allowOverlap: false, busy: [new BusyInterval(Guid.NewGuid(), VetA, at, at.AddMinutes(30))]))
            .Single(s => s.StartUtc == at).BookableWithoutVeterinarian.Should().BeTrue("başka klinikteki randevu bu kliniği doldurmaz");
    }

    [Fact]
    public void Request_Window_Should_Filter_Slots()
    {
        var input = Input(days: 2) with { EarliestUtc = Local(Monday, 12), LatestUtc = Local(Monday.AddDays(1), 10) };
        var slots = Slots(input);

        slots.First().StartUtc.Should().Be(Local(Monday, 12));
        slots.Last().StartUtc.Should().Be(Local(Monday.AddDays(1), 10));
    }

    [Fact]
    public void DailyCapacity_Should_Match_Empty_Day_Slots_Times_Resources()
    {
        var week = ClinicWorkingHoursDefaults.BuildWeek();
        var emptyDaySlots = Slots(Input(vets: [VetA], allowOverlap: false)).Count;

        AppointmentAvailabilityCalculator.DailyCapacity(week, Monday, 30, 15, resourceCount: 1).Should().Be(emptyDaySlots);
        AppointmentAvailabilityCalculator.DailyCapacity(week, Monday, 30, 15, resourceCount: 3).Should().Be(emptyDaySlots * 3);
        AppointmentAvailabilityCalculator.DailyCapacity(week, Monday, 30, 15, resourceCount: 0).Should().Be(emptyDaySlots, "hekimsiz klinik tek kaynaktır");
    }

    [Fact]
    public void DailyCapacity_Should_Be_Zero_On_Closed_Day_And_Skip_Break()
    {
        AppointmentAvailabilityCalculator.DailyCapacity(ClinicWorkingHoursDefaults.BuildWeek(), new DateOnly(2026, 11, 1), 30, 15, 2)
            .Should().Be(0, "pazar kapalı");

        var week = new List<ClinicWorkingHourDto>
        {
            new(DayOfWeek.Monday, false, new TimeOnly(9, 0), new TimeOnly(13, 0), new TimeOnly(11, 0), new TimeOnly(12, 0)),
        };
        AppointmentAvailabilityCalculator.DailyCapacity(week, Monday, 30, 15, 1).Should().Be(6, "09:00–11:00 ve 12:00–13:00");
        AppointmentAvailabilityCalculator.DailyCapacity(week, Monday, 45, 15, 1).Should().Be(3, "09:00, 09:45; 10:30 molaya taşar; 12:00");
    }
}
