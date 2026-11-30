using Backend.Veteriner.Application.Imports.Mapping;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Imports;

public sealed class ImportValueResolverTests
{
    private static readonly Guid Dog = Guid.NewGuid();
    private static readonly Guid Cat = Guid.NewGuid();
    private static readonly Guid Bird = Guid.NewGuid();
    private static readonly Guid GoldenRetriever = Guid.NewGuid();
    private static readonly Guid Tekir = Guid.NewGuid();
    private static readonly Guid Yellow = Guid.NewGuid();
    private static readonly Guid Rabies = Guid.NewGuid();
    private static readonly Guid Mixed = Guid.NewGuid();
    private static readonly Guid FeLv = Guid.NewGuid();
    private static readonly Guid Bronchine = Guid.NewGuid();

    private static readonly ImportCatalogs Catalogs = new(
        Species:
        [
            new(Dog, "Köpek", "DOG", null),
            new(Cat, "Kedi", "CAT", null),
            new(Bird, "Kuş", "BIRD", null),
        ],
        Breeds:
        [
            new(GoldenRetriever, "Golden Retriever", null, Dog),
            new(Tekir, "Tekir", null, Cat),
        ],
        Colors: [new(Yellow, "Sarı", "YELLOW", null)],
        Vaccines:
        [
            new(Rabies, "Kuduz", "RABIES", null),
            new(Mixed, "Karma", "MIXED", null),
            new(FeLv, "Kedi Lösemisi (FeLV)", "LEUKEMIA", Cat),
            new(Bronchine, "Bordetella / Parainfluenza (Bronşin)", "BRONCHINE", Dog),
        ]);

    private static ImportValueResolver Resolver(params ImportValueMapping[] userMappings) => new(Catalogs, userMappings);

    // E-vet geçişinde görülen adlar için genişletilmiş katalog (sistem kataloğunun 2026-11-12 eklemeleri).
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly Guid Exotic = Guid.NewGuid();
    private static readonly Guid GuineaPig = Guid.NewGuid();
    private static readonly Guid ScottishFold = Guid.NewGuid();
    private static readonly Guid InternalExternal = Guid.NewGuid();
    private static readonly Guid External = Guid.NewGuid();
    private static readonly Guid Internal = Guid.NewGuid();
    private static readonly Guid Fungal = Guid.NewGuid();
    private static readonly Guid MixedRabies = Guid.NewGuid();
    private static readonly Guid MixedRabiesCat = Guid.NewGuid();
    private static readonly Guid MixedDog = Guid.NewGuid();
    private static readonly Guid MixedCat = Guid.NewGuid();
    private static readonly Guid DistemperParvo = Guid.NewGuid();
    private static readonly Guid Tetanus = Guid.NewGuid();
    private static readonly Guid Mastitis = Guid.NewGuid();
    private static readonly Guid Enterotoxemia = Guid.NewGuid();
    private static readonly Guid Setter = Guid.NewGuid();
    private static readonly Guid Malinois = Guid.NewGuid();
    private static readonly Guid Piebald = Guid.NewGuid();
    private static readonly Guid Calico = Guid.NewGuid();
    private static readonly Guid Maltese = Guid.NewGuid();
    private static readonly Guid Husky = Guid.NewGuid();
    private static readonly Guid Dobermann = Guid.NewGuid();
    private static readonly Guid Vizsla = Guid.NewGuid();
    private static readonly Guid Brittany = Guid.NewGuid();
    private static readonly Guid Ppr = Guid.NewGuid();
    private static readonly Guid Lyme = Guid.NewGuid();
    private static readonly Guid ChowChow = Guid.NewGuid();
    private static readonly Guid Persian = Guid.NewGuid();
    private static readonly Guid MixedBreedDog = Guid.NewGuid();
    private static readonly Guid BullTerrier = Guid.NewGuid();
    private static readonly Guid BorderTerrier = Guid.NewGuid();
    private static readonly Guid Corona = Guid.NewGuid();
    private static readonly Guid Ferret = Guid.NewGuid();
    private static readonly Guid Rodent = Guid.NewGuid();
    private static readonly Guid BrownWhite = Guid.NewGuid();
    private static readonly Guid YellowWhite = Guid.NewGuid();
    private static readonly Guid LightBrown = Guid.NewGuid();
    private static readonly Guid GrayBlack = Guid.NewGuid();
    private static readonly Guid Orange = Guid.NewGuid();
    private static readonly Guid OrangeWhite = Guid.NewGuid();
    private static readonly Guid BritishShorthair = Guid.NewGuid();

