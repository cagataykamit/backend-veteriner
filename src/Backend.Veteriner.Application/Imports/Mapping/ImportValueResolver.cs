using System.Text.RegularExpressions;

namespace Backend.Veteriner.Application.Imports.Mapping;

/// <summary>
/// Katalog kaydı. <see cref="ParentId"/>: ırk için tür, aşı tanımı için tür (null: her tür), diğerlerinde boş.
/// </summary>
public sealed record ImportCatalogEntry(Guid Id, string Name, string? Code, Guid? ParentId);

/// <summary>Eşleme anında kiracıya görünür, <b>aktif</b> katalog kayıtları.</summary>
public sealed record ImportCatalogs(
    IReadOnlyList<ImportCatalogEntry> Species,
    IReadOnlyList<ImportCatalogEntry> Breeds,
    IReadOnlyList<ImportCatalogEntry> Colors,
    IReadOnlyList<ImportCatalogEntry> Vaccines,
    IReadOnlySet<Guid>? PatternIds = null)
{
    public IReadOnlyList<ImportCatalogEntry> Of(ImportValueKind kind) => kind switch
    {
        ImportValueKind.Species => Species,
        ImportValueKind.Breed => Breeds,
        ImportValueKind.Color => Colors,
        ImportValueKind.Vaccine => Vaccines,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

public enum ImportValueResolutionKind
{
    /// <summary>Katalog kaydına eşlendi.</summary>
    Resolved = 1,

    /// <summary>Kullanıcı bilinçli atladı (<c>targetId = null</c>).</summary>
    Skipped = 2,

    /// <summary>Eşleşme yok veya belirsiz; kullanıcı eşlemeli (yeni tanım oluşturulmaz, ADR-019 K6).</summary>
    Unmapped = 3,

    /// <summary>Kaynak değer boş.</summary>
    Empty = 4,
}

public readonly record struct ImportValueResolution(ImportValueResolutionKind Kind, Guid? TargetId)
{
    public static readonly ImportValueResolution Empty = new(ImportValueResolutionKind.Empty, null);
    public static readonly ImportValueResolution Unmapped = new(ImportValueResolutionKind.Unmapped, null);
    public static readonly ImportValueResolution Skipped = new(ImportValueResolutionKind.Skipped, null);
    public static ImportValueResolution Resolved(Guid id) => new(ImportValueResolutionKind.Resolved, id);
}

/// <summary>
/// Tür/ırk/aşı/renk adlarını katalog kaydına çözer (IMPORT_API_CONTRACT.md §5). Sıra: kullanıcı eşlemesi →
/// katalog ad/kod (katlanmış) → yerleşik takma ad → eşlenmemiş. Hiçbir zaman katalog kaydı oluşturmaz.
/// </summary>
public sealed class ImportValueResolver
{
    /// <summary>Katalog adlarının dışında kalan yaygın yazımlar (katlanmış anahtar → katlanmış katalog adı).</summary>
    private static readonly Dictionary<ImportValueKind, Dictionary<string, string>> BuiltInAliases = new()
    {
        [ImportValueKind.Species] = new()
        {
            ["dog"] = "kopek",
            ["cat"] = "kedi",
            ["bird"] = "kus",
            ["rabbit"] = "tavsan",
            ["exotic"] = "egzotik",
            ["kobay"] = "kobayginedomuzu",
            ["ginedomuzu"] = "kobayginedomuzu",
            ["gelincik"] = "ferretgelincik",
            ["papagan"] = "kus",
            ["muhabbetkusu"] = "kus",
            ["kanarya"] = "kus",
            // Kolayvet'in sabit tür listesi (K-16): "Kemirgen" → Küçük Kemirgen.
            ["kemirgen"] = "kucukkemirgen",
        },
        // Yazım farkları ve İngilizce adlar; hedef, hastanın türündeki katalog ırkıdır.
        [ImportValueKind.Breed] = new()
        {
            ["scottischfold"] = "scottishfold",
            ["scottishshorthair"] = "scottishstraight",
            ["pomerian"] = "pomeranian",
            ["siamessesiyamkedisi"] = "siyam",
            ["siamese"] = "siyam",
            ["irankedisi"] = "persian",
            ["iran"] = "persian",
            ["almancobankopegi"] = "almancobankopegialmankurdu",
            ["germanshepherd"] = "almancobankopegialmankurdu",
            ["malteseterrier"] = "maltese",
            ["maltesebichon"] = "maltese",
            ["fransizbulldog"] = "frenchbulldog",
            ["ingilizbulldog"] = "englishbulldog",
            ["bulldog"] = "englishbulldog",
            ["pitbull"] = "pitbulltipi",
            ["labrador"] = "labradorretriever",
            ["golden"] = "goldenretriever",
            ["sibiryakurduhusky"] = "sibiryakurdusiberianhusky",
            ["husky"] = "sibiryakurdusiberianhusky",
            ["siberianhusky"] = "sibiryakurdusiberianhusky",
            ["sibiryakurdu"] = "sibiryakurdusiberianhusky",
            ["doberman"] = "dobermann",
            ["dobermanpinscher"] = "dobermann",
            ["drahthaar"] = "almanteltuylupointerdrahthaar",
            ["almanteltuylupointer"] = "almanteltuylupointerdrahthaar",
            ["cocker"] = "ingilizcockerspaniel",
            ["ingilizcocker"] = "ingilizcockerspaniel",
            ["egzoticshorthair"] = "exoticshorthair",
            ["norwegianforest"] = "norwegianforestcat",
            ["norvecormankedisi"] = "norwegianforestcat",
            ["setter"] = "ingilizsetter",
            ["kurzhaar"] = "almankisatuylupointer",
            // Macar tazısı (Magyar agár) ayrı ırktır; yalnız Vizsla adı geçen eski yazım pointer ırkına gider.
            ["vizsla"] = "vizslamacarkisatuylupointer",
            ["macartazisivizsla"] = "vizslamacarkisatuylupointer",
            ["macarvizsla"] = "vizslamacarkisatuylupointer",
            ["belcikakurdu"] = "belcikacobankopegimalinois",
            ["belgianmalinois"] = "belcikacobankopegimalinois",
            ["malinois"] = "belcikacobankopegimalinois",
            ["pekinez"] = "pekingese",
            ["americanstaffordshireterrier"] = "amerikanstaffordshireterrier",
            ["zagarkopegi"] = "zagar",
            ["abyssinian"] = "habesabyssinian",
            ["habes"] = "habesabyssinian",
            ["oriental"] = "orientalshorthair",
            ["britishbluepoint"] = "britishshorthair",
            // Kolayvet: "British Cat" (kedi ırkı olarak yazılmış British Shorthair).
            ["britishcat"] = "britishshorthair",
            ["britishshorthairgoldenny11"] = "britishshorthair",
            ["britishshorthairtortie"] = "britishshorthair",
            ["britishangora"] = "britishlonghair",
            ["domesticshorthair"] = "evkedisikisatuylu",
            ["domesticlonghair"] = "evkedisiuzuntuylu",
            ["amerikancocker"] = "amerikancockerspaniel",
            ["americancocker"] = "amerikancockerspaniel",
            ["rusterrier"] = "russiyahterrier",
            ["blackrussianterrier"] = "russiyahterrier",
            ["bretonyaepanyolu"] = "epagneulbretonbrittany",
            ["epanyolbreton"] = "epagneulbretonbrittany",
            ["epagneulbreton"] = "epagneulbretonbrittany",
            ["brittany"] = "epagneulbretonbrittany",
            ["avustralyacobani"] = "avustralyacobankopegi",
            ["ingilizcobankopegibobtail"] = "eskiingilizcobankopegibobtail",
            ["bobtail"] = "eskiingilizcobankopegibobtail",
            ["papagan"] = "papagandiger",
            ["safkaningilizati"] = "safkaningilizthoroughbred",
            ["ingilizati"] = "safkaningilizthoroughbred",
            ["thoroughbred"] = "safkaningilizthoroughbred",
            ["lohmanbrown"] = "lohmannbrown",
            ["turkishangora"] = "ankarakedisiturkishangora",
            ["ankara"] = "ankarakedisiturkishangora",
            ["turkishvan"] = "vankedisi",
            ["bilinmiyor"] = "diger",
            ["mix"] = "melez",
            ["kirma"] = "melez",
            // 2026-11-13 kaynak araştırması: eski katalog adları yeni FCI/FIFe/tescil adlarına.
            ["almankurdu"] = "almancobankopegialmankurdu",
            ["kangal"] = "kangalcobankopegikangal",
            ["cockerspaniel"] = "ingilizcockerspaniel",
            ["englishcockerspaniel"] = "ingilizcockerspaniel",
            ["pointer"] = "ingilizpointerpointer",
            ["englishpointer"] = "ingilizpointerpointer",
            ["pinscher"] = "almanpinscher",
            ["spitz"] = "almanspitz",
            ["germanspitz"] = "almanspitz",
            ["belcikamalinois"] = "belcikacobankopegimalinois",
            ["mastiff"] = "ingilizmastifimastiff",
            ["polonyaavkopegi"] = "polonyaavkopegigończypolski",
            ["ankarakedisi"] = "ankarakedisiturkishangora",
            ["angoratavsani"] = "ankaratavsaniangora",
            ["arapati"] = "safkanarap",
            ["pony"] = "midillipony",
            ["midilli"] = "midillipony",
            ["holstein"] = "holstaynholstein",
            ["holstayn"] = "holstaynholstein",
            ["montofon"] = "esmermontofon",
            ["esmer"] = "esmermontofon",
            ["brownswiss"] = "esmermontofon",
            ["merinos"] = "merinosdiger",
            ["ivesi"] = "ivesianadoluivesisi",
            ["beta"] = "betabetta",
            ["betta"] = "betabetta",
            ["ciklet"] = "ciklit",
            // Kürk adı ırk değildir (TDK, FIFe): ev kedisi ırkına gider; renk/desen hekimce girilir.
            ["tekir"] = "evkedisikisatuylu",
            ["sarman"] = "evkedisikisatuylu",
            ["smokin"] = "evkedisikisatuylu",
        },
        // Renk yazım farkları (sıra ve kısaltma); hedef katalog rengidir.
        [ImportValueKind.Color] = new()
        {
            ["ucrenkli"] = "ucrenklicalico",
            // 2026-11-13: renk ile desen ayrıldı; eski "Kırçıllı" yazımları kaplan çizgili desenine, birleşik satırlar desene gider.
            ["kircilli"] = "kaplancizgilibrindle",
            ["kircil"] = "kircilroan",
            ["mavi"] = "maviseyreltiksiyah",
            ["tekir"] = "tekirtabby",
            ["kaplumbaga"] = "kaplumbagakabugutortoiseshell",
            ["siyahbakir"] = "siyahbakirblackandtan",
            ["samur"] = "samursable",
            ["dumanli"] = "dumanlismoke",
            ["gumus"] = "gumussilver",
            ["lila"] = "lilalilac",
            ["tarcin"] = "tarcincinnamon",
            ["kahve"] = "kahverengi",
            ["kahvebeyaz"] = "kahverengibeyaz",
            ["beyazkahve"] = "kahverengibeyaz",
            ["kahvesiyah"] = "kahverengisiyah",
            ["siyahkahve"] = "kahverengisiyah",
            ["beyazsari"] = "saribeyaz",
            ["beyazsiyah"] = "siyahbeyaz",
            ["beyazgri"] = "gribeyaz",
            ["beyazkircilli"] = "kaplancizgilibrindle",
            ["kircillibeyaz"] = "kaplancizgilibrindle",
            ["acikkahve"] = "acikkahverengi",
            ["karisik"] = "cokrenkli",
            ["mix"] = "cokrenkli",
            ["sarisiyah"] = "siyahsari",
            ["siyahgri"] = "grisiyah",
            ["kahvekrem"] = "kahverengikrem",
            ["kremkahve"] = "kahverengikrem",
            ["beyazbej"] = "bejbeyaz",
            ["kahvekircilli"] = "kaplancizgilibrindle",
            ["kahverengikircilli"] = "kaplancizgilibrindle",
            ["acikkahvekircilli"] = "kaplancizgilibrindle",
            ["beyazsampanya"] = "sampanya",
            ["portakalbeyaz"] = "turuncubeyaz",
            ["beyazturuncu"] = "turuncubeyaz",
            ["saribeyazsiyah"] = "ucrenklicalico",
            ["alaca"] = "alacali",
            ["beyazsarikircil"] = "cokrenkli",
            ["sarman"] = "turuncu",
        },
        [ImportValueKind.Vaccine] = new()
        {
            ["rabies"] = "kuduz",
            // 2026-11-13: karma türe göre ayrıldı (köpek DHPPi±L, kedi FVRCP); "|" ile ayrılan hedeflerden hastanın türündeki seçilir.
            ["karma"] = "kopekkarmadhppil|kedikarmafvrcp",
            ["karmakuduz"] = "kopekkarmakuduz|kedikarmakuduz",
            ["bronsinbordetella"] = "bordetellaparainfluenzabronsin",
            ["losemifelv"] = "kedilosemisifelv",
            ["koronavirus"] = "kopekkoronavirusenteriticcov",
            ["dpdistemperparvo"] = "kopekdpdistemperparvovirus",
            ["parvo"] = "kopekparvoviruscpv2",
            ["newcastle"] = "newcastlehastaligi",
            ["sarbon"] = "sarbonantraks",
            ["brusella"] = "sigirbrusellozus19|koyunkecibrusellozurev1",
            ["bruselloz"] = "sigirbrusellozus19|koyunkecibrusellozurev1",
            ["klamidya"] = "kediklamidyozuchlamydiafelis",
            ["mixed"] = "kopekkarmadhppil|kedikarmafvrcp",
            ["bronsin"] = "bordetellaparainfluenzabronsin",
            ["bordetella"] = "bordetellaparainfluenzabronsin",
            ["kennelcough"] = "bordetellaparainfluenzabronsin",
            ["kopekoksurugu"] = "bordetellaparainfluenzabronsin",
            ["losemi"] = "kedilosemisifelv",
            ["felv"] = "kedilosemisifelv",
            ["corona"] = "kopekkoronavirusenteriticcov",
            ["borelyoz"] = "lymeborelyoz",
            ["icdis"] = "icdisparazit",
            ["icvedisparazit"] = "icdisparazit",
            // Kolayvet aşı listesi: "İç Dış Multi" / "ic-dis multi" (aşı değil, iç ve dış antiparaziter).
            ["icdismulti"] = "icdisparazit",
            ["mera"] = "enterotoksemi",
            ["puppydp"] = "kopekdpdistemperparvovirus",
            ["dp"] = "kopekdpdistemperparvovirus",
            ["leptospira"] = "leptospiroz",
            ["lepto"] = "leptospiroz",
            ["mantar"] = "mantardermatofitoz",
            ["dermatofit"] = "mantardermatofitoz",
            ["dermatofitoz"] = "mantardermatofitoz",
            ["atgribi"] = "atinfluenzasi",
            ["koyunkecicicegi"] = "koyunvekecicicegi",
            ["nodulerekzantem"] = "sigirlarinnodulerekzantemilsd",
            ["lsd"] = "sigirlarinnodulerekzantemilsd",
            ["kucukruminantvebasi"] = "koyunvekecivebasippr",
            ["kucukruminantlarinvebasi"] = "koyunvekecivebasippr",
            ["kucukruminantlarinvebasippr"] = "koyunvekecivebasippr",
            ["koyunkecivebasi"] = "koyunvekecivebasippr",
            ["koyunvekecivebasi"] = "koyunvekecivebasippr",
            ["koyunvebasi"] = "koyunvekecivebasippr",
            // Ticari ürün adları (kombine iç-dış / yalnız dış / yalnız iç parazit)
            ["nexgardspectra"] = "icdisparazit",
            ["nexgardcombo"] = "icdisparazit",
            ["simparicatrio"] = "icdisparazit",
            ["broadline"] = "icdisparazit",
            ["advocate"] = "icdisparazit",
            ["stronghold"] = "icdisparazit",
            ["strongholdplus"] = "icdisparazit",
            ["revolution"] = "icdisparazit",
            ["nexgard"] = "disparazit",
            ["bravecto"] = "disparazit",
            ["seresto"] = "disparazit",
            ["scalibor"] = "disparazit",
            ["frontline"] = "disparazit",
            ["simparica"] = "disparazit",
            ["credelio"] = "disparazit",
            ["advantix"] = "disparazit",
            ["milbemax"] = "icparazit",
            ["drontal"] = "icparazit",
        },
    };

    private readonly Dictionary<ImportValueKind, ILookup<string, ImportCatalogEntry>> _byKey = new();

    /// <summary>Katalogdaki parantezli adların parçaları ("Sibirya Kurdu (Siberian Husky)" → sibiryakurdu, siberianhusky).</summary>
    private readonly Dictionary<ImportValueKind, ILookup<string, ImportCatalogEntry>> _byPart = new();
    private readonly Dictionary<(ImportValueKind Kind, string Key), Guid?> _userMappings = new();
    private readonly IReadOnlySet<Guid> _patternIds;

    /// <summary>Türe özgü aşı tanımlarının türleri (türü bilinmeyen hastada aşının türe göre değişip değişmediği).</summary>
    private readonly IReadOnlyList<Guid> _vaccineSpeciesIds;

    public ImportValueResolver(ImportCatalogs catalogs, IEnumerable<ImportValueMapping> userMappings)
    {
        _patternIds = catalogs.PatternIds ?? new HashSet<Guid>();
        _vaccineSpeciesIds = catalogs.Of(ImportValueKind.Vaccine).Select(e => e.ParentId).OfType<Guid>().Distinct().ToList();
        foreach (var kind in Enum.GetValues<ImportValueKind>())
        {
            _byKey[kind] = catalogs.Of(kind)
                .SelectMany(e => new[] { ImportTextFolding.Fold(e.Name), ImportTextFolding.Fold(e.Code) }
                    .Where(k => k.Length > 0)
                    .Distinct()
                    .Select(k => (Key: k, Entry: e)))
                .ToLookup(x => x.Key, x => x.Entry);
            _byPart[kind] = catalogs.Of(kind)
                .SelectMany(e => NameParts(e.Name).Select(p => (Key: p, Entry: e)))
                .ToLookup(x => x.Key, x => x.Entry);
        }

        foreach (var mapping in userMappings)
        {
            if (ImportValueKinds.TryParse(mapping.Kind, out var kind))
                _userMappings[(kind, ImportTextFolding.Fold(mapping.Source))] = mapping.TargetId;
        }
    }

    /// <summary>Renk kataloğundaki kayıt desen mi (hastada renk yerine desen alanına yazılır).</summary>
    public bool IsPattern(Guid colorId) => _patternIds.Contains(colorId);

    /// <param name="parentId">
    /// Irk için hayvanın türü (zorunlu: türsüz ırk eşlenmez); aşı için hastanın türü (tanımın türü doluysa aynı olmalı).
    /// </param>
    public ImportValueResolution Resolve(ImportValueKind kind, string? source, Guid? parentId = null)
    {
        var key = ImportTextFolding.Fold(source);
        if (key.Length == 0)
            return ImportValueResolution.Empty;

        if (TryCatalogOrAlias(kind, key, parentId, out var resolved))
            return resolved;

        // Aşı adı doz/yıl/tür ekleriyle yazılmışsa (YILLIK KEDİ KARMA, LÖSEMİ 2, İÇ PARAZİT 2 AYLIK) aşı serisinin adıyla denenir.
        if (kind == ImportValueKind.Vaccine && ReduceVaccineKey(key) is var series && series != key
            && TryCatalogOrAlias(kind, series, parentId, out resolved))
        {
            return resolved;
        }

        if (TryParts(kind, source!, key, parentId, out resolved))
            return resolved;

        // Kullanıcı eşlemesi yalnız kendiliğinden eşlenemeyen satırlara uygulanır (2026-11-14): ekran değeri yalnız bu satırların
        // sayısıyla gösterir; "atla" ya da seçilen karşılık, aynı yazımın hastanın türüne göre eşlenmiş öbür satırlarını bozmaz.
        if (_userMappings.TryGetValue((kind, key), out var target))
            return target is { } id ? ImportValueResolution.Resolved(id) : ImportValueResolution.Skipped;

        return ImportValueResolution.Unmapped;
    }

    /// <summary>
    /// Türü bilinmeyen hastanın aşısı: adında tür geçiyorsa (<c>Kedi Karma</c>) o türle; geçmiyorsa katalogdaki her türle denenir ve türe
    /// göre farklı tanıma gidiyorsa (<c>Karma</c> → Kedi Karma / Köpek Karma) tür tahmin edilmez: kullanıcı eşlemesi yoksa eşlenmemiş
    /// sayılır (kullanıcıya sorulur). Türe özgü olmayan ya da tek türde karşılığı olan ad (<c>Kuduz</c>, <c>Lösemi</c>) olduğu gibi çözülür.
    /// </summary>
    /// <param name="namedSpeciesId">Aşı adında geçen türün katalog kimliği (<see cref="VaccineSpecies"/>); yoksa null.</param>
    public ImportValueResolution ResolveVaccineForUnknownSpecies(string? source, Guid? namedSpeciesId)
    {
        if (namedSpeciesId is { } named)
            return Resolve(ImportValueKind.Vaccine, source, named);

        var any = Resolve(ImportValueKind.Vaccine, source);
        if (any.Kind != ImportValueResolutionKind.Resolved)
            return any;

        var targets = _vaccineSpeciesIds
            .Select(species => Resolve(ImportValueKind.Vaccine, source, species))
            .Where(r => r.Kind == ImportValueResolutionKind.Resolved)
            .Select(r => r.TargetId)
            .Distinct()
            .Count();
        if (targets <= 1)
            return any;

        return _userMappings.TryGetValue((ImportValueKind.Vaccine, ImportTextFolding.Fold(source)), out var target)
            ? target is { } id ? ImportValueResolution.Resolved(id) : ImportValueResolution.Skipped
            : ImportValueResolution.Unmapped;
    }

    /// <summary>
    /// Aşı serisi anahtarı: katlanmış addan baştaki/sondaki <c>yıllık</c>, sondaki doz numarası ve <c>N aylık</c>, sondaki
    /// <c>aşı</c>/<c>aşısı</c> (doz numarası ekten önce de olabilir: <c>Karma 2 Aşısı</c>), baştaki <c>kedi</c>/<c>köpek</c> atılır (<c>YILLIK KEDİ KARMA</c> = <c>KEDİ KARMA 2</c> = <c>Karma Aşısı</c> =
    /// <c>karma</c>). Sonraki aşı tarihini serinin
    /// son uygulamasına bağlamak (E-vet dönüştürücüsü) ve katalog eşlemesi aynı kuralı kullanır.
    /// </summary>
    public static string VaccineSeriesKey(string? vaccineName) => ReduceVaccineKey(ImportTextFolding.Fold(vaccineName));

    /// <summary>
    /// Aşı adının doz numarası (<c>Lösemi 1 Aşısı</c> → 1, <c>Lyme2</c> → 2, <c>KEDİ KARMA 3</c> → 3); <c>N aylık</c> doz sayılmaz, numarasız
    /// adda null. Aynı gün aynı tanıma inen iki ad (<c>Lösemi 1</c>, <c>Lösemi 2</c>) farklı dozdur; mükerrer aşı anahtarı bunu kullanır.
    /// </summary>
    public static int? VaccineDoseNumber(string? vaccineName)
    {
        var key = VaccineYearly.Replace(ImportTextFolding.Fold(vaccineName), string.Empty);
        key = VaccineMonthlySuffix.Replace(key, string.Empty);
        key = VaccineWordSuffix.Replace(key, string.Empty);
        var dose = VaccineDoseNumberSuffix.Match(key);
        return dose.Success && dose.Length < key.Length && int.TryParse(dose.Value, out var number) ? number : null;
    }

    /// <summary>
    /// Aşı adının belirttiği tür (katlanmış: <c>kedi</c> ya da <c>kopek</c>; <c>KEDİ KARMA</c>, <c>Yıllık Köpek Kuduz</c>); adda tür
    /// yoksa ya da ikisi de geçiyorsa null.
    /// </summary>
    public static string? VaccineSpecies(string? vaccineName)
    {
        var key = ImportTextFolding.Fold(vaccineName);
        var cat = key.Contains("kedi", StringComparison.Ordinal);
        var dog = key.Contains("kopek", StringComparison.Ordinal);
        return cat == dog ? null : cat ? "kedi" : "kopek";
    }

    /// <summary>
    /// Eski programın aşı paketinde aşı olmayan uygulama (tedavi, bağışıklık destek ürünü): adında <c>tedavi</c> geçer ya da bilinen
    /// tedavi ürünüdür. Aşı geçmişine değil klinik geçmişe yazılır; aşı kataloğuna eklenmez.
    /// </summary>
    public static bool IsTreatment(string? vaccineName)
    {
        var key = ImportTextFolding.Fold(vaccineName);
        return key.Contains("tedavi", StringComparison.Ordinal) || TreatmentProducts.Contains(VaccineSeriesKey(vaccineName));
    }

    /// <summary>Aşı paketine yazılan, aşı olmayan ürünler (katlanmış seri anahtarı): bağışıklık destek ve homeopatik ürünler.</summary>
    private static readonly HashSet<string> TreatmentProducts = new(StringComparer.Ordinal)
    {
        "zylexis", "theranekron", "theranekrond", "baypamun",
    };

    private static string ReduceVaccineKey(string key)
    {
        var reduced = VaccineYearly.Replace(key, string.Empty);
        reduced = VaccineDoseSuffix.Replace(reduced, string.Empty);
        reduced = VaccineWordSuffix.Replace(reduced, string.Empty);
        // Doz numarası ekten önce de gelebilir (Kolayvet: "Karma 2 Aşısı").
        reduced = VaccineDoseSuffix.Replace(reduced, string.Empty);
        reduced = VaccineSpeciesPrefix.Replace(reduced, string.Empty);
        return reduced.Length == 0 ? key : reduced;
    }

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex VaccineYearly = new("^yillik|yillik$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex VaccineDoseSuffix = new(@"\d*aylik$|\d+$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex VaccineMonthlySuffix = new(@"\d*aylik$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex VaccineDoseNumberSuffix = new(@"(?<!\d)\d{1,2}$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex VaccineWordSuffix =new("(?<=.{3})(asisi|asi)$", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex VaccineSpeciesPrefix = new("^(kedi|kopek)(?=.)", RegexOptions.Compiled, RegexTimeout);

    /// <summary>
    /// Parantezli adlar ("Çin Aslanı (Chow Chow)", "Persian (İran Kedisi)", "Melez (Mix)"): kaynağın parantez dışı ve içi ayrı ayrı katalog
    /// adı, takma ad ve aşı serisiyle; kaynak ve parçaları ayrıca katalogdaki parantezli adların parçalarıyla denenir. Bulunan kayıtlar
    /// tek ve kesinse bağlanır; birden çoksa ya da hiç yoksa kullanıcıya bırakılır (kapsam: ırkta tür, aşıda hastanın türü).
    /// </summary>
    private bool TryParts(ImportValueKind kind, string source, string key, Guid? parentId, out ImportValueResolution resolved)
    {
        var parts = NameParts(source);
        var found = new HashSet<Guid>();
        foreach (var part in parts)
        {
            if (TryCatalogOrAlias(kind, part, parentId, out var hit)
                || (kind == ImportValueKind.Vaccine && ReduceVaccineKey(part) is var series && series != part
                    && TryCatalogOrAlias(kind, series, parentId, out hit)))
            {
                found.Add(hit.TargetId!.Value);
            }
        }

        foreach (var candidate in parts.Prepend(key))
            found.UnionWith(_byPart[kind][candidate].Where(e => InScope(kind, e, parentId)).Select(e => e.Id));

        resolved = found.Count == 1 ? ImportValueResolution.Resolved(found.Single()) : ImportValueResolution.Unmapped;
        return found.Count == 1;
    }

    /// <summary>"Dış (İç)" adının katlanmış parçaları: parantez dışı ve parantez içi; parantez yoksa boş.</summary>
    private static string[] NameParts(string? name)
    {
        var open = name?.IndexOf('(') ?? -1;
        var close = open < 0 ? -1 : name!.IndexOf(')', open + 1);
        if (close < 0)
            return [];

        return new[] { name![..open] + name[(close + 1)..], name[(open + 1)..close] }
            .Select(ImportTextFolding.Fold)
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private bool TryCatalogOrAlias(ImportValueKind kind, string key, Guid? parentId, out ImportValueResolution resolved)
    {
        if (TryUnique(kind, key, parentId, out resolved))
            return true;

        if (!BuiltInAliases.TryGetValue(kind, out var aliases) || !aliases.TryGetValue(key, out var aliasTarget))
            return false;

        // Türe göre ayrılmış kayıtlar ("|" ile birden çok hedef): kapsamda tek eşleşen hedef seçilir.
        foreach (var target in aliasTarget.Split('|'))
        {
            if (TryUnique(kind, target, parentId, out resolved))
                return true;
        }

        return false;
    }

    private bool TryUnique(ImportValueKind kind, string key, Guid? parentId, out ImportValueResolution resolution)
    {
        var candidates = _byKey[kind][key]
            .Where(e => InScope(kind, e, parentId))
            .DistinctBy(e => e.Id)
            .Take(2)
            .ToList();

        // Belirsiz (birden fazla kayıt) otomatik eşlenmez; kullanıcı seçer.
        if (candidates.Count == 1)
        {
            resolution = ImportValueResolution.Resolved(candidates[0].Id);
            return true;
        }

        resolution = ImportValueResolution.Unmapped;
        return false;
    }

    private static bool InScope(ImportValueKind kind, ImportCatalogEntry entry, Guid? parentId) => kind switch
    {
        ImportValueKind.Breed => parentId is not null && entry.ParentId == parentId,
        ImportValueKind.Vaccine => entry.ParentId is null || parentId is null || entry.ParentId == parentId,
        _ => true,
    };
}
