using System.Security.Cryptography;
using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Clinics.AppointmentSettings;
using Backend.Veteriner.Application.Clinics.Contracts.Dtos;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Clinics.WorkingHours;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.Vaccinations;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Persistence.Seeding;

/// <summary>
/// Randevu takvimi: gün, hafta ve ay görünümü dolu görünsün diye son 14 gün ve önümüzdeki 14 gün kliniğin çalışma saatlerine
/// (mola ve kapalı gün hariç) uyan, iki hekime dağılmış randevularla doldurulur; aşı katmanında saatli ve saatsiz planlı aşılar
/// vardır. Her saat dolu değildir ("Boş saat bul" anlamlı sonuç verir). Hekim çakışması ve müsaitlik kuralı
/// (<c>AppointmentAvailabilityCalculator</c>: hekimsiz randevu bir hekim kapasitesi tüketir) korunur; kullanıcının kendi
/// randevuları da dolu sayılır.
/// <para>
/// Ek müşteri/hastalar örnek işaretlidir (temizlikle silinir). Tanıtım hekimleri kalıcıdır: yoksa parolası bilinmeyen,
/// giriş yapılamayan hesap olarak açılır, varsa korunur. Aynı gün için aynı takvim üretilir (gün tohumlu rastgelelik).
/// </para>
/// </summary>
public sealed partial class DemoClinicSeeder
{
    private const int CalendarPastDays = 14;
    private const int CalendarFutureDays = 14;
    private const int CalendarSeed = 20261208;

    /// <summary>Tanıtım hekimleri: e-posta kiracıya özgüdür (tek kiracı kuralı), giriş için kullanılmaz.</summary>
    private static readonly (string Key, string DisplayName)[] DemoVeterinarians =
    [
        ("hekim-1", "Dr. Cem Aksoy"),
        ("hekim-2", "Dr. Ece Tuna"),
    ];

    private static readonly (string Name, string? Email, string Address)[] CalendarClientSeeds =
    [
        ("Gamze Ertan", "gamze.ertan@example.com", "Caddebostan Mah. Plaj Yolu Sk. No:4, Kadıköy/İstanbul"),
        ("Oğuz Kalkan", null, "Rasimpaşa Mah. Söğütlüçeşme Cad. No:88, Kadıköy/İstanbul"),
        ("Pınar Sezer", "pinar.sezer@example.com", "Osmanağa Mah. Kırtasiyeci Sk. No:15, Kadıköy/İstanbul"),
        ("Tolga Uçar", "tolga.ucar@example.com", "Hasanpaşa Mah. Kurbağalıdere Sk. No:6, Kadıköy/İstanbul"),
        ("Nur Akın", null, "Fikirtepe Mah. Mandıra Cad. No:27, Kadıköy/İstanbul"),
        ("Serkan Ilgaz", "serkan.ilgaz@example.com", "Eğitim Mah. Poyraz Sk. No:11, Kadıköy/İstanbul"),
        ("İrem Karaca", "irem.karaca@example.com", "Dumlupınar Mah. Hüseyin Bey Sk. No:3, Kadıköy/İstanbul"),
        ("Volkan Er", null, "Feneryolu Mah. Bağdat Cad. No:140, Kadıköy/İstanbul"),
        ("Ceren Oral", "ceren.oral@example.com", "Altunizade Mah. Kuşbakışı Cad. No:20, Üsküdar/İstanbul"),
        ("Murat Tekin", "murat.tekin@example.com", "Bostancı Mah. Emin Ali Paşa Cad. No:55, Kadıköy/İstanbul"),
        ("Esra Güler", null, "Suadiye Mah. Kazım Özalp Sk. No:9, Kadıköy/İstanbul"),
        ("Kaan Yavuz", "kaan.yavuz@example.com", "Göztepe Mah. Tütüncü Mehmet Efendi Cad. No:31, Kadıköy/İstanbul"),
    ];