    private static readonly ImportCatalogs ExtendedCatalogs = new(
        Species: [new(Dog, "Köpek", "DOG", null), new(Cat, "Kedi", "CAT", null), new(GuineaPig, "Kobay (Gine Domuzu)", "GUINEA_PIG", null), new(Exotic, "Egzotik", "EXOTIC", null), new(Ferret, "Ferret (Gelincik)", "FERRET", null), new(Rodent, "Küçük Kemirgen", "SMALL_RODENT", null), new(Other, "Diğer", "OTHER", null)],
        Breeds: [new(ChowChow, "Chow Chow", null, Dog), new(Persian, "Persian", null, Cat), new(MixedBreedDog, "Melez", null, Dog), new(BullTerrier, "Bull Terrier", null, Dog), new(BorderTerrier, "Border Terrier", null, Dog), new(ScottishFold, "Scottish Fold", null, Cat), new(BritishShorthair, "British Shorthair", null, Cat), new(Setter, "İngiliz Setter", null, Dog), new(Malinois, "Belçika Çoban Köpeği (Malinois)", null, Dog), new(Maltese, "Maltese", null, Dog), new(Husky, "Sibirya Kurdu (Siberian Husky)", null, Dog), new(Dobermann, "Dobermann", null, Dog), new(Vizsla, "Vizsla (Macar Kısa Tüylü Pointer)", null, Dog), new(Brittany, "Epagneul Breton (Brittany)", null, Dog)],
        Colors:
        [
            new(Piebald, "Alacalı", "PIEBALD", null),
            new(Calico, "Üç Renkli (Calico)", "CALICO", null),
            new(BrownWhite, "Kahverengi-Beyaz", "BROWN_WHITE", null),
            new(YellowWhite, "Sarı-Beyaz", "YELLOW_WHITE", null),
            new(LightBrown, "Açık Kahverengi", "LIGHT_BROWN", null),
            new(GrayBlack, "Gri-Siyah", "GRAY_BLACK", null),
            new(Orange, "Turuncu", "ORANGE", null),
            new(OrangeWhite, "Turuncu-Beyaz", "ORANGE_WHITE", null),
        ],
        Vaccines:
        [
            new(InternalExternal, "İç-Dış Parazit", "INTERNAL_EXTERNAL_PARASITE", null),
            new(Rabies, "Kuduz", "RABIES", null),
            new(Bronchine, "Bordetella / Parainfluenza (Bronşin)", "BRONCHINE", Dog),
            new(Lyme, "Lyme (Borelyoz)", "LYME", Dog),
            new(Corona, "Köpek Koronavirüs Enteriti (CCoV)", "CORONA", Dog),
            new(FeLv, "Kedi Lösemisi (FeLV)", "LEUKEMIA", Cat),
            new(External, "Dış Parazit", "EXTERNAL_PARASITE", null),
            new(Internal, "İç Parazit", "INTERNAL_PARASITE", null),
            new(Fungal, "Mantar (Dermatofitoz)", "DERMATOPHYTOSIS", null),
            new(MixedRabies, "Köpek Karma + Kuduz", "MIXED_RABIES_DOG", Dog),
            new(MixedRabiesCat, "Kedi Karma + Kuduz", "MIXED_RABIES_CAT", Cat),
            new(MixedDog, "Köpek Karma (DHPPi±L)", "MIXED_DOG", Dog),
            new(MixedCat, "Kedi Karma (FVRCP)", "MIXED_CAT", Cat),
            new(DistemperParvo, "Köpek DP (Distemper-Parvovirüs)", "DISTEMPER_PARVO", Dog),
            new(Tetanus, "Tetanoz", "TETANUS", null),
            new(Mastitis, "Mastitis", "MASTITIS", null),
            new(Enterotoxemia, "Enterotoksemi", "ENTEROTOXEMIA", null),
            new(Ppr, "Koyun ve Keçi Vebası (PPR)", "PPR", null),
        ]);

    private static readonly ImportValueResolver Extended = new(ExtendedCatalogs, []);

