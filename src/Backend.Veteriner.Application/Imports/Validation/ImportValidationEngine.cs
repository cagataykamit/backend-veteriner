using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Pets;

namespace Backend.Veteriner.Application.Imports.Validation;

public sealed record ImportValidationInput(
    IReadOnlyDictionary<ImportTable, IReadOnlyList<ImportSourceRow>> Tables,
    ImportMappingDocument Mapping,
    ImportOptionsDocument Options,
    ImportCatalogs Catalogs,
    ImportExistingData Existing,
    DateTime NowUtc);

public sealed record ImportValidationOutput(IReadOnlyList<ImportRowResult> Rows)
{
    /// <summary>
    /// Tablo sayaçları. Değişmezler: <c>Valid + Warning + Error = Total</c>;
    /// <c>WillCreate + WillMatch + WillSkip = Valid + Warning</c> (hatalı satırın eylemi yoktur).
    /// </summary>
    public ImportTableCounts CountsOf(ImportTable table)
    {
        var rows = Rows.Where(r => r.Table == table).ToList();
        var accepted = rows.Where(r => r.Status != ImportRowValidationStatus.Error).ToList();
        return ImportTableCounts.Empty with
        {
            Total = rows.Count,
            Valid = rows.Count(r => r.Status == ImportRowValidationStatus.Valid),
            Warning = rows.Count(r => r.Status == ImportRowValidationStatus.Warning),
            Error = rows.Count(r => r.Status == ImportRowValidationStatus.Error),
            WillCreate = accepted.Count(r => r.Normalized.Action == ImportRowAction.Create),
            WillMatch = accepted.Count(r => r.Normalized.Action == ImportRowAction.Match),
            WillSkip = accepted.Count(r => r.Normalized.Action == ImportRowAction.Skip),
        };
    }
}

/// <summary>
/// Kuru çalıştırma motoru (IMPORT_API_CONTRACT.md §6.4): hiçbir şey yazmaz, veritabanına gitmez. Girdi tamamen bellekte
/// (satırlar, katalog, mevcut kayıt anlık görüntüsü) olduğundan satır başına sorgu yoktur. Sıra: müşteri → hasta → aşı →
/// klinik geçmiş → hesap hareketi → randevu → ürün (<see cref="ImportTables.All"/>); her tabloda dosya sırası (ilk görülen
/// kazanır). Kural kodları <see cref="ImportRules"/> kataloğundadır.
/// </summary>
public sealed partial class ImportValidationEngine
{
    private readonly ImportValidationInput _input;
    private readonly ImportValueResolver _resolver;
    private readonly Dictionary<Guid, ImportCatalogEntry> _breedsById;
    private readonly Dictionary<Guid, ImportCatalogEntry> _vaccinesById;
    private readonly DateOnly _today;
    private readonly string _onDuplicateClient;

    // Mevcut müşteri dizinleri (anahtar: katlanmış ad + telefon / e-posta).
    private readonly Dictionary<(string Name, string Phone), ImportExistingClient> _dbClientByNamePhone = new();
    private readonly Dictionary<(string Name, string Email), ImportExistingClient> _dbClientByNameEmail = new();
    private readonly Dictionary<string, List<ImportExistingClient>> _dbClientsByPhone = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dbClientNames = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ImportExistingClient> _dbClientsById = new();

    // Mevcut hayvan / aşı dizinleri.
    private readonly Dictionary<(Guid ClientId, string Name, Guid SpeciesId), ImportExistingPet> _dbPetByIdentity = new();
    private readonly Dictionary<(Guid ClientId, string Name), List<ImportExistingPet>> _dbPetsByOwnerName = new();
    private readonly Dictionary<string, List<ImportExistingPet>> _dbPetsByChip = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ImportExistingPet> _dbPetsById = new();
    /// <summary>Kiracıdaki uygulanmış aşı sayısı (hasta + tanım + gün); aynı gün iki doz (Lösemi 1, Lösemi 2) iki kayıttır.</summary>
    private readonly Dictionary<(Guid PetId, Guid DefinitionId, DateOnly Date), int> _dbVaccinations = new();

    /// <summary>Kiracıdaki aşı günleri (hasta + tanım): uygulanmışta uygulama, planlıda planlanan gün (karşılanmış plan denetimi).</summary>
    private readonly Dictionary<(Guid PetId, Guid DefinitionId), List<(DateOnly Day, bool Scheduled)>> _dbVaccinationDays = new();

    private readonly List<ImportRowResult> _results = new();

