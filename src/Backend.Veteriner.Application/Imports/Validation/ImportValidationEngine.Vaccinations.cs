using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Application.Vaccinations;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Vaccinations;

namespace Backend.Veteriner.Application.Imports.Validation;

public sealed partial class ImportValidationEngine
{
    private const int MaxVaccinationNotesLength = 4000;

    /// <summary>Dosyadaki uygulanmış aşılar: hasta + tanım + gün + doz numarası (<see cref="ImportValueResolver.VaccineDoseNumber"/>).</summary>
    private readonly HashSet<(string PetKey, Guid DefinitionId, DateOnly Date, int? Dose)> _fileVaccinations = new();

    /// <summary>Kiracıdaki aynı gün kayıtlarından dosya satırlarıyla eşleştirilmiş olanlar (her kayıt bir satırı karşılar).</summary>
    private readonly Dictionary<(Guid PetId, Guid DefinitionId, DateOnly Date), int> _dbVaccinationsMatched = new();

    /// <summary>Dosyadaki planlı aşılar (hasta + tanım + planlanan gün).</summary>
    private readonly HashSet<(string PetKey, Guid DefinitionId, DateOnly Date)> _filePlannedVaccinations = new();

    /// <summary>HayvanNo bağlantısı yalnız hasta tablosu varsa ve orada HayvanNo eşlenmişse geçerlidir.</summary>
    private bool PetReferenceUsable
        => _input.Tables.TryGetValue(ImportTable.Pets, out var rows) && rows.Count > 0
           && _input.Mapping.ColumnsOf(ImportTable.Pets).ContainsKey("HayvanNo");

    /// <summary>"Diğer" türünün katalog kodu: eski programda türü seçilmemiş hasta (E-vet "Hasta Türü" boş bırakılınca Diğer yazar).</summary>
    private const string UnknownSpeciesCode = "OTHER";

    private HashSet<Guid>? _unknownSpeciesIds;

