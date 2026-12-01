using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Backend.Veteriner.Application.Imports.Validation;

public enum ImportIssueSeverity
{
    /// <summary>Bilgi; satır durumunu değiştirmez.</summary>
    Info = 0,

    /// <summary>Uyarı; satır aktarılır, rapora düşer.</summary>
    Warning = 1,

    /// <summary>Hata; satır aktarılmaz.</summary>
    Error = 2,
}

/// <summary>Satır sorunu (<c>IssuesJson</c> öğesi). <see cref="Value"/> yalnız kullanıcının düzeltmesi için gereken kaynak değerdir.</summary>
public sealed record ImportIssue(ImportIssueSeverity Severity, string Code, string? Field, string Message, string? Value = null);

/// <summary>Kural tanımı: kod, önem ve varsayılan (kullanıcıya gösterilebilir, Türkçe) mesaj.</summary>
public sealed record ImportRule(string Code, ImportIssueSeverity Severity, string Message)
{
    public ImportIssue At(string? field = null, string? message = null, string? value = null)
        => new(Severity, Code, field, message ?? Message, value);
}

/// <summary>
/// Satır ve dosya düzeyi kural kodlarının tek yeri (IMPORT_API_CONTRACT.md §6.4). Kodlar, önem dereceleri ve varsayılan
/// mesajlar yalnız burada tanımlanır; doğrulama motoru, önizleme ve hata raporu bu kataloğu kullanır.
/// </summary>
public static class ImportRules
{
    // Zorunluluk / uzunluk
    public static readonly ImportRule RequiredMissing = new("Imports.RequiredMissing", ImportIssueSeverity.Error, "Zorunlu alan boş.");
    public static readonly ImportRule NameTooShort = new("Imports.NameTooShort", ImportIssueSeverity.Error, "Ad soyad en az 2 karakter olmalıdır.");
    public static readonly ImportRule ShortNameCustomerKept = new("Imports.ShortNameCustomerKept", ImportIssueSeverity.Warning,
        "Ad çok kısa; bağlı kaydı olduğu için yer tutucu adla aktarılacak, kontrol edin.");
    public static readonly ImportRule ShortNameCustomerSkipped = new("Imports.ShortNameCustomerSkipped", ImportIssueSeverity.Info,
        "Adı çok kısa ve bağlı kaydı (hasta, hesap hareketi, bakiye) olmayan müşteri (büyük olasılıkla deneme kaydı); atlanacak.");
    public static readonly ImportRule FieldTooLong = new("Imports.FieldTooLong", ImportIssueSeverity.Error, "Değer izin verilen uzunluğu aşıyor.");

    // Telefon / e-posta (K5)
    public static readonly ImportRule PhoneInvalid = new("Imports.PhoneInvalid", ImportIssueSeverity.Warning,
        "Telefon Türkiye cep numarası biçiminde değil; telefon alanı boş kalacak, numara müşteri notuna yazılacak.");
    public static readonly ImportRule EmailInvalid = new("Imports.EmailInvalid", ImportIssueSeverity.Warning,
        "E-posta adresi geçersiz; e-postasız aktarılacak.");

