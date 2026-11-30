using System.Globalization;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Pets;

namespace Backend.Veteriner.Application.Imports.Validation;

public sealed partial class ImportValidationEngine
{
    private const int MaxPetNameLength = 200;
    private const int MaxBreedTextLength = 150;
    private const int MaxPassportLength = 50;
    private const int MaxPetNotesLength = 2000;
    private const int MaxBirthDateAgeYears = 40;

    /// <summary>Hayvan bağlantı noktası: dosyada yeni/eşleşen (<c>file:satır</c>) veya mevcut kayıt (<c>db:id</c>).</summary>
    private sealed record PetRef(string Key, Guid? PetId, Guid SpeciesId, DateOnly? BirthDate, OwnerRef Owner);

    private sealed class PetNode
    {
        public PetNode(int row) => Row = row;

        public int Row { get; }
        public ImportRowValidationStatus Status { get; set; }

        /// <summary>Aşıların bağlanacağı hayvan; hatalı veya bilinçli atlanan satırda null.</summary>
        public PetRef? Ref { get; set; }

        /// <summary>Tür bilinçli atlandı (<c>targetId = null</c>); bağlı aşılar da atlanır.</summary>
        public bool SkippedByUser { get; set; }

        /// <summary>Satır hatalıysa ilk hatanın mesajı (bağlı satırlarda asıl neden olarak gösterilir).</summary>
        public string? Reason { get; set; }
    }