    public static TheoryData<string, string> EVetVaccineNames => new()
    {
        { "İÇ+DIŞ PARAZİT", nameof(InternalExternal) },
        { "İç-Dış Parazit 3 Aylık", nameof(InternalExternal) },
        { "Nexgard Spectra", nameof(InternalExternal) },
        { "Nexgard Combo", nameof(InternalExternal) },
        { "BRAVECTO", nameof(External) },
        { "Seresto", nameof(External) },
        { "SCALİBOR", nameof(External) },
        { "Nexgard", nameof(External) },
        { "Drontal", nameof(Internal) },
        { "MANTAR", nameof(Fungal) },
        { "MANTAR 2", nameof(Fungal) },
        { "Dermatofitoz", nameof(Fungal) },
        { "Karma + Kuduz", nameof(MixedRabies) },
        { "Köpek Karma +Kuduz", nameof(MixedRabies) },
        { "PUPPY DP", nameof(DistemperParvo) },
        { "TETANOZ YILLIK", nameof(Tetanus) },
        { "TETANOZ 1", nameof(Tetanus) },
        { "Mastitis Aşısı", nameof(Mastitis) },
        { "Mera Aşısı", nameof(Enterotoxemia) },
        { "Küçük Ruminant Vebası", nameof(Ppr) },
        { "Küçük Ruminantların Vebası (PPR)", nameof(Ppr) },
        { "Koyun Vebası", nameof(Ppr) },
    };

    [Theory]
    [MemberData(nameof(EVetVaccineNames))]
    public void EVet_Vaccine_And_Brand_Names_Should_Resolve_To_The_System_Catalog(string source, string expected)
        => Extended.Resolve(ImportValueKind.Vaccine, source, Dog).Should().Be(ImportValueResolution.Resolved(ExtendedVaccines[expected]));

    /// <summary>Kimlikler çalıştırmada üretilir; teori verisi adla taşır (keşif ve çalıştırma ayrı değer görür).</summary>
    private static readonly Dictionary<string, Guid> ExtendedVaccines = new()
    {
        [nameof(InternalExternal)] = InternalExternal,
        [nameof(External)] = External,
        [nameof(Internal)] = Internal,
        [nameof(Fungal)] = Fungal,
        [nameof(MixedRabies)] = MixedRabies,
        [nameof(DistemperParvo)] = DistemperParvo,
        [nameof(Tetanus)] = Tetanus,
        [nameof(Mastitis)] = Mastitis,
        [nameof(Enterotoxemia)] = Enterotoxemia,
        [nameof(Ppr)] = Ppr,
    };

    /// <summary>
    /// Gerçek Kolayvet aşı takvimindeki adların hepsi (2026-11-28, 14 ad; kaç kez geçtiği yorumda) kataloğa kendiliğinden eşlenir.
    /// "İç Dış Multi" aşı değil, iç ve dış paraziti birlikte kapsayan antiparaziter uygulamadır.
    /// </summary>
    public static TheoryData<string, string, string> KolayvetVaccineNames => new()
    {
        { "İç - Dış Parazit", "Dog", nameof(InternalExternal) }, // 106
        { "ic-dis multi", "Dog", nameof(InternalExternal) }, // 34
        { "İç Dış Multi", "Cat", nameof(InternalExternal) },
        { "İç-Dış", "Dog", nameof(InternalExternal) },
        { "iç dış parazit", "Dog", nameof(InternalExternal) },
        { "İç Parazit", "Dog", nameof(Internal) },
        { "Dış Parazit", "Dog", nameof(External) },
        { "Karma 2 Aşısı", "Dog", nameof(MixedDog) }, // 101
        { "Karma 1 Aşısı", "Cat", nameof(MixedCat) }, // 42
        { "Kuduz Aşısı", "Dog", nameof(Rabies) }, // 68
        { "Kuduz", "Cat", nameof(Rabies) }, // 45
        { "Lösemi 2 Aşısı", "Cat", nameof(FeLv) }, // 49
        { "Lösemi 1 Aşısı", "Cat", nameof(FeLv) }, // 21
        { "Bronchine 2", "Dog", nameof(Bronchine) }, // 15
        { "Bronchine 1", "Dog", nameof(Bronchine) }, // 7
        { "Corona 2", "Dog", nameof(Corona) }, // 14
        { "Corona 1", "Dog", nameof(Corona) }, // 10
        { "Lyme2", "Dog", nameof(Lyme) }, // 9
        { "Lyme1", "Dog", nameof(Lyme) }, // 5
    };