    // Tarih
    public static readonly ImportRule DateInvalid = new("Imports.DateInvalid", ImportIssueSeverity.Error,
        "Tarih okunamadı veya takvimde yok. Beklenen biçim: gg.aa.yyyy veya yyyy-aa-gg.");
    public static readonly ImportRule DateFormatAmbiguous = new("Imports.DateFormatAmbiguous", ImportIssueSeverity.Error,
        "Tarih biçimi belirsiz (iki haneli yıl, yalnız ay/yıl veya ay adı kabul edilmez). Beklenen biçim: gg.aa.yyyy.");
    public static readonly ImportRule DateOutOfRange = new("Imports.DateOutOfRange", ImportIssueSeverity.Error,
        "Tarih 01.01.1990'dan eski olamaz.");
    public static readonly ImportRule BirthDateInFuture = new("Pets.BirthDateInFuture", ImportIssueSeverity.Warning,
        "Doğum tarihi gelecekte; hasta doğum tarihsiz aktarılacak.");
    public static readonly ImportRule BirthDateIgnored = new("Imports.BirthDateIgnored", ImportIssueSeverity.Warning,
        "Doğum tarihi okunamadı; hasta doğum tarihsiz aktarılacak.");
    public static readonly ImportRule BirthDateImplausible = new("Imports.BirthDateImplausible", ImportIssueSeverity.Warning,
        "Doğum tarihi 40 yıldan eski; lütfen kontrol edin.");
    public static readonly ImportRule AppliedAtInFuture = new("Vaccinations.AppliedAtMustNotBeFuture", ImportIssueSeverity.Error,
        "Uygulanmış aşının uygulama tarihi gelecekte olamaz.");
    public static readonly ImportRule DueNotAfterApplied = new("Vaccinations.DueAtMustBeAfterAppliedAt", ImportIssueSeverity.Error,
        "Sonraki aşı tarihi uygulama tarihinden sonra olmalıdır.");
    // Uyarı (2026-11-30, K-21): çok ileri sonraki tarih yüzünden yapılmış aşının kendisi düşmez; yalnız sonraki tarih alınmaz.
    public static readonly ImportRule DueTooFarInFuture = new("Vaccinations.DueTooFarInFuture", ImportIssueSeverity.Warning,
        "Sonraki aşı tarihi 5 yıldan ileride; sonraki tarih alınmadı, aşı aktarılacak.");
    public static readonly ImportRule AppliedBeforeBirth = new("Imports.AppliedBeforeBirth", ImportIssueSeverity.Warning,
        "Uygulama tarihi hastanın doğum tarihinden önce.");

    // Mikroçip (K10)
    public static readonly ImportRule MicrochipInvalid = new("Imports.MicrochipInvalid", ImportIssueSeverity.Warning,
        "Mikroçip yalnız rakamlardan oluşmalıdır (en çok 50 hane); numara hastanın notuna yazılacak.");
    public static readonly ImportRule MicrochipScientificNotation = new("Imports.MicrochipScientificNotation", ImportIssueSeverity.Warning,
        "Mikroçip bilimsel gösterimde (örn. 9,85121E+14); Excel basamakları kaybetmiş olabilir. Hasta mikroçipsiz aktarılacak, okunan değer notuna yazılacak; hücreyi metin biçimine çevirip yeniden yükleyebilirsiniz.");
    public static readonly ImportRule MicrochipLength = new("Imports.MicrochipLength", ImportIssueSeverity.Warning,
        "Mikroçip 15 haneli değil (eski çip olabilir).");
    public static readonly ImportRule MicrochipConflict = new("Imports.MicrochipConflict", ImportIssueSeverity.Error,
        "Aynı mikroçip başka bir hastada kayıtlı.");

    // Değer eşleme (K6)
    public static readonly ImportRule SpeciesUnmapped = new("Imports.SpeciesUnmapped", ImportIssueSeverity.Error,
        "Hayvan türü katalogda bulunamadı; değer eşleyin veya Ayarlar'dan tür ekleyin.");
    public static readonly ImportRule VaccineUnmapped = new("Imports.VaccineUnmapped", ImportIssueSeverity.Error,
        "Aşı adı katalogda bulunamadı; değer eşleyin veya Ayarlar'dan aşı tanımı ekleyin.");
    public static readonly ImportRule ValueSkipped = new("Imports.ValueSkipped", ImportIssueSeverity.Warning,
        "Bu değer eşlemede bilinçli olarak atlandı; satır aktarılmayacak.");
    public static readonly ImportRule ParentSkipped = new("Imports.ParentSkipped", ImportIssueSeverity.Warning,
        "Bağlı olduğu hasta satırı atlandığı için bu satır da atlanacak.");
    public static readonly ImportRule BreedFreeText = new("Imports.BreedFreeText", ImportIssueSeverity.Info,
        "Irk katalogda bulunamadı; serbest metin olarak aktarılacak.");
    public static readonly ImportRule ColorFreeText = new("Imports.ColorFreeText", ImportIssueSeverity.Info,
        "Renk katalogda bulunamadı; nota eklenecek.");
    public static readonly ImportRule BreedSpeciesMismatch = new("Pets.BreedSpeciesMismatch", ImportIssueSeverity.Warning,
        "Eşlenen ırk bu hayvan türüne ait değil; ırk metin olarak aktarılacak.");
    public static readonly ImportRule VaccineInvalidSpecies = new("VaccineDefinitions.InvalidSpecies", ImportIssueSeverity.Error,
        "Eşlenen aşı tanımı hayvan türü ile uyumlu değil.");

