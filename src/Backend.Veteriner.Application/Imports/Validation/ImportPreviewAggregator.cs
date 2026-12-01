using Backend.Veteriner.Application.Imports.Contracts.Dtos;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Domain.Imports;

namespace Backend.Veteriner.Application.Imports.Validation;

/// <summary>Hatırlatma etkisi adayı: sonraki aşı tarihi, sahip anahtarı ve sahibin e-postası var mı.</summary>
public sealed record ImportReminderCandidate(DateTime? DueAtUtc, string? OwnerKey, bool OwnerHasEmail);

/// <summary>Randevu hatırlatma adayı (ADR-048 T5): başlangıç ve sahibin e-postası var mı.</summary>
public sealed record ImportAppointmentReminderCandidate(DateTime? ScheduledAtUtc, bool OwnerHasEmail);

/// <summary>
/// Önizleme toplulaştırması (IMPORT_API_CONTRACT.md §7.6): saklanan satır sonuçlarından (<c>IssuesJson</c>,
/// <c>NormalizedJson</c>) türetilir; saat bağımlı değerler (hatırlatma penceresi) çağrı anındaki saate göredir.
/// </summary>
public static class ImportPreviewAggregator
{
    private static readonly Dictionary<string, (ImportValueKind Kind, bool Blocking)> UnmappedCodes = new(StringComparer.Ordinal)
    {
        [ImportRules.SpeciesUnmapped.Code] = (ImportValueKind.Species, true),
        [ImportRules.VaccineUnmapped.Code] = (ImportValueKind.Vaccine, true),
        [ImportRules.BreedFreeText.Code] = (ImportValueKind.Breed, false),
        [ImportRules.ColorFreeText.Code] = (ImportValueKind.Color, false),
    };

    /// <summary><c>unmappedValues</c> içinde belirsiz hasta grubunun türü (kaynak: <c>Belirsiz: a / b</c>; seçim <c>petChoices</c> ile).</summary>
    public const string AmbiguousPetKind = "pet";