    /// <summary>Hastanın türü dosyada belirtilmemiş sayılır ("Diğer"): aşı-tür uyumu denetlenmez (kural tek yer).</summary>
    private bool IsUnknownSpecies(Guid speciesId)
        => (_unknownSpeciesIds ??= _input.Catalogs.Species
                .Where(s => string.Equals(s.Code, UnknownSpeciesCode, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Id)
                .ToHashSet())
            .Contains(speciesId);

    private Dictionary<string, Guid?>? _speciesByVaccines;

    /// <summary>
    /// Türü bilinmeyen hastanın (dosyada boş ya da "Diğer") aşılarından çıkan türü: hasta no'suyla bağlanan aşılardan türe özgü
    /// olanların hepsi aynı türü gösteriyorsa o tür; farklı türler ya da türe özgü aşı yoksa null (tür bilinmiyor kalır). Hasta
    /// tablosu aşılardan önce işlendiği için aşı satırları bir kez önden taranır.
    /// </summary>
    private Guid? SpeciesFromVaccines(string? reference)
    {
        if (reference is null)
            return null;

        _speciesByVaccines ??= ScanVaccineSpecies();
        return _speciesByVaccines.GetValueOrDefault(reference);
    }

    private Dictionary<string, Guid?> ScanVaccineSpecies()
    {
        var species = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        if (!PetReferenceUsable || !_input.Tables.TryGetValue(ImportTable.Vaccinations, out var rows))
            return [];

        var columns = _input.Mapping.ColumnsOf(ImportTable.Vaccinations);
        foreach (var row in rows)
        {
            var reader = new ImportRowReader(columns, row);
            var reference = ImportValueParsers.NormalizeText(reader.Raw("HayvanNo"));
            if (reference is null || VaccineSpeciesOf(reader.Raw("AsiAdi")) is not { } vaccineSpecies)
                continue;

            if (_petChoices.TryGetValue(reference, out var choice))
            {
                if (choice.PetNo is null)
                    continue;
                reference = choice.PetNo;
            }

            reference = _mergedPets.GetValueOrDefault(reference) ?? reference;
            if (!species.TryGetValue(reference, out var set))
                species[reference] = set = [];
            set.Add(vaccineSpecies);
        }

        return species.ToDictionary(kv => kv.Key, kv => kv.Value.Count == 1 ? kv.Value.First() : (Guid?)null, StringComparer.Ordinal);
    }

    /// <summary>
    /// Aşının türü: adında geçen tür (<c>KÖPEK KARMA 1</c>), yoksa eşlenen tanımın türü; ad türe göre farklı tanıma gidiyorsa (<c>Karma</c>)
    /// ya da türe özgü değilse null (tür tahmin edilmez).
    /// </summary>
    private Guid? VaccineSpeciesOf(string? rawVaccine)
    {
        var named = NamedVaccineSpecies(rawVaccine);
        if (named is not null)
            return named;

        var vaccine = _resolver.ResolveVaccineForUnknownSpecies(rawVaccine, null);
        return vaccine.Kind == ImportValueResolutionKind.Resolved ? _vaccinesById[vaccine.TargetId!.Value].ParentId : null;
    }

    /// <summary>Aşı adında geçen türün katalog kimliği (<see cref="ImportValueResolver.VaccineSpecies"/>); yoksa null.</summary>
    private Guid? NamedVaccineSpecies(string? rawVaccine)
        => ImportValueResolver.VaccineSpecies(rawVaccine) is { } named
           && _resolver.Resolve(ImportValueKind.Species, named) is { Kind: ImportValueResolutionKind.Resolved, TargetId: { } id }
            ? id
            : null;

    private ImportRowResult ProcessVaccination(ImportRowReader reader)
    {
        var issues = new List<ImportIssue>();

        // Dönüştürücünün kaynakta görüp aktarmadığı satır (ör. aynı seride fazladan yapılacak aşı): hiçbir kayıt sessizce düşmesin diye
        // satır olarak gelir ve nedeniyle atlanır (doğrulama ekranında ve atlananlar dosyasında listelenir).
        if (ImportValueParsers.NormalizeText(reader.Raw(ImportCanonicalSchema.VaccinationNotTransferredField)) is { } notTransferred)
        {
            issues.Add(ImportRules.SourceRowNotTransferred.At(ImportCanonicalSchema.VaccinationNotTransferredField, notTransferred));
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues,
                new ImportNormalizedVaccination(null, null, false, null, null, null, null, null, null, null), ImportRowAction.Skip);
        }

        var scheduled = ImportTextFolding.Fold(reader.Raw(ImportCanonicalSchema.VaccinationStatusField))
                        == ImportTextFolding.Fold(ImportCanonicalSchema.ScheduledVaccinationStatus);
        var (pet, petSkip) = ResolvePetLink(reader, issues);

        // Aşı tanımı (hastanın türüne göre; türü bilinmeyen hastada tür süzmeden)
        Guid? definitionId = null;
        string? vaccineName = null;
        var vaccineSkipped = false;
        var speciesUnverified = false;
        var unknownSpecies = pet is not null && IsUnknownSpecies(pet.SpeciesId);
        var rawVaccine = reader.Raw("AsiAdi");
        var vaccine = unknownSpecies
            ? _resolver.ResolveVaccineForUnknownSpecies(rawVaccine, NamedVaccineSpecies(rawVaccine))
            : _resolver.Resolve(ImportValueKind.Vaccine, rawVaccine, pet?.SpeciesId);
        switch (vaccine.Kind)
        {
            case ImportValueResolutionKind.Resolved:
                var entry = _vaccinesById[vaccine.TargetId!.Value];
                if (pet is not null && entry.ParentId is { } vaccineSpecies && vaccineSpecies != pet.SpeciesId)
                {
                    // Türü dosyada açıkça yazılı hastada uyumsuz aşı hatadır; türü bilinmeyen hastada aşı reddedilmez, uyarıyla gelir.
                    if (!unknownSpecies)
                    {
                        issues.Add(ImportRules.VaccineInvalidSpecies.At("AsiAdi", value: rawVaccine));
                        break;
                    }

                    issues.Add(ImportRules.VaccineSpeciesUnverified.At("AsiAdi", value: rawVaccine));
                    speciesUnverified = true;
                }

                definitionId = entry.Id;
                vaccineName = entry.Name;
                break;
            case ImportValueResolutionKind.Skipped:
                vaccineSkipped = true;
                break;
            case ImportValueResolutionKind.Unmapped:
                issues.Add(ImportRules.VaccineUnmapped.At("AsiAdi", value: rawVaccine));
                break;
            default:
                issues.Add(ImportRules.RequiredMissing.At("AsiAdi"));
                break;
        }

        if (scheduled)
            return ProcessScheduledVaccination(reader, issues, pet, petSkip, definitionId, vaccineName, vaccineSkipped, speciesUnverified, rawVaccine);

        // Tarihler
        var rawApplied = reader.Raw("UygulamaTarihi");
        DateOnly? appliedAt = null;
        if (rawApplied is null)
        {
            issues.Add(ImportRules.RequiredMissing.At("UygulamaTarihi"));
        }
        else
        {
            appliedAt = ReadDate(reader, "UygulamaTarihi", issues).Value;
            if (appliedAt is { } applied)
            {
                if (applied > _today)
                {
                    issues.Add(ImportRules.AppliedAtInFuture.At("UygulamaTarihi", value: rawApplied));
                    appliedAt = null;
                }
                else if (applied < ImportValueParsers.MinVaccinationDate)
                {
                    issues.Add(ImportRules.DateOutOfRange.At("UygulamaTarihi", value: rawApplied));
                    appliedAt = null;
                }
                else if (pet?.BirthDate is { } birth && applied < birth)
                {
                    issues.Add(ImportRules.AppliedBeforeBirth.At("UygulamaTarihi", value: rawApplied));
                }
            }
        }

        var rawDue = reader.Raw("SonrakiAsiTarihi");
        var (dueAt, _) = ReadDate(reader, "SonrakiAsiTarihi", issues);
        DateTime? appliedAtUtc = appliedAt is { } a ? OperationDayBounds.NoonUtcForLocalDate(a) : null;
        DateTime? dueAtUtc = null;
        var dueTime = ImportValueParsers.TimeOfDayIn(rawDue);
        if (dueAt is { } due)
        {
            // Saat eki varsa saat korunur (takvimde saatiyle durur); yoksa günün 12:00'si.
            dueAtUtc = dueTime is { } time
                ? OperationDayBounds.FromLocal(due.ToDateTime(time))
                : OperationDayBounds.NoonUtcForLocalDate(due);
            if (due > _today.AddYears(VaccinationDueAtWindow.MaxFutureYears))
            {
                issues.Add(ImportRules.DueTooFarInFuture.At("SonrakiAsiTarihi", value: rawDue));
                dueAtUtc = null;
            }
            else if (appliedAtUtc is not null)
            {
                // Durum/tarih tutarlılığı mevcut kuraldan (Applied dalı); bugün 12:00 "gelecek" sayılmasın diye +1 gün.
                var consistency = VaccinationStatusDateRules.Validate(
                    VaccinationStatus.Applied, appliedAtUtc, dueAtUtc, _input.NowUtc.AddDays(1));
                if (!consistency.IsSuccess)
                {
                    issues.Add(ImportRules.DueNotAfterApplied.At("SonrakiAsiTarihi", value: rawDue));
                    dueAtUtc = null;
                }
            }
        }

        var notes = ReadVaccinationNotes(reader, rawVaccine, vaccineName, issues);

        var normalized = new ImportNormalizedVaccination(
            pet?.Key,
            pet?.Owner.Key,
            pet?.Owner.HasEmail ?? false,
            definitionId,
            vaccineName,
            appliedAt,
            dueAt,
            appliedAtUtc,
            dueAtUtc,
            notes,
            speciesUnverified,
            DueTimeSpecified: dueAtUtc is not null && dueTime is not null);

        if (HasError(issues))
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized);

