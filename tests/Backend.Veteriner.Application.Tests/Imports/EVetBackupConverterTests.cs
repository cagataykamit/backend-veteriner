using System.Text;
using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Application.Imports.Reading;
using Backend.Veteriner.Application.Imports.Reading.EVet;
using Backend.Veteriner.Application.Imports.Validation;
using Backend.Veteriner.Domain.Imports;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SourceRow = Backend.Veteriner.Application.Imports.Validation.ImportSourceRow;

namespace Backend.Veteriner.Application.Tests.Imports;

/// <summary>
/// E-vet "Genel &gt; Yedek Al" dosyası ve raporları (IMPORT_API_CONTRACT.md §13). Yapı gerçek dosyadan alındı; değerler uydurmadır
/// (gerçek kişisel veri yok).
/// </summary>
public sealed class EVetBackupConverterTests
{
    // 2026-10-14 12:00 İstanbul.
    private static readonly DateTime Now = new(2026, 10, 14, 9, 0, 0, DateTimeKind.Utc);

    private static readonly object?[] CustomerHeader =
    [
        "Kayıt Tarihi", "Müşteriler", "Bakiye", "Protokol No", "Kimlik No", "Gsm", "Tel1", "Email", "Vergi Dairesi", "Vergi No",
        "Şehir", "İlçe", "Köy - Mahalle", "Adres", "Durum", "Tel2", "Doğum Tarihi", "Meslek", "Bilgi", "Açıklama",
    ];

    private static readonly object?[] PetHeader =
    [
        "Müşteriler", "Hastalar", "Protokol No", "Çip No", "Kart No", "Doğum Tarihi", "Hasta Türü", "Irk", "Cinsiyet", "Renk",
        "Ağırlık", "Kalıtsal Hastalık", "Ölüm Zamanı", "Pasif Nedeni", "Durum", "Kayıt Tarihi", "Çiftleştir", "Sahiplendir",
    ];

    private static readonly object?[] TaskHeader =
        ["Müşteriler", "Hastalar", "Görev Tipi", "Başlangıç Tarihi", "Aşı Paketi", "Veteriner", "Bilgi", "Açıklama", "Durum"];

    private static readonly object?[] ExaminationHeader =
    [
        "Tarih", "Hasta Sahibi", "Hasta Adı", "Veteriner Hekim", "Ağırlık", "Vücut Sıcaklığı", "Semptom", "Hastalık Teşhisi",
        "Anamnez", "Tedavi Şekli", "Açıklama", "Diğer Parametreler",
    ];

    private static readonly DateTime Registered = new(2024, 1, 1);