    // Türü bilinmeyen hasta (dosyada boş ya da "Diğer"; 2026-11-16): tür aşılarından çıkarılır, çıkarılamazsa aşı reddedilmez.
    public static readonly ImportRule SpeciesFromVaccines = new("Imports.SpeciesFromVaccines", ImportIssueSeverity.Info,
        "Türü dosyada yok; aşılarının hepsi aynı türe ait olduğu için o türle aktarılacak.");
    public static readonly ImportRule VaccineSpeciesUnverified = new("Imports.VaccineSpeciesUnverified", ImportIssueSeverity.Warning,
        "Hastanın türü bilinmiyor; aşının türüyle karşılaştırılamadı, aşı yine de aktarılacak.");

    // Hasta alanları
    public static readonly ImportRule GenderUnrecognized = new("Imports.GenderUnrecognized", ImportIssueSeverity.Warning,
        "Cinsiyet tanınmadı; boş aktarılacak.");
    public static readonly ImportRule NeuteredUnrecognized = new("Imports.NeuteredUnrecognized", ImportIssueSeverity.Warning,
        "Kısır değeri tanınmadı; 'Hayır' aktarılacak.");
    public static readonly ImportRule WeightInvalid = new("Imports.WeightInvalid", ImportIssueSeverity.Warning,
        "Ağırlık geçersiz (0 ile 9999,99 kg arasında bir sayı olmalı); boş aktarılacak.");

    // Mükerrer / eşleşme (K4)
    public static readonly ImportRule DuplicateReference = new("Imports.DuplicateReference", ImportIssueSeverity.Error,
        "Bu numara dosyada daha önce kullanılmış; numaralar benzersiz olmalıdır.");
    public static readonly ImportRule DuplicateInFile = new("Imports.DuplicateInFile", ImportIssueSeverity.Warning,
        "Aynı kayıt dosyada daha önce geçiyor; bu satır atlanacak.");
    public static readonly ImportRule DuplicateClient = new("Imports.DuplicateClient", ImportIssueSeverity.Error,
        "Aynı ad ve telefon/e-posta ile kayıtlı müşteri var (seçenek: mükerrerde hata).");
    public static readonly ImportRule MatchedExisting = new("Imports.MatchedExisting", ImportIssueSeverity.Info,
        "Mevcut kayıtla eşleşti; yeni kayıt oluşmayacak, mevcut bilgiler değişmeyecek.");
    public static readonly ImportRule MatchedBySourceId = new("Imports.MatchedBySourceId", ImportIssueSeverity.Info,
        "Önceki aktarmadaki kayıtla (eski programdaki numarasıyla) eşleşti; yeni kayıt oluşmayacak, mevcut bilgiler değişmeyecek.");
    public static readonly ImportRule SharedPhone = new("Imports.SharedPhone", ImportIssueSeverity.Info,
        "Aynı telefon başka bir müşteride de kayıtlı (aile bireyi olabilir); yeni müşteri oluşacak.");
    public static readonly ImportRule PossibleDuplicate = new("Imports.PossibleDuplicate", ImportIssueSeverity.Warning,
        "Telefon ve e-posta yok; aynı adlı bir müşteri zaten var. Ayırt edilemediği için yeni müşteri oluşacak.");
    public static readonly ImportRule DuplicateVaccination = new("Imports.DuplicateVaccination", ImportIssueSeverity.Info,
        "Aynı hasta, aynı aşı ve aynı uygulama günü için kayıt zaten var; bu satır atlanacak.");
    public static readonly ImportRule ScheduledVaccinationOverdue = new("Imports.ScheduledVaccinationOverdue", ImportIssueSeverity.Info,
        "Eski programda yapılmamış ve tarihi geçmiş aşı: gecikmiş planlı aşı olarak aktarılacak.");
    public static readonly ImportRule PlannedVaccineCovered = new("Imports.PlannedVaccineCovered", ImportIssueSeverity.Info,
        "Bu aşı Vetinity'de planlanan günde ya da sonrasında yapılmış veya aynı güne planlanmış; plan yeniden aktarılmayacak.");
    /// <summary>Dosya dönüştürücüsünün kaynakta görüp aktarmadığı satır; mesaj satırdaki nedendir (hiçbir kayıt sessizce düşmez).</summary>
    public static readonly ImportRule SourceRowNotTransferred = new("Imports.SourceRowNotTransferred", ImportIssueSeverity.Info,
        "Eski programdaki kayıt aktarılmayacak.");