        // Bilinçli atlama: hasta veya aşı değeri kullanıcı tarafından atlandı.
        if (petSkip is { } skip)
        {
            issues.Add(skip);
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        if (vaccineSkipped)
        {
            issues.Add(ImportRules.ValueSkipped.At("AsiAdi", value: rawVaccine));
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        // Mükerrer aşı: aynı hasta + tanım + uygulama günü + doz numarası dosyada iki kez, ya da kiracıda o gün o tanımla kayıt var.
        // Farklı doz (Lösemi 1 ve Lösemi 2 aynı gün) mükerrer değildir. Kiracıdaki her kayıt dosyanın bir satırını karşılar: o gün
        // tek kaydı olan hastada iki dozdan ilki atlanır, ikincisi gelir (eski aktarmada kaybolan doz güncellemede tamamlanır).
        if (!_fileVaccinations.Add((pet!.Key, definitionId!.Value, appliedAt!.Value, ImportValueResolver.VaccineDoseNumber(rawVaccine))))
            return Duplicate();

        var sameDayInDb = 0;
        if (pet.PetId is { } petId)
        {
            var dbKey = (petId, definitionId.Value, appliedAt.Value);
            sameDayInDb = _dbVaccinations.GetValueOrDefault(dbKey);
            var matched = _dbVaccinationsMatched.GetValueOrDefault(dbKey);
            if (matched < sameDayInDb)
            {
                _dbVaccinationsMatched[dbKey] = matched + 1;
                return Duplicate();
            }
        }

        return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized with { SameDayInVetinity = sameDayInDb }, ImportRowAction.Create);

        ImportRowResult Duplicate()
        {
            issues.Add(ImportRules.DuplicateVaccination.At());
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }
    }