    [Theory]
    [MemberData(nameof(KolayvetVaccineNames))]
    public void Kolayvet_Vaccine_Names_Should_Resolve_To_The_System_Catalog(string source, string species, string expected)
        => Extended.Resolve(ImportValueKind.Vaccine, source, species == "Cat" ? Cat : Dog)
            .Should().Be(ImportValueResolution.Resolved(KolayvetVaccines[expected]));

    private static readonly Dictionary<string, Guid> KolayvetVaccines = new()
    {
        [nameof(InternalExternal)] = InternalExternal,
        [nameof(Internal)] = Internal,
        [nameof(External)] = External,
        [nameof(MixedDog)] = MixedDog,
        [nameof(MixedCat)] = MixedCat,
        [nameof(Rabies)] = Rabies,
        [nameof(FeLv)] = FeLv,
        [nameof(Bronchine)] = Bronchine,
        [nameof(Corona)] = Corona,
        [nameof(Lyme)] = Lyme,
    };

    /// <summary>
    /// Gerçek Kolayvet hasta listesinde eşlenmeyen ırk adları (2026-11-28): parantezli adın dışı ve içi ayrı ayrı denenir; katalogdaki
    /// parantezli adların parçaları da aranır ("Siberian Husky" → "Sibirya Kurdu (Siberian Husky)").
    /// </summary>
    [Theory]
    [InlineData("Çin Aslanı (Chow Chow)", "Dog", nameof(ChowChow))]
    [InlineData("Persian (İran Kedisi)", "Cat", nameof(Persian))]
    [InlineData("Melez (Mix)", "Dog", nameof(MixedBreedDog))]
    [InlineData("British Cat", "Cat", nameof(BritishShorthair))]
    [InlineData("Siberian Husky", "Dog", nameof(Husky))]
    [InlineData("Husky (Sibirya Kurdu)", "Dog", nameof(Husky))]
    public void Parenthesized_And_Alias_Breed_Names_Should_Resolve(string source, string species, string expected)
        => Extended.Resolve(ImportValueKind.Breed, source, species == "Cat" ? Cat : Dog).TargetId
            .Should().Be(new Dictionary<string, Guid>
            {
                [nameof(ChowChow)] = ChowChow, [nameof(Persian)] = Persian, [nameof(MixedBreedDog)] = MixedBreedDog,
                [nameof(BritishShorthair)] = BritishShorthair, [nameof(Husky)] = Husky,
            }[expected]);

    /// <summary>Belirsiz ad ("Terrier" birden çok ırka uyar), iki ayrı ırka uyan parantez ve yanlış tür kendiliğinden bağlanmaz.</summary>
    [Theory]
    [InlineData("Terrier", "Dog")]
    [InlineData("Bull Terrier (Border Terrier)", "Dog")]
    [InlineData("Persian (İran Kedisi)", "Dog")]
    [InlineData("Çin Aslanı (Chow Chow)", "Cat")]
    public void Ambiguous_Or_Other_Species_Breed_Names_Should_Stay_Unmapped(string source, string species)
        => Extended.Resolve(ImportValueKind.Breed, source, species == "Cat" ? Cat : Dog).Kind.Should().Be(ImportValueResolutionKind.Unmapped);

    [Theory]
    [InlineData("Rabisin (Kuduz)", nameof(Rabies))]
    [InlineData("Kuduz Aşısı (Rabisin)", nameof(Rabies))]
    [InlineData("Nobivac (İç Dış Multi)", nameof(InternalExternal))]
    public void Parenthesized_Vaccine_Names_Should_Resolve(string source, string expected)
        => Extended.Resolve(ImportValueKind.Vaccine, source, Dog).TargetId.Should().Be(KolayvetVaccines[expected]);

    [Theory]
    [InlineData("UYUZ TEDAVİSİ")]
    [InlineData("ZYLEXİS")]
    public void Treatments_Should_Stay_Unmapped(string source)
        => Extended.Resolve(ImportValueKind.Vaccine, source, Dog).Kind.Should().Be(ImportValueResolutionKind.Unmapped);