    private static readonly byte[] BackupBytes = ImportTestFiles.Xlsx(
        ("Müşteri Listesi",
        [
            CustomerHeader,
            [Registered, "Ayşe Yılmaz", 1250.0000001, 101, "10000000146", "905321234567", "02160000001", null, null, null, "İstanbul", "Kadıköy", "Moda", "Örnek Sok. 1", "Aktif",
                "05320000002", new DateTime(1980, 5, 4), "Öğretmen", null, "Akşam arayın"],
            [Registered, "Can Demir", 0.0000001, 102, null, null, "905339876543", null, "Kadıköy", "1234567890", null, null, null, null, "Pasif",
                null, null, null, "Bilgi notu", null],
            [Registered, "Ayşe Yılmaz", -50.5, 103, null, "905551112233", null, null, null, null, null, null, null, null, "Aktif"],
        ]),
        ("Hasta Listesi",
        [
            PetHeader,
            ["Ayşe Yılmaz", "Pamuk", 201, "985000000000001", null, new DateTime(2020, 1, 1), "Kedi", "Tekir", "Kısırlaştırılmış Dişi", "Beyaz", 4.2000001, "Böbrek", null, null, "Aktif",
                Registered, true, false],
            ["Can Demir", "Karabaş", 202, "985000000000001", "TR001", null, "Köpek", "Kangal", "Erkek", null, 0d, null, new DateTime(2025, 9, 2), "Yaşlılık", "Ölü"],
            ["Ayşe Yılmaz", "Boncuk", 203, null, null, null, "Köpek", "Melez", "Kısır", null, null, null, null, "Sahiplendirildi", "Pasif",
                null, "FALSE", "TRUE"],
            ["Ayşe Yılmaz", "Pamuk", 204, null, null, null, "Kedi", "Tekir", "Dişi", null, null, null, null, null, "Aktif"],
            ["Ayşe Yılmaz", "Tarçın", 205, "abc 123", null, null, "Kedi", "Tekir", "Bilinmiyor", null, null, null, null, null, "Aktif"],
        ]),
        ("Randevu Listesi",
        [
            TaskHeader,
            ["Ayşe Yılmaz", "Tarçın", "Tamamlandı", new DateTime(2025, 10, 1, 10, 0, 0), "KEDİ KARMA 1", "Dr. A", null, "İlk doz", "Tamamlandı"],
            ["Ayşe Yılmaz", "Tarçın", "Aşılama", new DateTime(2025, 10, 22, 10, 0, 0), "KEDİ KARMA 2", "Dr. A", null, null, "Yapılacak"],
            ["Ayşe Yılmaz", "Tarçın", "Aşılama", new DateTime(2026, 11, 20, 10, 30, 0), "KUDUZ", "Dr. A", null, null, "Yapılacak"],
            ["Ayşe Yılmaz", "Tarçın", "Kontrol Muayanesi", new DateTime(2026, 10, 20, 14, 0, 0), null, "Dr. B", null, "Dikiş kontrol", "Yapılacak"],
            ["Ayşe Yılmaz", "Tarçın", "Kontrol Muayanesi", new DateTime(2025, 1, 1, 14, 0, 0), null, "Dr. B", null, null, "Tamamlandı"],
            ["Ayşe Yılmaz", null, "BORÇ HATIRLATMA", new DateTime(2026, 11, 1), null, "Dr. B", null, null, "Yapılacak"],
            ["Can Demir", "Karabaş", "Maaş", new DateTime(2026, 11, 1), null, "Dr. B", null, null, "Yapılacak"],
            ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2026, 12, 1, 9, 0, 0), "KUDUZ", "Dr. A", null, null, "Yapılacak"],
            ["Ayşe Yılmaz", "Tarçın", "Aşılama", new DateTime(2025, 5, 1, 9, 0, 0), "MANTAR 1", "Dr. A", null, null, "Yapılacak"],
            ["Ayşe Yılmaz", "Tarçın", "Tamamlandı", new DateTime(2025, 10, 1, 10, 20, 0), "İÇ+DIŞ PARAZİT", "Dr. A", null, null, "Tamamlandı"],
            ["Can Demir", "Karabaş", "Aşılama", new DateTime(2024, 3, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ["Can Demir", "Karabaş", "Aşılama", new DateTime(2024, 3, 2, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "İptal"],
            ["Ayşe Yılmaz", "Tarçın", "DİKİŞ ALINMASI", new DateTime(2025, 6, 10, 15, 0, 0), null, "Dr. B", "Aranacak", "Arandı, gelmedi", "Yapılacak"],
            ["Can Demir", "Karabaş", "Kısırlaştırma", new DateTime(2025, 2, 1, 9, 0, 0), null, "Dr. A", null, null, "Tamamlandı"],
            ["Ayşe Yılmaz", "Tarçın", "Bilgi", new DateTime(2025, 2, 1, 9, 0, 0), null, "Dr. A", null, "Not", "Tamamlandı"],
            ["Can Demir", "Karabaş", "Aşılama", new DateTime(2025, 3, 1, 9, 0, 0), "UYUZ TEDAVİSİ", "Dr. A", null, null, "Tamamlandı"],
        ]),
        ("Muayene Listesi",
        [
            ExaminationHeader,
            [new DateTime(2025, 6, 1, 11, 0, 0), "Ayşe Yılmaz", "Tarçın", "Dr. A", 4.25, "38.50000000", "Kusma", "Gastrit", null, "Serum", null,
                "Genel Durum: NORMAL, Solunum Sayısı: -, Kapiller Dolum: 2.00"],
            [new DateTime(2025, 6, 2, 11, 0, 0), "Ayşe Yılmaz", "Pamuk", "Dr. A", 0d, null, "Öksürük", null, null, null, null, null],
            [new DateTime(2025, 6, 3, 11, 0, 0), "Ayşe Yılmaz", "Tarçın", "Dr. A", 3.1, null, null, null, null, null, null,
                "Genel Durum: -, Solunum Sayısı: -"],
        ]));

    private const string PatientReport =
        ";;;;;;;14.10.2026;\n"
        + "AKTİF MÜŞTERİ VE HASTA LİSTESİ;;;;;;;;\n"
        + "#;Protokol;Müşteri;Kayıt Tarihi;Kart No;;Gsm;;\n"
        + "1;101;Ayşe Yılmaz;01.01.2024;;;905321234567;;\n"
        + ";Hasta Adı;Protokol;Tür;Hasta Irkı;Cinsiyet;Doğum Tarihi;Kayıt Tarihi;\n"
        + "Pamuk;201;;Kedi;Tekir;Kısırlaştırılmış Dişi;01.01.2020;01.01.2024;\n"
        + "Boncuk;203;;Köpek;Melez;Kısır;;01.01.2024;\n"
        + "Tarçın;205;;Kedi;Tekir;Bilinmiyor;;01.01.2024;\n"
        + "2;103;Ayşe Yılmaz;01.02.2024;;;905551112233;;\n"
        + ";Hasta Adı;Protokol;Tür;Hasta Irkı;Cinsiyet;Doğum Tarihi;Kayıt Tarihi;\n"
        + "Pamuk;204;;Kedi;Tekir;Dişi;;01.02.2024;\n";

    private const string VaccineReport =
        ";;;;;;;;;;;14.10.2026;;\n"
        + "AŞI BİLGİ RAPORU;;;;;;;;;;;;;\n"
        + "#;Tarih;Hasta Sahibi;T.C.;Hasta;Tür;Çip No;Ürün;Seri No;S.K.T;Birim;Miktar;Fiyat;Toplam\n"
        + "1;01.10.2025 10:05;Ayşe Yılmaz;;Tarçın;Kedi;-;Felocell Cvr (Kedi Karma);SER-1;31.12.2026;Doz;1,00;100,00;100,00\n"
        + "2;01.03.2024 10:00;Can Demir;;Karabaş;Köpek;-;Rabisin ( Kuduz );SER-2;belirsiz;Doz;1,00;100,00;100,00\n"
        + "3;05.05.2025 11:00;Ayşe Yılmaz;;Doğrudan Satış;-;-;Rabisin;SER-3;;Doz;1,00;100,00;100,00\n";

    private const string ProductReport =
        ";;;;;;;;14.10.2026;;\n"
        + "Ürün Listesi;;;;;;;;;;\n"
        + ";#;Ürün;Barkod-1;Barkod-2;Alış KDV;Alış Fiyatı;Satış KDV;Satış Fiyatı;Durum;\n"
        + "Aşı;;;;;;;;;;\n"
        + ";;;;;;;;;;\n"
        + ";1;Kuduz Aşısı;8690000000001;;10;₺100,00;10;₺250,00;;[+]\n"
        + "MSD;;;;;;;;;;\n"
        + ";2;Nobivac;8690000000002;X2;18;₺1.100,25;20;₺1.250,50;;[+]\n"
        + ";3;Eski Aşı;;;10;₺1,00;10;₺2,00;;[-]\n"
        + "Hizmet;;;;;;;;;;\n"
        + ";;;;;;;;;;\n"
        + ";4;Muayene;;;0;₺0,00;20;₺500,00;;[+]\n";

    private static ImportUploadReader Reader(Action<ImportFileLimits>? configure = null)
        => new(Options.Create(ImportTestFiles.Limits(configure)), new FakeTimeProvider(Now));

    private static ImportUploadedFile Csv(string text, string name) => ImportTestFiles.Csv(text, name, bom: true);

    private static ImportFileSet Files(bool patientReport = true, bool vaccineReport = true, bool products = true)
        => new(
            ImportTestFiles.XlsxFile(BackupBytes, "backup.xlsx"),
            null,
            null,
            null,
            ProductsCsv: products ? Csv(ProductReport, "urunler.csv") : null,
            EVetPatientReport: patientReport ? Csv(PatientReport, "hasta.csv") : null,
            EVetVaccineReport: vaccineReport ? Csv(VaccineReport, "asi.csv") : null);

    private static ImportReadResult Read(ImportFileSet files)
    {
        var reader = Reader();
        var prepared = reader.Prepare(files, null, null, ImportSourceProfile.EVet);
        prepared.IsSuccess.Should().BeTrue(prepared.IsSuccess ? null : prepared.Error.Message);
        var read = reader.Read(prepared.Value!, trialTenant: false);
        read.IsSuccess.Should().BeTrue(read.IsSuccess ? null : read.Error.Message);
        return read.Value!;
    }

    private static List<Dictionary<string, string?>> Rows(ImportReadResult result, ImportTable table)
    {
        var source = result.Tables.Single(t => t.Table == table);
        return source.Rows
            .Select(r => source.Headers.Select((h, i) => (h, v: r.Cells[i])).ToDictionary(x => x.h, x => x.v))
            .ToList();
    }

    // ================================================================ Dosya kabulü

    [Fact]
    public void Backup_Should_Be_Converted_To_Canonical_Tables_In_Validation_Order()
    {
        var result = Read(Files());

        result.Tables.Select(t => t.Table).Should().Equal(
            ImportTable.Customers, ImportTable.Pets, ImportTable.Vaccinations, ImportTable.ClinicalRecords, ImportTable.Appointments,
            ImportTable.Products);
        result.Tables.SelectMany(t => t.Headers).Should().OnlyContain(h =>
            result.Tables.Any(t => ImportCanonicalSchema.IsCanonical(t.Table, h)));
        result.Warnings.Should().OnlyContain(w => w.Code.StartsWith("Imports.EVet.") && w.Severity != null && w.Count != null && w.Title != null);
        result.Warnings.Select(w => w.Code).Should().OnlyHaveUniqueItems("her not türünün kendi kodu var");
    }

    [Fact]
    public void Notes_Should_Carry_Kind_Count_And_Breakdown()
    {
        var notes = Read(Files()).Warnings.ToDictionary(w => w.Code);

        var owner = notes[EVetNotes.OwnerLinkCode];
        (owner.Severity, owner.Unit, owner.Title, owner.Source).Should().Be(("info", "hasta", "sahibine bağlanacak", "Hasta Listesi raporu"));
        owner.Count.Should().Be(owner.Parts!.Sum(p => p.Count));

        var skipped = notes[EVetNotes.TasksSkippedCode];
        skipped.Severity.Should().Be("skipped");
        skipped.Count.Should().Be(skipped.Parts!.Sum(p => p.Count));
        skipped.Parts.Should().Contain(new ImportNotePart("Hastası olmayan", 1)).And.Contain(new ImportNotePart("İptal edilmiş", 1));
        skipped.Parts.Select(p => p.Count).Should().BeInDescendingOrder();

        notes[EVetNotes.TaskConversionCode].Severity.Should().Be("info");
        notes[EVetNotes.TasksToRecordsCode].Parts!.Select(p => p.Count).Should().Equal(3, 1);
    }

    [Theory]
    [InlineData(4, 1, "decision", 1, true)]
    [InlineData(4, 0, "info", 4, false)]
    public void Same_Owner_Same_Name_Note_Should_Be_A_Decision_Only_While_Rows_Await_A_Choice(
        int resolved, int unresolved, string severity, int count, bool hasTarget)
    {
        var note = EVetNotes.SameOwnerSameName(resolved, unresolved);

        (note.Severity, note.Count).Should().Be((severity, count));
        (note.Target?.Anchor == ImportNoteTarget.Required).Should().Be(hasTarget);
    }

    [Theory]
    [InlineData(3, 2, "attention", 2, "rapor satırı")]
    [InlineData(3, 0, "info", 3, "aşı")]
    public void Vaccine_Report_Note_Should_Ask_Attention_Only_For_Unmatched_Rows(
        int matched, int unmatched, string severity, int count, string unit)
    {
        var note = EVetNotes.VaccineReport(matched, unmatched);

        (note.Severity, note.Count, note.Unit).Should().Be((severity, count, unit));
    }

    [Fact]
    public void EVet_Reports_Should_Be_Rejected_Without_EVet_Profile_Or_Backup()
    {
        var reader = Reader();
        reader.Prepare(Files(), null, null, ImportSourceProfile.Generic).Error.Code.Should().Be("Imports.UnsupportedFile");

        var withoutBackup = new ImportFileSet(null, Csv("AdSoyad\nAyşe", "m.csv"), null, null, EVetPatientReport: Csv(PatientReport, "h.csv"));
        reader.Prepare(withoutBackup, null, null, ImportSourceProfile.EVet).Error.Code.Should().Be("Imports.UnsupportedFile");
    }

    [Fact]
    public void Workbook_With_Products_Csv_Should_Be_Accepted_Only_For_EVet()
    {
        var reader = Reader();
        var files = Files(patientReport: false, vaccineReport: false);

        reader.Prepare(files, null, null, ImportSourceProfile.Generic).Error.Code.Should().Be("Imports.UnsupportedFile");
        reader.Prepare(files, null, null, ImportSourceProfile.EVet).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Content_Hash_Should_Include_The_Reports()
    {
        var reader = Reader();
        var full = reader.Prepare(Files(), null, null, ImportSourceProfile.EVet).Value!.ContentHash;
        var backupOnly = reader.Prepare(Files(false, false, false), null, null, ImportSourceProfile.EVet).Value!.ContentHash;

        full.Should().NotBe(backupOnly);
        backupOnly.Should().Be(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(BackupBytes)));
    }

    [Fact]
    public void Unrecognized_Patient_Report_Should_Be_Rejected()
    {
        var reader = Reader();
        var files = Files() with { EVetPatientReport = Csv("a;b;c\n1;2;3\n", "h.csv") };

        reader.Read(reader.Prepare(files, null, null, ImportSourceProfile.EVet).Value!, false).Error.Code.Should().Be("Imports.UnsupportedFile");
    }

    [Fact]
    public void Template_Workbook_Should_Still_Be_Read_Generically_With_EVet_Profile()
    {
        var reader = Reader();
        var files = new ImportFileSet(ImportTestFiles.XlsxFile(ImportTestFiles.Xlsx(("Musteriler", [["AdSoyad"], ["Ayşe Yılmaz"]]))), null, null, null);

        var read = reader.Read(reader.Prepare(files, null, null, ImportSourceProfile.EVet).Value!, false);

        read.Value!.Tables.Single().Headers.Should().Equal("AdSoyad");
    }

    [Fact]
    public void Converted_Table_Above_Row_Limit_Should_Be_Rejected()
    {
        var reader = Reader(l => l.MaxRowsPerTable = 3);

        var read = reader.Read(reader.Prepare(Files(), null, null, ImportSourceProfile.EVet).Value!, false);

        read.Error.Code.Should().Be("Imports.TooManyRows");
    }

    // ================================================================ Müşteri

    [Fact]
    public void Customer_Should_Get_Protocol_Address_Rounded_Balance_And_Identity()
    {
        var customers = Rows(Read(Files()), ImportTable.Customers);

        customers[0]["MusteriNo"].Should().Be("101");
        customers[0]["Adres"].Should().Be("Örnek Sok. 1, Moda, Kadıköy / İstanbul");
        customers[0]["AcikBakiye"].Should().Be("1250.00");
        customers[0]["KimlikNo"].Should().Be("10000000146");
        customers[1]["AcikBakiye"].Should().BeNull("kuruş altı kayan nokta artığı sıfırdır");
        customers[1]["Telefon"].Should().Be("905339876543", "Gsm boşsa Tel1");
        customers[1]["KimlikNo"].Should().Be("1234567890", "vergi numarası kimlik numarasından önce gelir");
        customers[1]["VergiDairesi"].Should().Be("Kadıköy");
        customers[1]["Durum"].Should().Be("Pasif");
        customers[2]["AcikBakiye"].Should().Be("-50.50");
    }

    [Fact]
    public void Customer_Fields_Without_Counterpart_Should_Become_Note_Lines()
    {
        var customers = Rows(Read(Files()), ImportTable.Customers);

        customers[0]["Not"].Should().Be(
            "Akşam arayın\nMeslek: Öğretmen\nDoğum tarihi: 04.05.1980\nİkinci telefon: 02160000001, 05320000002\nEski programa kayıt: 01.01.2024",
            "Gsm telefon olduğunda Tel1 de ikinci telefondur");
        customers[1]["Not"].Should().Be("Bilgi notu\nEski programa kayıt: 01.01.2024", "Gsm boşken Tel1 telefon olarak kullanılır");
        customers[2]["Not"].Should().Be("Eski programa kayıt: 01.01.2024");
    }

    // ================================================================ Hasta

    [Fact]
    public void Pet_Owner_Should_Come_From_Patient_Report_Then_From_Unique_Owner_Name()
    {
        var pets = Rows(Read(Files()), ImportTable.Pets);

        pets.Single(p => p["HayvanNo"] == "201")["MusteriNo"].Should().Be("101");
        pets.Single(p => p["HayvanNo"] == "204")["MusteriNo"].Should().Be("103", "aynı adlı iki müşteriyi rapor ayırır");
        pets.Single(p => p["HayvanNo"] == "202")["MusteriNo"].Should().Be("102", "raporda yok, sahip adı tek");
    }

    [Fact]
    public void Without_Patient_Report_Same_Named_Owners_Should_Stay_Unlinked()
    {
        var result = Read(Files(patientReport: false));
        var pets = Rows(result, ImportTable.Pets);

        pets.Single(p => p["HayvanNo"] == "201")["MusteriNo"].Should().BeNull();
        pets.Single(p => p["HayvanNo"] == "201")["SahipAdSoyad"].Should().Be("Ayşe Yılmaz");
        pets.Single(p => p["HayvanNo"] == "202")["MusteriNo"].Should().Be("102");
        result.Warnings.Should().Contain(w => w.Message.Contains("Hasta Listesi raporu yüklenmedi"));
    }

    [Fact]
    public void Gender_Cell_Should_Be_Split_Into_Gender_And_Neutered()
    {
        var pets = Rows(Read(Files()), ImportTable.Pets).ToDictionary(p => p["HayvanNo"]!);

        (pets["201"]["Cinsiyet"], pets["201"]["Kisir"]).Should().Be(("Dişi", "Evet"));
        (pets["202"]["Cinsiyet"], pets["202"]["Kisir"]).Should().Be(("Erkek", null));
        (pets["203"]["Cinsiyet"], pets["203"]["Kisir"]).Should().Be((null, "Evet"));
        (pets["205"]["Cinsiyet"], pets["205"]["Kisir"]).Should().Be((null, null));
    }

    [Fact]
    public void Deceased_And_Passive_Pets_Should_Be_Marked_And_Noted()
    {
        var pets = Rows(Read(Files()), ImportTable.Pets).ToDictionary(p => p["HayvanNo"]!);

        pets["202"]["Durum"].Should().Be("Vefat");
        pets["202"]["VefatTarihi"].Should().Be("2025-09-02");
        pets["202"]["Not"].Should().Contain("Eski program vefat notu: Yaşlılık");
        pets["203"]["Durum"].Should().BeNull("pasifin karşılığı yok: aktif kalır");
        pets["203"]["Not"].Should().Be("Eski programda sahiplendirilecek olarak işaretli\nEski programda pasif. Sahiplendirildi");
        pets["201"]["Not"].Should().Be(
            "Kalıtsal hastalık: Böbrek\nEski programa kayıt: 01.01.2024\nEski programda çiftleştirilecek olarak işaretli");
    }

    [Fact]
    public void Duplicate_Or_Non_Numeric_Chip_Should_Move_To_Notes_And_Zero_Weight_Be_Empty()
    {
        var pets = Rows(Read(Files()), ImportTable.Pets).ToDictionary(p => p["HayvanNo"]!);

        pets["201"]["Mikrocip"].Should().Be("985000000000001");
        pets["202"]["Mikrocip"].Should().BeNull("aynı çip başka hastada");
        pets["202"]["Not"].Should().Contain("Mikroçip (eski program): 985000000000001");
        pets["205"]["Mikrocip"].Should().BeNull();
        pets["205"]["Not"].Should().Contain("Mikroçip (eski program): abc 123");
        pets["201"]["Agirlik"].Should().Be("4.2");
        pets["202"]["Agirlik"].Should().BeNull();
        pets["202"]["KarneNo"].Should().Be("TR001");
    }

    [Fact]
    public void Repeated_Protocols_Should_Get_Row_Suffixed_Keys_Instead_Of_Being_Dropped()
    {
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi",
            [
                CustomerHeader,
                [Registered, "Ayşe Yılmaz", 0d, 7, null, null, null, null, null, null, null, null, null, null, "Aktif"],
                [Registered, "Can Demir", 0d, 7, null, null, null, null, null, null, null, null, null, null, "Aktif"],
            ]),
            ("Hasta Listesi",
            [
                PetHeader,
                ["Ayşe Yılmaz", "Pamuk", 9, null, null, null, "Kedi", null, "Dişi", null, null, null, null, null, "Aktif"],
                ["Can Demir", "Karabaş", 9, null, null, null, "Köpek", null, "Erkek", null, null, null, null, null, "Aktif"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                [new DateTime(2025, 6, 1), "Can Demir", "Karabaş", "Dr. A", 12d, null, "Topallık", null, null, null, null, null],
            ]));
        var files = new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null);