    /// <summary>
    /// Planlı aşı (<c>Durum = Planlı</c>, yalnız dönüştürücüler): eski programda yapılmamış aşı; tarihi <c>SonrakiAsiTarihi</c>. Geçmişteyse
    /// gecikmiş planlı aşı olur (<c>Imports.ScheduledVaccinationOverdue</c>). Kiracıda aynı aşı o gün ya da sonra yapılmışsa veya aynı güne
    /// planlıysa plan aktarılmaz (<c>Imports.PlannedVaccineCovered</c>); dosyada aynı hasta + tanım + günde ikinci plan mükerrerdir.
    /// </summary>
    private ImportRowResult ProcessScheduledVaccination(
        ImportRowReader reader,
        List<ImportIssue> issues,
        PetRef? pet,
        ImportIssue? petSkip,
        Guid? definitionId,
        string? vaccineName,
        bool vaccineSkipped,
        bool speciesUnverified,
        string? rawVaccine)
    {
        var rawDue = reader.Raw("SonrakiAsiTarihi");
        var (dueAt, _) = ReadDate(reader, "SonrakiAsiTarihi", issues);
        if (rawDue is null)
        {
            issues.Add(ImportRules.RequiredMissing.At("SonrakiAsiTarihi", "Planlı aşının tarihi boş."));
        }
        else if (dueAt is { } planned
                 && (planned < ImportValueParsers.MinVaccinationDate || planned > _today.AddYears(VaccinationDueAtWindow.MaxFutureYears)))
        {
            issues.Add(ImportRules.DateOutOfRange.At("SonrakiAsiTarihi", value: rawDue));
            dueAt = null;
        }

        if (dueAt < _today)
            issues.Add(ImportRules.ScheduledVaccinationOverdue.At("SonrakiAsiTarihi", value: rawDue));

        var dueTime = ImportValueParsers.TimeOfDayIn(rawDue);
        DateTime? dueAtUtc = dueAt is not { } due
            ? null
            : dueTime is { } time ? OperationDayBounds.FromLocal(due.ToDateTime(time)) : OperationDayBounds.NoonUtcForLocalDate(due);

        var normalized = new ImportNormalizedVaccination(
            pet?.Key,
            pet?.Owner.Key,
            pet?.Owner.HasEmail ?? false,
            definitionId,
            vaccineName,
            AppliedAt: null,
            dueAt,
            AppliedAtUtc: null,
            dueAtUtc,
            ReadVaccinationNotes(reader, rawVaccine, vaccineName, issues),
            speciesUnverified,
            DueTimeSpecified: dueAtUtc is not null && dueTime is not null,
            Scheduled: true);

        if (HasError(issues))
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized);