    [Fact]
    public void Exotic_And_Common_Species_Words_Should_Resolve()
    {
        Extended.Resolve(ImportValueKind.Species, "Egzotik").TargetId.Should().Be(Exotic);
        Extended.Resolve(ImportValueKind.Species, "Exotic").TargetId.Should().Be(Exotic);
        Extended.Resolve(ImportValueKind.Species, "Kobay").TargetId.Should().Be(GuineaPig);
        Extended.Resolve(ImportValueKind.Species, "Gine Domuzu").TargetId.Should().Be(GuineaPig);
        Extended.Resolve(ImportValueKind.Species, "Guinea Pig").TargetId.Should().Be(GuineaPig);
        Extended.Resolve(ImportValueKind.Species, "Gelincik").TargetId.Should().Be(Ferret);
        Extended.Resolve(ImportValueKind.Species, "Ferret").TargetId.Should().Be(Ferret);
        Extended.Resolve(ImportValueKind.Species, "Kemirgen").TargetId.Should().Be(Rodent, "Kolayvet tür listesi (K-16)");
        Extended.Resolve(ImportValueKind.Species, "ARABA").Kind.Should().Be(ImportValueResolutionKind.Unmapped);
    }

    [Fact]
    public void Breed_Misspellings_Should_Resolve_Within_Species()
    {
        Extended.Resolve(ImportValueKind.Breed, "Scottisch Fold", Cat).TargetId.Should().Be(ScottishFold);
        Extended.Resolve(ImportValueKind.Breed, "Scottisch Fold", Dog).Kind.Should().Be(ImportValueResolutionKind.Unmapped);
        Extended.Resolve(ImportValueKind.Breed, "Setter", Dog).TargetId.Should().Be(Setter);
        Extended.Resolve(ImportValueKind.Breed, "Belçika Kurdu", Dog).TargetId.Should().Be(Malinois);
        Extended.Resolve(ImportValueKind.Breed, "Terrier", Dog).Kind.Should().Be(ImportValueResolutionKind.Unmapped);
        Extended.Resolve(ImportValueKind.Breed, "British Blue Point", Cat).TargetId.Should().Be(BritishShorthair);
    }

    [Fact]
    public void Mixed_Vaccine_Should_Resolve_To_The_Species_Specific_Definition()
    {
        // Karma türe göre ayrıldı (köpek DHPPi±L, kedi FVRCP): eski "Karma" yazımı hastanın türündeki tanıma gider.
        Extended.Resolve(ImportValueKind.Vaccine, "Karma", Dog).TargetId.Should().Be(MixedDog);
        Extended.Resolve(ImportValueKind.Vaccine, "Karma", Cat).TargetId.Should().Be(MixedCat);
        Extended.Resolve(ImportValueKind.Vaccine, "YILLIK KEDİ KARMA", Cat).TargetId.Should().Be(MixedCat);
        Extended.Resolve(ImportValueKind.Vaccine, "Karma + Kuduz", Cat).TargetId.Should().Be(MixedRabiesCat);
        Extended.Resolve(ImportValueKind.Vaccine, "Kedi Karma + Kuduz", Cat).TargetId.Should().Be(MixedRabiesCat);
    }

    [Fact]
    public void Coat_Pattern_Names_Should_Resolve_And_Be_Reported_As_Pattern()
    {
        var tabby = Guid.NewGuid();
        var brindle = Guid.NewGuid();
        var black = Guid.NewGuid();
        var resolver = new ImportValueResolver(
            new ImportCatalogs(
                Species: [], Breeds: [], Vaccines: [],
                Colors: [new(tabby, "Tekir (Tabby)", "TABBY", null), new(brindle, "Kaplan Çizgili (Brindle)", "BRINDLE", null), new(black, "Siyah", "BLACK", null)],
                PatternIds: new HashSet<Guid> { tabby, brindle }),
            []);

        resolver.Resolve(ImportValueKind.Color, "Tekir").TargetId.Should().Be(tabby);
        // Eski "Kırçıllı" adı brindle (kaplan çizgili) anlamında kullanılıyordu.
        resolver.Resolve(ImportValueKind.Color, "Kırçıllı").TargetId.Should().Be(brindle);
        resolver.IsPattern(tabby).Should().BeTrue();
        resolver.IsPattern(black).Should().BeFalse();
    }

