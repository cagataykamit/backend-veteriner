using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Appointments.Availability;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Clinics.WorkingHours;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.LegalAcceptances;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Domain.Visits;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Tenants;

/// <summary>
/// Tanıtım kliniğinin takvimi (DbMigrator <c>seed-demo-clinic</c>): gece sıfırlaması bugün ve önümüzdeki iki haftayı çalışma
/// saatlerine uyan, iki hekime çakışmasız dağılmış randevularla doldurur, boş saat bırakır, aşı katmanında saatli ve saatsiz
/// planlı aşı yazar, açık geliş bırakmaz ve tekrar çalışınca birikmez; gündüz çalışınca bugünkü gelişler şu anki saate göre kurulur.
/// </summary>
public sealed class DemoClinicCalendarIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Password = "Abc12345!";

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public DemoClinicCalendarIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task NightReset_Should_Fill_Calendar_Within_Hours_Without_Conflicts_And_Not_Accumulate()
    {
        var tenantId = await SignupTenantAsync();
        var today = NextTuesday();
        var night = OperationDayBounds.ForLocalDate(today).DayStartUtc.AddMinutes(5);

        await RunAsync(tenantId, night);
        await RunAsync(tenantId, night);
        var second = await CalendarCountAsync(tenantId);
        var report = await RunAsync(tenantId, night);
        (await CalendarCountAsync(tenantId)).Should().Be(second, "her çalıştırma öncekini silip aynı günü yeniden üretir");
        report.Should().Contain(l => l.StartsWith("Takvim:", StringComparison.Ordinal));

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clinicId = await db.Clinics.Where(c => c.TenantId == tenantId).Select(c => c.Id).SingleAsync();
        var vets = await DemoVeterinariansAsync(db, tenantId, clinicId);
        vets.Should().HaveCount(2, "tanıtım hekimleri bir kez açılır");

        var week = ClinicWorkingHoursDefaults.Effective(await db.ClinicWorkingHours.Where(h => h.ClinicId == clinicId).ToListAsync());
        var fromUtc = OperationDayBounds.ForLocalDate(today.AddDays(-14)).DayStartUtc;
        var toUtc = OperationDayBounds.ForLocalDate(today.AddDays(15)).DayStartUtc;
        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.ClinicId == clinicId && a.ScheduledAtUtc >= fromUtc && a.ScheduledAtUtc < toUtc)
            .ToListAsync();

        // Çalışma saati: açılış–kapanış arası, molada ve kapalı günde randevu yok.
        foreach (var a in appointments)
        {
            var local = OperationDayBounds.ToLocal(a.ScheduledAtUtc);
            var hours = ExampleClinicDataGenerator.OpenHours(week, DateOnly.FromDateTime(local));
            hours.Should().NotBeNull($"{local:ddd dd.MM HH:mm} kapalı güne düştü");
            ExampleClinicDataGenerator.FitsOpenHours(hours!, TimeOnly.FromDateTime(local), a.DurationMinutes)
                .Should().BeTrue($"{local:ddd dd.MM HH:mm} ({a.DurationMinutes} dk) çalışma saati dışında");
        }

        // Çakışma: aynı hekim ve aynı hasta üst üste binmez; eşzamanlı randevu hekim sayısını aşmaz (hekimsiz örnek randevu dahil).
        var active = appointments.Where(a => a.Status != AppointmentStatus.Cancelled).ToList();
        foreach (var a in active)
        {
            var overlapping = active.Where(b => b.Id != a.Id && b.ScheduledAtUtc < a.ScheduledEndUtc && a.ScheduledAtUtc < b.ScheduledEndUtc).ToList();
            overlapping.Should().NotContain(b => b.VeterinarianUserId != null && b.VeterinarianUserId == a.VeterinarianUserId);
            overlapping.Should().NotContain(b => b.PetId == a.PetId);
            active.Count(b => b.ScheduledAtUtc <= a.ScheduledAtUtc && a.ScheduledAtUtc < b.ScheduledEndUtc)
                .Should().BeLessThanOrEqualTo(vets.Count, $"{OperationDayBounds.ToLocal(a.ScheduledAtUtc):dd.MM HH:mm} eşzamanlı randevu");
        }

        // Bugün ve yakın günler dolu, iki hekime dağılmış; gece çalıştığı için bugün henüz başlamadı.
        var todayStart = OperationDayBounds.ForLocalDate(today).DayStartUtc;
        var todays = appointments.Where(a => a.ScheduledAtUtc >= todayStart && a.ScheduledAtUtc < todayStart.AddDays(1)).ToList();
        todays.Select(a => a.VeterinarianUserId).Should().Contain(vets[0]).And.Contain(vets[1]);
        todays.Should().HaveCountGreaterThanOrEqualTo(12);
        todays.Should().OnlyContain(a => a.Status == AppointmentStatus.Scheduled);
        for (var offset = 1; offset <= 4; offset++)
        {
            var day = today.AddDays(offset);
            if (ExampleClinicDataGenerator.OpenHours(week, day) is null)
                continue;
            var start = OperationDayBounds.ForLocalDate(day).DayStartUtc;
            appointments.Count(a => a.ScheduledAtUtc >= start && a.ScheduledAtUtc < start.AddDays(1))
                .Should().BeGreaterThanOrEqualTo(6, $"{day:dd.MM} yakın gün");
        }

        appointments.Select(a => a.AppointmentType).Should().Contain([AppointmentType.Examination, AppointmentType.Vaccination,
            AppointmentType.Checkup, AppointmentType.Surgery]);
        var past = appointments.Where(a => a.ScheduledEndUtc <= night && a.VeterinarianUserId != null).ToList();
        past.Select(a => a.Status).Should().Contain([AppointmentStatus.Completed, AppointmentStatus.NoShow, AppointmentStatus.Cancelled]);
        past.Should().NotContain(a => a.Status == AppointmentStatus.Scheduled);

        // Aşı katmanı: saatli (aşı randevusuyla) ve saatsiz planlı aşılar; bugün de var.
        var vaccinations = await db.Vaccinations.AsNoTracking()
            .Where(v => v.ClinicId == clinicId && v.Status == VaccinationStatus.Scheduled && v.DueAtUtc >= todayStart && v.DueAtUtc < toUtc)
            .ToListAsync();
        vaccinations.Should().Contain(v => v.DueTimeSpecified).And.Contain(v => !v.DueTimeSpecified);
        vaccinations.Should().Contain(v => v.DueAtUtc < todayStart.AddDays(1));

        // Gece sıfırlaması açık geliş bırakmaz (Klinikte paneli bayat süre göstermez).
        (await db.Visits.CountAsync(v => v.ClinicId == clinicId)).Should().Be(0);

        // "Boş saat bul": yakın günlerde boş saat kalır.
        var availability = scope.ServiceProvider.GetRequiredService<AppointmentAvailabilityService>();
        var days = await availability.GetDaysAsync(tenantId, clinicId, null, 30, today.AddDays(1), 5, night, toUtc, CancellationToken.None);
        days.Where(d => ExampleClinicDataGenerator.OpenHours(week, d.LocalDate) is not null)
            .Should().OnlyContain(d => d.Slots.Count > 0);
    }

    [Fact]
    public async Task DaytimeReset_Should_Write_TodayVisits_And_Settle_Past_Slots()
    {
        var tenantId = await SignupTenantAsync();
        var today = NextTuesday();
        var afternoon = OperationDayBounds.ForLocalDate(today).DayStartUtc.AddHours(14).AddMinutes(20);

        await RunAsync(tenantId, afternoon);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clinicId = await db.Clinics.Where(c => c.TenantId == tenantId).Select(c => c.Id).SingleAsync();

        var visits = await db.Visits.AsNoTracking().Where(v => v.ClinicId == clinicId).ToListAsync();
        visits.Should().Contain(v => v.IsUrgent && v.CareStatus == VisitCareStatus.InProgress);
        visits.Should().OnlyContain(v => v.ArrivedAtUtc <= afternoon && v.ArrivedAtUtc >= afternoon.AddHours(-1));

        var todayStart = OperationDayBounds.ForLocalDate(today).DayStartUtc;
        var todays = await db.Appointments.AsNoTracking()
            .Where(a => a.ClinicId == clinicId && a.ScheduledAtUtc >= todayStart && a.ScheduledAtUtc < todayStart.AddDays(1))
            .ToListAsync();
        todays.Where(a => a.ScheduledEndUtc <= afternoon).Should().NotBeEmpty()
            .And.OnlyContain(a => a.Status != AppointmentStatus.Scheduled);
        todays.Where(a => a.ScheduledAtUtc > afternoon).Should().NotBeEmpty()
            .And.OnlyContain(a => a.Status == AppointmentStatus.Scheduled);
    }

    /// <summary>Gelecekteki ilk salı (kayıt anından sonra; operasyon günü, molalı çalışma günü).</summary>
    private static DateOnly NextTuesday()
    {
        var day = OperationDayBounds.ToLocalDate(DateTime.UtcNow).AddDays(1);
        while (day.DayOfWeek != DayOfWeek.Tuesday)
            day = day.AddDays(1);
        return day;
    }

    private async Task<IReadOnlyList<string>> RunAsync(Guid tenantId, DateTime utcNow)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var clock = new FakeTimeProvider(utcNow);
        var loader = ActivatorUtilities.CreateInstance<ExampleClinicDataGenerator>(scope.ServiceProvider, clock);
        var seeder = ActivatorUtilities.CreateInstance<DemoClinicSeeder>(scope.ServiceProvider, clock, loader);
        return await seeder.RunAsync(tenantId, null, aiCredits: 0, CancellationToken.None);
    }

    private async Task<int> CalendarCountAsync(Guid tenantId)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Appointments.CountAsync(a => a.TenantId == tenantId && a.VeterinarianUserId != null);
    }

    private static async Task<List<Guid>> DemoVeterinariansAsync(AppDbContext db, Guid tenantId, Guid clinicId)
    {
        var suffix = $".{tenantId:N}@example.com";
        return await db.Users.Where(u => u.Email.EndsWith(suffix)
                && db.UserClinics.Any(c => c.UserId == u.Id && c.ClinicId == clinicId)
                && db.UserOperationClaims.Any(c => c.UserId == u.Id && c.OperationClaim!.Name == ClinicVeterinarianRules.ClaimName))
            .OrderBy(u => u.Email)
            .Select(u => u.Id)
            .ToListAsync();
    }

    private async Task<Guid> SignupTenantAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var email = $"demo-takvim-{suffix}@example.com";
        var documents = LegalDocumentCatalog.CurrentVersions
            .Select(kv => (object)new { documentType = kv.Key.ToString(), version = kv.Value })
            .ToArray();
        var trialSignup = await IntegrationTestTrialSignup.CreateVerifiedAsync(_factory.Services, email);
        var response = await _client.PostAsJsonAsync("/api/v1/public/owner-signup", new
        {
            planCode = "Basic",
            tenantName = $"Demo Takvim {suffix}",
            clinicName = "Demo Klinik",
            clinicCity = "İstanbul",
            email,
            password = Password,
            emailVerificationToken = trialSignup.Token,
            taxIdentityNumber = trialSignup.TaxNumber,
            acceptedLegalDocuments = documents,
            startWithExampleClinic = false,
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tenantId").GetGuid();
    }
}