    /// <summary>
    /// Belirsiz grupların aday hastaları: hasta satırlarından istenen hasta no'larınınki (kanonik başlıklar). E-vet kayıt
    /// tarihi hasta notundaki "Eski programa kayıt: gg.aa.yyyy" satırından okunur.
    /// </summary>
    public static IReadOnlyList<ImportPetCandidateDto> PetCandidates(
        IEnumerable<(int RowNumber, string? SourceJson)> petRows, IReadOnlySet<string> petNos)
    {
        var result = new List<ImportPetCandidateDto>();
        foreach (var (rowNumber, json) in petRows)
        {
            var values = ImportSourceRow.FromJson(rowNumber, json).Values;
            string? V(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
            if (V("HayvanNo") is not { } petNo || !petNos.Contains(petNo))
                continue;

            var registered = RegisteredOn.Match(V("Not") ?? string.Empty);
            result.Add(new ImportPetCandidateDto(
                petNo, rowNumber, V("HayvanAdi"), V("SahipAdSoyad"), V("Tur"), V("Irk"), V("Renk"), V("Cinsiyet"), V("DogumTarihi"),
                V("Durum"), registered.Success ? registered.Groups[1].Value : null));
        }

        return result.OrderBy(c => c.RowNumber).ToList();
    }

    /// <summary>Belirsiz hasta grubu başına gösterilen kayıt sayısı (kalanı grubun satır sayısından anlaşılır).</summary>
    public const int PetRowsPerGroup = 5;

    private const int PetRowSummaryWords = 6;

    /// <summary>
    /// Belirsiz grupların kayıtları (kanonik başlıklar): grup başına tarih sırasıyla ilk <see cref="PetRowsPerGroup"/> satır. Aşıda
    /// aşı adı; muayene ve randevuda kayıt türü ve notun ilk birkaç kelimesi (tanı, şikâyet, tedavi, not ya da randevu nedeni).
    /// </summary>
    public static IReadOnlyList<ImportPetRowDto> PetRows(
        IEnumerable<(ImportTable Table, int RowNumber, string? SourceJson)> rows, IReadOnlySet<string> references)
    {
        var result = new List<ImportPetRowDto>();
        foreach (var (table, rowNumber, json) in rows)
        {
            var values = ImportSourceRow.FromJson(rowNumber, json).Values;
            string? V(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
            if (V("HayvanNo") is not { } reference || !references.Contains(reference))
                continue;

            result.Add(table switch
            {
                ImportTable.Vaccinations => new ImportPetRowDto(reference, ImportCanonicalNames.Key(table), rowNumber, V("UygulamaTarihi"), V("AsiAdi"), null),
                ImportTable.Appointments => new ImportPetRowDto(reference, ImportCanonicalNames.Key(table), rowNumber, V("Tarih"), V("RandevuTuru"),
                    FirstWords(V("Neden") ?? V("Not"))),
                _ => new ImportPetRowDto(reference, ImportCanonicalNames.Key(table), rowNumber, V("Tarih"), V("KayitTuru"),
                    FirstWords(V("Tani") ?? V("Sikayet") ?? V("Tedavi") ?? V("Not"))),
            });
        }

        return result
            .GroupBy(r => r.Reference, StringComparer.Ordinal)
            .SelectMany(g => g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Table, StringComparer.Ordinal).Take(PetRowsPerGroup))
            .ToList();
    }

    private static string? FirstWords(string? text)
    {
        if (text is null)
            return null;

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= PetRowSummaryWords ? string.Join(' ', words) : string.Join(' ', words.Take(PetRowSummaryWords)) + " …";
    }

    private static readonly System.Text.RegularExpressions.Regex RegisteredOn =
        new(@"Eski programa kayıt: (\d{2}\.\d{2}\.\d{4})", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>Eşlenemeyen değerler ile sorun kodu sayıları (her ikisi de satır başına bir kez sayar).</summary>
    public static (IReadOnlyList<ImportUnmappedValueDto> Unmapped, IReadOnlyList<ImportIssueCountDto> Counts) AggregateIssues(
        IEnumerable<string?> issuesJsonPerRow)
    {
        var unmapped = new Dictionary<(ImportValueKind Kind, string Key), (string Source, bool Blocking, int Rows)>();
        var counts = new Dictionary<string, (ImportIssueSeverity Severity, int Rows)>(StringComparer.Ordinal);
        var ambiguousPets = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var json in issuesJsonPerRow)
        {
            var issues = ImportIssueJson.Parse(json);
            foreach (var reference in issues
                         .Where(i => i.Code == ImportRules.PetNotFound.Code && ImportPetChoice.CandidatesOf(i.Value ?? string.Empty).Count > 1)
                         .Select(i => i.Value!)
                         .Distinct())
            {
                ambiguousPets[reference] = ambiguousPets.GetValueOrDefault(reference) + 1;
            }
            foreach (var code in issues.Select(i => i.Code).Distinct())
            {
                var severity = issues.First(i => i.Code == code).Severity;
                counts[code] = counts.TryGetValue(code, out var c) ? (c.Severity, c.Rows + 1) : (severity, 1);
            }

            var seenInRow = new HashSet<(ImportValueKind, string)>();
            foreach (var issue in issues)
            {
                if (!UnmappedCodes.TryGetValue(issue.Code, out var info) || issue.Value is not { } value)
                    continue;

                var key = (info.Kind, ImportTextFolding.Fold(value));
                if (!seenInRow.Add(key))
                    continue;

                unmapped[key] = unmapped.TryGetValue(key, out var u)
                    ? (u.Source, u.Blocking, u.Rows + 1)
                    : (value, info.Blocking, 1);
            }
        }

        var unmappedDtos = unmapped
            .OrderBy(kv => kv.Key.Kind)
            .ThenByDescending(kv => kv.Value.Rows)
            .ThenBy(kv => kv.Value.Source, StringComparer.Ordinal)
            .Select(kv => new ImportUnmappedValueDto(ImportValueKinds.Key(kv.Key.Kind), kv.Value.Source, kv.Value.Rows, kv.Value.Blocking))
            // Belirsiz hasta grubu (bölüm 13.4): kayıtların hangi hastaya ait olduğu seçilmeden aktarılmaz.
            .Concat(ambiguousPets
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new ImportUnmappedValueDto(AmbiguousPetKind, kv.Key, kv.Value, Blocking: true)))
            .ToList();

        var countDtos = counts
            .OrderByDescending(kv => kv.Value.Rows)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new ImportIssueCountDto(kv.Key, kv.Value.Severity.ToString(), kv.Value.Rows))
            .ToList();