    [Fact]
    public void Old_Or_Common_Spellings_Should_Resolve_To_Literature_Breed_Names()
    {
        Extended.Resolve(ImportValueKind.Breed, "Maltese Terrier", Dog).TargetId.Should().Be(Maltese);
        Extended.Resolve(ImportValueKind.Breed, "Husky", Dog).TargetId.Should().Be(Husky);
        Extended.Resolve(ImportValueKind.Breed, "Sibirya Kurdu", Dog).TargetId.Should().Be(Husky);
        Extended.Resolve(ImportValueKind.Breed, "Doberman", Dog).TargetId.Should().Be(Dobermann);
        Extended.Resolve(ImportValueKind.Breed, "Epanyol Breton", Dog).TargetId.Should().Be(Brittany);
        Extended.Resolve(ImportValueKind.Breed, "Brittany", Dog).TargetId.Should().Be(Brittany);
        Extended.Resolve(ImportValueKind.Breed, "Macar Tazısı (Vizsla)", Dog).TargetId.Should().Be(Vizsla);
        // Macar tazısı (Magyar agár) Vizsla değildir; kullanıcı eşler.
        Extended.Resolve(ImportValueKind.Breed, "Macar Tazısı", Dog).Kind.Should().Be(ImportValueResolutionKind.Unmapped);
    }

    [Theory]
    [InlineData("Üç Renkli", "CALICO")]
    [InlineData("Calico", "CALICO")]
    [InlineData("Sarı Beyaz Siyah", "CALICO")]
    [InlineData("Alacalı", "PIEBALD")]
    [InlineData("Alaca", "PIEBALD")]
    [InlineData("Kahve Beyaz", "BROWN_WHITE")]
    [InlineData("Beyaz - Sarı", "YELLOW_WHITE")]
    [InlineData("Sarı Beyaz", "YELLOW_WHITE")]
    [InlineData("Açık Kahve", "LIGHT_BROWN")]
    [InlineData("Gri Siyah", "GRAY_BLACK")]
    [InlineData("Sarman", "ORANGE")]
    [InlineData("Portakal Beyaz", "ORANGE_WHITE")]
    public void EVet_Color_Spellings_Should_Resolve(string source, string code)
        => Extended.Resolve(ImportValueKind.Color, source).TargetId.Should().Be(ExtendedColors[code]);

    private static readonly Dictionary<string, Guid> ExtendedColors = new()
    {
        ["CALICO"] = Calico,
        ["PIEBALD"] = Piebald,
        ["BROWN_WHITE"] = BrownWhite,
        ["YELLOW_WHITE"] = YellowWhite,
        ["LIGHT_BROWN"] = LightBrown,
        ["GRAY_BLACK"] = GrayBlack,
        ["ORANGE"] = Orange,
        ["ORANGE_WHITE"] = OrangeWhite,
    };

    [Theory]
    [InlineData("YILLIK KEDİ KARMA", "karma")]
    [InlineData("KÖPEK KARMA 3", "karma")]
    [InlineData("LÖSEMİ  1", "losemi")]
    [InlineData("İÇ PARAZİT 2 AYLIK", "icparazit")]
    [InlineData("İç Parazit 1,5 Aylık", "icparazit")]
    [InlineData("TETANOZ YILLIK", "tetanoz")]
    [InlineData("Kedi", "kedi")]
    [InlineData("İÇ+DIŞ PARAZİT", "icdisparazit")]
    [InlineData("Karma 2 Aşısı", "karma")]
    [InlineData("Lösemi 1 Aşısı", "losemi")]
    [InlineData("Kuduz Aşısı", "kuduz")]
    public void Vaccine_Series_Key_Should_Drop_Dose_Year_And_Species_Words(string name, string expected)
        => ImportValueResolver.VaccineSeriesKey(name).Should().Be(expected);

    [Theory]
    [InlineData("Lösemi 1 Aşısı", 1)]
    [InlineData("Lösemi 2 Aşısı", 2)]
    [InlineData("Lyme2", 2)]
    [InlineData("KEDİ KARMA 3", 3)]
    [InlineData("Corona 1", 1)]
    [InlineData("YILLIK KÖPEK KARMA", null)]
    [InlineData("İÇ PARAZİT 2 AYLIK", null)]
    [InlineData("İç Parazit 1,5 Aylık", null)]
    [InlineData("Kuduz Aşısı", null)]
    [InlineData("ic-dis multi", null)]
    [InlineData(null, null)]
    public void Vaccine_Dose_Number_Should_Come_From_The_Trailing_Number(string? name, int? expected)
        => ImportValueResolver.VaccineDoseNumber(name).Should().Be(expected);