    /// <summary>(müşteri sırası, ad, tür kodu, ırk, cinsiyet, yaş ay, kilo kg)</summary>
    private static readonly (int Owner, string Name, string Species, string Breed, PetGender Gender, int AgeMonths, decimal Weight)[] CalendarPetSeeds =
    [
        (0, "Fıstık", "DOG", "Poodle", PetGender.Female, 30, 6.4m),
        (0, "Tekir", "CAT", "Ev Kedisi (Kısa Tüylü)", PetGender.Male, 60, 5.0m),
        (1, "Odin", "DOG", "Alman Çoban Köpeği (Alman Kurdu)", PetGender.Male, 28, 34.0m),
        (2, "Minnoş", "CAT", "British Shorthair", PetGender.Female, 18, 4.1m),
        (2, "Sarı", "BIRD", "Kanarya", PetGender.Male, 14, 0.02m),
        (3, "Çakıl", "DOG", "Beagle", PetGender.Male, 42, 13.1m),
        (4, "Prenses", "CAT", "Persian", PetGender.Female, 72, 3.8m),
        (5, "Bobi", "DOG", "Melez", PetGender.Male, 84, 21.5m),
        (5, "Kuki", "CAT", "Melez", PetGender.Female, 10, 3.0m),
        (6, "Lucky", "DOG", "Golden Retriever", PetGender.Male, 16, 27.0m),
        (7, "Gölge", "CAT", "Scottish Fold", PetGender.Male, 34, 4.4m),
        (8, "Maya", "DOG", "Labrador Retriever", PetGender.Female, 54, 29.0m),
        (8, "Pofuduk", "CAT", "Van Kedisi", PetGender.Male, 40, 5.2m),
        (9, "Reis", "DOG", "Kangal Çoban Köpeği (Kangal)", PetGender.Male, 64, 50.0m),
        (10, "Mavi", "BIRD", "Muhabbet Kuşu", PetGender.Female, 12, 0.04m),
        (10, "Bıdık", "DOG", "Maltese", PetGender.Female, 36, 3.9m),
        (11, "Şans", "DOG", "Cocker Spaniel", PetGender.Male, 26, 12.5m),
        (11, "Leo", "CAT", "Siyam", PetGender.Male, 20, 4.0m),
    ];

    private static readonly string[] ExaminationNotes =
    [
        "Kusma ve iştahsızlık.", "Topallama, sol ön bacak.", "Kaşıntı ve tüy dökülmesi.", "Kulak kaşıntısı ve koku.",
        "İki gündür ishal.", "Öksürük ve hapşırma.", "Gözde akıntı ve kızarıklık.", "Halsizlik; su tüketimi arttı.",
    ];

    private static readonly string[] CheckupNotes =
    [
        "Tedavi sonrası kontrol.", "Dikiş kontrolü.", "Kilo takibi.", "Kan tahlili sonucunun değerlendirilmesi.", "Kulak tedavisi kontrolü.",
    ];

    private static readonly string[] ConsultationNotes =
    [
        "Beslenme danışmanlığı.", "Yavru bakımı danışmanlığı.", "Davranış danışmanlığı.",
    ];

    private static readonly string[] GroomingNotes = ["Tıraş ve tırnak kesimi.", "Tüy bakımı ve banyo."];

    private static readonly string[] SurgeryNotes =
    [
        "Kısırlaştırma operasyonu; 12 saat aç gelecek.", "Diş taşı temizliği (genel anestezi).", "Deri kitlesi eksizyonu.",
        "Kastrasyon; 12 saat aç gelecek.",
    ];

    private static readonly string[] DogVaccineCodes = ["MIXED_DOG", "RABIES", "LEPTOSPIROSIS", "BRONCHINE"];
    private static readonly string[] CatVaccineCodes = ["MIXED_CAT", "RABIES", "LEUKEMIA"];

    /// <summary>Saatsiz planlı aşıların günleri (bugünden itibaren; kapalı güne düşerse ertesi açık gün).</summary>
    private static readonly int[] UntimedVaccinationOffsets = [0, 1, 3, 6, 8, 11];

    private sealed record CalendarBusy(Guid PetId, Guid? VeterinarianUserId, DateTime StartUtc, DateTime EndUtc);