    /// <summary>E-vet dönüştürücüsünün ayırt edemediği hasta bağlantısı (<c>HayvanNo</c>): bu önek + aday protokoller.</summary>
    public const string AmbiguousPetReferencePrefix = "Belirsiz: ";

    // Bağlantılar
    public static readonly ImportRule AmbiguousPet = new("Imports.AmbiguousPet", ImportIssueSeverity.Error,
        "Aynı sahipte aynı adlı birden çok hasta var; kayıtların hangisine ait olduğunu seçin (önizleme engeli).");
    public static readonly ImportRule AmbiguousPetSkipped = new("Imports.AmbiguousPetSkipped", ImportIssueSeverity.Info,
        "Aynı adlı hastalardan hangisine ait olduğu sorusunda \"atla\" seçildi; satır atlanacak.");
    public static readonly ImportRule PetMergedByChoice = new("Imports.PetMergedByChoice", ImportIssueSeverity.Info,
        "Seçiminizle aynı adlı öbür hastayla tek hasta sayıldı; bu kayıt ayrı aktarılmaz, aşı ve muayeneleri o hastaya bağlanır.");
    public static readonly ImportRule OwnerlessPetSkipped = new("Imports.OwnerlessPetSkipped", ImportIssueSeverity.Info,
        "Hastanın sahibi yok (eski programda müşteri kartı silinmiş) ve bağlı aşı, muayene ya da randevusu yok; atlanacak.");
    public static readonly ImportRule OwnerNotFound = new("Imports.OwnerNotFound", ImportIssueSeverity.Error,
        "Hastanın sahibi dosyada veya kayıtlı müşterilerde bulunamadı.");
    public static readonly ImportRule OwnerRowInvalid = new("Imports.OwnerRowInvalid", ImportIssueSeverity.Error,
        "Sahip müşteri aktarılamadığı için bu satır aktarılamaz.");
    public static readonly ImportRule PetNotFound = new("Imports.PetNotFound", ImportIssueSeverity.Error,
        "Satırın hastası dosyada veya kayıtlı hastalarda bulunamadı.");
    public static readonly ImportRule PetRowInvalid = new("Imports.PetRowInvalid", ImportIssueSeverity.Error,
        "Hasta aktarılamadığı için bu satır aktarılamaz.");

    // Açık bakiye (müşteri; ADR-048 T3)
    public static readonly ImportRule AmountInvalid = new("Imports.AmountInvalid", ImportIssueSeverity.Warning,
        "Tutar okunamadı (örnek: 1.250,50); tutar aktarılmayacak.");
    public static readonly ImportRule BalanceMergedFromDuplicate = new("Imports.BalanceMergedFromDuplicate", ImportIssueSeverity.Info,
        "Dosyadaki mükerrer kartın bakiyesi aynı müşterinin bakiyesine eklendi.");
    public static readonly ImportRule BalanceNotAppliedToExisting = new("Imports.BalanceNotAppliedToExisting", ImportIssueSeverity.Info,
        "Müşteri mevcut bir kayıtla eşleşti veya dosyada tekrar ediyor; bakiye eklenmeyecek (mevcut bilgi değişmez).");
    public static readonly ImportRule BalanceDateIgnored = new("Imports.BalanceDateIgnored", ImportIssueSeverity.Warning,
        "Bakiye tarihi okunamadı veya gelecekte; devir açıklamasına yazılmayacak.");
    public static readonly ImportRule BalanceDifference = new("Imports.BalanceDifference", ImportIssueSeverity.Warning,
        "Dosyadaki bakiye Vetinity'dekinden farklı; uygularken farkı devir olarak açabilir ya da atlayabilirsiniz.");