    [Theory]
    [InlineData("YILLIK KEDİ KARMA", "kedi")]
    [InlineData("Köpek Kuduz", "kopek")]
    [InlineData("KUDUZ", null)]
    [InlineData("Kedi köpek iç parazit", null)]
    [InlineData(null, null)]
    public void Vaccine_Species_Should_Come_From_The_Vaccine_Name(string? name, string? expected)
        => ImportValueResolver.VaccineSpecies(name).Should().Be(expected);

    [Theory]
    [InlineData("YILLIK KEDİ KARMA")]
    [InlineData("KÖPEK KARMA 2")]
    [InlineData("Karma Aşısı")]
    public void Vaccine_With_Dose_Or_Year_Words_Should_Resolve_To_Its_Series(string source)
        => Resolver().Resolve(ImportValueKind.Vaccine, source, Dog).Should().Be(ImportValueResolution.Resolved(Mixed));

    [Fact]
    public void Exact_Vaccine_Name_Should_Win_Over_Series_Reduction()
    {
        var yearly = Guid.NewGuid();
        var catalogs = Catalogs with { Vaccines = [.. Catalogs.Vaccines, new(yearly, "Yıllık Karma", null, null)] };

        new ImportValueResolver(catalogs, []).Resolve(ImportValueKind.Vaccine, "YILLIK KARMA", Dog)
            .Should().Be(ImportValueResolution.Resolved(yearly));
    }

    [Theory]
    [InlineData("Köpek")]
    [InlineData("KÖPEK")]
    [InlineData("kopek")]
    [InlineData("  Kopek ")]
    [InlineData("dog")]
    [InlineData("DOG")]
    public void Species_Should_Match_By_Folded_Name_Code_Or_Alias(string source)
    {
        var result = Resolver().Resolve(ImportValueKind.Species, source);

        result.Kind.Should().Be(ImportValueResolutionKind.Resolved);
        result.TargetId.Should().Be(Dog);
    }

    [Fact]
    public void Dotted_And_Dotless_I_Should_Fold_Together()
        => Resolver().Resolve(ImportValueKind.Species, "KEDİ").TargetId.Should().Be(Cat);