    private readonly Dictionary<string, PetNode> _petByRef = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string OwnerKey, string Name, Guid SpeciesId), PetNode> _petByIdentity = new();
    private readonly Dictionary<string, (string PetKey, int Row)> _fileChips = new(StringComparer.Ordinal);

    /// <summary>Sahip + ad → dosyadaki hastalar (türsüz bağlantı için; türleri farklı aynı adlı hastalar belirsizdir).</summary>
    private readonly Dictionary<(string OwnerKey, string Name), List<PetNode>> _petsByOwnerName = new();

    /// <summary>MusteriNo bağlantısı yalnız müşteri tablosu varsa ve orada MusteriNo eşlenmişse geçerlidir.</summary>
    private bool CustomerReferenceUsable
        => _input.Tables.TryGetValue(ImportTable.Customers, out var rows) && rows.Count > 0
           && _input.Mapping.ColumnsOf(ImportTable.Customers).ContainsKey("MusteriNo");

    private ImportRowResult ProcessPet(ImportRowReader reader)
    {
        var issues = new List<ImportIssue>();
        var node = new PetNode(reader.RowNumber);

        var reference = ImportValueParsers.NormalizeText(reader.Raw("HayvanNo"));
        var name = ImportValueParsers.NormalizeText(reader.Raw("HayvanAdi"));
        if (name is null)
            issues.Add(ImportRules.RequiredMissing.At("HayvanAdi"));
        else if (name.Length > MaxPetNameLength)
            issues.Add(ImportRules.FieldTooLong.At("HayvanAdi", $"Hasta adı en fazla {MaxPetNameLength} karakter olabilir."));

        var owner = ResolveOwnerLink(reader, issues);

        // Tür
        Guid? speciesId = null;
        var speciesSkipped = false;
        var rawSpecies = reader.Raw("Tur");
        var species = _resolver.Resolve(ImportValueKind.Species, rawSpecies);
        switch (species.Kind)
        {
            case ImportValueResolutionKind.Resolved:
                speciesId = species.TargetId;
                break;
            case ImportValueResolutionKind.Skipped:
                speciesSkipped = true;
                break;
            case ImportValueResolutionKind.Unmapped:
                issues.Add(ImportRules.SpeciesUnmapped.At("Tur", value: rawSpecies));
                break;
            default:
                issues.Add(ImportRules.RequiredMissing.At("Tur"));
                break;
        }

        // Türü bilinmeyen hasta (dosyada boş ya da "Diğer"): aşılarının türe özgü olanları hep aynı türü gösteriyorsa o türle gelir.
        if ((species.Kind == ImportValueResolutionKind.Empty || speciesId is { } known && IsUnknownSpecies(known))
            && SpeciesFromVaccines(reference) is { } inferred)
        {
            issues.RemoveAll(i => i.Code == ImportRules.RequiredMissing.Code && i.Field == "Tur");
            speciesId = inferred;
            var inferredName = _input.Catalogs.Species.First(s => s.Id == inferred).Name;
            issues.Add(ImportRules.SpeciesFromVaccines.At("Tur",
                $"Türü dosyada yok ({rawSpecies ?? "boş"}); aşılarının hepsi {inferredName} aşısı olduğu için {inferredName} olarak aktarılacak.",
                rawSpecies));
        }

        // Irk (türe bağlı; eşlenmezse serbest metin)
        Guid? breedId = null;
        string? breedText = null;
        string? breedNote = null;
        if (reader.Raw("Irk") is { } rawBreed)
        {
            var breed = speciesId is null
                ? ImportValueResolution.Unmapped
                : _resolver.Resolve(ImportValueKind.Breed, rawBreed, speciesId);
            if (breed.Kind == ImportValueResolutionKind.Resolved
                && _breedsById.TryGetValue(breed.TargetId!.Value, out var entry) && entry.ParentId == speciesId)
            {
                breedId = breed.TargetId;
                // Katalog ırkına inen özgün ad (Tekir, Sarman → Ev Kedisi (Kısa Tüylü); desen bilgisi) notta kalır (K-37).
                if (!ImportTextFolding.Fold(entry.Name).Contains(ImportTextFolding.Fold(rawBreed), StringComparison.Ordinal))
                    breedNote = $"Dosyadaki ırk: {rawBreed.Trim()}";
            }
            else
            {
                // Eşlenemeyen ya da türe uymayan ırk hastayı düşürmez: metin olarak aktarılır.
                breedText = rawBreed;
                issues.Add(breed.Kind == ImportValueResolutionKind.Resolved
                    ? ImportRules.BreedSpeciesMismatch.At("Irk", value: rawBreed)
                    : ImportRules.BreedFreeText.At("Irk", value: rawBreed));
                if (breedText.Length > MaxBreedTextLength)
                    issues.Add(ImportRules.FieldTooLong.At("Irk", $"Irk en fazla {MaxBreedTextLength} karakter olabilir."));
            }
        }

        // Cinsiyet, kısır
        // Alınmayan alan değeri kaybolmaz: hastanın notuna "Dosyadaki …: değer (neden, alınmadı)" satırı yazılır.
        var dropped = new List<string>();

        var rawGender = reader.Raw("Cinsiyet");
        var (gender, genderRecognized) = ImportValueParsers.ParseGender(rawGender);
        if (!genderRecognized)
            issues.Add(Dropped(ImportRules.GenderUnrecognized, "Cinsiyet", "cinsiyet", rawGender, "tanınmadı", dropped));

        var rawNeutered = reader.Raw("Kisir");
        var (neutered, neuteredRecognized) = ImportValueParsers.ParseNeutered(rawNeutered);
        if (!neuteredRecognized)
            issues.Add(Dropped(ImportRules.NeuteredUnrecognized, "Kisir", "kısırlık", rawNeutered, "tanınmadı", dropped));

        // Doğum tarihi: okunamayan tarih hastayı düşürmez (bağlı geçmişi de düşerdi); hasta doğum tarihsiz aktarılır.
        var birthIssues = new List<ImportIssue>();
        var (birthDate, _) = ReadDate(reader, "DogumTarihi", birthIssues);
        foreach (var issue in birthIssues)
        {
            issues.Add(issue.Severity == ImportIssueSeverity.Error
                ? Dropped(ImportRules.BirthDateIgnored, "DogumTarihi", "doğum tarihi", issue.Value, "okunamadı", dropped, $"{issue.Message} Hasta doğum tarihsiz aktarılacak")
                : issue);
        }

        if (birthDate is { } birth)
        {
            if (birth > _today)
            {
                issues.Add(Dropped(ImportRules.BirthDateInFuture, "DogumTarihi", "doğum tarihi",
                    birth.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), "gelecek tarih", dropped));
                birthDate = null;
            }
            else if (birth < _today.AddYears(-MaxBirthDateAgeYears))
            {
                issues.Add(ImportRules.BirthDateImplausible.At("DogumTarihi", value: reader.Raw("DogumTarihi")));
            }
        }

        // Mikroçip biçimi (çakışma kimlik çözüldükten sonra); okunamayan numara hastayı düşürmez, notuna yazılır.
        var rawChip = reader.Raw("Mikrocip");
        var chip = ImportValueParsers.ParseMicrochip(rawChip);
        switch (chip.Problem)
        {
            case ImportMicrochipProblem.ScientificNotation:
                issues.Add(Dropped(ImportRules.MicrochipScientificNotation, "Mikrocip", "mikroçip", rawChip, "bilimsel gösterim", dropped));
                break;
            case ImportMicrochipProblem.Invalid:
                issues.Add(Dropped(ImportRules.MicrochipInvalid, "Mikrocip", "mikroçip", rawChip, "okunamadı", dropped));
                break;
            default:
                if (chip.Value is { Length: not ImportValueParsers.StandardMicrochipLength })
                    issues.Add(ImportRules.MicrochipLength.At("Mikrocip", value: rawChip));
                break;
        }

        // Renk (katalogda yoksa not)
        Guid? colorId = null;
        Guid? patternId = null;
        string? colorNote = null;
        if (reader.Raw("Renk") is { } rawColor)
        {
            var color = _resolver.Resolve(ImportValueKind.Color, rawColor);
            if (color.Kind == ImportValueResolutionKind.Resolved)
            {
                // Desen satırına eşlenen değer (ör. "Tekir") hastanın desen alanına yazılır.
                if (_resolver.IsPattern(color.TargetId!.Value))
                    patternId = color.TargetId;
                else
                    colorId = color.TargetId;
            }
            else
            {
                colorNote = $"Renk: {rawColor}";
                issues.Add(ImportRules.ColorFreeText.At("Renk", value: rawColor));
            }
        }

        // Ağırlık
        var rawWeight = reader.Raw("Agirlik");
        var (weight, weightValid) = ImportValueParsers.ParseWeight(rawWeight);
        if (!weightValid)
            issues.Add(Dropped(ImportRules.WeightInvalid, "Agirlik", "ağırlık", rawWeight, "geçersiz", dropped));

        var passport = reader.Raw("KarneNo");
        if (passport is { Length: > MaxPassportLength })
            issues.Add(ImportRules.FieldTooLong.At("KarneNo", $"Karne numarası en fazla {MaxPassportLength} karakter olabilir."));

        // Alerji: hasta uyarısı (bayrak + kısa not); uyarı notuna sığmayan metin hasta notuna da yazılır.
        string? alertNote = null;
        string? allergyNote = null;
        if (ImportValueParsers.NormalizeText(reader.Raw("Alerji")) is { } allergy)
        {
            alertNote = allergy.Length <= Pet.MaxAlertNoteLength ? allergy : "Alerji ayrıntısı hasta notunda.";
            allergyNote = allergy.Length <= Pet.MaxAlertNoteLength ? null : $"Alerji: {allergy}";
        }

        var (deceased, deceasedOn) = ReadPetStatus(reader, birthDate, issues, dropped);

        var notes = string.Join('\n', new[] { colorNote, breedNote }.Concat(dropped).Concat([allergyNote, reader.Raw("Not")]).Where(s => s is not null));
        if (notes.Length > MaxPetNotesLength)
            issues.Add(ImportRules.FieldTooLong.At("Not", $"Not (renk satırıyla birlikte) en fazla {MaxPetNotesLength} karakter olabilir."));

        // Kayıt anahtarı: tekrarlanan numara
        if (reference is not null)
        {
            if (_petByRef.TryGetValue(reference, out var first))
            {
                issues.Add(ImportRules.DuplicateReference.At(
                    "HayvanNo", $"Bu hasta numarası {first.Row}. satırda da kullanılmış.", reference));
            }
            else
            {
                _petByRef[reference] = node;
            }
        }

        var normalized = new ImportNormalizedPet(
            owner?.Key, reference, name, speciesId, breedId, breedText, gender, birthDate, neutered,
            chip.Value, colorId, weight, passport, notes.Length == 0 ? null : notes, alertNote, deceased, deceasedOn, patternId);

        // Kullanıcı bu hastayı aynı adlı öbür hastayla tek hasta saydı (bölüm 13.4): ayrı aktarılmaz; bağlı satırlar hedefe yönlenir.
        if (reference is not null && _mergedPets.TryGetValue(reference, out var mergedInto))
        {
            issues.Clear();
            issues.Add(ImportRules.PetMergedByChoice.At("HayvanNo", value: mergedInto));
            return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Skip));
        }

        // Sahipsiz hasta: eski programda müşteri kartı silinmiş (sahip adı boş ya da "."). Bağlı aşı / klinik geçmiş / randevusu yoksa
        // aktarılacak bilgi yoktur: hata değil, bilerek atlanır. Geçmişi varsa sahip hatası kalır (kayıt kaybı görünür kalsın).
        if (owner is null && IsOwnerless(reader) && (reference is null || !HasLinkedRecords(reference)))
        {
            issues.RemoveAll(i => i.Code == ImportRules.OwnerNotFound.Code || i.Code == ImportRules.OwnerRowInvalid.Code);
            if (!HasError(issues))
            {
                issues.Add(ImportRules.OwnerlessPetSkipped.At());
                return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Skip));
            }
        }

        if (HasError(issues) || owner is null)
            return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized));

        // Tür bilinçli atlandı: satır ve bağlı aşılar atlanır.
        if (speciesSkipped)
        {
            issues.Add(ImportRules.ValueSkipped.At("Tur", value: rawSpecies));
            node.SkippedByUser = true;
            return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Skip));
        }

        var nameKey = PetNameKey(name!);
        var identity = (owner.Key, nameKey, speciesId!.Value);

        // Dosya içi mükerrer (aynı sahip + ad + tür): ilk görülen kazanır.
        if (_petByIdentity.TryGetValue(identity, out var canonical))
        {
            node.Ref = canonical.Ref;
            issues.Add(ImportRules.DuplicateInFile.At(null, $"Aynı hasta {canonical.Row}. satırda da var; bu satır atlanacak."));
            return Complete(node, Finish(
                ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Skip, mergedIntoRow: canonical.Row));
        }

        // Kiracıda mevcut hayvan: önce kaynak kimliği (ADR-051; adı, türü ya da sahibi değişmiş olabilir; mevcut bilgi ezilmez), sonra
        // aynı müşteri + küçük harf ad + tür.
        var bySource = reference is not null && _input.Existing.PetLinks.TryGetValue(reference, out var linkedId)
            ? _dbPetsById.GetValueOrDefault(linkedId)
            : null;
        var existing = bySource;
        if (existing is null && owner.ClientId is { } clientId)
            _dbPetByIdentity.TryGetValue((clientId, nameKey, speciesId.Value), out existing);

        // Mikroçip çakışması (K10): başka hayvanda dosyada veya kiracıda.
        var petKey = existing is not null ? $"db:{existing.Id}" : $"file:{reader.RowNumber}";
        if (chip.Value is { } chipValue)
        {
            var conflict = FindChipConflict(chipValue, petKey, existing?.Id);
            if (conflict is not null)
            {
                issues.Add(ImportRules.MicrochipConflict.At("Mikrocip", conflict, rawChip));
                return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized));
            }

            _fileChips[chipValue] = (petKey, reader.RowNumber);
        }

        node.Ref = new PetRef(petKey, existing?.Id, speciesId.Value, birthDate ?? existing?.BirthDate, owner);
        _petByIdentity[identity] = node;
        if (!_petsByOwnerName.TryGetValue((owner.Key, nameKey), out var sameName))
            _petsByOwnerName[(owner.Key, nameKey)] = sameName = [];
        sameName.Add(node);

        if (existing is not null)
        {
            issues.Add(bySource is not null ? ImportRules.MatchedBySourceId.At("HayvanNo", value: reference) : ImportRules.MatchedExisting.At());
            return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Match, existing.Id));
        }

        return Complete(node, Finish(ImportTable.Pets, reader.RowNumber, issues, normalized, ImportRowAction.Create));
    }

    /// <summary>
    /// Durum: boş/Aktif → aktif; Vefat/Ölü → vefat (tarih isteğe bağlı, gelecekte veya doğumdan önce olamaz: uyarı, tarihsiz);
    /// tanınmayan → uyarı, aktif. Vefat kuralı <c>Pet.SetStatus</c>'tadır; uygulama onu çağırır.
    /// </summary>
    private (bool Deceased, DateOnly? DeceasedOn) ReadPetStatus(
        ImportRowReader reader, DateOnly? birthDate, List<ImportIssue> issues, List<string> dropped)
    {
        var raw = reader.Raw("Durum");
        switch (ImportTextFolding.Fold(raw))
        {
            case "" or "aktif" or "active":
                return (false, null);
            case "vefat" or "olu" or "oldu" or "deceased" or "exitus":
                break;
            default:
                issues.Add(Dropped(ImportRules.StatusUnrecognized, "Durum", "durum", raw, "tanınmadı", dropped));
                return (false, null);
        }

        var rawDate = reader.Raw("VefatTarihi");
        if (rawDate is null)
            return (true, null);

        var date = ImportValueParsers.ParseDate(rawDate).Value;
        if (date is { } value && value <= _today && (birthDate is null || value >= birthDate))
            return (true, value);

        issues.Add(Dropped(ImportRules.DeceasedDateIgnored, "VefatTarihi", "vefat tarihi", rawDate, "geçersiz", dropped));
        return (true, null);
    }

    /// <summary>
    /// Alınmayan alan değeri (B3, 2026-11-14): sorun mesajı değeri söyler, hastanın (klinik geçmişte kaydın) notuna <c>Dosyadaki &lt;alan&gt;: &lt;değer&gt;
    /// (&lt;neden&gt;, alınmadı)</c> satırı eklenir; eski programdaki bilgi kaybolmaz.
    /// </summary>
    private static ImportIssue Dropped(
        ImportRule rule, string field, string label, string? value, string reason, List<string> dropped, string? message = null,
        string noteOf = "hastanın")
    {
        dropped.Add($"Dosyadaki {label}: {value} ({reason}, alınmadı)");
        return rule.At(field, $"{(message ?? rule.Message).TrimEnd('.')}. Dosyadaki değer ({value}) {noteOf} notuna yazılacak.", value);
    }

    /// <summary>Satırın sahip adı harf/rakam taşımıyor ya da tek karakter (E-vet'te silinmiş müşteri kartı: ".").</summary>
    private static bool IsOwnerless(ImportRowReader reader)
        => reader.Raw("SahipAdSoyad") is { } ownerName && ImportTextFolding.Fold(ownerName).Length < 2;

    private HashSet<string>? _petRefsWithRecords;

    /// <summary>Aşı, klinik geçmiş ya da randevu satırı bu hasta numarasına bağlanıyor mu.</summary>
    private bool HasLinkedRecords(string reference)
    {
        _petRefsWithRecords ??= new[] { ImportTable.Vaccinations, ImportTable.ClinicalRecords, ImportTable.Appointments }
            .Where(_input.Tables.ContainsKey)
            .SelectMany(t => _input.Tables[t].Select(row => new ImportRowReader(_input.Mapping.ColumnsOf(t), row).Raw("HayvanNo")))
            .Select(ImportValueParsers.NormalizeText)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _petRefsWithRecords.Contains(reference);
    }

    private static ImportRowResult Complete(PetNode node, ImportRowResult result)
    {
        node.Status = result.Status;
        if (result.Status == ImportRowValidationStatus.Error)
        {
            node.Ref = null;
            node.Reason = FirstError(result);
        }

        return result;
    }

    /// <summary>Çakışma varsa kullanıcıya gösterilecek açıklama, yoksa null.</summary>
    private string? FindChipConflict(string chip, string petKey, Guid? matchedPetId)
    {
        if (_fileChips.TryGetValue(chip, out var seen) && seen.PetKey != petKey)
            return $"Aynı mikroçip {seen.Row}. satırdaki başka bir hastada da var.";

        if (_dbPetsByChip.TryGetValue(chip, out var dbPets) && dbPets.Any(p => p.Id != matchedPetId))
            return "Aynı mikroçip kayıtlı başka bir hastada var.";

        return null;
    }

    /// <summary>
    /// Müşteriye bağlanan satırın (hasta, hesap hareketi) sahibini çözer (bölüm 6.4 bağlantı çözümü). Çözülemezse nedeni <paramref name="issues"/>'a ekler.
    /// </summary>
    private OwnerRef? ResolveOwnerLink(ImportRowReader reader, List<ImportIssue> issues)
    {
        var reference = ImportValueParsers.NormalizeText(reader.Raw("MusteriNo"));
        if (reference is not null && CustomerReferenceUsable)
        {
            if (!_customerByRef.TryGetValue(reference, out var node))
            {
                issues.Add(ImportRules.OwnerNotFound.At(
                    "MusteriNo", $"'{reference}' numaralı müşteri dosyada bulunamadı.", reference));
                return null;
            }

            if (node.Owner is null)
            {
                issues.Add(ImportRules.OwnerRowInvalid.At("MusteriNo", $"Müşteri aktarılmadı: {node.Reason} (Müşteriler satır {node.Row})", reference));
                return null;
            }

            return node.Owner;
        }

        return FindOwnerByNameAndPhone(reader, issues, ImportRules.OwnerNotFound);
    }

    /// <summary>
    /// Sahibi <c>SahipAdSoyad + SahipTelefon</c> ile çözer: telefon geçerliyse dosyadaki sonra kiracıdaki müşteri
    /// (ad + telefon); telefon boş/geçersizse dosyadaki aynı adlı <b>tek</b> müşteri.
    /// </summary>
    private OwnerRef? FindOwnerByNameAndPhone(ImportRowReader reader, List<ImportIssue> issues, ImportRule notFound)
    {
        var fullName = ImportValueParsers.NormalizeText(reader.Raw("SahipAdSoyad"));
        if (fullName is null)
        {
            issues.Add(notFound.At("SahipAdSoyad", "Sahip adı boş; sahip bulunamadı."));
            return null;
        }

        var rawPhone = reader.Raw("SahipTelefon");
        var (phone, phoneInvalid) = ImportValueParsers.ParsePhone(rawPhone);
        if (phoneInvalid)
            issues.Add(ImportRules.PhoneInvalid.At("SahipTelefon", value: rawPhone));

        var nameKey = NameKey(fullName);
        if (phone is not null)
        {
            if (_customerByNamePhone.TryGetValue((nameKey, phone), out var node) && node.Owner is { } fileOwner)
                return fileOwner;

            if (_dbClientByNamePhone.TryGetValue((nameKey, phone), out var existing))
                return new OwnerRef($"db:{existing.Id}", existing.Id, existing.Email is not null);

            issues.Add(notFound.At("SahipAdSoyad", "Sahip dosyada veya kayıtlı müşterilerde bulunamadı.", fullName));
            return null;
        }

        if (_customerByName.TryGetValue(nameKey, out var sameName))
        {
            var owners = sameName.Where(n => n.Owner is not null).Select(n => n.Owner!).DistinctBy(o => o.Key).ToList();
            if (owners.Count == 1)
                return owners[0];

            issues.Add(notFound.At("SahipAdSoyad", "Telefon olmadığı için sahip ayırt edilemedi (aynı adlı birden fazla müşteri var).", fullName));
            return null;
        }

        issues.Add(notFound.At("SahipAdSoyad", "Sahip dosyadaki müşteriler arasında bulunamadı (telefon yok/geçersiz).", fullName));
        return null;
    }
}