    // Fatura kimliği ve durum (E-vet yedeği ile; IMPORT_API_CONTRACT.md §13)
    public static readonly ImportRule TaxIdInvalid = new("Imports.TaxIdInvalid", ImportIssueSeverity.Warning,
        "Kimlik / vergi numarası geçersiz (11 haneli T.C. kimlik no veya 10 haneli vergi no olmalı); fatura bilgisi boş aktarılacak.");
    public static readonly ImportRule StatusUnrecognized = new("Imports.StatusUnrecognized", ImportIssueSeverity.Warning,
        "Durum tanınmadı (müşteride Aktif / Pasif, hastada Aktif / Vefat); aktif aktarılacak.");
    public static readonly ImportRule InactiveClient = new("Imports.InactiveClient", ImportIssueSeverity.Info,
        "Eski programda pasif müşteri; aktarılır ve hatırlatma istemiyor olarak işaretlenir.");
    public static readonly ImportRule DeceasedDateIgnored = new("Imports.DeceasedDateIgnored", ImportIssueSeverity.Warning,
        "Vefat tarihi okunamadı, gelecekte ya da doğum tarihinden önce; hasta tarihsiz vefat olarak aktarılacak.");

    // Klinik geçmiş (ADR-048 T1)
    public static readonly ImportRule DateInFuture = new("Imports.DateInFuture", ImportIssueSeverity.Error,
        "Tarih gelecekte olamaz.");
    public static readonly ImportRule RecordBeforeBirth = new("Imports.RecordBeforeBirth", ImportIssueSeverity.Warning,
        "Kayıt tarihi hastanın doğum tarihinden önce.");
    public static readonly ImportRule ClinicalRecordEmpty = new("Imports.ClinicalRecordEmpty", ImportIssueSeverity.Info,
        "Klinik kaydın içeriği boş (şikâyet, anamnez, bulgular, tanı, tedavi, reçete, lab sonucu, not, kilo ve ateş yok) ve hastası ya da tarihi okunamadı; aktarılacak bilgi olmadığı için satır atlanacak.");

    // Boş muayene satırı (tarih, hekim, hasta var): hasta o gün gelmiştir (2026-11-16).
    public static readonly ImportRule ClinicalRecordArrival = new("Imports.ClinicalRecordArrival", ImportIssueSeverity.Info,
        "İçeriği boş muayene satırı; hasta o gün gelmiş: hastanın geçmişine geliş kaydı (tarih, hekim) olarak aktarılacak.");
    public static readonly ImportRule BlankExaminationSameDay = new("Imports.BlankExaminationSameDay", ImportIssueSeverity.Info,
        "Aynı gün başka kaydı var; geliş o kayıtla görünüyor.");
    public static readonly ImportRule TemperatureInvalid = new("Imports.TemperatureInvalid", ImportIssueSeverity.Warning,
        "Ateş geçersiz (25-45 °C arasında bir sayı olmalı); boş aktarılacak.");
    // Mükerrer klinik kayıt (aynı hasta, gün, içerik, hekim, kilo ve ateş): dosya içinde tekrar ya da önceki aktarmada gelmiş.
    public static readonly ImportRule DuplicateClinicalRecord = new("Imports.DuplicateClinicalRecord", ImportIssueSeverity.Info,
        "Dosyada aynı satır iki kez var; biri aktarılıyor.");
    public static readonly ImportRule ClinicalRecordImportedBefore = new("Imports.ClinicalRecordImportedBefore", ImportIssueSeverity.Info,
        "Bu kayıt daha önceki bir aktarmada geldi; tekrar eklenmiyor.");

    // Hesap hareketleri (ADR-048 T4)
    public static readonly ImportRule EntryKindUnrecognized = new("Imports.EntryKindUnrecognized", ImportIssueSeverity.Error,
        "İşlem türü tanınmadı; Borç veya Tahsilat olmalı.");
    public static readonly ImportRule EntryAmountInvalid = new("Imports.EntryAmountInvalid", ImportIssueSeverity.Error,
        "Tutar okunamadı veya sıfırdan büyük değil (örnek: 1.250,50).");
    public static readonly ImportRule DuplicateAccountEntry = new("Imports.DuplicateAccountEntry", ImportIssueSeverity.Info,
        "Aynı müşteri, tarih, tür, tutar ve belgeyle hareket zaten var; bu satır atlanacak.");