    /// <summary>Belirsiz hasta grubu (<c>Belirsiz: a / b</c>) → kullanıcının seçimi (bölüm 13.4).</summary>
    private readonly Dictionary<string, ImportPetChoice> _petChoices;

    /// <summary>"Tek hasta say" seçiminde öbür adayın hasta no'su → seçilen hasta no.</summary>
    private readonly Dictionary<string, string> _mergedPets;

    private ImportValidationEngine(ImportValidationInput input)
    {
        _input = input;
        _resolver = new ImportValueResolver(input.Catalogs, input.Mapping.ValueMappings);
        _breedsById = input.Catalogs.Breeds.ToDictionary(e => e.Id);
        _vaccinesById = input.Catalogs.Vaccines.ToDictionary(e => e.Id);
        _today = OperationDayBounds.ToLocalDate(input.NowUtc);
        _onDuplicateClient = input.Options.OnDuplicateClient;
        _petChoices = input.Mapping.PetChoices.ToDictionary(c => c.Reference, StringComparer.Ordinal);
        _mergedPets = input.Mapping.PetChoices
            .Where(c => c is { Merge: true, PetNo: not null })
            .SelectMany(c => c.Candidates.Where(p => p != c.PetNo).Select(p => (Other: p, Target: c.PetNo!)))
            .GroupBy(x => x.Other, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Target, StringComparer.OrdinalIgnoreCase);

        IndexExistingData(input.Existing);
    }

    public static ImportValidationOutput Run(ImportValidationInput input)
        => new ImportValidationEngine(input).Execute();

    private ImportValidationOutput Execute()
    {
        foreach (var table in ImportCanonicalNames.Tables)
        {
            if (!_input.Tables.TryGetValue(table, out var rows) || rows.Count == 0)
                continue;

            var columns = _input.Mapping.ColumnsOf(table);
            foreach (var row in rows)
            {
                var reader = new ImportRowReader(columns, row);
                _results.Add(table switch
                {
                    ImportTable.Customers => ProcessCustomer(reader),
                    ImportTable.Pets => ProcessPet(reader),
                    ImportTable.Vaccinations => ProcessVaccination(reader),
                    ImportTable.ClinicalRecords => ProcessClinicalRecord(reader),
                    ImportTable.AccountEntries => ProcessAccountEntry(reader),
                    ImportTable.Appointments => ProcessAppointment(reader),
                    ImportTable.Products => ProcessProduct(reader),
                    _ => throw new ArgumentOutOfRangeException(nameof(table)),
                });
            }
        }

        ResolveArrivals();
        return new ImportValidationOutput(_results);
    }

    // ---------------------------------------------------------------- Ortak

    private static string NameKey(string fullName)
        => Client.NormalizeFullNameForDuplicateCheck(ImportValueParsers.NormalizeText(fullName) ?? string.Empty);

    private static bool HasError(List<ImportIssue> issues) => issues.Any(i => i.Severity == ImportIssueSeverity.Error);

    /// <summary>Hatalı satırın ilk hata mesajı: ona bağlı satırlarda (hasta → aşı, müşteri → hasta) asıl neden olarak yazılır.</summary>
    private static string? FirstError(ImportRowResult result)
        => result.Issues.FirstOrDefault(i => i.Severity == ImportIssueSeverity.Error)?.Message;

    private static ImportRowValidationStatus StatusOf(List<ImportIssue> issues)
        => HasError(issues)
            ? ImportRowValidationStatus.Error
            : issues.Any(i => i.Severity == ImportIssueSeverity.Warning)
                ? ImportRowValidationStatus.Warning
                : ImportRowValidationStatus.Valid;

    /// <summary>Satır sonucunu kurar; hatalı satırın eylemi, hedefi ve birleşme bilgisi yoktur.</summary>
    private static ImportRowResult Finish(
        ImportTable table,
        int rowNumber,
        List<ImportIssue> issues,
        ImportNormalizedRow normalized,
        ImportRowAction? action = null,
        Guid? targetId = null,
        int? mergedIntoRow = null)
    {
        var status = StatusOf(issues);
        var final = status == ImportRowValidationStatus.Error
            ? normalized
            : normalized with { Action = action, TargetId = targetId, MergedIntoRow = mergedIntoRow };
        return new ImportRowResult(table, rowNumber, status, issues, final);
    }