        var result = Read(files);

        Rows(result, ImportTable.Customers).Select(c => c["MusteriNo"]).Should().Equal("7#2", "7#3");
        var pets = Rows(result, ImportTable.Pets);
        pets.Select(p => (p["HayvanNo"], p["MusteriNo"])).Should().Equal(("9#2", "7#2"), ("9#3", "7#3"));
        Rows(result, ImportTable.ClinicalRecords).Single()["HayvanNo"].Should().Be("9#3");
        result.Warnings.Should().Contain(w => w.Message.Contains("1 müşteri ve 1 hasta protokol numarası"));
    }

    [Fact]
    public void Same_Owner_Same_Named_Different_Pets_Should_Stay_Separate_And_Records_Follow_Lifecycle()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Cinsiyet", "Doğum Tarihi", "Ölüm Zamanı", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                [new DateTime(2020, 1, 1), "Ayşe Yılmaz", "Pamuk", 1, "Kedi", "Dişi", null, new DateTime(2023, 5, 1), "Ölü"],
                [new DateTime(2024, 1, 1), "Ayşe Yılmaz", "Pamuk", 2, "Kedi", "Erkek", null, null, "Aktif"],
                [new DateTime(2024, 1, 3), "Ayşe Yılmaz", "Pamuk", 3, "Kedi", "Erkek", null, null, "Aktif"],
                [new DateTime(2021, 1, 1), "Ayşe Yılmaz", "Boncuk", 4, "Köpek", "Erkek", null, null, "Aktif"],
                [new DateTime(2021, 2, 1), "Ayşe Yılmaz", "Boncuk", 5, "Köpek", "Dişi", null, null, "Aktif"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                [new DateTime(2022, 6, 1), "Ayşe Yılmaz", "Pamuk", "Dr. A", 4d, null, "Eski kedi", null, null, null, null, null],
                [new DateTime(2025, 6, 1), "Ayşe Yılmaz", "Pamuk", "Dr. A", 5d, null, "Yeni kedi", null, null, null, null, null],
                [new DateTime(2025, 6, 1), "Ayşe Yılmaz", "Boncuk", "Dr. A", 9d, null, "Hangisi?", null, null, null, null, null],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        // Aktif ve en yeni olan adını korur; ölü eski kedi E-vet protokolüyle ayrılır; aynı bilgili tekrar kayıt (3) ilk kayıtla birleşir.
        Rows(result, ImportTable.Pets).Select(p => p["HayvanAdi"]).Should().Equal(
            "Pamuk (E-vet 1)", "Pamuk", "Pamuk", "Boncuk (E-vet 4)", "Boncuk");
        Rows(result, ImportTable.ClinicalRecords).Select(r => r["HayvanNo"]).Should().Equal(
            "1", "3", "Belirsiz: 4 / 5");
        result.Warnings.Should().Contain(w => w.Message.Contains("bilgileri farklı 2 hasta") && w.Message.Contains("bilgileri aynı 1 tekrar"));
    }

    [Fact]
    public void Owner_Changed_Pet_Should_Merge_Former_Record_Into_New_Owner_By_Protocol_Or_Chip()
    {
        // E-vet sahip değişiminde eski sahipteki kaydı ölü (ölüm tarihi boş) bırakır, yeni sahipte aynı protokolle kayıt açar.
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Çip No", "Hasta Türü", "Bilgi", "Ölüm Zamanı", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi",
            [
                CustomerHeader,
                [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"],
                [Registered, "Can Demir", 0d, 102, null, null, null, null, null, null, null, null, null, null, "Aktif"],
            ]),
            ("Hasta Listesi",
            [
                header,
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Duman", 301, null, "Kedi", "Sakin", null, "Ölü"],
                [new DateTime(2025, 1, 1), "Can Demir", "Duman", 301, null, "Kedi", null, null, "Aktif"],
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Mia", 302, "985000000000009", "Kedi", null, null, "Ölü"],
                [new DateTime(2025, 1, 1), "Can Demir", "Minnoş", 303, "985000000000009", "Kedi", null, null, "Aktif"],
                // Ölüm tarihi olan gerçek vefat: aynı protokol olsa da birleşmez.
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Kont", 304, null, "Köpek", null, new DateTime(2024, 3, 1), "Ölü"],
                [new DateTime(2025, 1, 1), "Can Demir", "Kont", 304, null, "Köpek", null, null, "Aktif"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                ["Ayşe Yılmaz", "Duman", "Aşılama", new DateTime(2023, 4, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                [new DateTime(2023, 6, 1), "Ayşe Yılmaz", "Mia", "Dr. A", 4d, null, "Kusma", null, null, null, null, null],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        var pets = Rows(result, ImportTable.Pets);
        pets.Select(p => (p["HayvanNo"], p["HayvanAdi"], p["Durum"])).Should().Equal(
            ("301#3", "Duman", null), ("303", "Minnoş", null), ("304#6", "Kont", "Vefat"), ("304#7", "Kont", null));
        pets[0]["MusteriNo"].Should().Be("102");
        pets[0]["Not"].Should().Contain("E-vet'te önceki sahip kaydı: müşteri no 101, hasta no 301, kayıt: 01.01.2022")
            .And.Contain("Önceki kayıttaki not: Sakin");
        pets[1]["Mikrocip"].Should().Be("985000000000009");
        pets[1]["Not"].Should().Contain("E-vet'te önceki sahip kaydı: müşteri no 101, hasta no 302");

        // Eski sahip dönemindeki aşı ve muayene yeni sahipteki hastaya bağlanır.
        Rows(result, ImportTable.Vaccinations).Single()["HayvanNo"].Should().Be("301#3");
        Rows(result, ImportTable.ClinicalRecords).Single()["HayvanNo"].Should().Be("303");
        result.Warnings.Should().Contain(w => w.Message.Contains("Aynı hayvanın 2 ek kaydı") && w.Message.Contains("1 aynı protokolle, 1 aynı mikroçiple; aynı sahipte 0 kopya"));
    }

    [Fact]
    public void Task_Completed_Before_Its_Future_Date_Should_Be_Imported_On_Import_Day_With_Planned_Date_Note()
    {
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi", [PetHeader, ["Ayşe Yılmaz", "Tarçın", 201, null, null, null, "Kedi", null, "Dişi", null, null, null, null, null, "Aktif"]]),
            ("Randevu Listesi",
            [
                TaskHeader,
                ["Ayşe Yılmaz", "Tarçın", "Kontrol Muayenesi", new DateTime(2026, 10, 20, 14, 0, 0), null, "Dr. B", "Kilo 4,2", null, "Tamamlandı"],
                ["Ayşe Yılmaz", "Tarçın", "Aşılama", new DateTime(2026, 10, 25, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        var record = Rows(result, ImportTable.ClinicalRecords).Single();
        record["Tarih"].Should().Be("2026-10-14");
        record["Not"].Should().Be("E-vet görevi: Tamamlandı; E-vet'te planlanan tarih: 20.10.2026; erken tamamlanmış; Kilo 4,2");
        var vaccination = Rows(result, ImportTable.Vaccinations).Single();
        vaccination["UygulamaTarihi"].Should().Be("2026-10-14");
        vaccination["Not"].Should().Be("E-vet'te planlanan tarih: 25.10.2026; erken tamamlanmış");
        result.Warnings.Should().Contain(w => w.Message.Contains("2 görev planlanan tarihinden önce tamamlanmış"));
    }

    [Fact]
    public void Owner_Changed_Pet_Should_Not_Merge_When_Ambiguous()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Ölüm Zamanı", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                // İki aktif kayıt: hangisinin yeni kayıt olduğu bilinmez.
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Pamuk", 401, "Kedi", null, "Ölü"],
                [new DateTime(2025, 1, 1), "Ayşe Yılmaz", "Pamuk 2", 401, "Kedi", null, "Aktif"],
                [new DateTime(2025, 2, 1), "Ayşe Yılmaz", "Pamuk 3", 401, "Kedi", null, "Aktif"],
                // Farklı tür: aynı hayvan değil.
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Zeytin", 402, "Kedi", null, "Ölü"],
                [new DateTime(2025, 1, 1), "Ayşe Yılmaz", "Zeytin", 402, "Köpek", null, "Aktif"],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        Rows(result, ImportTable.Pets).Should().HaveCount(5);
        result.Warnings.Should().NotContain(w => w.Message.Contains("Aynı hayvanın"));
    }

    [Fact]
    public void Same_Chip_Chain_Should_Become_One_Pet_And_Old_Owner_Records_Should_Not_Be_Ambiguous()
    {
        // A → B → A: Ayşe'de eski kayıt + aktif kayıt, Can'da iki eski kayıt (biri vefat girilmiş); hepsi aynı mikroçip.
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Çip No", "Hasta Türü", "Ölüm Zamanı", "Durum"];
        const string chip = "985000000000077";
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi",
            [
                CustomerHeader,
                [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"],
                [Registered, "Can Demir", 0d, 102, null, null, null, null, null, null, null, null, null, null, "Aktif"],
            ]),
            ("Hasta Listesi",
            [
                header,
                [new DateTime(2020, 1, 1), "Ayşe Yılmaz", "Boncuk", 501, chip, "Kedi", null, "Ölü"],
                [new DateTime(2021, 1, 1), "Can Demir", "Boncuk", 502, chip, "Kedi", null, "Ölü"],
                [new DateTime(2022, 1, 1), "Can Demir", "Boncuk", 503, chip, "Kedi", new DateTime(2022, 6, 1), "Ölü"],
                [new DateTime(2023, 1, 1), "Ayşe Yılmaz", "Boncuk", 504, chip, "Kedi", null, "Aktif"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                // Eski sahip adıyla yazılmış aşılar: Ayşe'deki iki kayıt da o tarihte hayatta (önceden "Belirsiz").
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 3, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
                ["Can Demir", "Boncuk", "Aşılama", new DateTime(2021, 6, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        var pet = Rows(result, ImportTable.Pets).Single();
        (pet["HayvanNo"], pet["HayvanAdi"], pet["Durum"], pet["MusteriNo"], pet["Mikrocip"]).Should().Be(("504", "Boncuk", null, "101", chip));
        pet["Not"].Should().Contain("E-vet'te aynı hayvanın eski kaydı, hasta no 501, kayıt: 01.01.2020")
            .And.Contain("E-vet'te önceki sahip kaydı: müşteri no 102, hasta no 502")
            .And.Contain("E-vet'te önceki sahip kaydı: müşteri no 102, hasta no 503");
        Rows(result, ImportTable.Vaccinations).Select(v => v["HayvanNo"]).Should().Equal("504", "504");
        result.Warnings.Should().Contain(w => w.Message.Contains("Aynı hayvanın 3 ek kaydı") && w.Message.Contains("3 aynı mikroçiple"));
    }

    [Fact]
    public void Ambiguous_Same_Named_Pets_Should_Resolve_By_Life_Span_Then_To_The_Only_Active_One()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Doğum Tarihi", "Ölüm Zamanı", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                // Ölmüş eski kedi (kendi dönemi) ve yeni kedi; doğum tarihleri farklı, birleşmez.
                [new DateTime(2015, 1, 1), "Ayşe Yılmaz", "Pamuk", 801, "Kedi", new DateTime(2014, 3, 3), new DateTime(2020, 1, 1), "Ölü"],
                [new DateTime(2021, 1, 1), "Ayşe Yılmaz", "Pamuk", 802, "Kedi", new DateTime(2020, 7, 7), null, "Aktif"],
                // Yanlışlıkla açılıp vefat girilmiş kopya (doğum tarihi yok): o tarihte ikisi de kayıtlı → aktif olana.
                [new DateTime(2022, 1, 1), "Ayşe Yılmaz", "Pamuk", 803, "Kedi", null, null, "Ölü"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                ["Ayşe Yılmaz", "Pamuk", "Aşılama", new DateTime(2018, 5, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
                ["Ayşe Yılmaz", "Pamuk", "Aşılama", new DateTime(2024, 5, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        Rows(result, ImportTable.Vaccinations).Select(v => v["HayvanNo"]).Should().Equal("801", "802");
    }

    [Fact]
    public void Ambiguous_Same_Named_Pets_Should_Resolve_By_Birth_Date_And_Vaccine_Species_And_Count_It()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Doğum Tarihi", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                // Aynı adlı kedi ve köpek; köpeğin E-vet kayıt tarihi yok, doğum tarihi var.
                [new DateTime(2021, 3, 1), "Ayşe Yılmaz", "Boncuk", 811, "Kedi", new DateTime(2021, 2, 2), "Aktif"],
                [null, "Ayşe Yılmaz", "Boncuk", 812, "Köpek", new DateTime(2023, 5, 5), "Aktif"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                // Köpek doğmadan önce: kediye.
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2022, 4, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
                // Aşının türü: köpek / kedi.
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 4, 1, 10, 0, 0), "KÖPEK KARMA", "Dr. A", null, null, "Tamamlandı"],
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 5, 1, 10, 0, 0), "Yıllık Kedi Karma", "Dr. A", null, null, "Tamamlandı"],
                // İkisi de hayatta, aşı türsüz: sorulur.
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 6, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                [new DateTime(2022, 1, 10), "Ayşe Yılmaz", "Boncuk", "Dr. A", 4d, null, "Kusma", null, null, null, null, null],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        Rows(result, ImportTable.Vaccinations).Select(v => v["HayvanNo"]).Should().Equal("811", "812", "811", "Belirsiz: 811 / 812");
        Rows(result, ImportTable.ClinicalRecords).Select(r => r["HayvanNo"]).Should().Equal("811");
        result.Warnings.Should().Contain(w => w.Message.StartsWith("Aynı sahipte aynı adlı birden çok hasta: 4 muayene / görev satırı")
            && w.Message.Contains("1 satırın hangi hastaya ait olduğu aktarma ekranında sorulacak")
            && w.Code == EVetNotes.SameOwnerSameNameCode && w.Severity == ImportNoteSeverity.Decision && w.Count == 1);
    }

    [Fact]
    public void Ambiguous_Same_Named_Pets_Should_Resolve_By_Vaccine_Report_Chip_Or_Species_And_By_Weight()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Doğum Tarihi", "Çip No", "Ağırlık", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                [new DateTime(2019, 1, 1), "Ayşe Yılmaz", "Boncuk", 811, "Kedi", new DateTime(2018, 6, 1), "985000000000811", 4d, "Aktif"],
                [new DateTime(2020, 1, 1), "Ayşe Yılmaz", "Boncuk", 812, "Kedi", new DateTime(2019, 6, 1), "985000000000812", 4.5d, "Aktif"],
                [new DateTime(2019, 1, 1), "Ayşe Yılmaz", "Boncuk", 813, "Köpek", new DateTime(2018, 2, 1), null, 30d, "Aktif"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                // Raporun çipi 812'yi, türü köpeği gösterir (aşı adı türsüz).
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 4, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 5, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
                // Notta 3,230 kg: yetişkin 30 kg'lık köpek elenir; iki kedi kalır, sorulur.
                ["Ayşe Yılmaz", "Boncuk", "Aşılama", new DateTime(2024, 6, 1, 10, 0, 0), "KUDUZ", "Dr. A", null, "3.230gr", "Tamamlandı"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                // 25 kg kedi olamaz.
                [new DateTime(2024, 7, 1), "Ayşe Yılmaz", "Boncuk", "Dr. A", 25d, null, "Topallık", null, null, null, null, null],
            ]));
        const string report =
            "#;Tarih;Hasta Sahibi;T.C.;Hasta;Tür;Çip No;Ürün;Seri No;S.K.T;Birim;Miktar;Fiyat;Toplam\n"
            + "1;01.04.2024 10:05;Ayşe Yılmaz;;Boncuk;Kedi;985000000000812;Rabisin;S-1;;Doz;1,00;100,00;100,00\n"
            + "2;01.05.2024 10:05;Ayşe Yılmaz;;Boncuk;Köpek;-;Rabisin;S-2;;Doz;1,00;100,00;100,00\n";

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null, EVetVaccineReport: Csv(report, "asi.csv")));

        Rows(result, ImportTable.Vaccinations).Select(v => v["HayvanNo"]).Should().Equal("812", "813", "Belirsiz: 811 / 812 / 813");
        Rows(result, ImportTable.ClinicalRecords).Select(r => r["HayvanNo"]).Should().Equal("813");
    }

    [Theory]
    [InlineData("3.230gr", 3.23)]
    [InlineData("Kilo: 3,230 gr", 3.23)]
    [InlineData("850 gr", 0.85)]
    [InlineData("12 kg", 12.0)]
    [InlineData("4,5 Kg", 4.5)]
    [InlineData("2 tablet 250 gr, kilo 3.230gr", null)]
    [InlineData("0,5 gr", null)]
    [InlineData("Karma aşı yapıldı", null)]
    public void Note_Weight_Should_Be_Read_Only_When_Single_And_Plausible(string note, double? expected)
        => EVetCells.NoteWeightKg(note).Should().Be(expected is { } kg ? (decimal)kg : null);

    [Fact]
    public void Two_Active_Copies_With_Same_Birth_Date_And_No_Conflict_Should_Merge_Others_Stay_Ambiguous()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Hasta Türü", "Irk", "Renk", "Doğum Tarihi", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi", [CustomerHeader, [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"]]),
            ("Hasta Listesi",
            [
                header,
                // Kopya: doğum tarihi aynı, renk birinde boş.
                [new DateTime(2023, 3, 1), "Ayşe Yılmaz", "Duman", 901, "Kedi", "Tekir", "Gri", new DateTime(2020, 4, 4), "Aktif"],
                [new DateTime(2023, 6, 1), "Ayşe Yılmaz", "Duman", 902, "Kedi", "Tekir", null, new DateTime(2020, 4, 4), "Aktif"],
                // Renkleri çelişiyor: birleşmez, belirsiz kalır.
                [new DateTime(2023, 3, 1), "Ayşe Yılmaz", "Zeytin", 903, "Kedi", null, "Siyah", new DateTime(2021, 1, 5), "Aktif"],
                [new DateTime(2023, 6, 1), "Ayşe Yılmaz", "Zeytin", 904, "Kedi", null, "Beyaz", new DateTime(2021, 1, 5), "Aktif"],
            ]),
            ("Muayene Listesi",
            [
                ExaminationHeader,
                [new DateTime(2024, 6, 1), "Ayşe Yılmaz", "Duman", "Dr. A", 4d, null, "Topallık", null, null, null, null, null],
                [new DateTime(2024, 6, 1), "Ayşe Yılmaz", "Zeytin", "Dr. A", 4d, null, "Kusma", null, null, null, null, null],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        Rows(result, ImportTable.Pets).Select(p => p["HayvanNo"]).Should().Equal("902", "903", "904");
        Rows(result, ImportTable.ClinicalRecords).Select(r => r["HayvanNo"]).Should().Equal("902", "Belirsiz: 903 / 904");
    }

    [Fact]
    public void Group_Without_Active_Record_Should_Merge_Into_Latest_And_Same_Owner_Copy_Into_Active()
    {
        object?[] header = ["Kayıt Tarihi", "Müşteriler", "Hastalar", "Protokol No", "Çip No", "Hasta Türü", "Doğum Tarihi", "Ölüm Zamanı", "Durum"];
        var workbook = ImportTestFiles.Xlsx(
            ("Müşteri Listesi",
            [
                CustomerHeader,
                [Registered, "Ayşe Yılmaz", 0d, 101, null, null, null, null, null, null, null, null, null, null, "Aktif"],
                [Registered, "Can Demir", 0d, 102, null, null, null, null, null, null, null, null, null, null, "Aktif"],
            ]),
            ("Hasta Listesi",
            [
                header,
                // Aktif kaydı olmayan hayvan: son kayıt hedef, vefat tarihi yok → vefat gelmez.
                [new DateTime(2020, 1, 1), "Ayşe Yılmaz", "Fıstık", 601, "985000000000088", "Köpek", null, null, "Ölü"],
                [new DateTime(2023, 1, 1), "Can Demir", "Fıstık", 602, "985000000000088", "Köpek", null, null, "Ölü"],
                // Aynı sahipte yanlışlıkla açılıp vefat girilmiş kopya (aynı tür + doğum tarihi).
                [new DateTime(2023, 1, 1), "Ayşe Yılmaz", "Pamuk", 701, null, "Kedi", new DateTime(2019, 5, 5), null, "Aktif"],
                [new DateTime(2023, 1, 15), "Ayşe Yılmaz", "Pamuk", 702, null, "Kedi", new DateTime(2019, 5, 5), new DateTime(2023, 2, 1), "Ölü"],
            ]),
            ("Randevu Listesi",
            [
                TaskHeader,
                ["Ayşe Yılmaz", "Pamuk", "Aşılama", new DateTime(2023, 1, 20, 10, 0, 0), "KUDUZ", "Dr. A", null, null, "Tamamlandı"],
            ]));

        var result = Read(new ImportFileSet(ImportTestFiles.XlsxFile(workbook), null, null, null));

        var pets = Rows(result, ImportTable.Pets);
        pets.Select(p => (p["HayvanNo"], p["HayvanAdi"], p["Durum"])).Should().Equal(("602", "Fıstık", null), ("701", "Pamuk", null));
        pets[0]["Not"].Should().Contain("vefat olarak aktarılmadı").And.Contain("E-vet'te önceki sahip kaydı: müşteri no 101, hasta no 601");
        pets[1]["Not"].Should().Contain("E-vet'te aynı hayvanın eski kaydı, hasta no 702");
        Rows(result, ImportTable.Vaccinations).Single()["HayvanNo"].Should().Be("701");
        result.Warnings.Should().Contain(w => w.Message.Contains("1 aynı mikroçiple; aynı sahipte 1 kopya"));
    }

    // ================================================================ Randevu → aşı / randevu

    [Fact]
    public void Completed_Vaccine_Tasks_Should_Become_Vaccinations_With_Due_Date_From_Pending_Series_Task()
    {
        var all = Rows(Read(Files()), ImportTable.Vaccinations);
        var vaccinations = all.Where(v => v["Durum"] is null).ToList();

        vaccinations.Should().HaveCount(3);
        // K-07: seride uygulaması olmayan, tarihi geçmiş yapılacak aşı görevi ("Gelmedi") gecikmiş planlı aşı olur; düşmez.
        all.Should().ContainSingle(v => v["Durum"] == "Planlı").Which.Should().Contain(new Dictionary<string, string?>
        {
            ["AsiAdi"] = "MANTAR 1",
            ["UygulamaTarihi"] = null,
            ["SonrakiAsiTarihi"] = "2025-05-01 09:00",
            ["AktarilmamaNedeni"] = null,
        });
        var karma = vaccinations.Single(v => v["AsiAdi"] == "KEDİ KARMA 1");
        karma["HayvanNo"].Should().Be("205");
        karma["UygulamaTarihi"].Should().Be("2025-10-01");
        karma["SonrakiAsiTarihi"].Should().Be("2025-10-22 10:00", "aynı serinin (karma) yapılacak görevi, saatiyle");
        karma["Uygulayan"].Should().Be("Dr. A");
        vaccinations.Single(v => v["AsiAdi"] == "İÇ+DIŞ PARAZİT")["SonrakiAsiTarihi"].Should().BeNull();
    }

    [Fact]
    public void Vaccine_Report_Should_Add_Serial_By_Single_Match_Or_By_Product_Series()
    {
        var vaccinations = Rows(Read(Files()), ImportTable.Vaccinations);

        var karma = vaccinations.Single(v => v["AsiAdi"] == "KEDİ KARMA 1");
        karma["Seri"].Should().Be("SER-1", "aynı gün iki aşı var; ürün adı karma serisini içeriyor");
        karma["Not"].Should().Be("Ürün: Felocell Cvr (Kedi Karma); SKT: 31.12.2026; İlk doz");
        vaccinations.Single(v => v["AsiAdi"] == "İÇ+DIŞ PARAZİT")["Seri"].Should().BeNull();
        var rabies = vaccinations.Single(v => v["HayvanNo"] == "202");
        rabies["Seri"].Should().Be("SER-2");
        rabies["Not"].Should().Be("Ürün: Rabisin ( Kuduz )", "okunamayan S.K.T yazılmaz");
    }

    [Fact]
    public void Future_Tasks_Should_Become_Appointments_And_Others_Skipped()
    {
        var result = Read(Files());
        var appointments = Rows(result, ImportTable.Appointments);

        appointments.Should().HaveCount(2);
        var vaccine = appointments.Single(a => a["RandevuTuru"] == "Aşı");
        (vaccine["HayvanNo"], vaccine["Tarih"], vaccine["Saat"], vaccine["Not"]).Should().Be(("205", "2026-11-20", "10:30", "Aşı: KUDUZ"));
        var checkup = appointments.Single(a => a["RandevuTuru"] == "Kontrol");
        (checkup["Neden"], checkup["Hekim"], checkup["Not"]).Should().Be(("Kontrol Muayanesi", "Dr. B", "Dikiş kontrol"));

        var skipped = result.Warnings.Single(w => w.Message.Contains("görev aktarılmayacak")).Message;
        skipped.Should().Contain("hastası olmayan: 1").And.Contain("hasta işi olmayan türde (maaş, borç/ödeme hatırlatması, bilgi): 2")
            .And.Contain("iptal edilmiş: 1").And.Contain("vefat ya da pasif hastaya ait yapılacak aşı: 1")
            .And.NotContain("tarihi geçmiş", "geçmiş yapılacak aşı artık gecikmiş planlı aşı olarak aktarılır");
    }

    [Fact]
    public void Past_Non_Vaccine_Tasks_Should_Become_Clinical_Records_With_Outcome_Note()
    {
        var result = Read(Files());
        var source = result.Tables.Single(t => t.Table == ImportTable.ClinicalRecords);
        var records = Rows(result, ImportTable.ClinicalRecords);

        // Muayene satırları önce, görevler 1.000.000 + Excel satırıyla (aynı tabloda çakışmasın).
        source.Rows.Select(r => r.RowNumber).Should().Equal(2, 3, 4, 1_000_006, 1_000_014, 1_000_015, 1_000_017);
        var checkup = records[3];
        (checkup["HayvanNo"], checkup["Tarih"], checkup["KayitTuru"], checkup["Hekim"], checkup["Not"])
            .Should().Be(("205", "2025-01-01", "Kontrol Muayanesi", "Dr. B", "E-vet görevi: Tamamlandı"));
        records[4]["Not"].Should().Be("E-vet görevi: Gelmedi; Aranacak; Arandı, gelmedi", "geçmiş Yapılacak görev E-vet'te Gelmedi'dir");
        (records[5]["HayvanNo"], records[5]["KayitTuru"]).Should().Be(("202", "Kısırlaştırma"), "vefat eden hastanın geçmişi de alınır");
        records.Should().NotContain(r => r["KayitTuru"] == "Bilgi", "hasta işi olmayan tür");

        result.Warnings.Should().Contain(w => w.Table == ImportTable.ClinicalRecords
                                              && w.Message.Contains("4 aşı dışı görev (3 tamamlanmış, 1 gelinmemiş)")
                                              && w.Message.Contains("1 tedavi"));
    }

    [Fact]
    public void Treatment_In_Vaccine_Package_Should_Become_Clinical_Record_Not_Vaccination()
    {
        var result = Read(Files());
        var treatment = Rows(result, ImportTable.ClinicalRecords).Single(r => r["KayitTuru"] == "Tedavi");

        (treatment["HayvanNo"], treatment["Tarih"], treatment["Tedavi"], treatment["Not"])
            .Should().Be(("202", "2025-03-01", "UYUZ TEDAVİSİ", "E-vet görevi: Tamamlandı"));
        Rows(result, ImportTable.Vaccinations).Should().NotContain(v => v["AsiAdi"] == "UYUZ TEDAVİSİ");
    }

    [Theory]
    [InlineData("UYUZ TEDAVİSİ", true)]
    [InlineData("ZYLEXİS", true)]
    [InlineData("Theranekron D6", true)]
    [InlineData("KUDUZ", false)]
    [InlineData("İÇ+DIŞ PARAZİT", false)]
    public void Treatment_Names_Should_Be_Told_Apart_From_Vaccines(string name, bool expected)
        => ImportValueResolver.IsTreatment(name).Should().Be(expected);

    // ================================================================ Muayene

    [Fact]
    public void Examination_Should_Link_By_Owner_And_Pet_Name_And_Map_Fields()
    {
        var records = Rows(Read(Files()), ImportTable.ClinicalRecords);

        var first = records[0];
        (first["HayvanNo"], first["Tarih"], first["KayitTuru"], first["Hekim"]).Should().Be(("205", "2025-06-01", "Muayene", "Dr. A"));
        (first["Kilo"], first["Ates"], first["Sikayet"], first["Tani"], first["Tedavi"]).Should().Be(("4.25", "38.5", "Kusma", "Gastrit", "Serum"));
        first["Bulgular"].Should().Be("Genel Durum: NORMAL; Kapiller Dolum: 2.00", "boş (-) parametreler atılır");
        records[1]["HayvanNo"].Should().Be("Belirsiz: 201 / 204", "aynı sahip adı + hasta adı iki hastada: doğrulama hata verir, yanlış hastaya yazılmaz");
        records[1]["Kilo"].Should().BeNull();
        (records[2]["Kilo"], records[2]["Bulgular"]).Should().Be(("3.1", null));
    }

    // ================================================================ Ürün listesi

    [Fact]
    public void Product_Report_Should_Resolve_Groups_Prices_And_Skip_Passive()
    {
        var result = Read(Files());
        var products = Rows(result, ImportTable.Products);

        products.Select(p => (p["Ad"], p["UrunTuru"], p["Kategori"], p["SatisFiyati"])).Should().Equal(
            ("Kuduz Aşısı", "Aşı", "Aşı", "₺250,00"),
            ("Nobivac", "Aşı", "Aşı", "₺1.250,50"),
            ("Muayene", "Hizmet", "Hizmet", "₺500,00"));
        products[1]["Aciklama"].Should().Be("Grup: MSD; Barkod 2: X2; Alış KDV: %18", "alış fiyatı dolu ve alış KDV'si satıştan farklı");
        products[0]["Aciklama"].Should().BeNull("alış KDV'si satış KDV'siyle aynı");
        products[0]["Barkod"].Should().Be("8690000000001");
        products.Select(p => (p["KdvOrani"], p["AlisFiyati"])).Should().Equal(
            ("10", "₺100,00"),
            ("20", "₺1.100,25"),
            ("20", "₺0,00"));
        result.Warnings.Should().Contain(w => w.Message.Contains("1 pasif ürün"));
    }

    // ================================================================ Doğrulama motoru ile uçtan uca

    [Fact]
    public void Converted_Tables_Should_Validate_With_Exact_Mapping()
    {
        var result = Read(Files());
        Guid cat = Guid.NewGuid(), dog = Guid.NewGuid(), karma = Guid.NewGuid(), kuduz = Guid.NewGuid();
        var catalogs = new ImportCatalogs(
            Species: [new(cat, "Kedi", null, null), new(dog, "Köpek", null, null)],
            Breeds: [],
            Colors: [],
            Vaccines: [new(karma, "Karma", "MIXED", null), new(kuduz, "Kuduz", "RABIES", null)]);
        var tables = result.Tables
            .Where(t => t.Table != ImportTable.Products)
            .ToDictionary(
                t => t.Table,
                t => (IReadOnlyList<SourceRow>)t.Rows.Select(r => SourceRow.FromJson(r.RowNumber, ImportSourceRowJson.Serialize(t.Headers, r.Cells))).ToList());
        var mapping = new ImportMappingDocument
        {
            Columns = result.Tables.ToDictionary(t => ImportCanonicalNames.Key(t.Table), t => t.Headers.ToDictionary(h => h, h => h)),
        };

        var output = ImportValidationEngine.Run(new ImportValidationInput(
            tables, mapping, new ImportOptionsDocument(ImportOptionsDocument.Match), catalogs, ImportExistingData.Empty, Now));

        ImportRowResult Row(ImportTable table, int row) => output.Rows.Single(r => r.Table == table && r.RowNumber == row);

        var deceased = (ImportNormalizedPet)Row(ImportTable.Pets, 3).Normalized;
        (deceased.Deceased, deceased.DeceasedOn).Should().Be((true, new DateOnly(2025, 9, 2)));
        var pasif = (ImportNormalizedCustomer)Row(ImportTable.Customers, 3).Normalized;
        (pasif.RemindersOptedOut, pasif.TaxNumber, pasif.TaxOffice).Should().Be((true, "1234567890", "Kadıköy"));
        ((ImportNormalizedCustomer)Row(ImportTable.Customers, 2).Normalized).NationalId.Should().Be("10000000146");

        var karmaRow = (ImportNormalizedVaccination)Row(ImportTable.Vaccinations, 2).Normalized;
        (karmaRow.VaccineDefinitionId, karmaRow.DueAt, karmaRow.Notes).Should().Be(
            (karma, new DateOnly(2025, 10, 22),
                "Eski programdaki ad: KEDİ KARMA 1; Seri: SER-1; Uygulayan: Dr. A; Ürün: Felocell Cvr (Kedi Karma); SKT: 31.12.2026; İlk doz"));
        (karmaRow.DueTimeSpecified, karmaRow.DueAtUtc).Should().Be(
            (true, new DateTime(2025, 10, 22, 7, 0, 0, DateTimeKind.Utc)), "E-vet görev saati gerçek saattir (10:00 İstanbul)");

        Row(ImportTable.ClinicalRecords, 3).Issues.Should().Contain(i => i.Code == ImportRules.PetNotFound.Code, "belirsiz eşleşme hatadır");
        Row(ImportTable.ClinicalRecords, 4).Status.Should().NotBe(ImportRowValidationStatus.Error, "yalnız kilo taşıyan kayıt boş değildir");
        output.Rows.Where(r => r.Table == ImportTable.ClinicalRecords && r.RowNumber > EVetBackupConverter.TaskClinicalRowOffset)
            .Should().HaveCount(4).And.OnlyContain(r => r.Status != ImportRowValidationStatus.Error, "geçmiş görev ve tedavi kaydı geçerlidir");
        output.Rows.Where(r => r.Table == ImportTable.Appointments).Should().OnlyContain(r => r.Status != ImportRowValidationStatus.Error);
    }
}