    // Randevular (ADR-048 T5)
    public static readonly ImportRule TimeInvalid = new("Imports.TimeInvalid", ImportIssueSeverity.Error,
        "Randevu saati okunamadı; SS:dd (24 saat) biçiminde olmalı.");
    public static readonly ImportRule DurationInvalid = new("Imports.DurationInvalid", ImportIssueSeverity.Warning,
        "Süre 5-240 dakika arasında olmalı; 30 dakika aktarılacak.");
    public static readonly ImportRule VeterinarianUnmatched = new("Imports.VeterinarianUnmatched", ImportIssueSeverity.Info,
        "Hekim bir kullanıcıyla eşleşmedi; adı randevu notuna yazılacak.");
    public static readonly ImportRule ReasonFreeText = new("Imports.ReasonFreeText", ImportIssueSeverity.Info,
        "Randevu nedeni tanımlı nedenlerde yok; randevu notuna yazılacak.");
    public static readonly ImportRule AppointmentTypeDefaulted = new("Imports.AppointmentTypeDefaulted", ImportIssueSeverity.Info,
        "Randevu türü tanınmadı; Diğer olarak aktarılacak.");
    public static readonly ImportRule PastAppointmentSkipped = new("Imports.PastAppointmentSkipped", ImportIssueSeverity.Info,
        "Geçmiş randevu aktarılmaz; bu satır atlanacak.");
    public static readonly ImportRule DuplicateAppointment = new("Imports.DuplicateAppointment", ImportIssueSeverity.Info,
        "Aynı hasta için aynı saatte randevu zaten var; bu satır atlanacak.");

    // Ürünler (ADR-048 T7)
    public static readonly ImportRule ProductKindDefaulted = new("Imports.ProductKindDefaulted", ImportIssueSeverity.Warning,
        "Ürün türü tanınmadı (Hizmet, İlaç, Aşı, Diğer); Diğer olarak aktarılacak.");
    public static readonly ImportRule CategoryUnmapped = new("Imports.CategoryUnmapped", ImportIssueSeverity.Info,
        "Kategori tanımlı kategorilerde yok; ürün kategorisiz aktarılacak.");
    public static readonly ImportRule VatRateInvalid = new("Imports.VatRateInvalid", ImportIssueSeverity.Warning,
        "KDV oranı okunamadı (0-100 arası, en çok 2 ondalık; örnek: 20 veya %20); ürün klinik varsayılan KDV'siyle aktarılacak.");
    public static readonly ImportRule PurchasePriceInvalid = new("Imports.PurchasePriceInvalid", ImportIssueSeverity.Warning,
        "Alış fiyatı okunamadı (örnek: 1.250,50); alış fiyatı boş aktarılacak.");
    public static readonly ImportRule ProductNameSpellingSuspect = new("Imports.ProductNameSpellingSuspect", ImportIssueSeverity.Warning,
        "Ürün adında yazımı şüpheli kelime var (i yerine ı olabilir); ad olduğu gibi aktarılacak, kontrol edin.");

    // Uygulama (B4; satır sonucu yazılırken sorun listesine eklenir, doğrulama durumu değişmez)
    public static readonly ImportRule OwnerUnitFailed = new("Imports.OwnerUnitFailed", ImportIssueSeverity.Error,
        "Aynı sahibe bağlı başka bir satır uygulanamadığı için bu satır da uygulanmadı (sahip birimi bütün olarak yazılır).");
    public static readonly ImportRule MatchedAtCommit = new("Imports.MatchedAtCommit", ImportIssueSeverity.Info,
        "Önizlemeden sonra eklenmiş mevcut kayıtla eşleşti; yeni kayıt oluşmadı.");
    public static readonly ImportRule ApplyFailed = new("Imports.ApplyFailed", ImportIssueSeverity.Error,
        "Kayıt yazılırken veritabanı çakışması oluştu ve yeniden deneme de başarısız oldu.");

    // Geri alma (B5; Kept satırına eklenir, value = virgülle ayrılmış neden kodları, IMPORT_API_CONTRACT.md §9)
    public static readonly ImportRule RollbackKept = new("Imports.RollbackKept", ImportIssueSeverity.Info,
        "Geri almada silinmedi: kayda bağlı başka kayıt var veya kayıt sonradan değiştirilmiş.");