    private void IndexExistingData(ImportExistingData existing)
    {
        foreach (var client in existing.Clients.OrderBy(c => c.Id))
        {
            _dbClientsById.TryAdd(client.Id, client);
            var nameKey = NameKey(client.FullName);
            _dbClientNames.Add(nameKey);

            if (client.Phone is { Length: > 0 } phone)
            {
                _dbClientByNamePhone.TryAdd((nameKey, phone), client);
                if (!_dbClientsByPhone.TryGetValue(phone, out var sharing))
                    _dbClientsByPhone[phone] = sharing = new List<ImportExistingClient>();
                sharing.Add(client);
            }

            if (client.Email is { Length: > 0 } email)
                _dbClientByNameEmail.TryAdd((nameKey, email), client);
        }

        foreach (var pet in existing.Pets.OrderBy(p => p.Id))
        {
            _dbPetsById.TryAdd(pet.Id, pet);
            _dbPetByIdentity.TryAdd((pet.ClientId, PetNameKey(pet.Name), pet.SpeciesId), pet);
            if (!_dbPetsByOwnerName.TryGetValue((pet.ClientId, PetNameKey(pet.Name)), out var sameName))
                _dbPetsByOwnerName[(pet.ClientId, PetNameKey(pet.Name))] = sameName = [];
            sameName.Add(pet);

            if (ImportValueParsers.ParseMicrochip(pet.Microchip).Value is { } chip)
            {
                if (!_dbPetsByChip.TryGetValue(chip, out var list))
                    _dbPetsByChip[chip] = list = new List<ImportExistingPet>();
                list.Add(pet);
            }
        }

        foreach (var vaccination in existing.Vaccinations)
        {
            if (vaccination.AppliedAtUtc is { } appliedAt)
            {
                var key = (vaccination.PetId, vaccination.VaccineDefinitionId, OperationDayBounds.ToLocalDate(appliedAt));
                _dbVaccinations[key] = _dbVaccinations.GetValueOrDefault(key) + 1;
            }

            if ((vaccination.Scheduled ? vaccination.DueAtUtc : vaccination.AppliedAtUtc) is { } at)
            {
                if (!_dbVaccinationDays.TryGetValue((vaccination.PetId, vaccination.VaccineDefinitionId), out var days))
                    _dbVaccinationDays[(vaccination.PetId, vaccination.VaccineDefinitionId)] = days = [];
                days.Add((OperationDayBounds.ToLocalDate(at), vaccination.Scheduled));
            }
        }

        // Tam geçiş tabloları (ADR-048).
        foreach (var record in existing.ClinicalRecords)
            _dbClinicalRecords.Add((record.PetId, record.RecordedOn, ClinicalRecordKey(record)));

        foreach (var entry in existing.AccountEntries)
        {
            _dbAccountEntries.Add((entry.ClientId, entry.OccurredOn, entry.Kind, entry.Amount,
                ImportTextFolding.Fold(entry.DocumentNumber), ImportTextFolding.Fold(entry.Description)));
        }

        foreach (var appointment in existing.Appointments)
            _dbAppointments.Add((appointment.PetId, appointment.ScheduledAtUtc));

        foreach (var product in existing.Products.OrderBy(p => p.Id))
        {
            if (product.Barcode is { Length: > 0 } barcode)
                _dbProductsByBarcode.TryAdd(barcode.Trim(), product);
            _dbProductsByName.TryAdd((ImportTextFolding.Fold(product.Name), product.Kind), product);
        }

        IndexByName(_veterinariansByName, existing.Veterinarians);
        IndexByName(_reasonsByName, existing.AppointmentReasons);
        IndexByName(_categoriesByName, existing.ProductCategories);
    }

    /// <summary>Hayvan mükerrer anahtarı: Türkçe duyarlı, aksan duyarsız ad anahtarı (CreatePetCommand ile aynı kural).</summary>
    private static string PetNameKey(string name)
        => Pet.NormalizeNameForDuplicateCheck(ImportValueParsers.NormalizeText(name) ?? string.Empty);

    /// <summary>
    /// Tarih alanını okur; ayrıştırma hatasını sorun listesine ekler. Boş alan <c>(null, false)</c>, hatalı alan
    /// <c>(null, true)</c>.
    /// </summary>
    private static (DateOnly? Value, bool Failed) ReadDate(ImportRowReader reader, string field, List<ImportIssue> issues)
    {
        var raw = reader.Raw(field);
        if (raw is null)
            return (null, false);

        var parsed = ImportValueParsers.ParseDate(raw);
        if (parsed.Value is { } date)
            return (date, false);

        var rule = parsed.Failure == ImportDateFailure.Ambiguous ? ImportRules.DateFormatAmbiguous : ImportRules.DateInvalid;
        issues.Add(rule.At(field, value: raw));
        return (null, true);
    }
}