        return (unmappedDtos, countDtos);
    }

    /// <summary>
    /// Tablo başına aktarılmayacak satırların nedenleri: hatalı satırda ilk hata kodu (<c>Error</c>), hatasız satırda ilk
    /// atlama kuralı (<see cref="ImportRules.SkipReasons"/>, <c>Skipped</c>). Satır başına bir neden: toplamlar tablo sayacının
    /// <c>error</c> ve <c>willSkip</c> değerlerine eşittir. Sıra: tablo, tür (atlanan önce), satır sayısı azalan.
    /// </summary>
    public static IReadOnlyList<ImportNotImportedReasonDto> NotImportedReasons(
        IEnumerable<(ImportTable Table, ImportRowValidationStatus Status, string? IssuesJson)> rows)
    {
        var skipCodes = ImportRules.SkipReasons.Select(r => r.Code).ToList();
        var counts = new Dictionary<(ImportTable Table, bool Error, string Code), int>();
        foreach (var (table, status, json) in rows)
        {
            var issues = ImportIssueJson.Parse(json);
            var error = status == ImportRowValidationStatus.Error;
            var code = error
                ? issues.FirstOrDefault(i => i.Severity == ImportIssueSeverity.Error)?.Code
                : skipCodes.FirstOrDefault(c => issues.Any(i => i.Code == c));
            if (code is null)
                continue;

            counts[(table, error, code)] = counts.GetValueOrDefault((table, error, code)) + 1;
        }

        return counts
            .OrderBy(kv => kv.Key.Table)
            .ThenBy(kv => kv.Key.Error)
            .ThenByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Code, StringComparer.Ordinal)
            .Select(kv => new ImportNotImportedReasonDto(
                ImportCanonicalNames.Key(kv.Key.Table), kv.Key.Error ? "Error" : "Skipped", kv.Key.Code, kv.Value))
            .ToList();
    }

    /// <summary>
    /// Yalnız <c>Create</c> eylemli hatasız aşı satırları. Geçmişte kalan sonraki-aşı tarihi hatırlatma üretmez;
    /// pencere: <c>(şimdi, şimdi + windowDays]</c> (mevcut hatırlatma işçisinin adayları).
    /// </summary>
    public static ImportReminderImpactDto ReminderImpact(
        IEnumerable<string?> vaccinationNormalizedJson,
        DateTime nowUtc,
        int windowDays,
        bool tenantRemindersEnabled)
        => ReminderImpactOf(
            vaccinationNormalizedJson
                .Select(ImportNormalizedJson.ParseVaccination)
                .Where(row => row is { Action: ImportRowAction.Create })
                .Select(row => new ImportReminderCandidate(row!.DueAtUtc, row.OwnerKey, row.OwnerHasEmail)),
            nowUtc,
            windowDays,
            tenantRemindersEnabled);

    /// <summary>
    /// Sayım kuralının tek yeri: önizlemede normalize satırlardan, uygulama sonrası gerçek içe aktarılmış aşılardan
    /// (<see cref="ImportReminderImpactReader"/>) gelen adaylar aynı tanımla sayılır.
    /// </summary>
    public static ImportReminderImpactDto ReminderImpactOf(
        IEnumerable<ImportReminderCandidate> candidates,
        DateTime nowUtc,
        int windowDays,
        bool tenantRemindersEnabled)
    {
        var windowEnd = nowUtc.AddDays(windowDays);
        var withDue = 0;
        var future = 0;
        var past = 0;
        var inWindow = 0;
        var owners = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in candidates)
        {
            if (row.DueAtUtc is not { } due)
                continue;

            withDue++;
            if (due <= nowUtc)
            {
                past++;
                continue;
            }

            future++;
            if (!row.OwnerHasEmail)
                continue;

            if (row.OwnerKey is not null)
                owners.Add(row.OwnerKey);
            if (due <= windowEnd)
                inWindow++;
        }

        return new ImportReminderImpactDto(withDue, future, past, owners.Count, inWindow, windowDays, tenantRemindersEnabled, ExcludedByDefault: true);
    }

    /// <summary>Yalnız <c>Create</c> eylemli hatasız randevu satırları (önizleme tahmini).</summary>
    public static IEnumerable<ImportAppointmentReminderCandidate> AppointmentCandidates(IEnumerable<string?> appointmentNormalizedJson)
        => appointmentNormalizedJson
            .Select(json => ImportNormalizedJson.Parse(Domain.Imports.ImportTable.Appointments, json) as ImportNormalizedAppointment)
            .Where(row => row is { Action: ImportRowAction.Create })
            .Select(row => new ImportAppointmentReminderCandidate(row!.ScheduledAtUtc, row.OwnerHasEmail));

    /// <summary>
    /// Randevu hatırlatma etkisini aşı etkisine ekler (sayım kuralının tek yeri; önizlemede normalize satırlardan, uygulama
    /// sonrası gerçek randevulardan). Pencere: başlangıç <c>(şimdi, şimdi + windowHours]</c> ve sahip e-postalı.
    /// </summary>
    public static ImportReminderImpactDto WithAppointments(
        ImportReminderImpactDto impact,
        IEnumerable<ImportAppointmentReminderCandidate> candidates,
        DateTime nowUtc,
        int windowHours,
        bool tenantAppointmentRemindersEnabled)
    {
        var windowEnd = nowUtc.AddHours(windowHours);
        var future = 0;
        var inWindow = 0;
        foreach (var row in candidates)
        {
            if (row.ScheduledAtUtc is not { } start || start <= nowUtc)
                continue;

            future++;
            if (row.OwnerHasEmail && start <= windowEnd)
                inWindow++;
        }

        return impact with
        {
            FutureAppointments = future,
            AppointmentEmailsWithinReminderWindow = inWindow,
            AppointmentReminderWindowHours = windowHours,
            TenantAppointmentRemindersEnabled = tenantAppointmentRemindersEnabled,
        };
    }

    /// <summary>Bakiye farkı listesinde en çok gösterilen öğe (kalanı <c>count</c>'tan anlaşılır).</summary>
    public const int MaxBalanceDifferenceItems = 200;

    /// <summary>
    /// Güncelleme özeti (ADR-051, §14.4): tablo başına yeni (<c>willCreate</c>) ve zaten var (<c>willMatch</c> + ilk atlama nedeni
    /// <see cref="ImportRules.AlreadyExistsReasons"/> olan satırlar). Örtüşme payı en az yarıysa <c>isUpdate</c>.
    /// </summary>
    public static ImportOverlapDto Overlap(
        Func<ImportTable, ImportTableCounts> countsOf,
        IReadOnlyList<ImportNotImportedReasonDto> reasons,
        IReadOnlyList<ImportIssueCountDto> issueCounts)
    {
        var existsCodes = ImportRules.AlreadyExistsReasons.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var tables = ImportCanonicalNames.Tables
            .Select(table =>
            {
                var key = ImportCanonicalNames.Key(table);
                var skippedExisting = reasons
                    .Where(r => r.Table == key && r.Kind == "Skipped" && existsCodes.Contains(r.Code))
                    .Sum(r => r.RowCount);
                var counts = countsOf(table);
                return (Total: counts.Total, Dto: new ImportOverlapTableDto(key, counts.WillCreate, counts.WillMatch + skippedExisting));
            })
            .Where(t => t.Total > 0)
            .Select(t => t.Dto)
            .ToList();

        var existing = tables.Sum(t => t.AlreadyExists);
        var all = existing + tables.Sum(t => t.WillCreate);
        var bySource = issueCounts.FirstOrDefault(c => c.Code == ImportRules.MatchedBySourceId.Code)?.RowCount ?? 0;
        return new ImportOverlapDto(existing > 0 && existing * 2 >= all, bySource, tables);
    }

    /// <summary>Bakiye farkı listesi (§14.3): <c>Imports.BalanceDifference</c> kodlu müşteri satırlarının normalize değerlerinden.</summary>
    public static ImportBalanceDifferencesDto BalanceDifferences(IEnumerable<(int RowNumber, string? NormalizedJson)> customerRows)
    {
        var items = customerRows
            .Select(r => (r.RowNumber, Data: ImportNormalizedJson.Parse(ImportTable.Customers, r.NormalizedJson) as ImportNormalizedCustomer))
            .Where(r => r.Data is { BalanceDifference: { } d } && d != 0)
            .Select(r => new ImportBalanceDifferenceDto(
                r.RowNumber,
                r.Data!.TargetId,
                r.Data.FullName,
                r.Data.ExistingBalance ?? 0m,
                (r.Data.ExistingBalance ?? 0m) + r.Data.BalanceDifference!.Value,
                r.Data.BalanceDifference.Value))
            .ToList();
        if (items.Count == 0)
            return ImportBalanceDifferencesDto.None;

        return new ImportBalanceDifferencesDto(
            items.Count,
            items.Where(i => i.Difference > 0).Sum(i => i.Difference),
            -items.Where(i => i.Difference < 0).Sum(i => i.Difference),
            items.OrderByDescending(i => Math.Abs(i.Difference)).ThenBy(i => i.RowNumber).Take(MaxBalanceDifferenceItems).ToList(),
            items.Count > MaxBalanceDifferenceItems);
    }

    /// <summary>
    /// Yeni oluşacak (<c>Create</c>) müşterilere açılacak devir: artı bakiye devir borcu, eksi devir alacağı (§12.5). Mükerrer kartın bakiyesi
    /// ilk karta eklenmiştir; eşleşen müşterinin farkı ayrıca <see cref="BalanceDifferences"/>.
    /// </summary>
    public static ImportOpeningBalancesDto OpeningBalances(IEnumerable<string?> customerNormalizedJson)
    {
        var balances = customerNormalizedJson
            .Select(json => ImportNormalizedJson.Parse(ImportTable.Customers, json) as ImportNormalizedCustomer)
            .Where(c => c is { Action: ImportRowAction.Create, OpeningBalance: { } b } && b != 0)
            .Select(c => c!.OpeningBalance!.Value)
            .ToList();
        return balances.Count == 0
            ? ImportOpeningBalancesDto.None
            : new ImportOpeningBalancesDto(
                balances.Count(b => b > 0), balances.Where(b => b > 0).Sum(), balances.Count(b => b < 0), -balances.Where(b => b < 0).Sum());
    }

    /// <summary>Bloklayan eşlenmemiş değer kodları (tür/aşı) — yalnız satırı olanlar.</summary>
    public static IReadOnlyList<string> BlockingCodes(IReadOnlyList<ImportUnmappedValueDto> unmapped)
        => unmapped
            .Where(u => u is { Blocking: true, RowCount: > 0 })
            .Select(u => u.Kind == ImportValueKinds.Key(ImportValueKind.Species) ? ImportRules.SpeciesUnmapped.Code
                : u.Kind == AmbiguousPetKind ? ImportRules.AmbiguousPet.Code
                : ImportRules.VaccineUnmapped.Code)
            .Distinct()
            .ToList();
}