    /// <summary>Takvimi dolduran ek örnek müşteri ve hastalar (okuma modeli olaylarıyla); bağlama eklenir.</summary>
    private async Task<(string Line, Ctx Ctx)> WriteCalendarPatientsAsync(Ctx ctx, CancellationToken ct)
    {
        var codes = CalendarPetSeeds.Select(s => s.Species).Distinct().ToList();
        var species = await _db.Species.AsNoTracking().Where(s => codes.Contains(s.Code)).ToDictionaryAsync(s => s.Code, ct);
        var speciesIds = species.Values.Select(s => s.Id).ToList();
        var breeds = await _db.Breeds.AsNoTracking().Where(b => speciesIds.Contains(b.SpeciesId) && b.IsActive).ToListAsync(ct);

        var clients = new List<Client>(CalendarClientSeeds.Length);
        for (var i = 0; i < CalendarClientSeeds.Length; i++)
        {
            var (name, email, address) = CalendarClientSeeds[i];
            var client = new Client(ctx.TenantId, name, ctx.NowUtc, phone: $"05321002{i + 1:D3}", email: email, address: Tag(address));
            clients.Add(client);
            _db.Clients.Add(client);
            await _clientEvents.EnqueueAsync(ClientIntegrationEventTypes.Created,
                new ClientCreatedIntegrationEvent(Guid.NewGuid(), ctx.NowUtc, ClientProjectionSnapshotFactory.Create(client)), ct);
        }

        var pets = new List<Pet>(CalendarPetSeeds.Length);
        for (var i = 0; i < CalendarPetSeeds.Length; i++)
        {
            var seed = CalendarPetSeeds[i];
            var kind = species[seed.Species];
            var breed = breeds.FirstOrDefault(b => b.SpeciesId == kind.Id && string.Equals(b.Name, seed.Breed, StringComparison.OrdinalIgnoreCase));
            var colors = ctx.Pets.Where(p => p.SpeciesId == kind.Id && p.ColorId != null).Select(p => p.ColorId).ToList();
            var client = clients[seed.Owner];
            var pet = new Pet(ctx.TenantId, client.Id, seed.Name, kind.Id, breed: breed?.Name ?? seed.Breed,
                birthDate: ctx.Today.AddMonths(-seed.AgeMonths).AddDays(-(i * 7 % 28)), breedId: breed?.Id, gender: seed.Gender,
                colorId: colors.Count > 0 ? colors[i % colors.Count] : null, weight: seed.Weight, notes: Tag("Örnek klinik hastası."),
                microchipNumber: seed.Species == "BIRD" ? null : $"9920001{i + 1:D8}", isNeutered: i % 3 == 0);
            pets.Add(pet);
            _db.Pets.Add(pet);
            await _petEvents.EnqueueAsync(PetIntegrationEventTypes.Created,
                new PetCreatedIntegrationEvent(Guid.NewGuid(), ctx.NowUtc, PetProjectionSnapshotFactory.Create(pet, client, kind, breed)), ct);
        }

        await _db.SaveChangesAsync(ct);
        var extended = ctx with { Clients = [.. ctx.Clients, .. clients], Pets = [.. ctx.Pets, .. pets] };
        return ($"Takvim hastaları: {clients.Count} müşteri, {pets.Count} hasta eklendi.", extended);
    }