    // Dosya düzeyi (satır sorunu değil; preview.blockers)
    public static readonly ImportRule OwnerLinkUnavailable = new("Imports.OwnerLinkUnavailable", ImportIssueSeverity.Error,
        "Hasta veya hesap hareketi tablosu yalnız MusteriNo ile bağlanıyor ancak müşteri tablosu yok veya MusteriNo sütunu eşlenmemiş.");
    public static readonly ImportRule PetLinkUnavailable = new("Imports.PetLinkUnavailable", ImportIssueSeverity.Error,
        "Aşı, klinik geçmiş veya randevu tablosu yalnız HastaNo ile bağlanıyor ancak hasta tablosu yok veya HastaNo sütunu eşlenmemiş.");
    public static readonly ImportRule ClinicRequired = new("Imports.ClinicRequired", ImportIssueSeverity.Error,
        "Açık bakiye eşlendi ancak partide klinik yok; devir ücreti için klinik seçerek dosyayı yeniden yükleyin.");
    public static readonly ImportRule NoImportableRows = new("Imports.NoImportableRows", ImportIssueSeverity.Error,
        "Aktarılabilir (geçerli) satır yok.");

    /// <summary>Tüm kurallar (katalog); kodlar benzersizdir.</summary>
    public static IReadOnlyList<ImportRule> All { get; } = typeof(ImportRules)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(ImportRule))
        .Select(f => (ImportRule)f.GetValue(null)!)
        .ToList();

    public static ImportRule? Find(string? code)
        => All.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.Ordinal));

    /// <summary>
    /// Hatasız satırı bilerek atlatan kurallar (satır <c>Skip</c> eylemi alır): önizlemede "atlanacak" nedeni olarak sayılır
    /// (IMPORT_API_CONTRACT.md §7.6 <c>notImportedReasons</c>). Sıra öncelik sırasıdır: satırda birden çoğu varsa ilki neden sayılır.
    /// </summary>
    public static IReadOnlyList<ImportRule> SkipReasons { get; } =
    [
        ValueSkipped, ParentSkipped, AmbiguousPetSkipped, PetMergedByChoice, OwnerlessPetSkipped, ShortNameCustomerSkipped, ClinicalRecordEmpty, BlankExaminationSameDay,
        DuplicateInFile, DuplicateVaccination, DuplicateClinicalRecord, ClinicalRecordImportedBefore, DuplicateAccountEntry, DuplicateAppointment,
        PastAppointmentSkipped, PlannedVaccineCovered, SourceRowNotTransferred,
    ];

    /// <summary>
    /// "Zaten var" atlama nedenleri (ADR-051 güncelleme özeti): satır daha önce aktarılmış ya da Vetinity'de aynı kayıt var. Önizlemedeki
    /// <c>overlap.alreadyExists</c>, <c>Match</c> eylemli satırlara ilk atlama nedeni bunlardan biri olan satırları ekler.
    /// </summary>
    public static IReadOnlyList<ImportRule> AlreadyExistsReasons { get; } =
        [DuplicateVaccination, PlannedVaccineCovered, ClinicalRecordImportedBefore, DuplicateAccountEntry, DuplicateAppointment];
}

/// <summary>Satır sorunları listesinin (<c>IssuesJson</c>) serileştirilmesi; tek yer.</summary>
public static class ImportIssueJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Sorun yoksa null (sütun boş kalır).</summary>
    public static string? Serialize(IReadOnlyList<ImportIssue> issues)
        => issues.Count == 0 ? null : JsonSerializer.Serialize(issues, Options);

    public static IReadOnlyList<ImportIssue> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<ImportIssue>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Uygulama anı sorununu mevcut listeye ekler (doğrulama sorunları korunur).</summary>
    public static string? Append(string? json, ImportIssue? issue)
        => issue is null ? json : Serialize([.. Parse(json), issue]);

    /// <summary>Satır sorunlarından birinin kodunu <c>LIKE</c> ile aramak için JSON parçası.</summary>
    public static string CodeFragment(string code) => $"\"code\":\"{code}\"";
}