    [Theory]
    [InlineData("Kus", true)]
    [InlineData("Hamster", false)]
    [InlineData("Köpek ırkı", false)]
    public void Species_Without_Catalog_Entry_Should_Be_Unmapped_And_Never_Created(string source, bool resolved)
    {
        var result = Resolver().Resolve(ImportValueKind.Species, source);

        (result.Kind == ImportValueResolutionKind.Resolved).Should().Be(resolved);
        if (!resolved)
            result.Should().Be(ImportValueResolution.Unmapped);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    public void Blank_Source_Should_Be_Empty(string? source)
        => Resolver().Resolve(ImportValueKind.Species, source).Should().Be(ImportValueResolution.Empty);

    [Fact]
    public void User_Mapping_Should_Apply_Only_Where_Automatic_Matching_Fails()
    {
        Resolver(new ImportValueMapping("species", "KOPEK", Bird)).Resolve(ImportValueKind.Species, "Köpek").TargetId.Should().Be(Dog);

        // Ekranda "KÖPEK KARMA 1 — 1 satırda" (türü Diğer olan hasta) için "atla": köpekte ve kedide türüne göre eşlenmeye devam eder.
        var skipOne = new ImportValueResolver(ExtendedCatalogs, [new ImportValueMapping("vaccine", "KÖPEK KARMA 1", null)]);
        skipOne.Resolve(ImportValueKind.Vaccine, "KÖPEK KARMA 1", Dog).TargetId.Should().Be(MixedDog);
        skipOne.Resolve(ImportValueKind.Vaccine, "KÖPEK KARMA 1", Cat).TargetId.Should().Be(MixedCat);
        skipOne.Resolve(ImportValueKind.Vaccine, "KÖPEK KARMA 1", Other).Should().Be(ImportValueResolution.Skipped);
        Extended.Resolve(ImportValueKind.Vaccine, "KÖPEK KARMA 1", Other).Kind.Should().Be(ImportValueResolutionKind.Unmapped);
    }

    [Fact]
    public void User_Mapping_Should_Resolve_Free_Text_And_Null_Target_Should_Skip()
    {
        var resolver = Resolver(
            new ImportValueMapping("species", "Muhabbet kuşu", Bird),
            new ImportValueMapping("vaccine", "Kuduz-2023", Rabies),
            new ImportValueMapping("vaccine", "Bilinmeyen aşı", null));

        resolver.Resolve(ImportValueKind.Species, "muhabbet KUŞU").TargetId.Should().Be(Bird);
        resolver.Resolve(ImportValueKind.Vaccine, "kuduz_2023").TargetId.Should().Be(Rabies);
        resolver.Resolve(ImportValueKind.Vaccine, "Bilinmeyen Aşı").Should().Be(ImportValueResolution.Skipped);
    }

    [Fact]
    public void User_Mapping_Should_Be_Scoped_By_Kind()
    {
        var resolver = Resolver(new ImportValueMapping("color", "Kuş", Yellow));

        resolver.Resolve(ImportValueKind.Species, "Kuş").TargetId.Should().Be(Bird);
        resolver.Resolve(ImportValueKind.Color, "Kuş").TargetId.Should().Be(Yellow);
    }

    [Fact]
    public void Unknown_User_Mapping_Kind_Should_Be_Ignored()
        => Resolver(new ImportValueMapping("zzz", "Hamster", Bird)).Resolve(ImportValueKind.Species, "Hamster")
            .Should().Be(ImportValueResolution.Unmapped);

    [Fact]
    public void Breed_Should_Resolve_Only_Within_The_Pets_Species()
    {
        var resolver = Resolver();

        resolver.Resolve(ImportValueKind.Breed, "golden retriever", Dog).TargetId.Should().Be(GoldenRetriever);
        resolver.Resolve(ImportValueKind.Breed, "golden retriever", Cat).Should().Be(ImportValueResolution.Unmapped);
        resolver.Resolve(ImportValueKind.Breed, "Tekir", null).Should().Be(ImportValueResolution.Unmapped);
    }

    [Fact]
    public void Vaccine_Should_Match_Name_Code_And_Builtin_Aliases()
    {
        var resolver = Resolver();

        resolver.Resolve(ImportValueKind.Vaccine, "Kuduz", Dog).TargetId.Should().Be(Rabies);
        resolver.Resolve(ImportValueKind.Vaccine, "rabies", Dog).TargetId.Should().Be(Rabies);
        resolver.Resolve(ImportValueKind.Vaccine, "Kuduz aşısı", Dog).TargetId.Should().Be(Rabies);
        resolver.Resolve(ImportValueKind.Vaccine, "Karma Aşısı", Cat).TargetId.Should().Be(Mixed);
        resolver.Resolve(ImportValueKind.Vaccine, "Bronchine", Dog).TargetId.Should().Be(Bronchine);
    }

    [Fact]
    public void Vaccine_Definition_With_Species_Should_Not_Match_Other_Species()
    {
        var resolver = Resolver();

        resolver.Resolve(ImportValueKind.Vaccine, "Lösemi", Cat).TargetId.Should().Be(FeLv);
        resolver.Resolve(ImportValueKind.Vaccine, "losemi", Dog).Should().Be(ImportValueResolution.Unmapped);
        // Hastanın türü bilinmiyorsa tür süzmesi yapılmaz.
        resolver.Resolve(ImportValueKind.Vaccine, "Lösemi").TargetId.Should().Be(FeLv);
    }

    [Fact]
    public void Color_Should_Match_By_Name_And_Code()
    {
        var resolver = Resolver();

        resolver.Resolve(ImportValueKind.Color, "sari").TargetId.Should().Be(Yellow);
        resolver.Resolve(ImportValueKind.Color, "YELLOW").TargetId.Should().Be(Yellow);
        resolver.Resolve(ImportValueKind.Color, "Mor").Should().Be(ImportValueResolution.Unmapped);
    }

    [Fact]
    public void Ambiguous_Catalog_Match_Should_Not_Be_Resolved_Automatically()
    {
        var other = Guid.NewGuid();
        var catalogs = Catalogs with
        {
            Species = [.. Catalogs.Species, new(other, "KOPEK", "DOG2", null)],
        };

        new ImportValueResolver(catalogs, []).Resolve(ImportValueKind.Species, "kopek")
            .Should().Be(ImportValueResolution.Unmapped);
    }

    [Fact]
    public void Alias_Should_Not_Resolve_When_Catalog_Has_No_Target()
    {
        var catalogs = Catalogs with { Species = [new(Cat, "Kedi", "CAT", null)] };

        new ImportValueResolver(catalogs, []).Resolve(ImportValueKind.Species, "dog")
            .Should().Be(ImportValueResolution.Unmapped);
    }
}