    /// <summary>
    /// Takvim iki hekime dağılır: tanıtım hekimleri yoksa açılır (klinik hekimi: kliniğe atanmış, "Veteriner" yetkili). Hesapların
    /// parolası rastgeledir ve hiçbir yerde yazılmaz; giriş yapılamaz, ekip listesinde ve takvimin hekim sütunlarında görünür.
    /// </summary>
    private async Task<(string Line, IReadOnlyList<Guid> VeterinarianIds)> EnsureDemoVeterinariansAsync(Ctx ctx, CancellationToken ct)
    {
        var claim = await _db.OperationClaims.FirstOrDefaultAsync(c => c.Name == ClinicVeterinarianRules.ClaimName, ct)
            ?? throw new InvalidOperationException("Hekim yetkisi (Veteriner) bulunamadı; temel seed çalışmamış.");

        var ids = new List<Guid>(DemoVeterinarians.Length);
        var created = 0;
        foreach (var (key, displayName) in DemoVeterinarians)
        {
            var email = $"{key}.{ctx.TenantId:N}@example.com";
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
            if (user is null)
            {
                user = new User(email, _passwordHasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))), ctx.NowUtc);
                var named = user.SetDisplayName(displayName, ctx.NowUtc);
                var titled = user.SetProfessionalIdentity("Veteriner Hekim", null, null, ctx.NowUtc);
                if (!named.IsSuccess || !titled.IsSuccess)
                    throw new InvalidOperationException($"Tanıtım hekimi yazılamadı: {displayName}.");
                user.ConfirmEmail(ctx.NowUtc);
                _db.Users.Add(user);
                created++;
            }

            if (!await _db.UserTenants.AnyAsync(x => x.UserId == user.Id, ct))
                _db.UserTenants.Add(new UserTenant(user.Id, ctx.TenantId, ctx.NowUtc));
            if (!await _db.UserOperationClaims.AnyAsync(x => x.UserId == user.Id && x.OperationClaimId == claim.Id, ct))
                _db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            if (!await _db.UserClinics.AnyAsync(x => x.UserId == user.Id && x.ClinicId == ctx.Clinic.Id, ct))
                _db.UserClinics.Add(new UserClinic(user.Id, ctx.Clinic.Id, ctx.NowUtc));
            ids.Add(user.Id);
        }

        await _db.SaveChangesAsync(ct);
        var names = string.Join(", ", DemoVeterinarians.Select(v => v.DisplayName));
        return (created > 0 ? $"Tanıtım hekimleri açıldı ({names})." : $"Tanıtım hekimleri hazır ({names}).", ids);
    }

    private async Task<string> WriteCalendarAsync(Ctx ctx, IReadOnlyList<Guid> veterinarianIds, CancellationToken ct)
    {
        var week = await ClinicWeekAsync(ctx, ct);
        var settings = await _db.ClinicAppointmentSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClinicId == ctx.Clinic.Id, ct);
        var interval = settings?.SlotIntervalMinutes ?? ClinicAppointmentSettingsDefaults.Build().SlotIntervalMinutes;
        // Yarım saatlik ızgara (slot aralığı 30'u bölüyorsa); başlangıçlar her durumda slot aralığına hizalı.
        var step = 30 % interval == 0 ? 30 : interval;

        var windowStartUtc = OperationDayBounds.ForLocalDate(ctx.Today.AddDays(-CalendarPastDays)).DayStartUtc;
        var windowEndUtc = OperationDayBounds.ForLocalDate(ctx.Today.AddDays(CalendarFutureDays + 1)).DayStartUtc;
        var busy = (await _db.Appointments.AsNoTracking()
                .Where(a => a.ClinicId == ctx.Clinic.Id && a.Status != AppointmentStatus.Cancelled
                    && a.ScheduledAtUtc < windowEndUtc && a.ScheduledAtUtc >= windowStartUtc.AddDays(-1))
                .Select(a => new { a.PetId, a.VeterinarianUserId, a.ScheduledAtUtc, a.DurationMinutes })
                .ToListAsync(ct))
            .Select(a => new CalendarBusy(a.PetId, a.VeterinarianUserId, a.ScheduledAtUtc, a.ScheduledAtUtc.AddMinutes(a.DurationMinutes)))
            .ToList();

        var speciesCodes = await _db.Species.AsNoTracking().Where(s => s.Code == "DOG" || s.Code == "CAT" || s.Code == "BIRD")
            .ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        string SpeciesOf(Pet pet) => speciesCodes.GetValueOrDefault(pet.SpeciesId, "OTHER");
        var vaccineCodes = DogVaccineCodes.Concat(CatVaccineCodes).Distinct().ToList();
        var vaccines = (await _db.VaccineDefinitions.AsNoTracking().Where(d => d.TenantId == null && d.IsActive && vaccineCodes.Contains(d.Code))
                .ToListAsync(ct))
            .GroupBy(d => d.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var plannedVaccines = (await _db.Vaccinations.AsNoTracking()
                .Where(v => v.ClinicId == ctx.Clinic.Id && v.Status == VaccinationStatus.Scheduled)
                .Select(v => new { v.PetId, v.VaccineDefinitionId })
                .ToListAsync(ct))
            .Select(v => (v.PetId, v.VaccineDefinitionId))
            .ToHashSet();

        // Karamel ve Pamuk'un sunum ve portal geçmişi elle kurgulanmıştır; takvime karıştırılmaz.
        // Sıra sabit (veritabanı sırası değil): aynı gün aynı takvim üretilir.
        var pool = ctx.Pets.Where(p => p.Name != ShowcaseDogName && p.Name != ShowcaseCatName)
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var walkInPetId = ctx.Pet("Rocky").Id;
        var hospitalizedPetId = ctx.Pet("Max").Id;
        var random = new Random(CalendarSeed + ctx.Today.DayNumber);

        var written = new List<Appointment>();
        var timedVaccinations = 0;
        for (var offset = -CalendarPastDays; offset <= CalendarFutureDays; offset++)
        {
            var day = ctx.Today.AddDays(offset);
            var hours = ExampleClinicDataGenerator.OpenHours(week, day);
            if (hours is null)
                continue;

            var dayStartUtc = OperationDayBounds.ForLocalDate(day).DayStartUtc;
            var usedPets = busy.Where(b => b.StartUtc >= dayStartUtc && b.StartUtc < dayStartUtc.AddDays(1)).Select(b => b.PetId).ToHashSet();
            if (offset == 0)
                usedPets.Add(walkInPetId);
            if (offset is 0 or 1)
                usedPets.Add(hospitalizedPetId);

            var (min, max) = PerVeterinarianRange(offset);
            for (var v = 0; v < veterinarianIds.Count; v++)
            {
                var veterinarianId = veterinarianIds[v];
                var target = random.Next(min, max + 1);
                var placed = 0;
                var starts = CandidateStarts(hours, step).ToList();

                // Operasyon günü: birinci hekim salı ve perşembe ilk saatte ameliyatta.
                if (v == 0 && day.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Thursday && starts.Count > 0)
                {
                    var patient = PickPatient(random, pool, usedPets, p => SpeciesOf(p) is "DOG" or "CAT");
                    if (patient is not null && await TryPlaceAsync(patient, starts[0], AppointmentType.Surgery, 90, Pick(random, SurgeryNotes)))
                        placed++;
                }

                foreach (var start in starts.OrderBy(_ => random.Next()).ToList())
                {
                    if (placed >= target)
                        break;
                    var patient = PickPatient(random, pool, usedPets, _ => true);
                    if (patient is null)
                        break;

                    var (type, duration, note, vaccine) = PickVisit(random, SpeciesOf(patient));
                    if (vaccine is not null)
                    {
                        (type, duration, note, vaccine) = vaccines.TryGetValue(vaccine, out var definition)
                            ? (type, duration, $"Aşı: {definition.Name}.", vaccine)
                            : (AppointmentType.Checkup, 30, Pick(random, CheckupNotes), null);
                    }

                    if (await TryPlaceAsync(patient, start, type, duration, note, vaccine))
                        placed++;
                }

                async Task<bool> TryPlaceAsync(Pet pet, TimeOnly start, AppointmentType type, int duration, string note, string? vaccineCode = null)
                {
                    if (!ExampleClinicDataGenerator.FitsOpenHours(hours, start, duration))
                        return false;
                    var startUtc = ctx.LocalToUtc(day, start);
                    var endUtc = startUtc.AddMinutes(duration);
                    if (!HasCapacity(busy, veterinarianId, veterinarianIds.Count, startUtc, endUtc))
                        return false;

                    var status = CalendarStatus(random, ctx.NowUtc, startUtc, endUtc, offset);
                    var text = status switch
                    {
                        AppointmentStatus.Cancelled => $"{note} Sahibi aradı, iptal etti.",
                        AppointmentStatus.NoShow => $"{note} Hasta gelmedi.",
                        _ => note,
                    };
                    var appointment = new Appointment(ctx.TenantId, ctx.Clinic.Id, pet.Id, startUtc, duration, type, status, Tag(text),
                        veterinarianUserId: veterinarianId);
                    await AddAppointmentAsync(ctx, appointment, ct);
                    written.Add(appointment);
                    usedPets.Add(pet.Id);
                    if (status != AppointmentStatus.Cancelled)
                        busy.Add(new CalendarBusy(pet.Id, veterinarianId, startUtc, endUtc));

                    // Aşı randevusunun planlı aşısı aynı saatte durur (takvimin aşı katmanı, saatli).
                    if (vaccineCode is not null && status == AppointmentStatus.Scheduled && vaccines.TryGetValue(vaccineCode, out var definition)
                        && plannedVaccines.Add((pet.Id, definition.Id)))
                    {
                        _db.Vaccinations.Add(new Vaccination(ctx.TenantId, pet.Id, ctx.Clinic.Id, null, definition.Id, definition.Name,
                            VaccinationStatus.Scheduled, null, startUtc, Tag("Aşı randevusu alındı."), ctx.NowUtc, dueTimeSpecified: true));
                        timedVaccinations++;
                    }

                    return true;
                }
            }
        }

        // Saatsiz planlı aşılar: vadesi gelen rapel, sahibi henüz randevu almadı (takvimde günün başında, saatsiz).
        var untimedVaccinations = 0;
        foreach (var offset in UntimedVaccinationOffsets)
        {
            var day = ctx.Today.AddDays(offset);
            for (var i = 0; i < 7 && ExampleClinicDataGenerator.OpenHours(week, day) is null; i++)
                day = day.AddDays(1);
            var dueUtc = OperationDayBounds.NoonUtcForLocalDate(day);
            foreach (var pet in pool.Where(p => SpeciesOf(p) is "DOG" or "CAT").OrderBy(_ => random.Next()))
            {
                var codes = SpeciesOf(pet) == "DOG" ? DogVaccineCodes : CatVaccineCodes;
                if (!vaccines.TryGetValue(Pick(random, codes), out var definition) || !plannedVaccines.Add((pet.Id, definition.Id)))
                    continue;
                _db.Vaccinations.Add(new Vaccination(ctx.TenantId, pet.Id, ctx.Clinic.Id, null, definition.Id, definition.Name,
                    VaccinationStatus.Scheduled, null, dueUtc, Tag("Rapel vadesi; sahibi henüz randevu almadı."), ctx.NowUtc));
                untimedVaccinations++;
                break;
            }
        }

        await _db.SaveChangesAsync(ct);

        var todayEndUtc = OperationDayBounds.ForLocalDate(ctx.Today).DayStartUtc.AddDays(1);
        var past = written.Where(a => a.ScheduledEndUtc <= ctx.NowUtc).ToList();
        var today = written.Count(a => a.ScheduledAtUtc >= OperationDayBounds.ForLocalDate(ctx.Today).DayStartUtc && a.ScheduledAtUtc < todayEndUtc);
        return $"Takvim: {written.Count} randevu, {veterinarianIds.Count} hekime dağıtıldı (bugün {today}; biten {past.Count}: "
            + $"{past.Count(a => a.Status == AppointmentStatus.Completed)} tamamlandı, {past.Count(a => a.Status == AppointmentStatus.NoShow)} gelmedi, "
            + $"{written.Count(a => a.Status == AppointmentStatus.Cancelled)} iptal toplam); planlı aşı: {timedVaccinations} saatli, {untimedVaccinations} saatsiz.";
    }

    private async Task<IReadOnlyList<ClinicWorkingHourDto>> ClinicWeekAsync(Ctx ctx, CancellationToken ct)
        => ClinicWorkingHoursDefaults.Effective(
            await _db.ClinicWorkingHours.AsNoTracking().Where(h => h.ClinicId == ctx.Clinic.Id).ToListAsync(ct));

    /// <summary>Hekim başına günlük randevu aralığı: bugün ve yakın günler yoğun, uzak günler seyrek, geçmiş orta.</summary>
    private static (int Min, int Max) PerVeterinarianRange(int offset) => offset switch
    {
        < 0 => (3, 5),
        0 => (6, 8),
        <= 4 => (4, 6),
        <= 9 => (2, 4),
        _ => (1, 3),
    };

    /// <summary>Günün başlangıç saatleri: açılıştan ızgara adımına hizalı, kapanışa kadar (mola ve süre kontrolü yerleştirmede).</summary>
    private static IEnumerable<TimeOnly> CandidateStarts(ClinicWorkingHourDto hours, int step)
    {
        var open = (int)hours.OpensAt!.Value.ToTimeSpan().TotalMinutes;
        var close = (int)hours.ClosesAt!.Value.ToTimeSpan().TotalMinutes;
        for (var minute = (open + step - 1) / step * step; minute < close; minute += step)
            yield return TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute));
    }

    /// <summary>
    /// Müsaitlik kuralıyla aynı kapasite: hekim o aralıkta boş olmalı ve çakışan atanmış hekim + hekimsiz randevu sayısı hekim
    /// sayısını aşmamalı (hekimsiz örnek randevu bir hekim kapasitesi tüketir).
    /// </summary>
    private static bool HasCapacity(List<CalendarBusy> busy, Guid veterinarianId, int veterinarianCount, DateTime startUtc, DateTime endUtc)
    {
        var overlapping = busy.Where(b => b.StartUtc < endUtc && startUtc < b.EndUtc).ToList();
        if (overlapping.Any(b => b.VeterinarianUserId == veterinarianId))
            return false;
        var assigned = overlapping.Where(b => b.VeterinarianUserId is not null).Select(b => b.VeterinarianUserId).Distinct().Count();
        var unassigned = overlapping.Count(b => b.VeterinarianUserId is null);
        return assigned + unassigned + 1 <= veterinarianCount;
    }

    /// <summary>
    /// Biten randevu çoğunlukla tamamlandı (~%10 gelmedi, ~%12 iptal); başlamamış ya da süren randevu planlı, birkaç gün sonrası
    /// için seyrek iptal (sahibi önceden aradı).
    /// </summary>
    private static AppointmentStatus CalendarStatus(Random random, DateTime nowUtc, DateTime startUtc, DateTime endUtc, int offset)
    {
        var roll = random.Next(100);
        if (endUtc <= nowUtc)
            return roll < 10 ? AppointmentStatus.NoShow : roll < 22 ? AppointmentStatus.Cancelled : AppointmentStatus.Completed;
        return startUtc > nowUtc && offset >= 2 && roll < 6 ? AppointmentStatus.Cancelled : AppointmentStatus.Scheduled;
    }

    private static Pet? PickPatient(Random random, IReadOnlyList<Pet> pool, HashSet<Guid> usedToday, Func<Pet, bool> eligible)
    {
        var candidates = pool.Where(p => !usedToday.Contains(p.Id) && eligible(p)).ToList();
        return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
    }

    /// <summary>Tür, süre, not ve (aşıysa) aşı kodu: muayene ağırlıklı; kuşa aşı, tıraş ve danışmanlık yok.</summary>
    private static (AppointmentType Type, int Duration, string Note, string? VaccineCode) PickVisit(Random random, string speciesCode)
    {
        var roll = random.Next(100);
        if (speciesCode is not ("DOG" or "CAT"))
            return roll < 60 ? (AppointmentType.Examination, 30, Pick(random, ExaminationNotes), null) : (AppointmentType.Checkup, 30, Pick(random, CheckupNotes), null);

        if (roll < 40)
            return (AppointmentType.Examination, 30, Pick(random, ExaminationNotes), null);
        if (roll < 62)
        {
            var code = Pick(random, speciesCode == "DOG" ? DogVaccineCodes : CatVaccineCodes);
            return (AppointmentType.Vaccination, 15, string.Empty, code);
        }
        if (roll < 82)
            return (AppointmentType.Checkup, roll % 2 == 0 ? 15 : 30, Pick(random, CheckupNotes), null);
        if (roll < 90)
            return (AppointmentType.Consultation, 30, Pick(random, ConsultationNotes), null);
        return (AppointmentType.Grooming, 45, Pick(random, GroomingNotes), null);
    }

    private static string Pick(Random random, string[] items) => items[random.Next(items.Length)];
}