        if (petSkip is { } skip)
        {
            issues.Add(skip);
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        if (vaccineSkipped)
        {
            issues.Add(ImportRules.ValueSkipped.At("AsiAdi", value: rawVaccine));
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        if (!_filePlannedVaccinations.Add((pet!.Key, definitionId!.Value, dueAt!.Value)))
        {
            issues.Add(ImportRules.DuplicateVaccination.At());
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        if (pet.PetId is { } petId && IsPlanCoveredInDb(petId, definitionId.Value, dueAt.Value))
        {
            issues.Add(ImportRules.PlannedVaccineCovered.At());
            return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Skip);
        }

        return Finish(ImportTable.Vaccinations, reader.RowNumber, issues, normalized, ImportRowAction.Create);
    }

    /// <summary>Plan kiracıda karşılanmış: aynı tanım plan günü ya da sonra uygulanmış veya aynı güne planlı (kural tek yer, uygulama da kullanır).</summary>
    internal static bool IsPlanCovered(IEnumerable<(DateOnly Day, bool Scheduled)> existing, DateOnly planned)
        => existing.Any(v => v.Scheduled ? v.Day == planned : v.Day >= planned);

    private bool IsPlanCoveredInDb(Guid petId, Guid definitionId, DateOnly planned)
        => _dbVaccinationDays.TryGetValue((petId, definitionId), out var days) && IsPlanCovered(days, planned);

    /// <summary>
    /// Aşı notu: dosyadaki ad katalog adından farklıysa <c>Eski programdaki ad: …</c> (doz numarası ve ürün adı korunur: <c>Lösemi 2 Aşısı</c>,
    /// <c>ic-dis multi</c>), sonra Seri / Uygulayan / Not (aşı varlığında ayrı alan yok).
    /// </summary>
    private static string? ReadVaccinationNotes(ImportRowReader reader, string? rawVaccine, string? vaccineName, List<ImportIssue> issues)
    {
        var sourceName = ImportValueParsers.NormalizeText(rawVaccine);
        var notes = BuildNotes(
            sourceName is not null && vaccineName is not null && ImportTextFolding.Fold(sourceName) != ImportTextFolding.Fold(vaccineName)
                ? sourceName
                : null,
            reader.Raw("Seri"), reader.Raw("Uygulayan"), reader.Raw("Not"));
        if (notes is { Length: > MaxVaccinationNotesLength })
            issues.Add(ImportRules.FieldTooLong.At("Not", $"Not (seri/uygulayan ile birlikte) en fazla {MaxVaccinationNotesLength} karakter olabilir."));
        return notes;
    }

    /// <summary>
    /// Hastaya bağlanan satırın (aşı, klinik geçmiş, randevu) hayvanını çözer: <c>HayvanNo</c> doluysa dosyadaki hasta; yoksa sahip + hayvan adı + tür ile
    /// dosyadaki sonra sahibin kiracıdaki hastaları.
    /// </summary>
    private (PetRef? Pet, ImportIssue? Skip) ResolvePetLink(ImportRowReader reader, List<ImportIssue> issues)
    {
        var reference = ImportValueParsers.NormalizeText(reader.Raw("HayvanNo"));
        if (reference is not null && PetReferenceUsable)
        {
            // Kullanıcının belirsiz grup seçimi (bölüm 13.4): seçilen hasta ya da "atla"; tek hasta sayılanlar hedefe yönlenir.
            if (_petChoices.TryGetValue(reference, out var choice))
            {
                if (choice.PetNo is null)
                    return (null, ImportRules.AmbiguousPetSkipped.At("HayvanNo", value: reference));
                reference = choice.PetNo;
            }

            reference = _mergedPets.GetValueOrDefault(reference) ?? reference;

            if (!_petByRef.TryGetValue(reference, out var node))
            {
                issues.Add(ImportRules.PetNotFound.At("HayvanNo", reference.StartsWith(ImportRules.AmbiguousPetReferencePrefix, StringComparison.Ordinal)
                    ? $"Aynı sahipte aynı adlı birden çok hasta var (E-vet {reference[ImportRules.AmbiguousPetReferencePrefix.Length..]}); kaydın hangisine ait olduğu ayırt edilemedi."
                    : $"'{reference}' numaralı hasta dosyada bulunamadı.", reference));
                return (null, null);
            }

            if (node.SkippedByUser)
                return (null, ImportRules.ParentSkipped.At());

            if (node.Ref is null)
            {
                issues.Add(ImportRules.PetRowInvalid.At("HayvanNo", $"Hasta aktarılmadı: {node.Reason} (Hastalar satır {node.Row})", reference));
                return (null, null);
            }

            return (node.Ref, null);
        }

        var owner = FindOwnerByNameAndPhone(reader, issues, ImportRules.PetNotFound);
        if (owner is null)
            return (null, null);

        var petName = ImportValueParsers.NormalizeText(reader.Raw("HayvanAdi"));
        if (petName is null)
        {
            issues.Add(ImportRules.PetNotFound.At("HayvanAdi", "Hasta adı boş; hasta bulunamadı."));
            return (null, null);
        }

        var rawSpecies = reader.Raw("Tur");
        if (rawSpecies is null)
            return (FindPetWithoutSpecies(owner, PetNameKey(petName), petName, issues), null);

        var species = _resolver.Resolve(ImportValueKind.Species, rawSpecies);
        if (species.Kind == ImportValueResolutionKind.Skipped)
            return (null, ImportRules.ParentSkipped.At());

        if (species.Kind != ImportValueResolutionKind.Resolved)
        {
            issues.Add(species.Kind == ImportValueResolutionKind.Unmapped
                ? ImportRules.SpeciesUnmapped.At("Tur", value: rawSpecies)
                : ImportRules.PetNotFound.At("Tur", "Hayvan türü boş; hasta bulunamadı."));
            return (null, null);
        }

        var speciesId = species.TargetId!.Value;
        var nameKey = PetNameKey(petName);
        if (_petByIdentity.TryGetValue((owner.Key, nameKey, speciesId), out var filePet))
            return (filePet.Ref, null);

        if (owner.ClientId is { } clientId && _dbPetByIdentity.TryGetValue((clientId, nameKey, speciesId), out var dbPet))
            return (new PetRef($"db:{dbPet.Id}", dbPet.Id, dbPet.SpeciesId, dbPet.BirthDate, owner), null);

        issues.Add(ImportRules.PetNotFound.At("HayvanAdi", "Hasta dosyada veya sahibinin kayıtlı hastaları arasında bulunamadı.", petName));
        return (null, null);
    }

    /// <summary>
    /// Tür boşsa sahibin aynı adlı <b>tek</b> hastası (dosyada, yoksa kiracıda) bağlanır; aynı adlı birden çok hasta (farklı tür)
    /// belirsizdir (<c>PetNotFound</c>). Dosyada bilinçli atlanan hasta aranmaz.
    /// </summary>
    private PetRef? FindPetWithoutSpecies(OwnerRef owner, string nameKey, string petName, List<ImportIssue> issues)
    {
        var filePets = _petsByOwnerName.GetValueOrDefault((owner.Key, nameKey))?.Where(n => n.Ref is not null).ToList() ?? [];
        if (filePets.Count == 1)
            return filePets[0].Ref;

        if (filePets.Count == 0 && owner.ClientId is { } clientId
            && _dbPetsByOwnerName.TryGetValue((clientId, nameKey), out var dbPets) && dbPets.Count == 1)
        {
            var dbPet = dbPets[0];
            return new PetRef($"db:{dbPet.Id}", dbPet.Id, dbPet.SpeciesId, dbPet.BirthDate, owner);
        }

        issues.Add(ImportRules.PetNotFound.At(
            "HayvanAdi",
            filePets.Count > 1 || _dbPetsByOwnerName.GetValueOrDefault((owner.ClientId ?? Guid.Empty, nameKey))?.Count > 1
                ? "Tür olmadığı için hasta ayırt edilemedi (sahibin aynı adlı birden fazla hastası var)."
                : "Hasta dosyada veya sahibinin kayıtlı hastaları arasında bulunamadı.",
            petName));
        return null;
    }

    /// <summary><c>Eski programdaki ad: …; Seri: …; Uygulayan: …; &lt;Not&gt;</c> (dolu olanlar); hepsi boşsa null.</summary>
    private static string? BuildNotes(string? sourceName, string? serial, string? administeredBy, string? note)
    {
        var parts = new List<string>();
        if (sourceName is not null)
            parts.Add($"Eski programdaki ad: {sourceName}");
        if (serial is not null)
            parts.Add($"Seri: {serial}");
        if (administeredBy is not null)
            parts.Add($"Uygulayan: {administeredBy}");
        if (note is not null)
            parts.Add(note);

        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}
