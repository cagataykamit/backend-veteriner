# Yazdırılabilir çıktılar API sözleşmesi — reçete, aşı kartı, muayene özeti

Backend tek doğruluk kaynağıdır. Kaynak: P4 "çıktılar" işi; seçilen tasarım **B · Sıcak cep kartı (A5)** (koordinatör notları
`tasarim/ciktilar/B-sicak`). Çıktıyı panel çizer ve yazdırır; backend yalnız eksik veriyi verir. İlgili: `VACCINATIONS_API_CONTRACT.md`,
`PRESCRIPTION_ITEMS_API_CONTRACT.md`, `EXAMINATIONS_WORKSPACE_API_CONTRACT.md`, `CLINIC_SITE_API_CONTRACT.md`. Hata zarfı standart
`ProblemDetails` + `extensions.code`.

> **Durum:** uygulandı, dal `feature/ciktilar`. **Migration:** `AddDocumentSignatories` (yalnız boş olabilir sütun ekler). Yeni izin yok.

---

## 1) Kurallar

- **Hekim kimlik bilgileri** kullanıcıda durur (`Users.ProfessionalTitle` ≤ 60, `DiplomaNumber` ≤ 40, `ChamberRegistrationNumber` ≤ 40).
  Kişiye aittir (kiracıdan bağımsız). Kullanıcı kendisi düzenler; boş alan temizlenir.
- **Reçeteyi yazan:** `Prescriptions.PrescribedByUserId` = reçeteyi oluşturan kullanıcı. Düzenleme değiştirmez.
- **Aşıyı yapan:** `Vaccinations.AdministeredByUserId` = aşıyı "uygulandı" olarak ilk kaydeden kullanıcı (uygulanmış oluşturma ya da
  Planlı → Uygulandı güncellemesi). Planlı aşıda boş. Sonraki düzenlemeler değiştirmez. Kural `Vaccination.RecordAdministeredBy`.
- **Eski kayıtlar:** iki alan da bu sürümden önceki kayıtlarda boştur, geriye doldurulmaz. İmza nesnesi `null` döner; çıktıda imza alanı adsız kalır.
- **İmza nesnesi** `DocumentSignatoryDto`: `{ userId, name, title?, diplomaNumber?, chamberRegistrationNumber? }`. `name` görünen addır
  (yoksa e-postadan türetilen ad). Kaynak `IClinicVeterinarianReader.GetSignatoryAsync`.
- **Okunur belge numarası** saklanmaz, kayıttan türetilir: `{önek}-{oluşturulduğu İstanbul günü yyMMdd}-{kimliğin ilk 6 hanesi, büyük harf}`,
  ör. `R-261206-3F9A2C`. Önek reçetede `R`, muayenede `M`. Sıra numarası değildir; resmî numara yerine geçmez. Kural `PrintedDocumentNumber`.
- **Muayene özetinin imzası:** muayeneyi kesinleştiren hekim; kesinleşmemişse bağlı gelişin sorumlu hekimi; ikisi de yoksa `null`.
- **Muayenede kontrol tarihi** ayrı alan değildir: bağlı reçete ve tedavilerin `followUpDateUtc` değeri related-summary satırlarında döner;
  panel iptal edilmemişlerden en erken olanı gösterir.
- **Marka:** çıktı başlığının rengi ve logosu kliniğin **yayındaki** sitesinden okunur (online randevu sayfasıyla aynı okuyucu,
  `OnlineBookingBrandReader`). Site yoksa, kapalıysa ya da logo yoksa boş; panel başlıkta klinik adını yazar.

## 2) Uçlar

### 2.1 `PUT /api/v1/me/professional-identity`

Oturumdaki kullanıcının hekim kimlik bilgileri. Gövde `{ title?, diplomaNumber?, chamberRegistrationNumber? }`; tam değiştirme.
204; uzunluk aşımı 400 `Users.Validation`. `GET /api/v1/me/account-summary` aynı üç alanı (`professionalTitle`, `diplomaNumber`,
`chamberRegistrationNumber`) döner.

### 2.2 `GET /api/v1/pets/{id}/vaccination-card?clinicId=`

Yetki `Vaccinations.Read`. Kapsam hasta özetiyle aynı (aktif klinik ya da erişilen klinikler). İptal edilmiş aşı girmez.

| Alan | Not |
|---|---|
| `petId` | |
| `applied[]` | Uygulanmış aşılar, en yeni önce |
| `upcoming[]` | Vadeli aşılar (`VaccinationDueRule.IsOpenDue`: planlı ya da karşılanmamış sonraki tarih), en erken önce; gecikmişler dahil |
| `signatory` | En son uygulanan aşıyı yapan (`DocumentSignatoryDto`); o kayıtta boşsa `null` |

Satır `{ id, vaccineName, appliedAtUtc?, dueAtUtc?, lotNumber?, route?, site? }`. `lotNumber` bağlı uygulamanın partisidir (yalnız
`applied`); `route` `AdministrationRoute` adıdır. Hasta yoksa 404 `Pets.NotFound`.

### 2.3 `GET /api/v1/clinics/{id}/print-header` ve `GET /api/v1/clinics/{id}/print-header/logo`

Kliniğe erişen her personel (`Clinics.Read` **gerekmez**; hekim ve sekreter de çıktı alır). Erişilemeyen klinik
`Clinics.AccessDenied`/`Clinics.NotFound`.

`print-header` yanıtı `{ clinicId, name, city, district?, address?, phone?, email?, accentColor?, hasLogo }`; `accentColor` `#rrggbb` ya da `null`.
`logo` görsel içeriğidir (özel önbellek); logo yoksa 404 `Clinics.PrintLogoNotFound`.

## 3) Mevcut yanıtlara eklenenler (geriye uyumlu)

| Uç | Yeni alan |
|---|---|
| `GET /api/v1/prescriptions/{id}` | `documentNumber`, `prescribedBy` (`DocumentSignatoryDto?`) |
| `GET /api/v1/examinations/{id}` | `documentNumber`, `signatory` (`DocumentSignatoryDto?`) |
| `GET /api/v1/examinations/{id}/related-summary` | `treatments[].followUpDateUtc`, `prescriptions[].followUpDateUtc` |
| `GET /api/v1/me/account-summary` | `professionalTitle`, `diplomaNumber`, `chamberRegistrationNumber` |
