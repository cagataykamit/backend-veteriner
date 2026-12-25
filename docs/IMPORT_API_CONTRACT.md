# Veri içe aktarma (müşteri + hasta + aşı geçmişi) API sözleşmesi

Backend tek doğruluk kaynağıdır. Kaynak: ADR-014 K8 (ürün deposu), `ASAMA9_READINESS.md` Dilim 7. Tasarım gerekçesi, akış, riskler ve kullanıcı kararları: `ASAMA9_IMPORT_DESIGN.md`. Tüm uçlar `api/v1` altında, JSON (dosya yükleme ve indirme hariç), standart `ProblemDetails` + `extensions.code` hata zarfı, sayfalama mevcut liste uçlarındaki biçimde.

> **Durum:** Kararlar kesinleşti: ADR-019 (ürün deposu, K1–K12 önerilen seçeneklerle kabul). `[K#]` işaretleri o karara bağlıdır. **Uygulanan dilimler: B1 (temel)** — parti kaydı, durum makinesi, izinler, migration `AddDataImportBatches`; **B2 (okuma ve eşleme)** — XLSX/CSV okuyucu, dosya yükleme, sütun/değer eşleme, şablon (yeni migration yok); **B3 (doğrulama / kuru çalıştırma)** — satır kuralları, mükerrer ve çip denetimi, hatırlatma etkisi, preview/rows/errors uçları (yeni migration yok); **B4 (uygulama)** — commit, arka plan işi (kira/devralma, geri basınç), progress, hatırlatma dışlaması ve serbest bırakma (yeni migration yok); **B5 (geri alma ve temizlik)** — rollback-preview, rollback (arka plan, sahip bazlı), silme olayları (`client.deleted.v1`, `pet.deleted.v1`) ve projeksiyon desteği, 30 gün satır verisi temizliği, 7 gün `Expired` işi (yeni migration yok); **K13 (doğrulama arka planda)** — `POST .../validate` işi kuyruğa alır (`202`), doğrulama işçisi (kira/devralma) satırları işler, `progress` doğrulama fazını verir (yeni migration yok); **TIER-021 (kaynak program profilleri)** — `GET /imports/source-profiles`, yüklemede `sourceProfile`, öneri güveni `Profile`, migration `AddDataMigrationSupport` (bölüm 4.5).

## 0) Dilim durumu ve frontend için değişenler

| Dilim | Uç / yüzey | Durum |
|-------|------------|-------|
| B1 | `POST /imports/batches` (dosyasız iskelet), `GET /imports/batches`, `GET /imports/batches/{id}`, `DELETE /imports/batches/{id}`; izinler; durum makinesi; `Vaccination.ImportBatchId` | **Uygulandı** |
| B2 | `POST /imports/batches` dosya alanları (`file`, `customersFile`…), `GET /imports/template`, `PUT .../mapping`, yanıtta `tables[]` | **Uygulandı** |
| B3 | `POST .../validate`, `GET .../preview`, `GET .../rows`, `GET .../errors` | **Uygulandı** |
| B4 | `POST .../commit`, `GET .../progress`, `POST .../release-reminders`, hatırlatma dışlaması, arka plan işi | **Uygulandı** |
| B5 | `GET .../rollback-preview`, `POST .../rollback`, silme olayları + projeksiyon, 30 gün temizlik, `Expired` işi | **Uygulandı** |
| K13 | `POST .../validate` arka plan işi (`202`/`200` tekrar), `GET .../progress` doğrulama fazı (ADR-019 K13) | **Uygulandı** (backend; frontend sihirbazı henüz senkron yanıta göre — aşağıda geçiş) |
| TIER-021 | `GET /imports/source-profiles`, `POST /imports/batches` alanı `sourceProfile`, parti nesnesinde `sourceProfile`, öneri güveni `Profile` (bölüm 4.5, 7.15) | **Uygulandı** (migration `AddDataMigrationSupport`) |
| Tam geçiş (ADR-048) | Yeni tablolar `clinicalRecords`, `accountEntries`, `appointments`, `products`; müşteride `AcikBakiye`/`BakiyeTarihi`; devir ücreti; randevu hatırlatma dışlaması; okuma uçları `GET /pets/{id}/imported-clinical-records`, `GET /clients/{id}/imported-account-entries` (bölüm 12) | **Uygulandı** (migration `AddFullDataMigration`) |
| E-vet yedeği | `sourceProfile = EVet` ile Genel > Yedek Al dosyası + raporlar (`evetPatientReportFile`, `evetVaccineReportFile`, `productsFile`); fatura kimliği, müşteri/hasta durumu, alerji alanları; türsüz hasta bağlantısı; ölçümlü klinik kayıt (bölüm 13) | **Uygulandı** (migration yok) |
| Devir alacağı (ADR-048 T3 eki) | `AcikBakiye < 0` yeni müşteriye devir alacağı açar (müşteri kredisi, kaynak `OpeningBalance`); `Imports.CreditBalanceNotImported` kalktı; geri alma alacağı da siler (bölüm 12.3, 12.5, 12.7, 12.9; `CLIENT_CREDIT_API_CONTRACT.md` §13) | **Uygulandı** (migration `AddImportedClientCredits`) |
| E-vet geçmiş görevleri (ADR-048 eki, 2026-11-12) | Randevu Listesi'nde geçmişte kalan aşı dışı görev (tamamlanmış ya da gelinmemiş) klinik geçmiş satırına çevrilir; bu satırların `rowNumber` değeri `1.000.000 + Excel satırı` (bölüm 13.2) | **Uygulandı** (migration yok) |
| E-vet aynı hayvanın kayıtları (2026-11-14) | Sahibi değişen hayvanın eski kayıtları (aynı protokol ya da mikroçip, zincir dahil) ve aynı sahipteki kopya kayıt tek hastada birleşir: geçmişi ona bağlanır, vefat olarak gelmez (bölüm 13.2) | **Uygulandı** (migration yok) |
| Kolayvet dışa aktarmaları (2026-11-28) | `sourceProfile = Kolayvet` yeniden açıldı; tekrarlanan `kolayvetFiles` alanıyla Müşteri Listesi, Hasta Listesi, Aşı Takvimi ve Hasta Listesi (Detaylı) `.xlsx` dosyaları; aşı serisi anahtarı `Karma 2 Aşısı` biçimini de çözer (bölüm 15) | **Uygulandı** (migration yok) |
| Kolayvet denetimi (2026-11-30) | Hiçbir satır sessizce düşmez: aktarılmayan satır nedeniyle `Imports.SourceRowNotTransferred` (atlanacak); yapılmamış ve tarihi geçmiş aşı gecikmiş planlı aşı (`Scheduled`); mükerrer aşı anahtarında doz numarası; özgün aşı adı notta; Lokasyon → adres; cep olmayan telefon nota; mükerrer kart bakiyesi ilk karta; yeni uç `GET .../overdue-vaccinations`; yeni kodlar §8 (bölüm 6.1, 6.3, 7.16, 15.4) | **Uygulandı** (migration yok) |
| Aşı dozları ve detaylı rapor notu (2026-12-02) | Yapılmamış aşı planı seri + doz numarasıyla seçilir (gelecek tarihli 2. doz da randevu olur; 1. doz yapılmamışken tarihi geçmiş 2. doz aktarılmaz); uygulaması olan seride sıradaki doz önce gelir, eski uygulamadan kalan plan atlanır (E-vet ve Kolayvet ortak). Kolayvet'te bilinçli atlanan planlar yeni bilgi notu `Imports.Kolayvet.PlannedVaccinesNotNeeded`; `PetsNotInReport` dikkatten bilgiye indi ve "vefat ya da pasif olabilir" yorumu kalktı (bölüm 6.1, 13.2, 15.5) | **Uygulandı** (migration yok; API alanı değişmedi) |
| Yapılmamış tekrar zincirinde gelecek plan (2026-12-02) | Uygulaması olan seride sonraki aşı tarihi geçmişte kaldıysa gelecekteki ilk plan da randevu olur; önceden "sonraki plan" diye atlanıyor, ileride hatırlatma kalmıyordu (E-vet ve Kolayvet ortak; bölüm 15.5) | **Uygulandı** (migration yok; API alanı değişmedi) |
| Eksik alanlar (2026-11-12) | Müşteri `Not`; ürün `KdvOrani`, `AlisFiyati`; E-vet müşteri açıklaması/meslek/doğum tarihi/ikinci telefon/kayıt tarihi, hasta kayıt tarihi ve işaretleri, aşı SKT'si, ürün KDV'si ve alış fiyatı (bölüm 4.3, 13.2) | **Uygulandı** (migration `AddProductTaxAndClientNotes`) |
| Dosya notları (2026-11-16) | `warnings[]` öğesine isteğe bağlı satır alanları (`severity`, `count`, `unit`, `title`, `source`, `parts`, `outcome`, `example`, `target`); E-vet notlarına tür başına kod; notlar partiye yazılır ve parti ayrıntısıyla döner (bölüm 7.2.1) | **Uygulandı** (migration `AddImportBatchWarnings`) |
| Geri alma süresi ve sade liste (2026-11-16) | Geri alma uygulamadan sonra 30 gün açık, sonra aktarma kesinleşir (`409 Imports.RollbackWindowClosed`); parti nesnesinde `canRollback`, `rollbackDeadlineUtc`; liste varsayılan olarak kapanmış partileri (`RolledBack`, `Discarded`, `Expired`) göstermez, `includeClosed=true` ile gelir (bölüm 7.5, 7.11, 7.12, 9.1) | **Uygulandı** (migration yok) |
| Kalan kayıtların tanıtımı (2026-11-17) | `rollback-preview` `blockedItems` öğesine `groupId` (geri alma birimi) ve `record` (ad, tür, hasta, sahip, tarih; yalnız `Clients.Read` + `Pets.Read` ile); liste zincir sırasıyla gruplu (bölüm 7.11) | **Uygulandı** (migration yok; geriye uyumlu ekleme, sıralama değişti) |
| Geri alma süresi 15 gün (2026-11-17) | `ImportBatch.RollbackWindow` 30 → 15 gün; parti nesnesine `rollbackWindowDays` (süre, gün). Satır ve parti saklaması da bu süreyi kullanır (aşağıdaki saklama satırı, bölüm 7.5, 9.1, 10.1) | **Uygulandı** (migration yok) |
| Güncelleme aktarması (ADR-051, 2026-11-17) | Kaynak kimliği (`MusteriNo`, `HayvanNo`) kalıcı eşleme tablosunda; ikinci yedekte önce kaynak kimliğiyle eşleşme; klinik kayıtta uygulama anı mükerrer denetimi; bakiye farkı listesi ve commit seçimi `balanceDifferences`; önizlemede `overlap` özeti; geri almada fark hareketi (bölüm 14) | **Uygulandı** (migration `AddImportSourceLinks`) |
| Satır ve parti saklama (ADR-051 eki, 2026-11-17) | Aktarılmış partinin satırları geri alma süresi dolunca silinir; kapanmış parti (`RolledBack`, `Discarded`, `Expired`) aynı süre sonra kaydıyla silinir; parçalı bakım; ayrı saklama sabiti kalktı (bölüm 10.1) | **Uygulandı** (migration yok) |
| Ürün adı noktasız ı (2026-11-23) | Ürün `Ad` alanında büyük harfle yazılıp Türkçe küçültülmüş kelimeler ("Flexı", "Mavı") sözlükle düzeltilir; sözlükte olmayan şüpheli kelimeye uyarı `Imports.ProductNameSpellingSuspect`. Kayıtlı adlar için DbMigrator `fix-product-names` (bölüm 12.3) | **Uygulandı** (migration yok) |

**Frontend için değişenler (ürün adı noktasız ı, 2026-11-23; geriye uyumlu, bölüm 12.3):**
- Ürün satırının normalize adı düzeltilmiş addır (önizleme, satır listesi, oluşan ürün). Kaynak hücre değişmez.
- Yeni satır kodu `Imports.ProductNameSpellingSuspect` (uyarı, satır aktarılır, ad olduğu gibi kalır); `value` şüpheli kelimelerdir (`, ` ile). Ekran varsayılan mesajı gösterebilir.

**Frontend için değişenler (güncelleme aktarması, 2026-11-17; geriye uyumlu, bölüm 14):**
- Önizlemeye `overlap` (güncelleme özeti) ve `balanceDifferences` (bakiye farkı listesi) eklendi. `overlap.isUpdate = true` iken sayfanın en üstünde "Bu dosya önceki aktarmayla büyük ölçüde örtüşüyor: X yeni müşteri, Y yeni hasta, Z yeni aşı… gelecek; geri kalanı zaten var" özeti gösterilir.
- Commit gövdesine isteğe bağlı `balanceDifferences: "Skip" | "Apply"` (varsayılan `Skip`). Bakiye farkı varsa ekran farkları listeler ve tek seçimle "farkları devir olarak aç" ya da "atla" sunar.
- Yeni satır kodları: `Imports.MatchedBySourceId` (bilgi), `Imports.BalanceDifference` (uyarı). `Imports.BalanceNotAppliedToExisting` artık yalnız dosya içi mükerrer müşteride çıkar.
- `rollback-preview` yanıtına `balanceAdjustments: { delete, keep }`.
- **Saklama değişti (bölüm 10.1):** aktarılmış partinin satırları geri alma süresi dolunca tamamen silinir (`payloadPurgedAtUtc` dolar; `rows`/`errors` `410`, `rollback-preview` sayıları 0). Ekran bu partide "Bu aktarma kesinleşti, satır ayrıntısı saklanmıyor" demeli. `RolledBack`, `Discarded`, `Expired` partiler son hareketten geri alma süresi kadar sonra tamamen silinir (listede görünmez, uçları `404`); "kapanmış/geri alınanları göster" filtresi bunu söylemeli.

**Frontend için değişenler (geri alma süresi ve sade liste, 2026-11-16; bölüm 7.5, 9.1):**
- Parti nesnesine (ayrıntı, liste ve bütün parti yanıtları) `canRollback` (bool) ve `rollbackDeadlineUtc` (UTC, geri alınabilir durumda olmayan partide `null`) eklendi. "Geri al" düğmesi `canRollback` ile gösterilir; son tarih `rollbackDeadlineUtc`'den yazılır. `rollbackDeadlineUtc` geçmişse aktarma kesinleşmiştir. İstemci süreyi kendisi hesaplamaz.
- `POST .../rollback` süre dolmuş partide `409 Imports.RollbackWindowClosed` döner; `rollback-preview` aynı partide `canRollback = false`, `canDeleteUnblockedOnly = false` döner (önizleme okunabilir kalır).
- **Davranış değişikliği:** `GET /imports/batches` `status` verilmeden çağrılınca artık kapanmış partileri (`RolledBack`, `Discarded`, `Expired`) döndürmez; sayfalama ve `totalItems` buna göre hesaplanır. Hepsi için `includeClosed=true`; tek durum için `status=` (verilen durum her zaman uygulanır).

**Frontend için değişenler (dosya notları, 2026-11-16; geriye uyumlu, bölüm 7.2.1):**
- `warnings[]` artık yalnız yükleme yanıtında değil, **parti ayrıntısında** da döner (`GET /imports/batches/{id}`, eşleme, doğrulama, uygulama, geri alma yanıtları; `tables[]` ile birlikte). Notlar yüklemede partiye yazılır; sayfa yenilenince, geçmişten açılınca ya da başka cihazda da gelir. Bu alandan önce yüklenmiş partide `warnings = null`. Listede yine `null`.
- Öğeye isteğe bağlı alanlar eklendi; yoksa yazılmazlar. `message` her notta vardır; alanları olmayan not düz metin gösterilir ve "bilgi" sayılır.
- E-vet notlarının hepsi `Imports.EVetConversion` kodunu taşıyordu; artık her not türünün kendi kodu var (`Imports.EVet.*`, tablo bölüm 7.2.1). `Imports.EVetConversion` kalktı.

**Frontend için değişenler (B1):**
- Yeni izinler `Imports.Read`, `Imports.Manage`, `Imports.Commit` yalnız yönetici düzeyine (Admin, Owner, ClinicAdmin) bağlanır. Seed çalışıp kullanıcı çıkış-giriş yapana kadar bu uçlar `403` döner; menü öğesi izinle gizlenmelidir.
- `POST /imports/batches` B1'de **dosyasız** çalışır (yalnız `requestId`, `name`, `clinicId`); parti `Uploaded` durumunda, satırsız oluşur. Gövde zaten `multipart/form-data`'dır; B2 aynı uca dosya alanlarını ekler (alan adları değişmez). Sihirbaz (F1) B2–B3 sözleşmesi sabitlenene kadar bağlanmamalıdır.
- Parti yanıtındaki tarih alanları UTC, `status` metin (`"Uploaded"` …), sayaçlar `summary.<tablo>` altında (B1'de hepsi 0).
- Mevcut müşteri/hasta/aşı uçlarının sözleşmesi **değişmez** (`Vaccination.ImportBatchId` yalnız veritabanında; okuma DTO'larına eklenmedi).

**Frontend için değişenler (B2):**
- `POST /imports/batches` artık **dosya ister** (`file` XLSX veya `customersFile`/`petsFile`/`vaccinationsFile` CSV); dosyasız iskelet çağrısı `400 Imports.EmptyFile` döner. `requestId`, `name`, `clinicId` alanları değişmedi. Yeni isteğe bağlı alanlar `encoding`, `delimiter`. Yanıt (201/200) parti nesnesine `tables[]` (algılanan sütunlar + önerilen eşleme) ve yalnız yükleme yanıtında `warnings[]` ekler (bölüm 7.2).
- `GET /imports/batches/{id}` ve `PUT .../mapping` yanıtı da `tables[]` taşır (`columns[].mapped` = kayıtlı eşleme, yoksa `null`); parti listesinde `tables` ve `warnings` `null`'dır.
- `PUT /imports/batches/{id}/mapping` kullanılabilir (bölüm 7.3). `GET /imports/template` kullanılabilir (bölüm 7.1; `Imports.Read`).
- Aşı tablosu içeren partide `clinicId` zorunludur (`400 Imports.ClinicRequired`).
- Aynı dosya ikinci kez yüklenirse `409 Imports.DuplicateFile` + `extensions.batchId` (parti çağıranın görebildiği bir partiyse).
- Tür/ırk/renk/aşı **değer eşleme çözücüsü** B2'de iç servis olarak vardır; kullanıcıya dönük "eşlenemeyen değerler" listesi B3 `preview` ile gelir. `PUT mapping` yalnız hedefin varlığını/aktifliğini doğrular.
- Taslak silinince (`DELETE`) hazırlık satırları da silinir; parti `payloadPurgedAtUtc` ile görünür ve `tables[].columns` boş döner.
- Aktarma kapsamı yalnız veri okumadır: bu dilimde müşteri/hasta/aşı kaydı **oluşmaz**; doğrulama (B3) ve uygulama (B4) sonraki dilimlerdir.

**Frontend için değişenler (B3):**
- ~~`POST /imports/batches/{id}/validate` **senkron** çalışır ve `200` + güncel parti döner~~ — **K13 ile değişti** (aşağıda "Frontend için değişenler (K13)"): doğrulama artık arka plan işidir, `202` + `Validating` döner ve sonuç `progress` yoklanarak beklenir.
- Doğrulama bitince `summary.<tablo>` `valid/warning/error/willCreate/willMatch/willSkip` alanları dolar. Değişmezler: `valid + warning + error = total`; `willCreate + willMatch + willSkip = valid + warning`.
- `GET .../preview`, `GET .../rows` ve `GET .../errors` doğrulaması bitmiş partide çalışır (`ValidationFailed` dahil; dosya düzeyi nedenler `blockers` içindedir). Eşleme değişince parti `Mapped`'a düşer ve bu üç uç `409 Imports.InvalidState` döner (sonuç güncel değil).
- Satır sorunları `{ severity: "Info|Warning|Error", code, field, message, value? }` biçimindedir; kural kodlarının tam listesi ve davranışı bölüm 6.4'te, hata kodları bölüm 8'dedir.
- `reminderImpact` yalnız bilgidir: içe aktarılan aşılar varsayılan olarak hatırlatma dışıdır (bölüm 6.3); sayılar çağrı anındaki saate göre hesaplanır.
- `GET .../errors` hata raporunu `xlsx`/`csv` dosya olarak indirir. Satır verisi temizlenmiş partide `rows`/`errors` `410 Imports.PayloadPurged` döner; `preview` yalnız sayıları verir.
- B3 ürün tablolarına (müşteri/hasta/aşı) **hiçbir şey yazmaz**; uygulama (B4), geri alma ve temizlik işi (B5) sonraki dilimlerdir. B3'te yeni migration yoktur.

**Frontend için değişenler (B4):**
- `POST /imports/batches/{id}/commit` kullanılabilir (bölüm 7.9). Gövde `{ validationId, onErrors }`; yeni iş `202` + parti (`Committing`), aynı `validationId` ile tekrar `200` + aynı parti (yeni iş başlamaz). Önkoşul önizlemedeki `canCommit` ile **aynı kuraldır**; tutmuyorsa `409 Imports.CommitBlocked` (+ `extensions.blockers`).
- İlerleme için **`GET .../progress`** yoklanır (önerilen 2 sn; bölüm 7.14). Taslaktaki "parti nesnesinde `progress` alanı" yerine ayrı, hafif uç seçildi (parti ayrıntısı tablo/sütun bilgisini de okur; 2 sn'lik yoklamaya uygun değil). Parti nesnesine alan eklenmedi.
- Uygulama **arka planda** sürer: sekme kapansa, istemci kopsa da biter. Son durum `Committed` (satır hataları olsa da) veya `CommitFailed` (beklenmeyen hata; uygulanmış satırlar korunur).
- Uygulama sonrası `summary.<tablo>` `created/matched/skipped/failed` dolar; değişmez: `created + matched + skipped + failed = total`. **Doğrulama hatalı satırlar `skipped` sayılır** (`[K2]`; ayrıştırmak için `error` sayacı). `GET .../rows?status=Created|Matched|Skipped|Failed` ve satırın `apply.targetId` alanı (oluşan/eşleşen kayıt kimliği) dolar.
- Önizleme (`GET .../preview`) uygulama başladıktan sonra `reminderImpact`'i **gerçek içe aktarılmış aşılardan** hesaplar (bölüm 6.3); `release-reminders` onayındaki `confirmEmailCount` bu sayıdır.
- `POST .../release-reminders` kullanılabilir (bölüm 7.10); yanıt gövdesi `{ batch, reminderImpact, alreadyReleased, note }`.
- Yeni hata kodları: `Imports.CommitBlocked` (409), `Imports.AccessDenied` (403; commit için ek `Clients/Pets/Vaccinations.Create` izni yok). Satır düzeyi yeni kodlar: `Imports.OwnerUnitFailed`, `Imports.MatchedAtCommit`, `Imports.ApplyFailed` (bölüm 6.5).
- B4'te yeni migration **yoktur** (B1 alanları yeterli: kira, sayaçlar, satır sonucu, `Vaccinations.ImportBatchId`, `RemindersReleasedAtUtc`).

**Frontend için değişenler (B5):**
- `GET .../rollback-preview` kullanılabilir (bölüm 7.11). İzin taslaktaki `Imports.Read` yerine **`Imports.Commit`**dir (yıkıcı işlemin ön adımı; kayıt kimlikleri döner). Yanıt şekli taslaktan farklıdır: `blocked` artık sayılardır, engelli kayıt listesi `blockedItems` (en çok 200; `blockedItemsTruncated`), ayrıca `canRollback`, `canDeleteUnblockedOnly`, `rolledBack`, `warnings` eklendi.
- `POST .../rollback` kullanılabilir (bölüm 7.12). Gövdeye **`requestId` (zorunlu)** eklendi; `reason` zorunlu (≤ 500). `blockedPolicy` değerleri `Fail` (varsayılan) | **`DeleteUnblockedOnly`** (taslaktaki `KeepBlocked` adı değişti). Yeni iş `202` + parti (`RollingBack`), aynı `requestId` ile tekrar `200` + parti. Engel varsa ve politika `Fail` ise `409 Imports.RollbackBlocked` (+ `extensions.blocked`, `extensions.blockedItems`).
- İlerleme yine `GET .../progress` ile yoklanır: `RollingBack` iken `phase = "RollingBack"`, `processed`/`total` geri alma satırlarıdır (bölüm 7.14); yanıta `rolledBackAtUtc` eklendi.
- Son durumlar: `RolledBack` (partinin oluşturduğu kayıtların hepsi silindi), `PartiallyRolledBack` (bağı olanlar kaldı), `RollbackFailed` (yeniden denenebilir; `Fail` politikasında iş başlarken engel çıktıysa da bu durum). Parti özetindeki `created` sayaçları tarihçe olarak kalır; silinen/kalan sayıları `rollback-preview.rolledBack` ve satırların `RolledBack`/`Kept` uygulama durumu verir.
- Geri alma onay ekranı: `warnings` içinde `Imports.PetEditsNotTracked` (hayvan düzenlemeleri izlenemez, silinen hayvandaki düzenleme kaybolur; tasarım §9.3) ve `Imports.RemindersAlreadyReleased` (gönderilmiş hatırlatma e-postaları geri alınamaz) gösterilmelidir.
- `Expired` (7 gün hareketsiz taslak) partide hazırlık satırları **hemen** silinir (`Discarded` gibi; `payloadPurgedAtUtc` dolar). Uygulanmış/geri alınmış partilerde satır verisi son durum değişikliğinden 30 gün sonra temizlenir; temizlenen partide `rows`/`errors` `410 Imports.PayloadPurged` döner (davranış B3'ten beri aynı, artık işçi çalışıyor).
- B5'te yeni migration **yoktur**: geri alma isteği (`requestId`, politika) parti seçeneklerinde (`OptionsJson`) saklanır.

**Frontend için değişenler (K13 — doğrulama arka planda; geriye dönük KIRICI değişiklik):**
- `POST /imports/batches/{id}/validate` artık **hemen döner**: yeni iş `202 Accepted` + parti (`status = "Validating"`, `validationId = null`, sayaçlar eski/sıfır); parti zaten `Validating` ise (kuyrukta veya işçide) **`200` + aynı parti**, yeni iş başlamaz (çift tıklama güvenli). Gövde yok, `Location` yok. Hata kodları değişmedi (`404 Imports.BatchNotFound`, `409 Imports.InvalidState`, `409 Imports.AnotherJobRunning`, `400 Imports.MappingIncomplete`, `409 Imports.ConcurrencyConflict`); `500` artık istekte değil, işte olur (parti `ValidationFailed`).
- **Sihirbazın değişmesi gereken yeri:** eski kod `validate` yanıtını sonuç sayıyordu (`status`, `summary`, `validationId`). Yeni akış: `POST validate` → `GET .../progress` yokla (önerilen 1–2 sn; `phase = "Validating"`, `processed`/`total` satır, `leaseActive`) → `status` `Validating` dışına çıkınca (`Validated` | `ValidationFailed`) `GET .../{id}` ve `GET .../preview` oku. `validationId` (commit anahtarı) yalnız bu son okumadan alınır. Sekme kapanıp açılırsa parti `Validating` ise aynı yoklamaya dönülür (iş sürer).
- **Geçiş sinyali:** sürüm alanı eklenmedi; istemci yanıt koduyla ayırt edebilir: `202` (veya `200` + `status = "Validating"`) = arka plan sözleşmesi. Eski (senkron) istemci `200`'ü sonuç sanıp `status = "Validating"` görür; ön yüz bu dilimle birlikte güncellenmelidir (F1 sonraki iş).
- `Validating` iken: `preview`/`rows`/`errors` `409 Imports.InvalidState` (sonuç hazır değil; değişmedi), `PUT mapping`, `DELETE` ve `commit` `409 Imports.InvalidState`. Doğrulama **iptal edilemez** (iptal ucu yok); bitmesi beklenir veya eşleme bittikten sonra değiştirilip yeniden doğrulanır. Kiracıda tek aktif iş kuralı aynıdır (`409 Imports.AnotherJobRunning`).
- Sonuç kümesi **değişmedi**: satır kuralları, mükerrer/çip/bağlantı, Türkçe duyarlı ad anahtarları, `reminderImpact`, sorun kodları, sayaçlar ve değişmezler B3 ile birebir aynıdır (kural kodu tek yerde: `ImportValidationRunner` + `ImportValidationEngine`; yalnız çalışma biçimi değişti). Bugün/tarih kuralları işin çalıştığı ana göre hesaplanır (eskiden istek anı; fark saniyelerdir).
- K13'te yeni migration **yoktur** (`Validating` durumu, kira sütunları ve tek-aktif-iş indeksi B1'den beri vardır).

**Frontend için değişenler (TIER-021 — kaynak program profilleri; geriye uyumlu ekleme):**
- Yükleme öncesi "Hangi programdan geliyorsunuz?" seçenekleri `GET /imports/source-profiles` ile okunur (bölüm 7.15; `Imports.Read`, her pakette). Liste: `Generic` (Genel Excel / CSV), `Kolayvet`, `EVet`. `Kolayvet` 2026-11-22'de gizlenmişti; gerçek dışa aktarma dosyası görülünce yeniden açıldı (2026-11-28, bölüm 15). Seçenek adları ve not metni sunucudan gelir; istemci kopyalamaz.
- Seçilen profil `POST /imports/batches` gövdesinde `sourceProfile` alanıyla gönderilir (isteğe bağlı; yoksa `Generic`). Geçersiz değer `400 Validation.FluentValidation`. Aynı `requestId` ile farklı `sourceProfile` gelirse `409 Imports.RequestIdConflict`.
- Parti nesnesine (ayrıntı, liste, yükleme ve eşleme yanıtı) `sourceProfile` eklendi. Profil yüklemeden sonra değişmez; başka profil için dosya yeniden yüklenir (taslak silinebilir).
- `tables[].columns[].confidence` yeni değer alabilir: **`Profile`** (seçilen programın hazır eşlemesi). Sıra: `Exact` → `Profile` → `Alias`. Profil eşlemelerinin hepsi şu an **doğrulanmamıştır** (`verified = false`); ekran bunu kullanıcıya söylemeli ve eşlemeyi her zaman düzeltilebilir bırakmalıdır.
- Profil seçimi içe aktarmayı hiçbir pakette kilitlemez; yeni izin yoktur.

**Frontend için değişenler (E-vet yedeği, 2026-11-11; geriye uyumlu ekleme, bölüm 13):**
- `sourceProfile = EVet` iken `file` E-vet'in **Genel > Yedek Al** Excel dosyası olabilir; sunucu onu eşleme adımından önce kanonik tablolara çevirir (müşteri, hasta, aşı, klinik geçmiş, randevu). Sütunlar kanonik adlarla gelir (`confidence = Exact`); kullanıcı eşleme yapmaz, yalnız değer eşlemesi (tür, aşı adı) gerekebilir.
- Yedekle birlikte üç isteğe bağlı CSV alanı: `productsFile` (E-vet Rapor > Depo > Ürün Listesi; gruplu biçim çözülür), **`evetPatientReportFile`** (Rapor > Genel > Hasta Listesi; hasta → müşteri protokolü), **`evetVaccineReportFile`** (Rapor > Resmi > Aşı Bilgi; seri no ve ürün adı). Yeni alanlar yalnız `EVet` profilinde ve yedekle birlikte kabul edilir; aksi `400 Imports.UnsupportedFile`. `EVet` dışında `file` ile CSV birlikte gönderilemez (değişmedi).
- Yükleme yanıtının `warnings[]` dizisindeki `Imports.EVet.*` öğeleri dönüştürmenin özetini verir (bağlantı kaynağı, atlanan görevler ve nedenleri, sonraki aşı tarihi sayısı, seri eşleşmesi, pasif ürün). (2026-11-16'ya dek hepsi `Imports.EVetConversion` kodunu taşıyordu; kodlar ve türleri bölüm 7.2.1.)
- `GET /imports/source-profiles`: E-vet profilinin notu ve eşlemeleri gerçek dosyaya göre güncellendi, `verified = true`.
- Yeni kanonik alanlar (her profilde, şablonda da): müşteri `KimlikNo`, `VergiDairesi`, `Durum`; hasta `Alerji`, `Durum`, `VefatTarihi` (bölüm 4.3). Yeni satır kodları: `Imports.TaxIdInvalid`, `Imports.StatusUnrecognized`, `Imports.InactiveClient`, `Imports.DeceasedDateIgnored` (bölüm 6.4).
- **Davranış değişiklikleri:** klinik geçmişte yalnız kilo (> 0) veya ateş taşıyan satır artık boş sayılmaz (`ClinicalRecordEmpty` değişti, bölüm 12.3); hastaya bağlanan tablolarda `Tur` boşsa sahibin aynı adlı tek hastası bağlanır (bölüm 6.4); satır tavanları tablo başına 50.000, parti toplamı 100.000 oldu (bölüm 4.1).
- Yeni migration ve izin yoktur.

**Frontend için değişenler (devir alacağı, 2026-11-11; ADR-048 T3 eki):**
- `AcikBakiye < 0` artık aktarılır: yeni oluşan müşteriye tutarın mutlak değeri kadar **devir alacağı** açılır (bölüm 12.5). Satır kodu `Imports.CreditBalanceNotImported` **kaldırıldı**; eksi bakiye satır kodu üretmez (artı bakiyeyle aynı). Sihirbazdaki alan ipucu ve kod etiketi buna göre güncellenmeli.
- Kredi okuma DTO'su (`GET /clients/{id}/credits`): `source` yeni değer `OpeningBalance`; `sourcePaymentId` artık **nullable** (devir alacağında `null`); yeni alan `isImported` (bool). Ücretin tahsis listesinde devir alacağından yapılan mahsup satırının `paymentId`, `paidAtUtc`, `method` alanları `null`dur. Ayrıntı `CLIENT_CREDIT_API_CONTRACT.md` §13. Arayüz etiketi: "Devir alacağı (eski program)".
- `rollback-preview` `openingBalances` sayacı devir ücreti **ve** devir alacağını birlikte sayar (müşterinin eki). Yeni neden kodu yok: kullanılmış alacak `OpeningBalanceChanged` ile müşteriyi tutar (bölüm 12.9).
- Migration `AddImportedClientCredits`; yeni izin yok.

**Frontend için değişenler (E-vet geçmiş görevleri, 2026-11-12; geriye uyumlu, bölüm 13.2):**
- E-vet yedeğinde geçmişte kalan aşı dışı görevler (kontrol, kısırlaştırma, operasyon, taburcu, dikiş alma, tetkik…) artık atlanmaz; **klinik geçmiş** tablosuna satır olarak eklenir. `KayitTuru` görev tipidir; `Not` ilk satırı `E-vet görevi: Tamamlandı` ya da `E-vet görevi: Gelmedi`, ardından `; ` ile görevin bilgi ve açıklama metni.
- Bu satırlar klinik geçmiş tablosunda muayene satırlarıyla birlikte durur. Satır numarası çakışmasın diye `rowNumber = 1.000.000 + Randevu Listesi Excel satırı` olur (ör. `1000245` → Randevu Listesi satır 245). Hata listesinde 1.000.000 üstü numara görülürse ekran "Randevu Listesi satır N" diye gösterebilir; göstermezse de bilgi kaybı yoktur.
- Yükleme uyarısı (`Imports.EVetConversion`) geçmiş görevden oluşan klinik kayıt sayısını (tamamlanmış / gelinmemiş) ayrıca verir. Yeni alan, kod, izin ve migration yoktur.

**Frontend için değişenler (eksik alanlar, 2026-11-12; geriye uyumlu):**
- Yeni kanonik alanlar (her profilde, şablonda da): müşteri **`Not`** (en çok 4000 karakter, yeni müşterinin notu olur); ürün **`KdvOrani`** (0–100, `%` işareti ve ondalık virgül kabul edilir) ve **`AlisFiyati`** (TL, satış fiyatıyla aynı biçim). Sihirbaz alan etiketleri ve ipuçları eklenmeli.
- Yeni satır kodları (uyarı, satır aktarılır): `Imports.VatRateInvalid` (oran okunamadı; ürün klinik varsayılan KDV'siyle aktarılır), `Imports.PurchasePriceInvalid` (alış fiyatı okunamadı; boş aktarılır). `Not` sınır aşımı mevcut `Imports.FieldTooLong` (hata).
- Eşleşen (mevcut) müşteri ve ürünün notu, KDV'si ve alış fiyatı **değiştirilmez** (eşleşen kayda yazılmaz kuralı, bölüm 1).
- Ürün ve müşteri ekranlarındaki yeni alanlar: `BATCH_STOCK_API_CONTRACT.md` §2.1, `PET_STATUS_CLIENT_CONTACT_API_CONTRACT.md` §2.1.

## 1) Kapsam ve sınırlar

- **Var:** Müşteri (`Client`), hasta (`Pet`) ve **uygulanmış** aşı geçmişi (`Vaccination`, `Status = Applied`).
- **Tam geçiş (ADR-048, bölüm 12):** klinik geçmiş (salt okunur metin kayıt), açık bakiye (devir ücreti), hesap hareketleri (salt okunur), gelecek randevular, ürün/hizmet kartları. Aşağıdaki "Yok" listesi bölüm 12 ile daraldı.
- **Yok (ilk sürüm):** muayene, tedavi, reçete, lab, yatış, randevu, geliş, ücret, ödeme, stok, uygulama kaydı (`Administration`; stok düşer, bu yüzden bilinçli olarak dışarıda), planlı (`Scheduled`) aşı.
- Kiracı yalnızca JWT/bağlamdan çözülür; istekte `tenantId` yoktur. Müşteri ve hasta **kiracı geneli**dir (klinik filtresi yok); aşı kaydı için tek bir `clinicId` partide seçilir (bölüm 4.3).
- İçe aktarma, mevcut oluşturma yollarının kurallarını **yeniden yazmaz**: telefon normalizasyonu (`TurkishMobilePhone`), e-posta/ad kuralları, müşteri ve hayvan mükerrer kontrolü, tür/ırk doğrulaması, abonelik yazma koruması, outbox olayları aynen uygulanır. Yalnız aşı **tarih penceresi** içe aktarmaya özgüdür (bölüm 6.3).

## 2) Yetki (yeni izinler) `[K8]`

Seed ile gelir (`PermissionCatalog` + `RolePermissionBindingSeeder`); varsayılan olarak yalnız **yönetici düzeyi** rollere (`Admin`, `Owner`, `ClinicAdmin`; `*.Correct` izinleriyle aynı hiza) bağlanır. `Veteriner` ve `Sekreter` almaz. Mevcut özel roller elle almalıdır. Seed yalnız birleşik `main`'den çalıştırılır; sonrasında çıkış-giriş gerekir.

| İzin | Uçlar |
|------|-------|
| `Imports.Read` | Parti listesi/ayrıntısı, önizleme, satırlar, hata raporu, şablon indirme |
| `Imports.Manage` | Parti oluşturma (yükleme), eşleme, doğrulama, taslağı silme |
| `Imports.Commit` | Onaylayıp uygulama, hatırlatmaları açma, geri alma |

Ek zorunlu izinler (yetki yükseltmeyi önlemek için): `commit` çağıranın `Clients.Create` (müşteri içeren parti), `Pets.Create` (hasta içeren parti), `Vaccinations.Create` (aşı içeren parti) izinlerine de sahip olmasını gerektirir; biri eksikse `403`. Başka kiracının partisi `404` döner.

## 3) Yaşam döngüsü

Parti durumları (`status`): `Uploaded` → `Mapped` → `Validating` → `Validated` | `ValidationFailed` → `Committing` → `Committed` | `CommitFailed`; `Committed` → `RollingBack` → `RolledBack` | `PartiallyRolledBack` | `RollbackFailed`; taslak aşamalarından `Discarded`; 7 gün hareketsiz taslak `Expired`.

**Geçiş tablosu (B1, domain'de tek yer: `ImportBatch`).** Tabloda olmayan her geçiş `409 Imports.InvalidState` döner; iki istek aynı partiyi aynı anda değiştirirse ikincisi `409 Imports.ConcurrencyConflict` (rowversion).

| İşlem | Kaynak durum(lar) | Hedef |
|-------|-------------------|-------|
| Oluştur | — | `Uploaded` |
| Eşleme kaydet | `Uploaded`, `Mapped`, `Validated`, `ValidationFailed` | `Mapped` (önceki `validationId` geçersizleşir) |
| Doğrulama başlat (istek; K13) | `Mapped`, `Validated`, `ValidationFailed` | `Validating` (kuyrukta, kira boş) |
| Doğrulama işini al (işçi) | `Validating` + kira boş/dolmuş (çökme sonrası devralma) veya kendi kirası | `Validating` (kira işçide) |
| Doğrulama bitti | `Validating` | `Validated` (yeni `validationId`) \| `ValidationFailed` |
| Uygula | `Validated` + güncel `validationId` (aksi `Imports.ValidationStale`) | `Committing` |
| Uygulama bitti | `Committing` | `Committed` \| `CommitFailed` |
| Geri al | `Committed`, `PartiallyRolledBack`, `CommitFailed`, `RollbackFailed` (yeniden deneme) | `RollingBack` |
| Geri alma bitti | `RollingBack` | `RolledBack` \| `PartiallyRolledBack` \| `RollbackFailed` |
| Hatırlatmaları serbest bırak | `Committed`, `PartiallyRolledBack`; yalnız bir kez | durum değişmez, `remindersReleasedAtUtc` dolar |
| Taslağı sil | `Uploaded`, `Mapped`, `Validated`, `ValidationFailed` | `Discarded` |
| Süre doldu | taslak durumları + son hareketten ≥ 7 gün | `Expired` (hazırlık satırları aynı işlemde silinir; B5 bakım işi) |

Taslak = `Uploaded`, `Mapped`, `Validating`, `Validated`, `ValidationFailed` (açık taslak sınırı için sayılır). Aktif iş = `Validating`, `Committing`, `RollingBack`. Son durumlar: `Committed` (geri alınabilir), `RolledBack`, `Discarded`, `Expired`. Kiracı başına en fazla **5 açık taslak** (`409 Imports.TooManyOpenDrafts`; uygulama düzeyi sınır, eşzamanlı iki istekte 6. oluşabilir).

- Doğrulama (K13), uygulama ve geri alma **arka plan işidir** (`202 Accepted`); istemci `GET /imports/batches/{id}/progress` ile durumu ve ilerlemeyi yoklar (önerilen aralık 2 sn; bölüm 7.14). (B3'te doğrulama senkrondu.)
- Aynı kiracıda aynı anda **tek** aktif iş (`Validating`, `Committing`, `RollingBack`) olabilir; ikincisi `409 Imports.AnotherJobRunning`.
- Doğrulama tekrarlanabilir (eşleme değişince); her doğrulama yeni bir `validationId` üretir. `commit` yalnız en son `validationId` ile kabul edilir.

## 4) Girdi biçimi

### 4.1 Dosya biçimi

| Konu | Kural |
|------|-------|
| Biçim | `.xlsx` (tercih) ve `.csv`. `.xls`, `.xlsm` (makro), parolalı dosya reddedilir (`Imports.UnsupportedFile`). İçerik uzantıya değil **imzaya** göre doğrulanır (xlsx = zip `PK`). |
| Tablolar | Üç mantıksal tablo: **müşteri**, **hasta**, **aşı**. XLSX'te tek dosyada üç sayfa (`Musteriler`, `Hastalar`, `Asilar`; eski şablonun `Hayvanlar` sayfası da tanınır); CSV'de her tablo ayrı dosya. Parti en az bir tablo içerir; hasta tablosu müşteri tablosuna veya kiracıdaki mevcut müşterilere, aşı tablosu hasta tablosuna veya mevcut hastalara bağlanır. |
| CSV kodlama | UTF-8 (BOM'lu/BOM'suz). BOM yoksa ve UTF-8 geçersizse Windows-1254 denenir; istek `encoding` alanıyla zorlanabilir. Karakter bozulması (`�`) varsa `Imports.EncodingSuspect` uyarısı. |
| CSV ayırıcı | Otomatik: `;` `,` `\t` (Türkçe Excel `;` üretir); `delimiter` ile zorlanabilir. Tırnaklı alanlar RFC 4180. |
| Başlık | İlk dolu satır başlıktır. Başlık eşleştirme: büyük/küçük harf ve Türkçe harf farkı yok sayılır (`Telefon`, `telefon`, `TELEFON`, `Mikrocip` = `Mikroçip`). |
| Boyut | Dosya ≤ **10 MB**; tablo başına ≤ **50.000** veri satırı, parti toplamı ≤ **100.000** (2026-11-11; önce 10.000 / 25.000: E-vet yedeğinde randevu sayfası 28 bin satır) (`Imports.FileTooLarge`, `Imports.TooManyRows`). Sayılar pilot hacmine göredir (5–10 bin hasta); değerler yapılandırılabilir. Deneme kiracısında ayrı sınır yoktur (2026-11-30); tavanlar her kiracıda aynıdır (`TRIAL_LIMITS_API_CONTRACT.md` K4). |
| Boş satırlar | Tamamen boş satırlar sayılmaz ve yok sayılır. |
| Formül/Biçim | XLSX'te hücrenin **görüntülenen/önbellek değeri** okunur; formül çalıştırılmaz. Dış bağlantılar yok sayılır. |

**B2 okuyucu ayrıntıları (uygulandı):**

| Konu | Kural |
|------|-------|
| Alan–biçim eşleşmesi | `file` yalnız `.xlsx`; `customersFile`/`petsFile`/`vaccinationsFile` yalnız `.csv`. `file` ile CSV alanları birlikte verilemez (istisna: E-vet profilinde yedek + `productsFile` ve E-vet raporları, bölüm 13). Hiç dosya yoksa `Imports.EmptyFile`, boş (0 bayt) dosya `Imports.EmptyFile`. Başka uzantı (`.xls`, `.xlsm`, `.txt`…) `Imports.UnsupportedFile`. |
| İmza / MIME | İçerik uzantıya değil imzaya bakılır: xlsx = zip (`PK\x03\x04`); OLE2 imzası (`D0 CF 11 E0`: eski `.xls` veya parolalı xlsx) reddedilir; CSV'de zip/OLE/PDF/EXE imzası veya NUL bayt (ilk 8 KB) reddedilir. `Content-Type` güvenilmez ama verilmişse izinli kümede olmalıdır (xlsx: `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`, `application/octet-stream`, `application/zip`, `application/x-zip-compressed`; csv: `text/csv`, `application/csv`, `text/plain`, `text/comma-separated-values`, `application/vnd.ms-excel`, `application/octet-stream`); aksi `Imports.UnsupportedFile`. |
| XLSX güvenliği | Dosya belleğe alınmadan önce zip denetlenir: giriş sayısı ≤ 1.000, **gerçek** açılmış boyut ≤ 100 MB (başlıktaki boyuta güvenilmez; zip bombası), `vbaProject.bin` (makro) varsa veya XML parçalarında `<!DOCTYPE`/`<!ENTITY` varsa (XXE) `Imports.UnsupportedFile`. Dış bağlantı parçaları okunmaz. Çalışma kitabında en çok 20 sayfa. |
| XLSX sayfaları | Sayfa adları katlanarak (bölüm 5 katlaması) tanınır: `Musteriler`/`Musteri`/`Customers` = müşteri; `Hastalar`/`Hasta`/`Hayvanlar`/`Hayvan`/`Pets` = hasta; `Asilar`/`Asi`/`Vaccinations` = aşı. Tanınmayan sayfalar (örn. `Aciklama`) yok sayılır; hiçbiri tanınmazsa `Imports.UnsupportedFile` (tek sayfalı düz liste ilk sürümde yok, K1). Yalnız başlığı olan, veri satırı olmayan sayfa atlanır ve `Imports.TableEmpty` uyarısı verilir; hiçbir tabloda veri yoksa `Imports.EmptyFile`. |
| Tavanlar | Başlık sütunu ≤ 60; tek hücre ≤ 10.000 karakter; tablo başına ≤ 50.000, toplam ≤ 100.000 veri satırı (boş satırlar sayılmaz). Aşımda dosya reddedilir: boyut/hücre `Imports.FileTooLarge`, satır `Imports.TooManyRows`, sütun `Imports.UnsupportedFile`. Satır sayısı okunurken sayılır, aşıldığı anda okuma durur. Deneme kiracısında da aynı tavan ve kod geçerlidir (2026-11-30). Tavanlar `Imports:Limits` yapılandırmasıyla değişir; istek gövdesi üst sınırı (7 dosya için 72 MB) aşılırsa taşıma katmanı `413` döner. |
| Formül / enjeksiyon | Formül hücresinde yalnız dosyadaki önbellek değeri okunur (yoksa boş); formül **hiçbir zaman** değerlendirilmez. `=`, `+`, `-`, `@` ile başlayan metin hücresi (örn. `+90 532…`, `-5`) düz **metin** olarak, olduğu gibi saklanır; yorumlanmaz. Dışarı yazılan dosyalarda (şablon, hata raporu) bu karakterlerle başlayan metin hücrelerinin başına `'` eklenir. |
| Hücre değerleri | Satır kaynağı `başlık → metin` sözlüğü olarak saklanır (`SourceJson`). XLSX: metin olduğu gibi; sayı değişmez kültürle (bilimsel gösterim yok, `5321234567`); tarih hücresi `yyyy-MM-dd` (saat varsa `yyyy-MM-ddTHH:mm:ss`); mantıksal `true`/`false`; hata hücresi (`#N/A`) boş. Yalnız boşluk içeren hücre boştur (`null`). |
| Başlık sütunları | İlk dolu satır başlıktır. Başlığı boş sütun: verisi yoksa yok sayılır, varsa `Sütun N` adı verilir. Yinelenen başlık `Ad (2)`, `Ad (3)` olur. Başlık 200 karaktere kırpılır. |
| Satır numarası | Kullanıcıya gösterilen `rowNumber`: XLSX'te Excel satır numarası; CSV'de kayıt sırası (başlık dahil, boş kayıtlar sayılır). |
| CSV kodlama | BOM varsa (UTF-8, UTF-16) o kullanılır. BOM yoksa katı UTF-8 denenir, geçersizse Windows-1254. `encoding` alanıyla zorlanırsa (`utf-8`, `windows-1254`) çözümleme bozulmuşsa (`�`) `Imports.EncodingSuspect` uyarısı verilir (hata değil). |
| CSV ayırıcı | `delimiter` alanı yoksa ilk 20 kayıtta `;` `,` sekme adayları denenir; başlıkla aynı alan sayısına sahip kayıt sayısı en yüksek olan seçilir (eşitlikte `;`, `,`, sekme sırası). `delimiter` değerleri: `;` `,` `\t` (`semicolon`, `comma`, `tab` de kabul). Tırnaklı alanlar RFC 4180 (tırnak içinde ayırıcı, satır sonu ve `""`). |
| İçerik özeti | Tek `file`: dosyanın SHA-256'sı (küçük harf hex). CSV alanları: `customers=<h>;pets=<h>;vaccinations=<h>` (verilmeyen alan atlanır) metninin SHA-256'sı. `encoding`/`delimiter` özete girmez. |

### 4.2 Şablon (yönetici indirir)

`GET /imports/template?format=xlsx` (üç sayfa + `Aciklama` sayfası: kolon açıklamaları, örnek satır, kabul edilen değerler) ve `?format=csv&table=customers|pets|vaccinations`. Şablon başlıkları aşağıdaki **kanonik başlıklardır**; ayrıca kanonik başlıklar için kabul edilen takma adlar (`aliases`) sütun eşleme önerisinde kullanılır.

**Şablon başlığı ve API anahtarı (ADR-022, uygulandı):** hasta numarası ve adı şablonda `HastaNo` / `HastaAdi` başlığıyla yazılır (veri sayfası, CSV, `Aciklama`). API'deki kanonik alan anahtarı (eşleme isteği `columns`, yanıttaki `suggested`/`mapped`, satır sorunu `field`) **değişmeden** `HayvanNo` / `HayvanAdi` kalır; kırıcı değişiklik yoktur. Öneride hem şablon başlığı (`HastaNo`, `HastaAdi`) hem eski şablonun başlığı (`HayvanNo`, `HayvanAdi`) `Exact` eşleşir; `Hayvan No`, `Hayvan Adı` vb. takma adlar korunur, katlama kuralı aynıdır. Aşağıdaki tablolarda `HayvanNo`/`HayvanAdi` satırlarının şablon başlığı `HastaNo`/`HastaAdi`dır; diğer alanlarda başlık = anahtar. Kullanıcıya dönen okunabilir metinler (`Imports.MappingIncomplete` eksik alan listesi, `Imports.PetLinkUnavailable` mesajı) şablon başlığını kullanır.

**B2 şablon içeriği (uygulandı):** XLSX'te `Musteriler`, `Hastalar`, `Asilar` sayfaları yalnız **kanonik başlık satırını** taşır (sabit satır, filtre yok); örnek veri **veri sayfalarında yoktur** (şablon doldurulmadan yüklenirse sahte kayıt oluşmasın). `Aciklama` sayfası her kanonik başlık için tablo, zorunluluk, kural açıklaması ve örnek değer verir. Telefon, mikroçip, numara ve tarih sütunları metin biçimlidir (baştaki 0 ve 15 haneli çip kaybolmasın; tarih yerel biçime çevrilmesin). `format=csv` `table` ister; dosya UTF-8 BOM'lu, `;` ayırıcılı, yalnız başlık satırı. Dosya adları `vetinity-iceaktar-sablon.xlsx` ve `vetinity-iceaktar-<musteriler|hastalar|asilar>.csv`. Eksik/geçersiz `format` veya `table` `400 Validation.FluentValidation`.

**Sütun eşleme (mapping) `[K1]`:** Pilot kliniğin gerçek dosya biçimi bilinmiyor. Bu yüzden iki yol birlikte desteklenir: (a) şablona uyan dosya yüklenir, eşleme otomatik; (b) kliniğin kendi dosyası yüklenir, başlıklar otomatik önerilir (kanonik ad + takma ad, katlanmış karşılaştırma) ve kullanıcı eşlemeyi düzeltir. Kaynak sütun birden fazla kanonik alana eşlenemez; zorunlu kanonik alan eşlenmemişse `validate` reddedilir (`Imports.MappingIncomplete`). Eşleme parti kaydında saklanır (`PUT .../mapping`).

### 4.3 Kanonik alanlar

**Müşteri tablosu (`customers`)**

| Kanonik başlık | Zorunlu | Kural |
|----------------|---------|-------|
| `MusteriNo` | Hayır* | Kliniğin eski sistemindeki müşteri referansı. Hasta tablosundan bağlantı için tercih edilen anahtar. Dosya içinde benzersiz olmalı (aksi `Imports.DuplicateReference`). *Hasta tablosu müşteriye `MusteriNo` ile bağlanacaksa zorunlu. |
| `AdSoyad` | **Evet** | 2–300 karakter (mevcut müşteri kuralı); baştaki/sondaki boşluk kırpılır, art arda boşluk teke iner. |
| `Telefon` | Hayır (önerilir) | Türkiye cep standardı: `05XXXXXXXXX`, `5XXXXXXXXX`, `+90 5XX XXX XX XX`, `905XXXXXXXXX` → `905XXXXXXXXX`. Sabit hat/yabancı/geçersiz → **uyarı**, telefon boş aktarılır, özgün değer raporda görünür `[K5]`. Excel sayı hücresindeki `5321234567` (baştaki 0 kaybı) kabul edilir. |
| `Eposta` | Hayır | Mevcut müşteri e-posta kuralı (≤ 320, geçerli adres, küçük harfe çevrilir). Geçersiz → **uyarı**, e-posta boş aktarılır. |
| `Adres` | Hayır | ≤ 500 karakter; fazlası hata. |
| `KimlikNo` | Hayır | Fatura kimliği (ADR-036; boşluklar atılır). 11 hane geçerli TCKN → bireysel (`NationalId`); 10 hane geçerli VKN → kurumsal (`TaxNumber`, unvan = `AdSoyad`, vergi dairesi `VergiDairesi`). Geçersiz → **uyarı** `Imports.TaxIdInvalid`, müşteri kimliksiz aktarılır. Kural `TurkishTaxIdentity` / `Client.ApplyInvoicingIdentity`. Yalnız oluşturulan müşteriye yazılır (eşleşen mevcut müşteri ezilmez, K4). |
| `VergiDairesi` | Hayır | ≤ 100; yalnız `KimlikNo` geçerli VKN ise kullanılır. |
| `Durum` | Hayır | `Aktif`/boş → aktif; `Pasif` → müşteri aktarılır ve **hatırlatma istemiyor** (`RemindersOptedOut`) işaretlenir, bilgi `Imports.InactiveClient` (Vetinity'de pasif müşteri durumu yok; eski programda pasif müşteriye hatırlatma gitmesin). Tanınmayan → uyarı `Imports.StatusUnrecognized`, aktif. |
| `Not` | Hayır | Müşteri notu (2026-11-12): ≤ 4000 karakter (`Client.MaxNotesLength`); fazlası `Imports.FieldTooLong` (hata). Yalnız **yeni** müşteriye yazılır. |

**Hasta tablosu (`pets`)**

| Kanonik başlık | Zorunlu | Kural |
|----------------|---------|-------|
| `MusteriNo` **veya** (`SahipAdSoyad` + `SahipTelefon`) | **Evet** (biri) | Sahibe bağlantı. Önce `MusteriNo` (dosya içi), yoksa sahip adı + telefon ile dosyadaki müşteri tablosu, sonra kiracıdaki mevcut müşteri aranır. Bulunamayan → hata `Imports.OwnerNotFound`. |
| `HayvanNo` (şablon başlığı `HastaNo`) | Hayır* | Eski sistemdeki hasta referansı; aşı tablosundan bağlantı için tercih edilen anahtar. *Aşı tablosu `HayvanNo` ile bağlanacaksa zorunlu. |
| `HayvanAdi` (şablon başlığı `HastaAdi`) | **Evet** | 1–200 karakter. |
| `Tur` | **Evet** | Katalogdaki aktif `Species` ile eşleşir (bölüm 5). Eşleşmeyen → değer eşleme gerekir. |
| `Irk` | Hayır | Türe ait `Breed` ile eşleşirse `BreedId`; eşleşmezse serbest metin `Breed` (≤ 150), **hata değil**. |
| `Cinsiyet` | Hayır | `Erkek/E/Male/M` → `Male`; `Disi/Dişi/D/Female/F` → `Female`; boş → null. Tanınmayan → uyarı, null. |
| `DogumTarihi` | Hayır | Tarih biçimleri bölüm 4.4. Gelecekte olamaz (mevcut kural) → hata. |
| `Kisir` | Hayır | `Evet/E/Kısır/Kısırlaştırılmış/1/True` → true; `Hayir/H/0/False`/boş → false. |
| `Mikrocip` | Hayır | Boşluk, `-`, `.` temizlenir; yalnız rakam kalmalı (≤ 50). 15 hane değilse uyarı (eski çipler), rakam dışı karakter varsa hata `Imports.MicrochipInvalid`. Excel'in bilimsel gösterimi (`9,85121E+14`) hata `Imports.MicrochipScientificNotation` (ipucu: hücreyi metin yapın). |
| `Renk` | Hayır | `PetColor` ile eşleşirse renk satırı `ColorId`, desen satırı (`Kind = Pattern`, ör. Tekir, Kaplan Çizgili) `PatternId` olur (2026-11-13); eşleşmezse **veri kaybolmasın diye** `Notes` başına `Renk: <değer>` eklenir (uyarı yok). |
| `Agirlik` | Hayır | Ondalık virgül/nokta, `kg` eki atılır; 0 ≤ değer < 10.000, 2 ondalık (mevcut `decimal(6,2)`). |
| `KarneNo` | Hayır | `PassportOrTagNumber` (≤ 50). |
| `Alerji` | Hayır | Hastaya **alerji uyarısı** (`AlertFlags = Allergy`, uyarı notu = metin). Metin uyarı notu sınırını (200) aşarsa not "Alerji ayrıntısı hasta notunda." olur ve metin `Notes`'a `Alerji: …` olarak eklenir. |
| `Durum` | Hayır | `Aktif`/boş → aktif; `Vefat`/`Ölü` → hasta **vefat** (`Pet.SetStatus`, birimin son adımında: geçmiş kayıtlar önce yazılır). Tanınmayan → uyarı `Imports.StatusUnrecognized`, aktif. |
| `VefatTarihi` | Hayır | Yalnız vefatta; bölüm 4.4. Okunamayan, gelecekte veya doğumdan önce → uyarı `Imports.DeceasedDateIgnored`, tarihsiz vefat. |
| `Not` | Hayır | `Notes` (≤ 2000, `Renk` ve uzun `Alerji` satırıyla birlikte). Aşımda hata. |

**Aşı tablosu (`vaccinations`)**

| Kanonik başlık | Zorunlu | Kural |
|----------------|---------|-------|
| `HayvanNo` **veya** (`SahipAdSoyad` + `SahipTelefon` + `HayvanAdi` + `Tur`) | **Evet** (biri) | Hastaya bağlantı; sırayla dosyadaki hasta, sonra kiracıdaki mevcut hasta. Bulunamayan → hata `Imports.PetNotFound`. |
| `AsiAdi` | **Evet** | `VaccineDefinition` ile eşleşir (bölüm 5). Eşleşmeyen → değer eşleme gerekir. |
| `UygulamaTarihi` | **Evet** | Tarih biçimleri bölüm 4.4. Gelecekte olamaz; 1990-01-01'den eski olamaz (hata `Imports.DateOutOfRange`); hastanın doğum tarihinden önceyse **uyarı**. |
| `SonrakiAsiTarihi` | Hayır | Saat eki (`SS:dd`) varsa korunur ve vade saatli sayılır (`DueTimeSpecified`, APPOINTMENT_CALENDAR_API_CONTRACT.md §8.1); yoksa günün 12:00'si. `UygulamaTarihi`'nden **sonra** olmalı (mevcut `DueAtMustBeAfterAppliedAt` kuralı); yoksa/önceyse hata. Gelecek ≤ 5 yıl (mevcut `VaccinationDueAtWindow`). Geçmişte kalan sonraki tarih **geçerlidir** (geçmiş geçmiş kalır; hatırlatma üretmez). |
| `Seri`, `Uygulayan`, `Not` | Hayır | Aşı varlığında ayrı alan olmadığı için `Notes`'a `Seri: …; Uygulayan: …; <Not>` olarak birleştirilir (≤ 4000). |

Aşı için klinik: parti oluştururken `clinicId` verilir (aşı tablosu varsa zorunlu); çağıranın o kliniğe yazma erişimi olmalı (`VaccinationClinicWriteScope`) ve aktif klinik bağlamıyla çelişmemeli. Tüm aşı satırları o kliniğe yazılır. `ExaminationId` her zaman null'dır.

### 4.4 Tarih ve saat

Kabul edilen yalnız-tarih biçimleri (gün öncelikli, belirsizlik yok): `gg.aa.yyyy`, `gg/aa/yyyy`, `gg-aa-yyyy`, `yyyy-aa-gg` (ISO), Excel tarih hücresi ve Excel seri sayısı. Tek haneli gün/ay kabul edilir (`3.5.2024`). **Reddedilen:** iki haneli yıl (`3.5.24`), yalnız ay/yıl (`05.2024`), ay adı, aa/gg/yyyy (ABD) sırası. Saat bilgisi varsa yok sayılır (uyarı yok).

Saklama: tarih-saat alanları (`Vaccination.AppliedAtUtc`, `DueAtUtc`) için yalnız-tarih değeri **Europe/Istanbul 12:00** olarak yorumlanıp UTC'ye çevrilir (UTC kayması günü değiştirmesin diye öğlen seçilir; `Turkey Standard Time` yedek kimliği mevcut randevu kodundaki gibi). `Pet.BirthDate` zaten `DateOnly`'dir.

### 4.5 Kaynak program profilleri (TIER-021)

Klinik yükleme öncesi eski programını seçer: **Genel Excel / CSV** (`Generic`), **Kolayvet** (`Kolayvet`), **E-vet** (`EVet`). Seçim sütun önerisini genişletir; ikinci bir eşleme mekanizması yoktur. Kural tek yerdedir: `ImportSourceProfiles` (kod; başlık → kanonik alan, kaynak notu, `Verified`). Öneri sırası (bölüm 7.2): kanonik/şablon başlığı (`Exact`) → seçilen profilin başlığı (`Profile`) → genel takma adlar (`Alias`). Katlama bölüm 5'teki gibidir (büyük/küçük harf ve Türkçe harf farkı yok). Kullanıcı öneriyi `PUT .../mapping` ile her zaman düzeltir (ADR-019 K1).

- **Gerçek dışa aktarma dosyası görülmedi.** Her profil satırı kamuya açık bilgiden ya da rakip incelemesinde görülen sütun adından gelir ve `verified = false`'tur. Kaynağı bulunamayan başlık profile yazılmaz; genel takma ad listesinde kalır. Gerçek dosya görülünce yalnız `ImportSourceProfiles` düzeltilir ve ilgili satır `Verified = true` yapılır.
- **Kolayvet (2026-11-28, gerçek dosyayla görüldü):** liste dışa aktarmaları eşleme adımından önce kanonik tablolara çevrilir (bölüm 15); profil eşlemesizdir (`verified = false`, eşleme listesi boş). Kolayvet dosyası CSV alanlarıyla yüklenirse genel takma adlar kullanılır.
- **E-vet (2026-11-11, gerçek dosyayla doğrulandı, `verified = true`):** "Genel > Yedek Al" Excel dosyası eşleme adımından önce kanonik tablolara çevrilir (bölüm 13); sütun önerisi gerekmez. Profil eşlemeleri yalnız yedeğin tek sayfasının ayrıca CSV olarak yüklendiği durum içindir ve yedekteki gerçek başlıklardır: müşteri `Müşteriler` → `AdSoyad`, `Protokol No` → `MusteriNo`, `Gsm`, `Email`, `Bakiye` → `AcikBakiye`, `Kimlik No` → `KimlikNo`, `Vergi Dairesi`, `Durum`; hasta `Hastalar` (yedek) / `Hasta Adı` (rapor) → `HayvanAdi`, `Protokol No` → `HayvanNo`, `Müşteriler` → `SahipAdSoyad`, `Hasta Türü` → `Tur`, `Irk` / `Hasta Irkı` → `Irk`, `Cinsiyet`, `Doğum Tarihi`, `Çip No` → `Mikrocip`, `Kart No` → `KarneNo`, `Renk`, `Ağırlık`, `Alerjik Durumu` → `Alerji`, `Ölüm Zamanı` → `VefatTarihi`, `Durum`. (Eski, ekran görüntüsünden türetilmiş doğrulanmamış eşlemeler kaldırıldı.)
- Genel takma adlara bu dilimde eklenenler: `Hasta Irkı`, `Hayvan Irkı` (`Irk`), `Çip Numarası` (`Mikrocip`), `Kilo (kg)` (`Agirlik`), `Aşı Uygulama Tarihi` (`UygulamaTarihi`).
- Seçilen profil partide saklanır (`ImportBatches.SourceProfile`, istatistik ve destek için) ve parti nesnesinde `sourceProfile` olarak döner. Kişisel veri değildir.
- Depoda örnek rakip dosyası **yoktur** (kişisel veri riski); testler yalnız başlık satırıyla çalışır.

## 5) Tür / ırk / aşı / renk eşleme

Eşleme anahtarı katlanmış metindir: küçük harf, Türkçe harf farkı yok (`ş=s ğ=g ü=u ö=o ç=c ı=i İ=i`), baştaki/sondaki/art arda boşluk yok. Aynı katlama `DailySearchTerm.Fold` kuralından türetilir (kural tek yerde yaşar).

1. **Otomatik:** katlanmış değer, katalogdaki `Name` veya `Code` ile (türler: `Species`, ırklar: seçilen türe ait `Breed.Name`, renk: `PetColor`, aşı: kiracıya görünür aktif `VaccineDefinition` — global + kiracı özel — ve hastanın türüyle uyumlu) birebir eşleşirse eşlenir. Yerleşik takma adlar küçük ve sabittir (`kopek/köpek`, `kedi`, `kus`, `tavsan`, `kuduz`, `karma`, …) ve katalog adlarının dışında kalan yaygın yazımları kapsar; koda gömülü kısa liste, yönetilen bir tablo değildir.
2. **Benzersiz kaynak değer listesi:** doğrulamadan sonra `GET .../preview` yanıtında, eşlenemeyen her kaynak değer (kaç satırda geçtiğiyle) listelenir.
3. **Değer eşleme:** `PUT .../mapping` ile `valueMappings` içinde `{ kind: "species|breed|vaccine|color", source, targetId | null }` verilir; `targetId = null` bu değerli satırların **atlanması** demektir (ırk/renk için: serbest metin/nota düş). Değer eşlemeleri parti kaydında saklanır ve doğrulama tekrarında yeniden uygulanır.
4. **Yeni katalog kaydı oluşturma ilk sürümde yok** `[K6]`: eşlenemeyen tür/aşı satırları `Imports.SpeciesUnmapped` / `Imports.VaccineUnmapped` hatası alır; klinik gerekli aşı tanımını Ayarlar'dan ekleyip doğrulamayı yeniden çalıştırır.

**B2 çözücü (uygulandı, iç servis `ImportValueResolver`):** Katlama tek yerdedir (`ImportTextFolding.Fold`): `DailySearchTerm.Fold` (ı→i, İ→I) + küçük harf + `ç→c ğ→g ö→o ş→s ü→u â→a î→i û→u` + harf/rakam dışı her karakterin atılması (`Kuduz-2023`, `kuduz 2023`, `KUDUZ_2023` aynı anahtar). Sıra (2026-11-14): (1) katalog `Name`/`Code` birebir (katlanmış), (2) yerleşik takma ad tablosu (aşağıda; hedef, katalogda katlanmış adıyla aranır, yoksa eşleşmez), (3) aşıda seri anahtarı (doz/yıl/tür ekleri atılmış ad), (4) kullanıcının `valueMappings` kaydı (aynı `kind` + katlanmış `source`; `targetId = null` → `Skipped`), (5) `Unmapped`. Kullanıcı eşlemesi **yalnız kendiliğinden eşlenemeyen satırlara** uygulanır: ekran değeri yalnız bu satırların sayısıyla gösterir; önceden eşleme önce geliyordu ve örneğin türü "Diğer" olan tek hastadaki "KÖPEK KARMA 1" için "atla" demek, aynı yazımın köpek ve kedilerde türüne göre eşlenen yüzlerce satırını da atlıyordu. Boş/boşluk değer `Empty` döner (zorunlu alan denetimi B3'tür). Katalog kapsamı: tür = aktif `Species`; ırk = seçilen türün aktif `Breed` kayıtları; renk = aktif `PetColor`; aşı = kiracıya görünür (global + kiracı) aktif `VaccineDefinition`, tanımın türü doluysa hastanın türüyle aynı olmalı (farklıysa eşleşmez). Yerleşik takma adlar (tablo tek yerde: `ImportValueResolver.BuiltInAliases`): tür `dog→kopek`, `cat→kedi`, `bird→kus`, `rabbit→tavsan`, `exotic→egzotik`, `kobay`/`gine domuzu→Kobay (Gine Domuzu)` (tür adı 2026-11-12'de `Kobay (Gine Domuzu)` oldu; `seed` eski sistem adını yeniler, yöneticinin verdiği adı korur), `papağan`/`muhabbet kuşu`/`kanarya→kus`; ırk yaygın yazım farkları ve İngilizce adlar (ör. `Scottisch Fold→Scottish Fold`, `Pomerian→Pomeranian`, `İran Kedisi→Persian`, `Alman Çoban Köpeği→Alman Kurdu`), hedef yalnız hastanın türünde aranır; aşı `rabies→kuduz`, `mixed→karma`, `bronşin`/`bordetella`/`kennel cough→Bronşin (Bordetella)`, `lösemi`/`felv→Lösemi (FeLV)`, `mera→enterotoksemi`, `puppy dp`/`dp→DP (Distemper-Parvo)`, `lepto`/`leptospira→leptospiroz` ve ticari parazit ürünleri (kombine: Nexgard Spectra/Combo, Simparica Trio, Broadline, Advocate, Stronghold, Revolution → İç-Dış Parazit; dış: Nexgard, Bravecto, Seresto, Scalibor, Frontline, Simparica, Credelio, Advantix → Dış Parazit; iç: Milbemax, Drontal → İç Parazit). Aşı adı bulunamazsa seri anahtarıyla yeniden denenir: baştaki/sondaki `yıllık`, sondaki doz numarası ve `N aylık`, sondaki `aşı`/`aşısı` ve baştaki `kedi`/`köpek` atılır (`Mastitis Aşısı→mastitis`, `Kedi Karma + Kuduz→karma kuduz`). **Değişti (2026-11-12):** sistem tür kataloğuna `Egzotik` (`EXOTIC`, türü belirtilmemiş egzotik hayvan), ırk kataloğuna Türkiye'de yaygın 36 ırk (ör. İngiliz Setter, Pinscher, Pug, Belçika Malinois, Kafkas Çoban Köpeği; kedide Sarman, Smokin, Bombay; koyunda Dorper), renk kataloğuna 8 renk (Kırçıllı, Kırçıllı-Beyaz, Sarı-Beyaz, Kahverengi-Siyah, Açık Kahverengi, Boz, Bej, Mavi; migration `AddCommonPetColors`) eklendi; renk yazım farkları takma adla eşlenir (`Üç Renkli`/`Calico`/`Sarı Beyaz Siyah→Üç Renkli (Calico)`, `Alaca→Alacalı`, `Kahve Beyaz→Kahverengi-Beyaz`, `Beyaz - Sarı→Sarı-Beyaz`, `Açık Kahve→Açık Kahverengi`, `Karışık`/`Mix→Çok Renkli`); sistem aşı kataloğu genişledi (`VaccineDefinitionSeeder`: İç-Dış Parazit, Karma + Kuduz, Mantar, DP, Parvo, Leptospiroz, RHD, Miksomatoz, Newcastle, Tetanoz, At Gribi, Şap, Brusella, Enterotoksemi, Mastitis, Koyun-Keçi Çiçeği, Şarbon, Yanıkara, Nodüler Ekzantem, PPR); canlıda `seed` ile eklenir. Tedavi adları (uyuz tedavisi, Zylexis vb.) aşı kataloğuna eklenmez. **Değişti (2026-11-12, ikinci tur):** E-vet dönüştürücüsü aşı paketindeki tedavileri (`ImportValueResolver.IsTreatment`: adında `tedavi` geçen ya da bilinen tedavi ürünü — Zylexis, Theranekron, Baypamun) aşı geçmişine değil klinik geçmişe yazar (`KayitTuru = Tedavi`, `Tedavi` alanında ürün adı; gelecekteyse randevu notunda `Tedavi: …`); eşleme ekranına gelmez. Katalog ikinci turda 18 ırk (ör. Amerikan Cocker Spaniel, Epagneul Breton (Brittany), Rus Siyah Terrier; Türk ırkları Aksaray Malaklısı, Kars Çoban Köpeği, Tarsus Çatalburun, Türk Tazısı) ve 8 renk (Siyah-Sarı, Gri-Siyah, Kahverengi-Krem, Bej-Beyaz, Kahverengi-Kırçıllı, Şampanya, Çikolata, Turuncu-Beyaz; migration `AddMorePetColors`) ile genişledi; belirsiz adlar (`Terrier`, `Retriever`, `Golden Melezi`) bilerek eşlenmez, metin olarak aktarılır. **Değişti (2026-11-12, literatür düzeltmesi):** katalog adları FCI/FIFe ırk adlarına ve veteriner literatürüne göre düzeltildi; `seed` yalnız eski sistem adını taşıyan kaydı yeniden adlandırır (kimlik ve hasta bağı korunur, yöneticinin verdiği ad korunur). Tür: `Gelincik→Ferret (Gelincik)` (evcil ferret yabani gelincikten ayrı türdür). Irk: `Maltese Terrier→Maltese` (terrier değil bişon, FCI 65), `Macar Tazısı (Vizsla)→Vizsla (Macar Kısa Tüylü Pointer)` (Vizsla pointer ırkıdır; tek başına `Macar Tazısı` ayrı ırktır, otomatik eşlenmez), `Husky→Sibirya Kurdu (Siberian Husky)`, `Doberman→Dobermann`, `Drahthaar→Alman Tel Tüylü Pointer (Drahthaar)`, `Norwegian Forest→Norwegian Forest Cat`, `Lohman Brown→Lohmann Brown`, `Epanyol Breton→Epagneul Breton (Brittany)` (FCI 95); eski adlar takma adla yeni kayda gider. Aşı: `Bronşin→Bronşin (Bordetella)`, `Lösemi→Lösemi (FeLV)`, `Corona→Koronavirüs`, `Lyme→Lyme (Borelyoz)`, `Mantar→Mantar (Dermatofitoz)`, `At Gribi→At İnfluenzası`, `Koyun-Keçi Çiçeği→Koyun ve Keçi Çiçeği`, `Nodüler Ekzantem (LSD)→Sığırların Nodüler Ekzantemi (LSD)`, `Küçük Ruminant Vebası`/`Küçük Ruminantların Vebası→Koyun ve Keçi Vebası (PPR)` (Bakanlık ve HBS adı), `Tavşan Hemorajik Hastalığı→Tavşanların Viral Hemorajik Hastalığı (RHD)`; eski adlar takma adla eşlenir. Renk: `Alacalı` (yamalı, birkaç renkli) ile üç renkli kedi deseni ayrıldı: mevcut kayıt `PIEBALD` koduyla `Alacalı` kalır, `CALICO` kodu yeni `Üç Renkli (Calico)` kaydına geçer (migration `SplitCalicoFromPiebaldColor`). **Değişti (2026-11-13, kaynak araştırması; vetinity-product `research/sistem-kataloglari-kaynak-arastirmasi-2026-11.md`):** renk ile desen ayrıldı (FIFe EMS): `Renk` değeri desen satırına eşlenirse hastanın `PatternId` alanına yazılır; `Kırçıllı` ve birleşik yazımları `Kaplan Çizgili (Brindle)` desenine, `Tekir` `Tekir (Tabby)` desenine gider. Irk adları FCI/FIFe/2004-39 Tebliği adlarına geçti (ör. `Alman Kurdu→Alman Çoban Köpeği (Alman Kurdu)`, `Kangal→Kangal Çoban Köpeği (Kangal)`, `Pointer→İngiliz Pointer (Pointer)`, `Holstein→Holştayn (Holstein)`); eski adlar takma addır. Irk yerine kullanılan kürk adları (`Tekir`, `Sarman`, `Smokin`) `Ev Kedisi (Kısa Tüylü)` ırkına eşlenir. Aşıda karma ve karma + kuduz türe göre ayrıldı (`Köpek Karma (DHPPi±L)`, `Kedi Karma (FVRCP)`, `Köpek/Kedi Karma + Kuduz`), bruselloz S19 ve Rev-1 olarak ikiye bölündü; bir takma ad `|` ile birden çok hedef verebilir (`karma → köpek | kedi`), hastanın türündeki tek kayıt seçilir. FIV ve FIP aşı tanımları pasif olduğu için eşlenmez (kullanıcı eşler ya da atlar). Birden fazla katalog kaydı aynı anahtara düşerse (belirsiz) eşleşme **yapılmaz** (`Unmapped`).

## 6) Kurallar

### 6.1 Yinelenen kayıt kuralları

Karşılaştırma **mevcut oluşturma kurallarıyla aynı** anahtarlarla yapılır (kural tek yerde): müşteride `Client.NormalizeFullNameForDuplicateCheck` + normalize telefon/e-posta, hayvanda müşteri + aynı Türkçe duyarlı ad anahtarı (`Pet.NormalizeNameForDuplicateCheck`) + tür.

| Durum | Sonuç |
|-------|-------|
| Dosya içinde aynı müşteri (ad + telefon, veya ad + e-posta) iki kez | İkinci satır birincisine **birleştirilir**; satır durumu `DuplicateInFile` (atlandı), uyarı. |
| Kiracıda zaten aynı ad + telefon (veya ad + e-posta) müşteri var | **Mevcutla eşleşir** (`Matched`): yeni müşteri oluşmaz; dosyadaki hastalar bu müşteriye bağlanır `[K4]`. Müşteri alanları **güncellenmez** (mevcut veri ezilmez). |
| Aynı telefon, farklı ad | Yeni müşteri oluşur (aile bireyleri telefon paylaşır, mevcut hızlı kayıt kuralıyla aynı); satıra bilgi uyarısı `Imports.SharedPhone`. |
| Telefon ve e-posta yok, aynı ad | Birleştirilmez (ayırt edilemez); yeni müşteri, uyarı `Imports.PossibleDuplicate` (aynı katlanmış ad dosyada/kiracıda var). |
| Aynı müşteri + aynı hayvan adı + aynı tür dosyada iki kez | İkinci satır birincisine birleştirilir (`DuplicateInFile`). |
| Kiracıda aynı müşteri + ad + tür hayvan var | Mevcutla eşleşir (`Matched`), aşılar buna bağlanır; hayvan alanları güncellenmez. |
| Aynı mikroçip dosyada/kiracıda **başka** hastada | **Hata** `Imports.MicrochipConflict` `[K10]` (mevcut sistemde benzersizlik kuralı yoktur; içe aktarma kirli kopya yaymaz). |
| Aynı hasta + aynı aşı tanımı + aynı uygulama günü + aynı doz numarası dosyada iki kez, ya da kiracıda o gün o tanımla kayıt var | Atlandı, `DuplicateVaccination` (uyarı değil, bilgi). Doz numarası adın sonundaki sayıdır (`Lösemi 1` ≠ `Lösemi 2`; `ImportValueResolver.VaccineDoseNumber`, 2026-11-30); kiracıdaki her aynı gün kaydı dosyanın bir satırını karşılar (bölüm 15.4). |
| Seride uygulama yok; aynı aşının birden çok dozu planlı (dönüştürücüler, `Lösemi 1` ve `Lösemi 2`) | Her doz ayrı plan sayılır: gelecekteki ilk kayıtları ayrı randevu olur (aynı hasta + aynı an dosyada ya da kiracıda varsa `DuplicateAppointment`); 1. doz yapılmamışken tarihi geçmiş 2. doz aktarılmaz, nedeniyle `SourceRowNotTransferred` (bilgi; bölüm 15.5, 2026-12-02). |

Mevcutla eşleşen kayıtlar geri almada **silinmez** (bölüm 9).

### 6.2 Satır sonuçları

Doğrulama sonrası her satır: `Valid`, `Warning` (aktarılır, not düşülür), `Error` (aktarılmaz). Uygulama sonrası: `Created`, `Matched`, `Skipped` (`DuplicateInFile`/`DuplicateVaccination`/bilinçli atlama/**doğrulama hatalı satır** `[K2]`), `Failed`, ve geri almada `RolledBack`/`Kept`. Her satırın sorunları `{ severity, code, field, message }` listesidir; mesajlar Türkçe ve kullanıcıya gösterilebilir. Uygulama anında doğan sorunlar (bölüm 6.5) aynı listeye **eklenir**; doğrulama durumu (`validation.status`) değişmez.

### 6.3 Aşı geçmişi: tarih penceresi ve hatırlatma etkisi (açık kural)

- İçe aktarılan aşılar `ExaminationId = null`. Genel Excel şablonundan yalnız `Status = Applied` gelir. **İstisna (2026-11-30):** dosya dönüştürücüleri (E-vet, Kolayvet) eski programda hiç yapılmamış ve tarihi geçmiş aşıyı `Scheduled` yazar (planlanan tarih `DueAtUtc`, geçmişte olabilir: gecikmiş planlı aşı; bölüm 15.4).
- Günlük aşı girişindeki "uygulama en fazla 7 gün öncesine" penceresi (`VaccinationAppliedAtWindow`) içe aktarmada **uygulanmaz** (geçmiş geçmiştir); onun yerine 4.3'teki kurallar geçerlidir (gelecek yok, ≥ 1990-01-01). Günlük giriş penceresi **gevşetilmez**; içe aktarma kuralı yalnız içe aktarma kodunda yaşar. Durum/tarih tutarlılığı mevcut `VaccinationStatusDateRules` (Applied dalı) ile doğrulanır.
- **Hatırlatma e-postaları içe aktarılan kayıtlar için otomatik GİTMEZ.** Her içe aktarılan `Vaccination` kaydı `ImportBatchId` taşır; `ReminderProcessorService` aşı hatırlatma adaylarından, partisinin `remindersReleasedAtUtc` değeri **boş** olan kayıtları dışlar. Hatırlatma ancak yönetici `POST .../release-reminders` ile açıkça serbest bırakınca değerlendirilir; o zaman da yalnız `DueAtUtc` gelecekte kalanlar (mevcut kural) ve yalnız müşterisi e-postalı olanlar için gönderim hesaplanır. Önizleme bunun etkisini önceden verir (`reminderImpact`).
- Hastanın bir sonraki aşı tarihi `DueAtUtc` olarak saklanır; bu, uygulama ekranlarındaki "sonraki aşı" gösterimlerini besler, hatırlatma serbest bırakılmasa da görünür.
- Serbest bırakma sonrası gönderilmiş e-postalar geri alınamaz; geri alma onayında bu uyarı gösterilir.
- **B4 (uygulandı):** Dışlama kuralının tek yeri `ReminderProcessorService` aşı aday sorgusudur: `ImportBatchId` boş **veya** partisinin `RemindersReleasedAtUtc` değeri dolu olan aşılar aday olur (kiracıda başka aşı hatırlatma üreticisi yoktur; randevu hatırlatması etkilenmez). Dışlanan aşı için `ReminderDispatchLog` yazılmaz; serbest bırakma sonrası sıradaki turda mevcut kurallarla (pencere, e-posta, tekrar önleme anahtarı) değerlendirilir. **Önizlemedeki `reminderImpact`** parti `Validated`/`ValidationFailed` iken normalize satırlardan (B3), uygulama başladıktan sonra (`Committing` ve sonrası) **gerçek kayıtlardan** hesaplanır: partinin `ImportBatchId`'li `Applied` aşıları, hastanın **bugünkü** sahibi ve onun e-postası; tanımlar aynıdır (sayım kuralı kodda tek yer: `ImportPreviewAggregator.ReminderImpact`). Sayılar çağrı anındaki saate göredir.

### 6.5 Uygulama kuralları (B4, uygulandı)

- **Sıra ve birim:** Hatalı (doğrulama `Error`) satırlar uygulanmaz, `Skipped` işaretlenir `[K2]`. Kalan satırlar **sahip birimlerine** ayrılır: bir sahip (dosyadan oluşacak müşteri `file:<satır>` veya mevcut müşteri `db:<id>`) + o sahibe bağlı hasta satırları + onların aşı satırları. Birim **tek veritabanı işlemidir** (`TransactionBehavior`, `ITransactionalRollbackOnFailureRequest`): birimin bir adımı başarısız olursa birimin hiçbir kaydı kalmaz; başarısız satır `Failed` + nedeni (komutun hata kodu), birimin diğer satırları `Failed` + `Imports.OwnerUnitFailed`. Diğer birimler etkilenmez. Birimler dosya sırasıyla (ilk satır numarası) işlenir.
- **Mevcut yollar:** müşteri `CreateClientCommand`, hasta `CreatePetCommand` (doğrulama, mükerrer kontrolü, abonelik yazma koruması, outbox olayları `client.created.v1`/`pet.created.v1` aynen). Aşı: içe aktarma aşı yolu `CreateImportedVaccinationCommand` (Vaccinations modülü): mevcut katalog çözücü (`VaccinationCatalogResolver`: aktif, kiracıya görünür, tür uyumlu), mevcut durum/tarih kuralı (`VaccinationStatusDateRules`, Applied), mevcut vade penceresi (`VaccinationDueAtWindow`); günlük girişteki 7 günlük geçmiş penceresi **uygulanmaz** (bölüm 6.3). Kayıt `Status = Applied`, `ExaminationId = null`, `ImportBatchId` = parti; **ürün/stok/uygulama kaydı (`Administration`) yoktur, stok düşmez**. Klinik partinin `clinicId`'sidir.
- **Uygulama anında yeniden çözüm `[K4]`:** önizlemede `Create` olan müşteri, uygulama anında mevcut müşteriyle (oluşturma yolunun aynı kuralı: kiracı + ad (`Trim().ToLower()`) + normalize telefon, sonra ad + e-posta) eşleşirse oluşturulmaz: `onDuplicateClient = Match` → `Matched`, `Skip` → `Skipped` (her ikisinde de hayvanlar mevcut müşteriye bağlanır), `Error` → `Failed` (`Imports.DuplicateClient`, birim uygulanmaz). Eşleşme satırına `Imports.MatchedAtCommit` (Info) eklenir. Oluşturma sırasında yarışta `Clients.DuplicateClient` ya da benzersiz indeks ihlali olursa birim **bir kez** yeniden çözülüp tekrar denenir; ikinci başarısızlık `Failed` (`Imports.ApplyFailed`). Hasta: aynı müşteri + ad + tür mevcutsa `Matched` (+ `Imports.MatchedAtCommit`); mikroçip arada başka hastaya kaydedildiyse `Failed` (`Imports.MicrochipConflict` `[K10]`). Aşı: hasta mevcut bir hastaysa aynı tanım + aynı uygulama günü kaydı arada oluştuysa `Skipped` (`Imports.DuplicateVaccination`). Önizleme ile nihai sayılar bu yüzden farklı olabilir; nihai rapor esastır.
- **Satır sonucu:** her satırın `ApplyStatus`, `TargetEntityType` (`Client|Pet|Vaccination`), `TargetEntityId` (oluşan, eşleşen veya mükerrerde birleşilen kayıt), `Matched` (mevcut kayıt; geri almada silinmez) ve `AppliedAtUtc` alanları kayıtla **aynı işlemde** yazılır.
- **Kira ve devralma `[K11]`:** iş kuyruğu parti tablosudur; arka plan işçisi (`IHostedService`) `Committing` ve kirası boş/dolmuş partiyi `LeaseOwner`/`LeaseUntilUtc` (2 dk) ile alır (rowversion: iki örnekten yalnız biri alır), her parça öncesi ve geri basınç beklerken kirayı yeniler. Her birim işleminin sonunda parti kirası aynı işlemde yenilenir (rowversion denetimi): kirayı başka örnek devraldıysa birim geri alınır ve eski işçi durur (aynı birim iki kez yazılmaz). Süreç çökerse kira dolunca (en geç 2 dk) başka örnek/yeniden başlayan uygulama devralır; uygulanmış birimlerin satırları `Pending` olmadığından atlanır, yarım birim işlemi veritabanında hiç kalmamıştır. Beklenmeyen hata partiyi `CommitFailed` yapar (uygulanmış satırlar korunur, B5 ile geri alınabilir).
- **Geri basınç (R4):** her parça (varsayılan 50 sahip birimi) öncesi bekleyen outbox ölçülür; eşik aşılırsa işçi bekler (2 sn aralıkla yeniden ölçer, kirayı yeniler) ve eşik altına inince devam eder. Eşikler sağlık uçlarının eşiklerinden türetilir (`HeadroomRatio`, varsayılan 0,6): genel outbox bekleyeni ≥ `OutboxHealth:PendingDegradedThreshold × 0,6` (varsayılan 300); **açık** müşteri/hasta projeksiyonu için en eski bekleyen olay yaşı ≥ `*ProjectionHealth:DegradedAfterSeconds × 0,6` (varsayılan 6 sn) veya bekleyen ≥ `ProjectionPendingLimit` (varsayılan 200). Kapalı projeksiyon (varsayılan hasta) beklenmez (olayları tasarım gereği tüketilmez ve sağlığı etkilemez). Bekleme en çok `MaxWaitSeconds` (varsayılan 600) sürer; sonra parça yine işlenir ve uyarı günlüğe yazılır (iş sonsuza kadar durmaz). Yapılandırma: `Imports:Commit` (bölüm 11).

### 6.4 Doğrulama kuralları (B3, uygulandı)

Kural kodları, önem dereceleri ve varsayılan mesajlar kodda **tek yerde** tanımlıdır (`ImportRules`); aşağıdaki liste onun belgesidir. Her satır sorunu `{ severity, code, field, message, value? }`: `field` kanonik alan adı, `value` yalnız kullanıcının düzeltmesi için gereken kaynak değer (geçersiz telefon/e-posta, eşlenmeyen tür/aşı/ırk/renk adı). Satır durumu: herhangi bir `Error` → `Error`; yoksa herhangi bir `Warning` → `Warning`; yoksa `Valid` (`Info` durumu değiştirmez). Satırın planlanan eylemi (`action`): `Create` | `Match` (mevcut kayıtla eşleşir) | `Skip`; hatalı satırın eylemi yoktur. İşlem sırası: müşteri → hasta → aşı; her tablo dosya sırasıyla (ilk görülen kazanır).

| Kod | Önem | Kural |
|-----|------|-------|
| `Imports.RequiredMissing` | Error | Zorunlu alan boş (`AdSoyad`, `HayvanAdi`, `Tur`, `AsiAdi`, `UygulamaTarihi`). |
| `Imports.NameTooShort` | Error | Artık üretilmez (2026-11-15; eski partilerde kalır). Kısa ad iki kurala ayrıldı (aşağıda). |
| `Imports.ShortNameCustomerSkipped` | Info | Müşteri adı < 2 karakter (kırpılmış, eski programda `.` gibi). Bu `MusteriNo`'ya bağlı hasta ya da hesap hareketi satırı yok, açık bakiye de yok: büyük olasılıkla deneme kaydıdır, satır **atlanır**. |
| `Imports.ShortNameCustomerKept` | Warning | Müşteri adı < 2 karakter ama bağlı kaydı ya da bakiyesi var: `İsimsiz müşteri (<MusteriNo>)` adıyla aktarılır; notuna `Dosyadaki ad: <ad> (çok kısa, yer tutucu adla aktarıldı)` eklenir; kontrol edilmesi önerilir. |
| `Imports.FieldTooLong` | Error | Ad > 300 (müşteri) / 200 (hayvan), e-posta > 320 hariç (bkz. EmailInvalid), adres > 500, ırk serbest metni > 150, karne > 50, hasta notu > 2000 (Renk satırıyla birlikte), aşı notu > 4000. |
| `Imports.PhoneInvalid` | Warning | Telefon cep standardına uymuyor (sabit hat, yabancı, eksik hane); telefon boş aktarılır `[K5]`, `value` özgün numara. Sahip telefonu (hasta/aşı tablosu) geçersizse sahip yalnız ad ile aranır (aşağıda). |
| `Imports.EmailInvalid` | Warning | E-posta mevcut müşteri kuralıyla (FluentValidation `EmailAddress`, ≤ 320) geçersiz; boş aktarılır, `value` özgün. |
| `Imports.DateInvalid` | Error | Tarih ayrıştırılamadı veya takvimde yok (`31.02.2024`). |
| `Imports.DateFormatAmbiguous` | Error | Biçim belirsiz ve reddedilen sınıfta: iki haneli yıl, yalnız ay/yıl, ay adı (bölüm 4.4). |
| `Imports.DateOutOfRange` | Error | Uygulama tarihi 1990-01-01'den eski. |
| `Pets.BirthDateInFuture` | Warning | Doğum tarihi bugünden (İstanbul takvim günü) sonra; hasta doğum tarihsiz aktarılır (2026-11-14; önce Error: hasta ve bağlı geçmişi düşüyordu). |
| `Imports.BirthDateImplausible` | Warning | Doğum tarihi 40 yıldan eski (aktarılır). |
| `Imports.BirthDateIgnored` | Warning | Hasta doğum tarihi okunamadı (geçersiz ya da belirsiz biçim; mesaj tarih kuralının açıklamasını taşır); hasta doğum tarihsiz aktarılır (2026-11-14). |
| `Vaccinations.AppliedAtMustNotBeFuture` | Error | Uygulama tarihi bugünden sonra. |
| `Vaccinations.DueAtMustBeAfterAppliedAt` | Error | Sonraki aşı tarihi uygulama tarihinden sonra değil. |
| `Vaccinations.DueTooFarInFuture` | Error | Sonraki aşı tarihi bugünden 5 yıl ötede (geçmiş sınırı yok). |
| `Imports.AppliedBeforeBirth` | Warning | Uygulama tarihi hastanın doğum tarihinden önce (dosyadaki veya mevcut hasta). |
| `Imports.MicrochipInvalid` | Warning | Boşluk/`-`/`.` temizlendikten sonra rakam dışı karakter var veya > 50 hane; hasta mikroçipsiz aktarılır, değer notuna `Mikroçip (okunamadı): …` olarak yazılır (2026-11-14; önce Error). |
| `Imports.MicrochipScientificNotation` | Warning | Değer bilimsel gösterimde (`9,85121E+14`); hasta mikroçipsiz aktarılır, değer notuna yazılır; doğru numara için hücreyi metin yapıp yeniden yükleyin (2026-11-14; önce Error). |
| `Imports.MicrochipLength` | Warning | Çip 15 hane değil (eski çip olabilir). |
| `Imports.MicrochipConflict` | Error | Aynı çip dosyada önceki başka hayvanda **veya** kiracıda başka bir hayvanda `[K10]`; mesaj çakışan satırı/kaydı belirtir. Aynı hayvanın tekrarı (hasta mükerrer kuralı) çakışma sayılmaz. |
| `Imports.SpeciesUnmapped` / `Imports.VaccineUnmapped` | Error | Tür/aşı adı katalogda yok ve kullanıcı eşlememiş `[K6]`; `value` kaynak değer. Yeni tanım oluşmaz. |
| `Imports.ValueSkipped` | Warning | Tür/aşı değeri kullanıcı tarafından bilinçli atlanmış (`targetId = null`); satır eylemi `Skip`. |
| `Imports.ParentSkipped` | Warning | Bağlı üst satır (hasta) bilinçli atlandığı için satır da atlanır. |
| `Imports.BreedFreeText` | Info | Irk katalogda yok / atlandı → serbest metin; `value` kaynak. |
| `Imports.ColorFreeText` | Info | Renk katalogda yok / atlandı → `Notes`'a `Renk: <değer>` eklenir; `value` kaynak. |
| `Pets.BreedSpeciesMismatch` | Warning | Kullanıcının eşlediği ırk, satırın türüne ait değil; ırk metin olarak aktarılır (2026-11-14; önce Error). |
| `VaccineDefinitions.InvalidSpecies` | Error | Kullanıcının eşlediği aşı tanımı hastanın türüyle uyumsuz. Yalnız türü dosyada **açıkça yazılı** hastada; türü bilinmeyen hastada aşağıdaki iki kural geçerlidir. |
| `Imports.SpeciesFromVaccines` | Info | (2026-11-16) Hastanın türü dosyada boş ya da `Diğer` (katalog kodu `OTHER`; E-vet türü seçilmemiş hastaya `Diğer` yazar) ve hasta no'suyla bağlanan aşılarından türe özgü olanların hepsi aynı türü gösteriyor (eşlenen tanımın türü, yoksa adında geçen `kedi`/`köpek`): hasta o türle aktarılır. Mesaj türü söyler ("Türü dosyada yok (Diğer); aşılarının hepsi Köpek aşısı olduğu için Köpek olarak aktarılacak."). Boş türde `RequiredMissing` kalkar. Kural tek yerde: `ImportValidationEngine.SpeciesFromVaccines`. |
| `Imports.VaccineSpeciesUnverified` | Warning | (2026-11-16) Türü bilinmeyen (`Diğer`) hastanın aşıları farklı türleri gösteriyor ya da tür çıkarılamadı: türe özgü aşı **reddedilmez**, tür denetlenmeden aktarılır (normalize satırda `speciesUnverified = true`; uygulamada `CreateImportedVaccinationCommand.SpeciesUnverified`, aşı-tür uyumu `VaccinationCatalogResolver` içinde atlanır). Türü bilinmeyen hastanın aşı adı tür süzmeden eşlenir. |
| `Imports.GenderUnrecognized` | Warning | Cinsiyet tanınmadı; boş aktarılır. |
| `Imports.NeuteredUnrecognized` | Warning | Kısır değeri tanınmadı; `false` aktarılır. |
| `Imports.WeightInvalid` | Warning | Ağırlık sayı değil veya 0–9999,99 dışında; boş aktarılır. |
| `Imports.DuplicateReference` | Error | `MusteriNo`/`HayvanNo` dosyada daha önce kullanılmış (kırpılmış, büyük/küçük harf duyarsız). |
| `Imports.DuplicateInFile` | Warning | Satır, aynı dosyada önceki bir satırla aynı kayıt (müşteri: aynı ad+telefon veya ad+e-posta; hasta: aynı sahip+ad+tür); eylem `Skip`, bağlı satırlar ilk satıra bağlanır. |
| `Imports.DuplicateClient` | Error | Mevcut müşteriyle eşleşti ve `options.onDuplicateClient = Error`. |
| `Imports.MatchedExisting` | Info | Mevcut müşteri/hasta ile eşleşti (`Match`: eylem `Match`; `Skip` modu: eylem `Skip`). Mevcut alanlar güncellenmez `[K4]`. |
| `Imports.SharedPhone` | Info | Aynı telefon başka adlı müşteride var (dosyada veya kiracıda); yeni müşteri oluşur. |
| `Imports.PossibleDuplicate` | Warning | Telefon ve e-posta yok ve aynı (katlanmış) ad dosyada/kiracıda zaten var; yeni müşteri oluşur. |
| `Imports.OwnerNotFound` | Error | Hasta satırının sahibi dosyada veya kiracıda bulunamadı / belirsiz. |
| `Imports.OwnerlessPetSkipped` | Info | Sahipsiz hasta (2026-11-14): `SahipAdSoyad` dolu ama harf/rakam taşımıyor ya da tek karakter (E-vet'te silinmiş müşteri kartı: `.`), sahip çözülemedi ve hiçbir aşı / klinik geçmiş / randevu satırı bu `HayvanNo`'ya bağlanmıyor: aktarılacak bilgi olmadığından satır **atlanır** (hata değil). Bağlı kaydı olan sahipsiz hasta `OwnerNotFound` / `OwnerRowInvalid` hatası almaya devam eder. Yer tutucu müşteri yapılmadı: gerçek yedekte sahipsiz 5 hastanın 4'ü sahibi değişen hayvanın eski kaydıydı ve birleştirmeyle çözüldü; kalan 1 hastanın kaydı yok. |
| `Imports.OwnerRowInvalid` | Error | Sahip müşteri satırı hatalı olduğundan hasta aktarılamaz. Mesaj asıl nedeni taşır: `Müşteri aktarılmadı: <müşteri satırının ilk hatası> (Müşteriler satır N)` (2026-11-14). |
| `Imports.PetNotFound` | Error | Aşı satırının hastası dosyada veya kiracıda bulunamadı / belirsiz. |
| `Imports.PetRowInvalid` | Error | Hasta satırı hatalı olduğundan aşı / klinik geçmiş / randevu aktarılamaz. Mesaj asıl nedeni taşır: `Hasta aktarılmadı: <hasta satırının ilk hatası> (Hastalar satır N)` (2026-11-14). |
| `Imports.DuplicateVaccination` | Info | Aynı hasta + aynı aşı tanımı + aynı uygulama günü (+ aynı doz numarası) dosyada önceden var veya kiracıda kayıtlı; eylem `Skip`. |
| `Imports.ScheduledVaccinationOverdue` | Info | Dönüştürücü satırı (`Durum = Planlı`): eski programda yapılmamış, tarihi geçmiş aşı; gecikmiş planlı aşı olarak aktarılır (2026-11-30). |
| `Imports.PlannedVaccineCovered` | Info | Planlı satır: kiracıda aynı aşı plan günü ya da sonra yapılmış veya aynı güne planlı; eylem `Skip` (atlama nedeni, "zaten var"). |
| `Imports.SourceRowNotTransferred` | Info | Dönüştürücünün kaynakta görüp aktarmadığı satır (`AktarilmamaNedeni` dolu); mesaj nedendir; eylem `Skip`; atlananlar raporunda listelenir (2026-11-30). |
| `Imports.BalanceMergedFromDuplicate` | Info | Dosyadaki mükerrer müşteri kartının bakiyesi ilk karta eklendi (iki satıra da tutarıyla, 2026-11-30). |
| `Imports.TaxIdInvalid` | Warning | `KimlikNo` geçerli 11 haneli TCKN veya 10 haneli VKN değil; fatura bilgisi boş aktarılır (`value` özgün). |
| `Imports.StatusUnrecognized` | Warning | Müşteri (`Aktif`/`Pasif`) veya hasta (`Aktif`/`Vefat`/`Ölü`) durumu tanınmadı; aktif aktarılır. |
| `Imports.InactiveClient` | Info | Eski programda pasif müşteri; hatırlatma istemiyor olarak işaretlenir. |
| `Imports.DeceasedDateIgnored` | Warning | Vefat tarihi okunamadı, gelecekte ya da doğumdan önce; tarihsiz vefat aktarılır. |

Bağlantı çözümü: **Hasta→müşteri:** `MusteriNo` doluysa yalnız dosyadaki müşteri satırı aranır (bulunamazsa `OwnerNotFound`, `MusteriNo` kiracıdaki kayıtlara bağlanmaz). `MusteriNo` yoksa/eşlenmemişse `SahipAdSoyad + SahipTelefon`: telefon geçerliyse önce dosyadaki müşteri (ad+telefon), sonra kiracıdaki müşteri (ad+telefon); telefon boş/geçersizse (`PhoneInvalid` uyarısı) dosyadaki müşteri tablosunda **aynı katlanmış adlı tek** müşteri aranır (birden çok ya da yoksa `OwnerNotFound`; kiracı tarafında telefonsuz ad eşleşmesi yapılmaz). Müşteri satırı mevcut müşteriyle eşleştiyse (`Match`/`Skip` modu) hasta o kiracı müşterisine bağlanır. **Aşı→hasta:** `HayvanNo` doluysa dosyadaki hasta satırı; yoksa sahip (yukarıdaki kural) + `HayvanAdi` + `Tur` ile dosyadaki hasta, sonra sahibin kiracıdaki hastaları. Hasta mevcut hastayla eşleştiyse (aynı müşteri + Türkçe duyarlı ad anahtarı + tür) aşı o hastaya bağlanır. **`Tur` boşsa (2026-11-11):** sahibin aynı adlı **tek** hastası bağlanır (önce dosyada, dosyada yoksa kiracıda); aynı adlı birden çok hasta (farklı tür) `PetNotFound` ("Tür olmadığı için hasta ayırt edilemedi"). Kural aşı, klinik geçmiş ve randevu tablolarında aynıdır; eşleme düzeyindeki zorunlu alan grubu (`SahipAdSoyad + SahipTelefon + HastaAdi + Tur` veya `HastaNo`) değişmedi.

Katalog değerleri satır bağlamında `ImportValueResolver` ile çözülür (bölüm 5): tür → ırk (türün ırkları) → renk; aşı → hastanın türü. Sonuç `Empty` zorunlu alanda `RequiredMissing`; `Unmapped` tür/aşı `Error`, ırk/renk `Info` (serbest metin).

Normalize değerler: telefon `905XXXXXXXXX`; e-posta küçük harf; tarih `yyyy-MM-dd`; cinsiyet `Male|Female`; mikroçip yalnız rakam; aşı tarihleri bölüm 4.4'teki gibi İstanbul 12:00 → UTC. Normalize satır `NormalizedJson` içinde saklanır (kişisel veri: bölüm 10). Planlanan eylem ve bağlı kayıt kimliği de buradadır; B4 eşleşmeleri uygulama anında yeniden çözer.

Toplu sorgular (N+1 yok): doğrulama kiracının mevcut verisini sabit sayıda sorguyla okur — katalog (tür, ırk, renk, aşı tanımı: 4 sorgu), partinin hazırlık satırları (1), dosyadaki tüm telefon/e-posta/ad kümeleriyle **tek** müşteri sorgusu, bulunan müşterilerin ve dosyadaki çiplerin hastaları için **tek** hasta sorgusu, bulunan hastaların uygulanmış aşıları için **tek** aşı sorgusu (kümeler tek JSON parametresiyle gider); satır sonuçları EF toplu yazmasıyla kaydedilir (komut başına ~42 satır, satır başına komut yok). SELECT sayısı satır sayısına bağlı değildir. Ölçüm (yerel LocalDB, doğrulama isteği): 9 satırlı dosya ve 10.200 satırlı dosyada **16 SELECT** (kimlik/abonelik/yetki/parti okumaları dahil), 24.000 satırda da 16; 10.200 satır ≈ 1,3 sn, 243 satır-güncelleme komutu (24.000 satır: 572).

**Ad karşılaştırması (ADR-019 K4):** Türkçe duyarlı ve aksan duyarsızdır; `AYŞE YILMAZ`, `Ayşe Yılmaz` ve `AYSE YILMAZ` aynı kişidir, `I/ı/İ/i` birbirine eşittir, baştaki/sondaki/art arda boşluk yok sayılır. Yalnız karşılaştırma anahtarıdır; kayıtlı ad olduğu gibi kalır. Kural tek yerde (`Client.NormalizeFullNameForDuplicateCheck`) yaşar, içe aktarma onu aynen izler. Hayvan adı mükerreri de aynı kuralı izler (`KARAMEL` = `Karamel`; `Pet.NormalizeNameForDuplicateCheck`, müşteri kuralına yönlenir).

**Alınmayan alan değeri (2026-11-14):** Alan düzeyindeki bir sorun yüzünden alınmayan değer kaybolmaz.
- **Kapsam:**
  - Hastada: gelecek ya da okunamayan doğum tarihi, tanınmayan cinsiyet / kısırlık / durum, geçersiz ağırlık ve vefat tarihi, okunamayan mikroçip.
  - Klinik geçmişte: geçersiz kilo ve ateş.
- **Sorun mesajı** değeri söyler: `… Dosyadaki değer (01.01.2027) hastanın notuna yazılacak.` (klinik geçmişte `kaydın notuna`).
- **Not satırı:** hastanın notuna (klinik geçmişte kaydın `Not` alanına) `Dosyadaki doğum tarihi: 01.01.2027 (gelecek tarih, alınmadı)` biçiminde bir satır eklenir.
- Kural tek yerde: `ImportValidationEngine.Dropped`.

## 7) Uçlar

Hata zarfı için bölüm 8. `{id}` = parti kimliği.

### 7.1 `GET /imports/template`
`?format=xlsx` (tek dosya) veya `?format=csv&table=customers|pets|vaccinations`. `Imports.Read`. `200` dosya (`Content-Disposition`), `Cache-Control: no-store`. İçerik bölüm 4.2 ("B2 şablon içeriği").

### 7.2 `POST /imports/batches` (parti oluştur)
`multipart/form-data`, `Imports.Manage`. Alanlar:

| Alan | Zorunlu | Not |
|------|---------|-----|
| `requestId` | **Evet** (Guid) | Aynı kiracı + aynı `requestId` ikinci çağrıda **aynı partiyi** döndürür (`200`); farklı içerikle gelirse `409 Imports.RequestIdConflict`. |
| `file` | Evet (XLSX için) | XLSX: üç sayfa içerebilir. Ya `file` ya da CSV alanlarından en az biri zorunludur. |
| `customersFile`, `petsFile`, `vaccinationsFile` | CSV için | Her biri ayrı CSV. `file` ile birlikte verilemez. |
| `kolayvetFiles` | Kolayvet için | Tekrarlanan alan, en çok 4 `.xlsx` (bölüm 15). Yalnız `sourceProfile = Kolayvet` ile ve başka dosya alanı olmadan. |
| `clinicId` | Aşı varsa evet | Bölüm 4.3. |
| `name` | Hayır | Listede görünen etiket (≤ 100); kişisel veri içermemeli. |
| `encoding`, `delimiter` | Hayır | CSV zorlaması. |
| `sourceProfile` | Hayır | Kaynak program: `Generic` (varsayılan), `Kolayvet`, `EVet` (bölüm 4.5; TIER-021). Partide saklanır, sütun önerisini seçer. |

İşlem: dosya boyut/biçim denetimi, **içerik özeti (SHA-256)** hesabı, başlıkların okunması, kanonik başlıklarla otomatik eşleme önerisi. Satırlar bu aşamada saklanır (`Uploaded`) ama doğrulanmamıştır.

**B2 davranışı (uygulandı):** Dosya alanları işlenir (bölüm 4.1 "B2 okuyucu ayrıntıları"). Sıra: kiracı/klinik denetimi → dosya imza/boyut denetimi → içerik özeti → aynı `requestId` tekrarı (`200` aynı parti; `name`, `clinicId` **ve içerik özeti** aynı olmalı, aksi `409 Imports.RequestIdConflict`) → aynı özetli aktif parti (`409 Imports.DuplicateFile`; `extensions.batchId` yalnız çağıranın görebildiği partiyse) → açık taslak sınırı → okuma (bölüm 4.1 hataları) → aşı tablosu var ve `clinicId` yok (`400 Imports.ClinicRequired`) → kayıt. Parti ve hazırlık satırları **tek veritabanı işleminde** yazılır; okuma hatasında hiçbir şey kalmaz. Satırlar `ImportBatchRow` olarak saklanır (`SourceJson` = başlık → metin sözlüğü, `NormalizedJson` boş, doğrulama durumu `Pending`); `summary.<tablo>.total` satır sayısı olur. Dosya yoksa `400 Imports.EmptyFile`. Aşı için `clinicId` erişimi B1'deki gibi okuma kapsamıyla denetlenir; aşı yazma erişimi ve `Vaccinations.Create` denetimi uygulama (B4) adımındadır. `encoding` ve `delimiter` değerleri izinli kümede değilse `400 Validation.FluentValidation`. Audit payload'ı dosya içeriği ve satır verisi taşımaz (yalnız `requestId`, `name`, `clinicId`, `encoding`, `delimiter`).

Yanıt gövdesi (B1 alanlarına ek): `tables[]` ve `warnings[]` (dosya okunurken çıkan notlar, bölüm 7.2.1). `tables[].table` = `customers|pets|vaccinations`; `rowCount` = veri satırı sayısı; `columns[]` = dosyadaki başlıklar sırasıyla `{ source, suggested, confidence, mapped }`: `suggested` kanonik başlık veya `null`, `confidence` `Exact` (kanonik adla katlanmış eşit) | `Profile` (seçilen kaynak programın hazır eşlemesi, bölüm 4.5) | `Alias` (takma adla eşit) | `None`, `mapped` kayıtlı eşlemedeki kanonik ad (eşleme kaydedilmemişse `null`). Öneri kuralı: önce `Exact`, sonra `Profile`, sonra `Alias`; bir kanonik alan en çok bir sütuna, bir sütun en çok bir kanonik alana önerilir (ilk gelen kazanır). Sütun başlığı karşılaştırması bölüm 4.1/5 katlamasıyladır. Takma ad tablosu koddadır (`ImportCanonicalSchema`); yönetilen veri değildir.

**B1 davranışı (uygulandı):** Dosya alanları henüz yoktur; yalnız `requestId` (zorunlu), `name` (≤ 100, boşluk kırpılır, boşsa null) ve `clinicId` (opsiyonel) okunur. `clinicId` verilirse kiracıya ait ve çağıranın erişebildiği klinik olmalı (`404 Clinics.NotFound` / `403 Clinics.AccessDenied`) ve aktif klinik bağlamıyla çelişmemeli (`400 Imports.ClinicContextMismatch`). Pasif kiracı `403 Tenants.TenantInactive`; abonelik yazma koruması mevcut kodlarla. Aynı `requestId` + aynı `name`/`clinicId` → `200` aynı parti; farklı `name` veya `clinicId` → `409 Imports.RequestIdConflict` (B2'de içerik özeti de karşılaştırmaya girer). Kiracıda 5 açık taslak varsa `409 Imports.TooManyOpenDrafts`. Yanıt gövdesi bölüm 7.5'teki parti nesnesidir (`tables[]` B2'de eklenir).

Aynı kiracıda **aynı içerik özetli** ve durumu `Discarded/Expired/RolledBack/CommitFailed` **olmayan** parti varsa `409 Imports.DuplicateFile` + `extensions.batchId` (aynı dosya iki kez yüklenip çift kayıt oluşmasın; geri alınmış partinin dosyası yeniden yüklenebilir).

**İstemci ayrılırsa (2026-11-15):** Dosyalar sunucuya ulaştıktan sonra parti, istemci bağlantıyı kesse de (sayfa yenilendi, sekme kapandı) oluşturulur; okuma ve yazma yarıda kesilmez.
- Kullanıcı partiyi listede bulur. Aynı dosyanın yeniden yüklenmesi `409 Imports.DuplicateFile` + `extensions.batchId` ile o partiye yönlenir; ekran "Bu dosya zaten yüklendi" bağlantısını gösterir.
- Hazırlık satırları toplu yazılır (`IImportBatchRowBulkWriter`, `SqlBulkCopy`, komutun transaction'ında). Gerçek E-vet yedeğinde (~52 bin satır) yükleme yerelde 51 sn → ~15 sn (okuma ve dönüştürme ~8 sn, yazma ~6 sn).
- Yanıt şekli değişmedi.

`201 Created` (`Location` → `GET /imports/batches/{id}`):

```json
{
  "id": "guid", "status": "Uploaded", "name": "string?", "clinicId": "guid?", "sourceProfile": "Generic|Kolayvet|EVet",
  "tables": [
    { "table": "customers", "rowCount": 1200,
      "columns": [ { "source": "Ad Soyad", "suggested": "AdSoyad", "confidence": "Exact|Profile|Alias|None", "mapped": null } ] }
  ],
  "warnings": [ { "code": "Imports.EncodingSuspect", "table": "customers", "message": "...", "severity": "attention" } ],
  "createdAtUtc": "...", "createdBy": "guid"
}
```

#### 7.2.1 Dosya notları (`warnings[]`, 2026-11-16)

Hata olmayan okuma ve dönüştürme bulguları. Yüklemede partiye yazılır (`ImportBatches.WarningsJson`, yanıttaki biçimle) ve sonra değişmez; parti ayrıntısıyla (`tables[]` ile birlikte: yükleme, `GET .../{id}`, eşleme, doğrulama, uygulama, geri alma yanıtları) döner, listede `null`'dır. Bu alandan önce yüklenmiş partide `null`. Notlar kişisel veri taşımaz (sayı ve genel metin); satır verisi temizlense de kalır.

```json
{
  "code": "Imports.EVet.SameOwnerSameName", "table": "pets",
  "message": "Aynı sahipte aynı adlı birden çok hasta: 184 muayene / görev satırı … ; 26 satırın hangi hastaya ait olduğu aktarma ekranında sorulacak.",
  "severity": "decision", "count": 26, "unit": "satır", "title": "hangi hastaya ait, sizden sorulacak",
  "source": "Randevu ve Muayene Listesi",
  "parts": [ { "label": "Hastası size sorulacak", "count": 26, "severity": "decision" },
             { "label": "Doğru hastaya kendiliğinden bağlandı", "count": 184 } ],
  "outcome": "Aynı sahipte aynı adlı birden çok hasta var. …",
  "target": { "anchor": "required" }
}
```

| Alan | Anlam |
|------|-------|
| `code`, `table`, `message` | Değişmedi. `message` her notta vardır: tam cümle, geri dönüş ve günlük için. `table` kanonik anahtar ya da `null` (dosya geneli). |
| `severity` | `decision` (sizden seçim bekleniyor) · `attention` (aktarılır ama veri değişir ya da kontrol edilmeli) · `info` · `skipped` (aktarılmayacak). Yoksa `info` sayılır. Ekran sırası: karar → dikkat → bilgi → aktarılmayacak; aynı türde dizi sırası korunur. |
| `count`, `unit`, `title` | Tek satır: `{count} {unit} {title}` ("26 satır hangi hastaya ait, sizden sorulacak"). `count` ham sayıdır, biçimi ekran yapar. `count` ya da `title` yoksa not düz metin (`message`) gösterilir. |
| `source` | Notun dayandığı dosya ya da rapor ("Randevu Listesi", "Aşı Bilgisi raporu"). |
| `parts[]` | Alt kırılım `{ label, count, severity? }`. |
| `outcome`, `example` | "Ne olacak" cümlesi; örnek değer ("Pamuk (E-vet 1234)", "1234#56"). |
| `target` | Gidilecek yer. `anchor = required`: Doğrulama adımındaki "Sizden beklenen" (belirsiz hasta seçimi, bölüm 13.4). `anchor = rows` (`table`, `reason`): satır incelemesi; satırlar neden kodu taşımadığından **henüz üretilmez** (faz 2). Düğme metnini ekran üretir. |

Kodlar ve türler (tek yer: `ImportReadNotes`, `EVetNotes`):

| Kod | Tür | Ne zaman |
|-----|-----|----------|
| `Imports.EncodingSuspect` | attention (yapısız) | CSV'de okunamayan karakter var. |
| `Imports.TableEmpty` | skipped (yapısız) | Sayfa ya da dosyada veri satırı yok. |
| `Imports.EVet.OwnerLink` | info | Hastaların sahibine bağlanma yolu (rapordaki protokol / sahip adı). |
| `Imports.EVet.OwnerReportMissing` | attention | Hasta Listesi raporu yüklenmedi; hastalar sahibine yalnız adla bağlanır. |
| `Imports.EVet.ChipToNote` | attention | Mikroçip rakam dışı ya da başka hastada kayıtlı; nota taşınır. |
| `Imports.EVet.FormerRecordsMerged` | info | Aynı hayvanın ek kayıtları tek hastada birleşir. |
| `Imports.EVet.SameNameRenamed` | attention (yalnız birleşen tekrar kayıt varsa info) | Aynı sahipte aynı ad ve türle birden çok hasta; adına E-vet protokolü eklenir. |
| `Imports.EVet.DuplicateProtocol` | attention | Protokol numarası birden çok kayıtta; numaraya satır no eklenir. |
| `Imports.EVet.SameOwnerSameName` | decision (seçilecek satır yoksa info) | Aynı sahipte aynı adlı hastalar; çözülemeyen satırların hastası sorulur (`target.anchor = required`). |
| `Imports.EVet.TaskConversion` | info | Görevler aşı geçmişine ve randevuya dönüşür. |
| `Imports.EVet.TasksToRecords` | info | Geçmiş aşı dışı görevler eski program kayıtlarına eklenir. |
| `Imports.EVet.EarlyCompleted` | attention | Planlanandan önce tamamlanmış görev aktarma günüyle yazılır. |
| `Imports.EVet.TasksSkipped` | skipped | Aktarılmayacak görevler; `parts` nedenler (çoktan aza). |
| `Imports.EVet.VaccineReport` | attention (hepsi eşleştiyse info) | Aşı Bilgisi raporu satırlarının aşılarla eşleşmesi. |
| `Imports.EVet.PassiveProducts` | skipped | E-vet ürün listesindeki pasif (`[-]`) ürünler. |

Karar notu yükleme anının durumudur; seçimler doğrulamada yapılır. Önizlemede bekleyen hasta seçimi kalmadıysa ekran karar notunu "bilgi" gösterir (sunucu notu yeniden yazmaz).

### 7.3 `PUT /imports/batches/{id}/mapping`
`Imports.Manage`; durum `Uploaded|Mapped|Validated|ValidationFailed`. Tam değiştirme:

```json
{
  "columns": { "customers": { "AdSoyad": "Ad Soyad", "Telefon": "Cep" }, "pets": { }, "vaccinations": { } },
  "valueMappings": [ { "kind": "species", "source": "Kopek", "targetId": "guid" } ],
  "options": { "onDuplicateClient": "Match" }
}
```
`options.onDuplicateClient` `[K4]`: `Match` (öneri) | `Skip` | `Error`. Doğrulanmış parti eşleme değişince `Mapped`'a düşer (önizleme geçersiz). Yanıt: güncel parti özeti. Hatalar: `Imports.MappingIncomplete`, `Imports.MappingUnknownColumn`, `Imports.ValueMappingTargetInvalid` (hedef yok/pasif/tür uyumsuz).

**B2 davranışı (uygulandı):** `columns` anahtarı `kanonik başlık → kaynak sütun adı`dır (örnekteki gibi). `columns` / `valueMappings` / `options` tamamı tam değiştirme; `options` verilmezse `onDuplicateClient = Match`. Denetimler (tümü `400`, hiçbir şey kaydedilmez):
- Partide olmayan tablo anahtarı, tablonun kanonik listesinde olmayan alan adı (büyük/küçük harf duyarlı kanonik ad), tabloda bulunmayan kaynak sütun adı (başlıkla birebir) → `Imports.MappingUnknownColumn`.
- Aynı kaynak sütunun aynı tabloda iki kanonik alana eşlenmesi → `Imports.MappingSourceReused`.
- Partide bulunan her tablo için zorunlu alanlar: müşteri `AdSoyad`; hasta `HayvanAdi`, `Tur` ve sahip bağlantısı (`MusteriNo` **veya** `SahipAdSoyad`+`SahipTelefon`); aşı `AsiAdi`, `UygulamaTarihi` ve hasta bağlantısı (`HayvanNo` **veya** `SahipAdSoyad`+`SahipTelefon`+`HayvanAdi`+`Tur`). Eksik → `Imports.MappingIncomplete` (mesaj eksik alanları sayar). Tablolar arası bağlantı tutarlılığı (hasta `MusteriNo` ile bağlanıyorsa müşteri tablosunda `MusteriNo` eşlenmiş olması) `validate` (B3) adımındadır.
- `valueMappings[].kind` ∈ `species|breed|vaccine|color`; `source` boş olamaz (≤ 200); aynı `kind` + katlanmış `source` iki kez verilemez; `targetId` dolu ise hedef var, aktif ve (aşı için) kiracıya görünür olmalı → `Imports.ValueMappingTargetInvalid`. Tür uyumu (ırk–tür, aşı–hasta türü) satır bağlamı gerektirdiğinden `validate` (B3) adımındadır. `targetId = null` bilinçli atlamadır.
- `options.onDuplicateClient` izinli kümede değilse `400 Validation.FluentValidation`.
Durum geçişi domain'dedir (`Uploaded|Mapped|Validated|ValidationFailed` → `Mapped`, önceki `validationId` silinir); diğer durumda `409 Imports.InvalidState`. Yanıt `200` + parti nesnesi (`tables[].columns[].mapped` kayıtlı eşlemeyi gösterir). Audit eylemi `ImportBatch.Mapping` (hedef `ImportBatchId`; payload'da sütun/değer eşleme gövdesi **yazılmaz**: kaynak değerler kişisel veri taşıyabilir).

### 7.4 `POST /imports/batches/{id}/validate`
`Imports.Manage`; durum `Mapped|Validated|ValidationFailed`. **Veritabanına müşteri/hasta/aşı yazmaz** (yalnız parti ve satır sonuçları). K13'ten beri **arka plan işidir** (aşağıda). Sonuçta `Validated` (satır hataları olsa da) veya `ValidationFailed` (dosya düzeyi sorun: zorunlu sütun yok, yapısal bozukluk, hiç geçerli satır yok). Aynı kiracıda başka aktif iş varsa `409 Imports.AnotherJobRunning`. Bitmiş partide tekrar çağrılabilir (aynı eşleme → aynı sonuç, yeni `validationId`).

**K13 davranışı (uygulandı; ADR-019 K13, B4 commit işiyle aynı desen):**
- **İstek** (hızlı, satır okumaz): kiracı → görünürlük (`404 Imports.BatchNotFound`) → **tekrar**: parti `Validating` ise `200` + parti (yeni iş yok; eşleme bu sırada değiştirilemediği için aynı iştir) → durum `Mapped|Validated|ValidationFailed` değilse `409 Imports.InvalidState` (eşlemesiz `Uploaded` dahil) → zorunlu alan eşlemesi eksikse `400 Imports.MappingIncomplete` → parti `Validating` kaydedilir (kira boş = kuyrukta; kiracıda başka aktif iş `409 Imports.AnotherJobRunning`; eşzamanlı ikinci istek rowversion'a çarpar ve parti `Validating` olduysa `200` tekrar, aksi `409 Imports.ConcurrencyConflict`) → `202` + parti. Audit `ImportBatch.Validate` istekte yazılır (payload yalnız parti kimliği).
- **İş kuyruğu** parti tablosudur; doğrulama işçisi (`ImportValidationHostedService` + `ImportValidationProcessor`) `Validating` ve kirası boş/dolmuş partiyi `LeaseOwner`/`LeaseUntilUtc` (**5 dk**, `ImportBatch.ValidationLeaseDuration`) ile alır (rowversion: iki örnekten yalnız biri). Ayarlar uygulama işiyle ortaktır (`Imports:Commit:WorkerEnabled`, `PollIntervalSeconds`). Kullanıcı bağlamı olmadan partinin kiracısı adına çalışır.
- **Çalışma:** satırlar bir kez okunur, katalog + mevcut veri toplu okunur (sorgu sayısı satır sayısından bağımsız), kurallar bellekte çalışır (`ImportValidationRunner` → `ImportValidationEngine`; kurallar B3 ile aynı). Dosya düzeyi sorunda satırlara dokunulmaz, parti `ValidationFailed`. Aksi hâlde önceki satır sonuçları kira yenilemesiyle **aynı işlemde** sıfırlanır (`ValidationStatus = Pending`; ilerleme yalnız bu turu sayar), yeni sonuçlar **500 satırlık parçalarla** yazılır; her parça kira yenilemesiyle aynı `SaveChanges`'tedir (kira başka işçiye geçtiyse parça yazılmaz, eski işçi durur). Son adımda sayaçlar ve durum (`Validated` + yeni `validationId` | `ValidationFailed`) yazılır; kira bırakılır.
- **Çökme / yeniden başlatma:** süreç çökerse veya kapanırsa parti `Validating` kalır; kira dolunca (en geç 5 dk) başka örnek/yeniden başlayan uygulama devralır ve doğrulamayı **baştan** çalıştırır (ürün tablolarına yazılmadığı için tekrar zararsızdır; yarım yazılmış sonuçların üzerine yazılır). Beklenmeyen hata partiyi `ValidationFailed` yapar (yeniden doğrulanabilir) ve `ImportBatch.ValidationCompleted` audit kaydı başarısız yazılır; hata sonuç yazımı sırasında olduysa bazı satırların doğrulama durumu `Pending` kalabilir (sayaçlar yalnız `total`), sonuç için yeniden doğrulanmalıdır.
- **Geri basınç uygulanmaz:** doğrulama outbox olayı üretmez (yalnız `ImportBatchRows` ve parti güncellenir); sağlık uçlarını etkileyen birikim yoktur.
- **İptal yoktur:** başlamış doğrulama durdurulamaz; `Validating` iken eşleme, silme ve commit `409 Imports.InvalidState` döner. Ölçülen süre (pilot ölçeği 5.000 müşteri / 8.000 hasta / 20.000 aşı, LocalDB) yeniden doğrulamada ~2–4 sn, ilk doğrulamada ~11–27 sn (`IMPORT_PERFORMANCE_FINDINGS.md` §7).
- Audit: iş bitince `ImportBatch.ValidationCompleted` (aktör yok; hedef parti; payload yalnız durum ve tablo başına `total/valid/warning/error`).

**B3 davranışı (K13 ile değişti; tarihçe):** İş **kısa ve senkrondu**: istek `Validating` durumuna geçirip kaydeder (kiracıdaki tek-aktif-iş benzersiz indeksi ikinci eşzamanlı doğrulamayı/uygulamayı `409 Imports.AnotherJobRunning` ile reddeder), tüm satırları bellekte işler, satır sonuçlarını ve parti durumunu **tek veritabanı işleminde** yazar ve `200` + parti nesnesi döner (`202`/yoklama yok; sınırlar 25.000 satırı aşmadığından arka plan işi gereksiz bulundu — süre ölçümü ve gerekirse arka plana taşıma kararı T diliminde; T ölçümü: 23.000 satırlık ilk doğrulama yerelde ~38 sn, ikinci partide mevcut kayıt sorguları kiracı büyüdükçe karesel büyüyor, öneri `IMPORT_PERFORMANCE_FINDINGS.md` §4.1, §4.5). Kira (`leaseOwner`, `leaseUntilUtc`, 5 dakika) bir çökme sonrası takılı kalan `Validating` partiyi korur: kira dolduktan sonra aynı parti yeniden doğrulanabilir (`Validating` kaynak durum olur); kira dolmadan `409 Imports.AnotherJobRunning`. Beklenmeyen hata partiyi `ValidationFailed` yapar ve yeniden fırlatılır (500). Durum kuralları: kaynak `Mapped|Validated|ValidationFailed` (süresi dolmuş kirayla `Validating`); aksi `409 Imports.InvalidState` (eşlemesiz `Uploaded` dahil).
- **Dosya düzeyi başarısızlık** (`ValidationFailed`, satırlar işlenmez; nedenler `preview.blockers`): hasta tablosu yalnız `MusteriNo` ile bağlanıyorsa (sahip adı+telefon eşlenmemişse) müşteri tablosu partide yok veya orada `MusteriNo` eşlenmemiş (`Imports.OwnerLinkUnavailable`); aşı tablosu yalnız `HayvanNo` ile bağlanıyorsa hasta tablosu partide yok veya orada `HayvanNo` eşlenmemiş (`Imports.PetLinkUnavailable`); işlenen tüm satırlar hatalı (`valid + warning = 0` tüm tablolarda; `Imports.NoImportableRows`).
- Eşleme çok geç bozulmuşsa (zorunlu alan kaybı; olağan akışta `PUT mapping` engeller) `400 Imports.MappingIncomplete`.
- Önceki doğrulamanın satır sonuçları yeni sonuçlarla tamamen yer değiştirir; `validationId` her seferinde yenilenir.

### 7.5 `GET /imports/batches/{id}` ve `GET /imports/batches`
`Imports.Read`. Ayrıntı:

```json
{
  "id": "guid", "status": "Validated", "name": "string?", "clinicId": "guid?", "sourceProfile": "EVet",
  "validationId": "guid?", "validatedAtUtc": "...", "committedAtUtc": "...", "rolledBackAtUtc": "...",
  "remindersReleasedAtUtc": null,
  "progress": { "phase": "Validating|Committing|RollingBack", "processed": 4300, "total": 12000 },
  "summary": { "customers": {…}, "pets": {…}, "vaccinations": {…} },
  "payloadPurgedAtUtc": null
}
```
`summary.<tablo>`: `{ "total", "valid", "warning", "error", "willCreate", "willMatch", "willSkip" }`; uygulama sonrası `created`, `matched`, `skipped`, `failed`. Liste: `?page=1&pageSize=20&status=` (`pageSize` ≤ 100), yeniden eskiye sıralı, mevcut liste zarfıyla (`items`, toplam sayı).

**B1 yanıt şekli (uygulandı; ayrıntı ve liste öğesi aynı nesne):**

```json
{
  "id": "guid", "status": "Uploaded", "name": "Eski sistem 1. parti", "clinicId": "guid|null",
  "validationId": null, "createdByUserId": "guid", "createdAtUtc": "...", "updatedAtUtc": null,
  "validatedAtUtc": null, "committedAtUtc": null, "rolledBackAtUtc": null,
  "remindersReleasedAtUtc": null, "payloadPurgedAtUtc": null,
  "summary": {
    "customers":    { "total": 0, "valid": 0, "warning": 0, "error": 0, "willCreate": 0, "willMatch": 0, "willSkip": 0, "created": 0, "matched": 0, "skipped": 0, "failed": 0 },
    "pets":         { "...": 0 },
    "vaccinations": { "...": 0 }
  }
}
```

- `progress` parti nesnesine **eklenmedi**; B4'te ayrı uçtur (bölüm 7.14). `updatedAtUtc` son durum değişikliğidir (7 günlük süre bunun üzerinden, yoksa `createdAtUtc`).
- `rollbackWindowDays` (2026-11-17): geri alma süresi, gün (şu an 15). Her parti nesnesinde dolu; uygulamadan önce bilgi metni bunu kullanır.
- `canRollback`, `rollbackDeadlineUtc` (2026-11-16): geri almanın şu an başlatılabildiği ve son anı (bölüm 9.1). `rollbackDeadlineUtc` yalnız geri alınabilir durumda (`Committed|CommitFailed|PartiallyRolledBack|RollbackFailed`) doludur; geçmişse aktarma kesinleşmiştir ve `canRollback = false`.
- Liste: `GET /imports/batches?page=1&pageSize=20&status=Uploaded&includeClosed=false` → `{ items, page, pageSize, totalItems, totalPages }`; `pageSize` 1–100, `status` geçersizse `400`. Sıralama `createdAtUtc` azalan. `status` verilmezse kapanmış partiler (`RolledBack`, `Discarded`, `Expired`; kodda `ImportBatchStatusSets.Closed`) yalnız `includeClosed=true` ile gelir; verilen `status` her zaman uygulanır. Filtre sorguda uygulanır, `totalItems` ve sayfalama buna göre hesaplanır.
- Görünürlük: yalnız çağıranın kiracısı. Klinik bağlı parti (`clinicId` dolu) yalnız o kliniğe erişebilen kullanıcıya görünür; erişemeyen için ayrıntı `404 Imports.BatchNotFound`, listede görünmez. Klinik bağsız parti kiracıdaki `Imports.Read` sahiplerine görünür (müşteri/hasta kiracı genelidir).

### 7.6 `GET /imports/batches/{id}/preview` (kuru çalıştırma sonucu)
`Imports.Read`; doğrulaması bitmiş parti: `Validated`, `ValidationFailed`, `Committing`, `Committed`, `CommitFailed`, `RollingBack`, `RolledBack`, `PartiallyRolledBack`, `RollbackFailed`; diğer durumda (`Uploaded`, `Mapped`, `Validating`, `Discarded`, `Expired`) `409 Imports.InvalidState`. Yanıt (`Cache-Control: no-store`):

```json
{
  "validationId": "guid|null",
  "status": "Validated",
  "summary": { "customers": {…}, "pets": {…}, "vaccinations": {…} },
  "unmappedValues": [ { "kind": "species", "source": "Kopek", "rowCount": 41, "blocking": true } ],
  "reminderImpact": {
    "vaccinationsWithDueDate": 900, "vaccinationsWithFutureDueDate": 830, "vaccinationsWithPastDueDate": 70,
    "clientsWithEmail": 410, "emailsWithinReminderWindow": 95, "reminderWindowDays": 3,
    "tenantRemindersEnabled": false, "excludedByDefault": true
  },
  "issueCounts": [ { "code": "Imports.PhoneInvalid", "severity": "Warning", "rowCount": 37 } ],
  "canCommit": true,
  "blockers": [ "Imports.VaccineUnmapped" ],
  "payloadPurged": false,
  "notImportedReasons": [
    { "table": "clinicalRecords", "kind": "Skipped", "code": "Imports.ClinicalRecordEmpty", "rowCount": 4329 },
    { "table": "clinicalRecords", "kind": "Error", "code": "Imports.PetNotFound", "rowCount": 19 }
  ]
}
```
- `unmappedValues`: eşlenemeyen benzersiz kaynak değerler (katlanmış anahtarla tekilleştirilir; `source` ilk görülen yazım), `kind` = `species|vaccine|breed|color`, `rowCount` değerin geçtiği satır sayısı. `blocking`: tür/aşı için `true` (satırlar hatalıdır; kullanıcı `valueMappings` ile eşler veya `targetId: null` ile atlar), ırk/renk için `false` (serbest metin/nota düşer, eşleme isteğe bağlı). Sıralama: `kind`, sonra `rowCount` azalan.
- `reminderImpact` (yalnız bilgi; ADR-019 K3, bölüm 6.3): yalnız **`action = Create` ve hatasız** aşı satırları sayılır. `vaccinationsWithDueDate` sonraki aşı tarihi dolu olanlar; `vaccinationsWithFutureDueDate` / `vaccinationsWithPastDueDate` bunların çağrı anına göre gelecekte / geçmişte kalanı (geçmişte kalan hatırlatma **üretmez**); `clientsWithEmail` gelecek vadeli aşıların sahiplerinden e-postası olan benzersiz müşteri sayısı (dosyadaki veya eşleşen mevcut müşteri); `emailsWithinReminderWindow` vadesi `(şimdi, şimdi + reminderWindowDays]` içinde olan ve sahibinin e-postası bulunan aşı sayısı (hatırlatma serbest bırakılırsa mevcut işçi kuralının üreteceği e-posta üst sınırı; `BatchSize` turlarına bölünür); `reminderWindowDays` kiracı ayarı `VaccinationReminderDaysBefore` (ayar kaydı yoksa varsayılan 3); `tenantRemindersEnabled` kiracı aşı hatırlatması açık mı; `excludedByDefault` her zaman `true` (içe aktarılan aşılar varsayılan dışlanır). İleri tarihli e-postalar pencere ilerledikçe de oluşur; bu sayı yalnız bugünkü pencereyi gösterir.
- `issueCounts`: sorun kodu + önem başına etkilenen satır sayısı (aynı satırda aynı kod bir kez), `rowCount` azalan.
- `notImportedReasons` (2026-11-14, geriye uyumlu ekleme): tablo başına aktarılmayacak satırların nedeni. `kind = Skipped` bilerek atlanan hatasız satırdır, `kind = Error` hatalı satırdır. Satır başına **bir** neden sayılır:
  - Hatalı satırda ilk hata kodu.
  - Atlanan satırda ilk atlama kuralı. Atlama kuralları ve öncelik sırası tek yerde tutulur (`ImportRules.SkipReasons`): `ValueSkipped`, `ParentSkipped`, `AmbiguousPetSkipped`, `PetMergedByChoice`, `OwnerlessPetSkipped`, `ShortNameCustomerSkipped`, `ClinicalRecordEmpty`, `BlankExaminationSameDay`, `DuplicateInFile`, `DuplicateVaccination`, `DuplicateClinicalRecord`, `ClinicalRecordImportedBefore`, `DuplicateAccountEntry`, `DuplicateAppointment`, `PastAppointmentSkipped`.

  Bu yüzden bir tablonun `Error` toplamı `summary.<tablo>.error` değerine, `Skipped` toplamı `willSkip` değerine eşittir. Sıra: tablo (doğrulama sırası), önce `Skipped`, sonra `rowCount` azalan. Satır verisi temizlenmiş partide boştur. Ekran her tablo kartında "Atlanacak" ve "Hatalı" sayılarını bu nedenlerle açıklar.
- `canCommit`: durum `Validated`, `validationId` dolu, `blockers` boş ve `willCreate` toplamı > 0.
- `blockers`: dosya düzeyi nedenler (`Imports.OwnerLinkUnavailable`, `Imports.PetLinkUnavailable`, `Imports.NoImportableRows`) ve satırı olan **bloklayan** eşlenmemiş değer kodları (`Imports.SpeciesUnmapped`, `Imports.VaccineUnmapped`). Hatalı satırların varlığı tek başına engel değildir `[K2]` (`onErrors`, bölüm 7.9).
- Satır verisi temizlenmişse (`payloadPurgedAtUtc` dolu) `summary` korunur; `unmappedValues`, `issueCounts` boş, `payloadPurged = true`, `canCommit = false`, `blockers` yalnız dosya düzeyi. `reminderImpact` uygulanmış partide (B4) satır verisi gerektirmediği için gerçek kayıtlardan hesaplanmaya devam eder; uygulanmamış (`Expired`) partide sıfırdır.

### 7.7 `GET /imports/batches/{id}/rows`
`Imports.Read`; durum kuralı bölüm 7.6 ile aynı. Sorgu: `table=customers|pets|vaccinations` (verilmezse üç tablo: müşteri, hasta, aşı sırasıyla), `status=Valid|Warning|Error` (doğrulama durumu; uygulama sonrası `Created|Matched|Skipped|Failed|RolledBack|Kept` uygulama durumunu süzer; **`WillSkip`** (2026-11-15) doğrulamada bilerek atlanacak satırlar: hatasız ve eylemi `Skip`; önizlemedeki "atlanacak" sayısı, `code` ile tek nedene daralır), `code=<kural kodu>` (satırın sorunlarından birinin kodu), `page` (varsayılan 1), `pageSize` (varsayılan 50, 1–200). Sıralama: tablo, `rowNumber`. Yanıt `{ items, page, pageSize, totalItems, totalPages }`; öğe:

```json
{ "table": "pets", "rowNumber": 12,
  "validation": { "status": "Warning", "action": "Create" },
  "apply": { "status": "Pending", "targetId": null },
  "issues": [ { "severity": "Warning", "code": "Imports.MicrochipLength", "field": "Mikrocip", "message": "…" } ],
  "values": { "name": "Pamuk", "speciesId": "guid", "…": "…" },
  "source": { "Hayvan Adı": "Pamuk", "Tür": "Kedi" } }
```
`values` normalize edilmiş alanlardır (bölüm 6.4; tablo başına küçük camelCase nesne), `source` özgün satırdır (başlık → metin). Geçersiz `table`/`status`/sayfa parametresi `400 Validation.FluentValidation`. Kişisel veri içerdiğinden `Cache-Control: no-store`; temizlenmiş partide `410 Imports.PayloadPurged`.

### 7.8 `GET /imports/batches/{id}/errors?format=xlsx|csv[&rows=errors|skipped][&code=]`

**Atlananlar raporu (2026-11-15):** `rows=skipped` bilerek atlanacak satırları (§7.7 `WillSkip`) aynı biçimde indirir; `code=<kural kodu>` tek nedene daraltır. Ek sütunlar `SatirNo`, `Durum` (`Atlanacak`), `NedenKodu`, `Neden` (satırı atlatan kural, `ImportRules.SkipReasons`); dosya adı `vetinity-iceaktar-atlananlar.xlsx|csv`; satır yoksa tek `Atlanansiz` sayfası. Varsayılan `rows=errors` (aşağıdaki hata raporu, değişmedi); geçersiz `rows`/`code` `400`. Audit hedefine `rows` eklenir.

`Imports.Read`; durum kuralı bölüm 7.6 ile aynı; `format` zorunlu değil, varsayılan `xlsx` (geçersizse `400`). Hata raporu indirme: yalnız doğrulama durumu `Error` (veya uygulama durumu `Failed`) satırlar; her tablo için bölüm 4.3'teki **kanonik başlıklar değil, özgün kaynak sütunlar** (dosyadaki başlık sırasıyla, özgün değerlerle) ve ek sütunlar `SatirNo`, `Durum`, `HataKodu`, `Aciklama` (Türkçe; satırın birden çok hatası `;` ile ayrılır, `HataKodu`/`Aciklama` aynı sırada). XLSX'te tablo başına bir sayfa (`Musteriler`, `Hastalar`, `Asilar`; yalnız hatalı satırı olanlar; hata yoksa tek `Hatasiz` sayfası), CSV'de tablolar farklı başlık taşıdığından tek dosya sabit sütunlarla yazılır (UTF-8 BOM'lu, `;` ayırıcılı): `Tablo`, `SatirNo`, `Durum`, `HataKodu`, `Aciklama`, `Kaynak` (özgün satır `başlık=değer` çiftleri, `|` ile ayrılmış); düzeltilip yeniden yüklenecek rapor için XLSX önerilir. Düzeltilen dosya aynı şablonla **yeni parti** olarak yüklenebilir; daha önce oluşan kayıtlar `Matched`/`DuplicateVaccination` olacağından çift kayıt oluşmaz. Formül enjeksiyonu: `= + - @` (ve sekme/CR) ile başlayan **tüm** hücre değerlerinin başına `'` eklenir (`ImportCellSafety.ForExport`; başlık hücreleri dahil). XLSX'te bu `'`, Excel'in metin öneki (`quotePrefix`) olarak yazılır (hücre metindir, formül değildir, değer görünürde değişmez); CSV'de görünür `'` olarak yazılır. `Content-Disposition` dosya adı `vetinity-iceaktar-hatalar.xlsx|csv`; `Cache-Control: no-store`; temizlenmiş partide `410 Imports.PayloadPurged`. İndirme audit'e yazılır (`ImportBatch.ErrorReport`, hedef `ImportBatchId`; satır verisi yok).

### 7.9 `POST /imports/batches/{id}/commit`
`Imports.Commit` + bölüm 2'deki ek izinler. Gövde:

```json
{ "validationId": "guid", "onErrors": "SkipErrorRows" }
```
`onErrors` `[K2]`: `SkipErrorRows` (öneri; hatasız satırlar uygulanır, hatalılar atlanır ve raporlanır) | `FailIfAny` (hatalı satır varsa `409 Imports.HasErrorRows`, hiçbir şey yazılmaz). Önkoşullar: durum `Validated`; `validationId` güncel (`409 Imports.ValidationStale` aksi); kiracı aboneliği yazmaya açık (mevcut `TenantSubscriptionEffectiveWriteEvaluator`; aksi onun hata kodu); kiracı aktif. Yanıt `202 Accepted` + parti özeti (`Committing`). Aynı çağrının tekrarı (durum zaten `Committing/Committed`) **aynı özeti `200`** döner, yeni iş başlatmaz (idempotent).

**B4 davranışı (uygulandı):** `Imports.Commit` + parti tablolarına göre ek izinler (`Clients.Create`, `Pets.Create`, `Vaccinations.Create`; eksikse `403 Imports.AccessDenied`). Sıra: kiracı bağlamı → parti görünürlüğü (`404 Imports.BatchNotFound`) → **tekrar**: durum `Committing|Committed` ve gövdedeki `validationId` partinin `validationId`'si ise `200` + parti (iş yeniden başlamaz; `validationId` commit'in istek anahtarıdır: her doğrulama yeni kimlik ürettiği için ayrı `requestId` gerekmez) → durum `Validated` değilse `409 Imports.InvalidState`, `validationId` güncel değilse `409 Imports.ValidationStale` → ek izinler → pasif kiracı `403 Tenants.TenantInactive` (abonelik yazma koruması pipeline'da, mevcut kodlarla) → aşı tablosu varsa klinik: aktif klinik bağlamıyla çelişki `400 Imports.ClinicContextMismatch`, yazma erişimi `VaccinationClinicWriteScope` (`403 Clinics.AccessDenied` / `404 Clinics.NotFound`) → **önizlemedeki `canCommit` kuralı** (tek yer: `ImportCommitGate`; `blockers` boş ve `willCreate` toplamı > 0) tutmuyorsa `409 Imports.CommitBlocked` + `extensions.blockers` → `onErrors = FailIfAny` ve hatalı satır varsa `409 Imports.HasErrorRows` → durum `Committing` kaydedilir (kiracıda başka aktif iş `409 Imports.AnotherJobRunning`; eşzamanlı ikinci istek rowversion'a çarpar ve parti aynı `validationId` ile `Committing` olduysa **`200` tekrar** döner, aksi `409 Imports.ConcurrencyConflict`) → `202` + parti (`Location` yok; `GET .../progress` yoklanır). `onErrors` verilmezse `SkipErrorRows`; izinli küme dışı `400 Validation.FluentValidation`. Klinik yazma erişimi ve ek izinler **istek anında** denetlenir; arka plan işi kullanıcı bağlamı olmadan, partinin kiracısı adına çalışır. Audit: `ImportBatch.Commit` (payload: parti kimliği, `validationId`, `onErrors`); iş bitince `ImportBatch.CommitCompleted` (aktör yok; hedef parti, payload yalnız durum ve tablo başına sayılar).

Uygulama (arka plan): müşteri → hasta → aşı sırası; **sahip bazlı** işlem birimi (müşteri + hastaları + aşıları aynı veritabanı transaction'ında; sahip adımı başarısız olursa o sahibin tüm satırları `Skipped`/`Failed`, diğer sahipler etkilenmez). Her satırın sonucu ve oluşturulan/eşleşen kayıt kimliği, kaydın kendisiyle **aynı transaction'da** yazılır; süreç çökerse kaldığı yerden devam eder, yazılmış satır yeniden uygulanmaz. Uygulama anında eşleşme kuralları yeniden çözülür (önizlemeden sonra elle eklenen müşteri `Matched` olur); sayılar önizlemeden sapabilir ve nihai rapor esas alınır. Her kayıt mevcut oluşturma yoluyla (`CreateClientCommand`, `CreatePetCommand`, içe aktarma aşı yolu) yazıldığından outbox olayları (`client.created.v1`, `pet.created.v1`) aynen üretilir.

### 7.10 `POST /imports/batches/{id}/release-reminders`
`Imports.Commit`; durum `Committed|PartiallyRolledBack`. Gövde: `{ "confirmEmailCount": 95 }` (onay anındaki `emailsWithinReminderWindow` ile eşleşmezse `409 Imports.ReminderImpactChanged`, güncel sayı döner). Başarıda `remindersReleasedAtUtc` set edilir; geri alınamaz (tek yönlü), audit'e yazılır. Kiracıda aşı hatırlatması kapalıysa (`TenantReminderSettings`) yanıt `200` + `extensions.note` ("kiracı ayarı kapalı; hatırlatma gitmez"). `[K3]`

**B4 davranışı (uygulandı):** Sıra: kiracı → görünürlük (`404`) → **zaten serbest bırakılmışsa** `200` + `alreadyReleased: true` (sayı karşılaştırılmaz; idempotent, tarih değişmez) → durum `Committed|PartiallyRolledBack` değilse `409 Imports.InvalidState` → güncel etki **gerçek içe aktarılmış aşılardan** hesaplanır (bölüm 6.3) → `confirmEmailCount` güncel `emailsWithinReminderWindow`'a eşit değilse `409 Imports.ReminderImpactChanged` + `extensions.emailsWithinReminderWindow` (güncel sayı; kullanıcı yeniden onaylar) → `remindersReleasedAtUtc` yazılır (rowversion; çakışma `409 Imports.ConcurrencyConflict`). Gövde `{ "confirmEmailCount": int ≥ 0 }` (eksik/negatif `400 Validation.FluentValidation`). Yanıt `200`:

```json
{ "batch": { "...": "parti nesnesi" },
  "reminderImpact": { "emailsWithinReminderWindow": 95, "...": "bölüm 7.6 alanları" },
  "alreadyReleased": false,
  "note": "Kiracının aşı hatırlatma ayarı kapalı; ayar açılana kadar e-posta gitmez." }
```
`note` yalnız kiracı aşı hatırlatması kapalıysa doludur (taslaktaki `extensions.note` yerine gövdede; başarı yanıtında `ProblemDetails` yoktur). İşlem **geri alınamaz**; arayüz onay metninde bunu ve sayıyı göstermelidir. Serbest bırakma e-postayı hemen göndermez: hatırlatma işçisinin sonraki turunda (varsayılan 5 dk) pencere kuralıyla değerlendirilir. Audit: `ImportBatch.ReleaseReminders` (payload: parti kimliği, `confirmEmailCount`).

### 7.11 `GET /imports/batches/{id}/rollback-preview` (B5, uygulandı)
`Imports.Commit` (taslakta `Imports.Read`idi; yıkıcı işlemin ön adımıdır ve kayıt kimlikleri döner). Durum: uygulama başlamış parti (`Committed`, `CommitFailed`, `RollingBack`, `RolledBack`, `PartiallyRolledBack`, `RollbackFailed`); diğerlerinde `409 Imports.InvalidState`. Görünürlük bölüm 7.5 (başka kiracı/erişilemeyen klinik `404`). Hiçbir şey yazmaz; sabit sayıda sorgu (satır sayısına bağlı değil). `Cache-Control: no-store`.

```json
{ "status": "Committed",
  "canRollback": false, "canDeleteUnblockedOnly": true,
  "deletable": { "clients": 1199, "pets": 1898, "vaccinations": 3100 },
  "blocked":   { "clients": 1, "pets": 2, "vaccinations": 0 },
  "blockedItems": [ { "entity": "Pet", "id": "guid", "table": "pets", "rowNumber": 12, "reasons": ["HasVisits"],
                      "groupId": "guid",
                      "record": { "name": "Pamuk", "species": "Kedi", "petId": "guid", "petName": "Pamuk",
                                  "clientId": "guid", "ownerName": "Ayşe Yılmaz", "atUtc": null, "on": null, "kind": null } } ],
  "blockedItemsTruncated": false,
  "kept": { "matchedClients": 150, "matchedPets": 80 },
  "rolledBack": { "clients": 0, "pets": 0, "vaccinations": 0 },
  "remindersAlreadyReleased": false,
  "warnings": [ "Imports.PetEditsNotTracked" ] }
```
- Hesap yalnız uygulama sonucu `Created` (veya önceki kısmi geri almada `Kept`) satırların hedef kayıtları üzerindendir; kural ve neden kodları bölüm 9 (kodda tek yer: `ImportRollbackPlanner`; geri alma işi aynı kuralı birim işleminde yeniden çalıştırır).
- `deletable` / `blocked`: tablo başına kayıt sayısı. `blockedItems`: engelli kayıtlar (`entity` = `Client|Pet|Vaccination`, kaydı oluşturan satırın `table`/`rowNumber`'ı, `reasons` neden kodları); en çok 200 öğe, fazlası varsa `blockedItemsTruncated = true`. `entity` ayrıca `ClinicalRecord|AccountEntry|Appointment|Product` olabilir (bölüm 12.9).
- **Gruplama (2026-11-17):** `groupId` geri alma birimidir (müşteri kimliği; ürün kendi grubudur). Liste grup grup sıralıdır (birim sırası); grup içinde müşteri, hasta, randevu, aşı, klinik kayıt, hesap hareketi, sonra satır numarası. Böylece müşteri → hasta → randevu zinciri bir aradadır; 200 sınırı yalnız son grubu bölebilir. Zincir nedenleri (`HasKeptPets`, `HasKeptAppointments`, `HasKeptVaccinations`) aynı gruptaki kalan kayda işaret eder.
- **Kayıt tanıtımı (2026-11-17):** `record` kaydı kullanıcıya tanıtır; alanlar türe göre dolar, diğerleri `null`:

  | `entity` | `name` | Diğer alanlar |
  |---|---|---|
  | `Client` | ad soyad | `clientId` |
  | `Pet` | hasta adı | `species`, `petId`, `petName`, `clientId`, `ownerName` |
  | `Appointment` | — | `atUtc` (randevu anı), `kind` (randevu türü kodu), hasta ve sahip alanları |
  | `Vaccination` | aşı adı | `atUtc` (uygulama, yoksa sonraki tarih), hasta ve sahip alanları |
  | `ClinicalRecord` | kayıt türü | `on` (gün), hasta ve sahip alanları |
  | `AccountEntry` | açıklama | `on` (gün), `kind` (hareket türü kodu), `clientId`, `ownerName` |
  | `Product` | ürün adı | — |

  `record` kişisel veridir: yalnız önizlemede ve çağıranda `Imports.Commit` yanında **`Clients.Read` ve `Pets.Read`** izni varsa döner; yoksa ya da kayıt artık yoksa `null` (arayüz satır numarasına düşer). Günlüğe yazılmaz. `POST .../rollback` hatasındaki `extensions.blockedItems` `record` taşımaz (`groupId` taşır).
- `kept`: mevcut kayıtla eşleşen (`Matched`) satırlar; bunlar **hiçbir zaman** silinmez.
- `rolledBack`: daha önce geri alınmış (`RolledBack`) satır sayıları.
- `canRollback`: geri alma başlatılabilir (durum `Committed|CommitFailed|PartiallyRolledBack|RollbackFailed` **ve** geri alma süresi dolmamış, bölüm 9.1) ve `blocked` toplamı 0 (varsayılan `Fail` politikası). `canDeleteUnblockedOnly`: geri alma başlatılabilir, `blocked` > 0 ve `deletable` > 0. Süresi dolmuş partide ikisi de `false`; önizleme okunabilir kalır.
- `warnings`: `Imports.PetEditsNotTracked` (silinecek hayvan varsa: `Pet`'te düzenleme zamanı tutulmadığından sonradan yapılan düzenleme tespit edilemez ve hayvanla birlikte silinir; tasarım §9.3), `Imports.RemindersAlreadyReleased` (hatırlatmalar serbest bırakılmış: gönderilmiş e-postalar geri alınamaz). Arayüz onay metninde gösterir.

### 7.12 `POST /imports/batches/{id}/rollback` (B5, uygulandı)
`Imports.Commit` + parti tablolarına göre `Clients.Create` / `Pets.Create` / `Vaccinations.Create` (commit ile aynı kural, tek yer `ImportWritePermissions`; eksikse `403 Imports.AccessDenied`). Gövde:

```json
{ "requestId": "guid", "reason": "Yanlış dosya yüklendi", "blockedPolicy": "Fail" }
```
- `requestId` zorunlu (istek anahtarı). `reason` zorunlu, kırpılmış 1–500 karakter; audit'e yazılır (kişisel veri yazmayın). `blockedPolicy` `[K7]`: `Fail` (varsayılan) | `DeleteUnblockedOnly`. Geçersiz gövde `400 Validation.FluentValidation`.
- Sıra: kiracı → görünürlük (`404 Imports.BatchNotFound`) → **tekrar**: partinin son geri alma isteği bu `requestId` ise ve durum `RollingBack|RolledBack|PartiallyRolledBack|RollbackFailed` ise `200` + parti (iş yeniden başlamaz; aynı `requestId` farklı `blockedPolicy` ile gelirse `409 Imports.RequestIdConflict`) → durum `Committed|CommitFailed|PartiallyRolledBack|RollbackFailed` değilse `409 Imports.InvalidState` → geri alma süresi dolduysa `409 Imports.RollbackWindowClosed` ("Geri alma süresi doldu; aktarma kesinleşti.", bölüm 9.1) → ek izinler → pasif kiracı `403 Tenants.TenantInactive` → **plan** (bölüm 7.11 ile aynı hesap): `Fail` ve engelli kayıt varsa, ya da hiç silinebilir kayıt yokken engelli kayıt varsa `409 Imports.RollbackBlocked` + `extensions.blocked` (sayılar) + `extensions.blockedItems` (en çok 50) — hiçbir şey silinmez, durum değişmez → durum `RollingBack` kaydedilir (kiracıda başka aktif iş `409 Imports.AnotherJobRunning`; eşzamanlı ikinci istek aynı `requestId` ise `200` tekrar, aksi `409 Imports.ConcurrencyConflict`) → `202` + parti.
- **Arka plan işi** (commit işiyle aynı desen: iş kuyruğu parti tablosu, kira 2 dk + devralma, parça başına geri basınç; `Imports:Commit` ayarları geri alma işine de uygulanır): iş başında plan yeniden hesaplanır; `Fail` politikasında bu arada engel doğduysa hiçbir şey silinmez ve parti `RollbackFailed` olur (audit nedeni `Imports.RollbackBlocked`). Sonra **sahip birimleri** (bir müşteri + o müşterinin partide oluşturulan hastaları + bu hastaların ya da müşterinin mevcut hastalarının partide oluşturulan aşıları) sırayla, her biri **tek veritabanı işleminde** işlenir: bağımlılık denetimi silmeyle aynı işlemde yeniden yapılır (denetimle silme arasında açılan geliş/ücret yarışına karşı), sıra aşı → hasta → müşteri. `Fail` politikasında birimde iş sırasında engel doğarsa **birimin hiçbir kaydı silinmez** (satırlar `Kept`, neden `OwnerUnitBlocked`); `DeleteUnblockedOnly` politikasında birimin silinebilir kayıtları silinir, engelliler kalır. Satır sonucu (`RolledBack` / `Kept` + neden) ve kira yenilemesi silmeyle aynı işlemde yazılır; kirayı başka işçi devraldıysa birim geri alınır.
- Son durum: tüm hedef satırlar `RolledBack` → `RolledBack`; en az bir `Kept` → `PartiallyRolledBack`; beklenmeyen hata → `RollbackFailed` (silinmiş birimler silinmiş kalır; yeniden denenebilir). `PartiallyRolledBack` ve `RollbackFailed` partide geri alma süresi içinde (bölüm 9.1) **yeni `requestId`** ile tekrar geri alma başlatılabilir (yalnız kalan `Created`/`Kept` satırlar değerlendirilir).
- Silinen müşteri/hasta için `client.deleted.v1` / `pet.deleted.v1` outbox olayı silmeyle aynı işlemde yazılır (bölüm 9). Geri alma partinin içerik özetini serbest bırakır (`RolledBack`): aynı dosya yeniden yüklenebilir. `PartiallyRolledBack` serbest bırakmaz.
- Audit: istek `ImportBatch.Rollback` (payload: `id`, `requestId`, `reason`, `blockedPolicy`); iş bitince `ImportBatch.RollbackCompleted` (aktör yok; payload yalnız durum, politika ve tablo başına silinen/kalan sayılar; başarısızlıkta `failureReason` kodu).

### 7.13 `DELETE /imports/batches/{id}`
`Imports.Manage`; yalnız taslak durumları (`Uploaded|Mapped|Validated|ValidationFailed`). Hazırlık verisini siler (ürün verisine dokunmaz) → `Discarded`; `204`. `Committing/Committed` partide `409 Imports.InvalidState`.

**Davranış (B1 + B2, uygulandı):** Parti kaydı silinmez, durumu `Discarded` olur (liste/geçmişte görünür, içerik özeti serbest kalır). B2'den itibaren partinin hazırlık satırları (`ImportBatchRows`) **aynı işlemde silinir** ve `payloadPurgedAtUtc` silme anıyla dolar. Zaten `Discarded` parti için tekrar çağrı `409 Imports.InvalidState`. Başka kiracı/erişilemeyen klinik → `404 Imports.BatchNotFound`.

### 7.14 `GET /imports/batches/{id}/progress` (B4, uygulandı)
`Imports.Read`; her durumda çalışır (görünürlük bölüm 7.5). Hafif yoklama ucu (en çok üç sorgu), `Cache-Control: no-store`:

```json
{ "id": "guid", "status": "Committing", "phase": "Committing", "processed": 4300, "total": 12000,
  "updatedAtUtc": "...", "committedAtUtc": null, "rolledBackAtUtc": null, "leaseActive": true }
```
**Doğrulama (K13):** durum `Validating` iken `phase = "Validating"`, `total` = partinin tüm satırları (üç tablo), `processed` = bu turda doğrulama sonucu yazılmış satırlar. Kuyruktayken (işçi henüz almadı veya çöken işçinin kirası doldu, `leaseActive = false`) `processed = 0`; işçi aldıktan sonra kurallar bellekte çalışırken de 0 kalır, sonuçlar 500'lük parçalarla yazıldıkça artar (satır sayısının çoğunluğu bu aşamadadır). Doğrulama bitince (`Validated|ValidationFailed`) `phase = null`, `processed = 0` (uygulama başlamadı); yoklama bırakılır ve parti/önizleme okunur. `Validating` + `leaseActive = false` uzun sürerse işçi kapalı/çökmüş demektir (kira dolunca devralınır).

**Geri alma (B5):** durum `RollingBack` iken `phase = "RollingBack"`, `total` = geri alma hedefi satırlar (uygulama durumu `Created|RolledBack|Kept`), `processed` = sonucu yazılmış olanlar (`RolledBack|Kept`; yeniden denemede önceki `Kept` satırlar baştan sayılır). `leaseActive` uygulama veya geri alma kirası için aynı anlamdadır. Geri alma bitince (`RolledBack|PartiallyRolledBack|RollbackFailed`) aynı sayım döner.
`total` = partinin tüm satırları (üç tablo); `processed` = uygulama sonucu yazılmış (`ApplyStatus` ≠ `Pending`) satırlar — hatalı satırlar işin başında `Skipped` yazıldığından sayı başta sıçrayabilir. `phase` `Validating` / `Committing` / `RollingBack` iken aynı adla dolu, aksi `null`. Uygulama bitmiş partide (`Committed|CommitFailed` ve sonrası) `processed` yazılmış satır sayısıdır (`Committed`'da `total`'e eşittir). `leaseActive`: bir işçi şu an partiyi tutuyor mu (kira süresi dolmamış); `Committing` + `leaseActive = false` "işçi bekleniyor / devralınacak" anlamındadır. Önerilen yoklama aralığı 2 sn; durum `Committing` dışına çıkınca yoklama bırakılır ve parti/önizleme yeniden okunur.

### 7.15 `GET /imports/source-profiles` (TIER-021, uygulandı)
`Imports.Read`; her pakette. Yanıt `200`:

```json
[
  { "code": "Generic", "displayName": "Genel Excel / CSV", "note": "…", "verified": false, "mappings": [] },
  { "code": "EVet", "displayName": "E-vet", "note": "…", "verified": false,
    "mappings": [ { "table": "pets", "header": "Hasta Irkı", "field": "Irk", "source": "Rakip incelemesi: …", "verified": false } ] }
]
```

`verified` profil düzeyinde yalnız tüm eşlemeler doğrulandıysa `true`'dur (eşlemesiz profil doğrulanmış sayılmaz). Sıra sabittir. İçerik bölüm 4.5.

### 7.16 `GET /imports/batches/{id}/overdue-vaccinations?format=xlsx|csv` (2026-11-30)

"Eski programdan gelen gecikmiş aşılar" (ADR-028 eki): partinin oluşturduğu aşılardan bugün gecikmiş olanlar, **yaşına bakılmadan** (`VaccinationOverdueScope.All`): gecikmiş planlı aşı ve karşılanmamış sonraki doz; vefat eden hastanınki ve sonradan karşılanan doz çıkmaz. `Imports.Read`; parti görünürlüğü §7.5 ile aynı (`404 Imports.BatchNotFound`). `format` varsayılan `xlsx`, `csv` UTF-8 BOM'lu `;` ayırıcılı. Sütunlar: `Müşteri`, `Telefon`, `Hasta`, `Aşı`, `Vade` (`gg.aa.yyyy`), `Gecikme (gün)`, `Kayıt` (`Planlı aşı (eski programda yapılmamış)` | `Sonraki doz`); müşteri adı, hasta, vade sırasıyla. Gecikmiş yoksa tek satırlık açıklama. Dosya adı `vetinity-eski-programdan-gecikmis-asilar.xlsx|csv`; `Cache-Control: no-store`; indirme audit'e yazılır (`ImportBatch.OverdueVaccinations`, satır verisi yok). Hücreler formül enjeksiyonuna karşı güvenli yazılır. Parti geri alındıysa kayıt kalmadığından liste boştur.

## 8) Hata kodları

| HTTP | Kod | Durum |
|------|-----|-------|
| 400 | `Validation.FluentValidation` | İstek biçimi (eksik `requestId`, geçersiz sayfa vb.) |
| 400 | `Imports.UnsupportedFile` / `Imports.FileTooLarge` / `Imports.TooManyRows` / `Imports.EmptyFile` | Dosya düzeyi |
| 422 | `Files.MalwareDetected` | Dosyalardan birinde zararlı içerik bulundu ("Dosyada zararlı içerik bulundu; yüklenmedi."); parti oluşmaz. Tarama dosya düzeyi denetimlerden sonra, ayrıştırmadan önce yapılır (`IMAGING_API_CONTRACT.md`, Virüs taraması) |
| 503 | `Files.ScanUnavailable` | Virüs taraması açık ama tarayıcıya ulaşılamıyor ("Dosya şu an taranamıyor; biraz sonra tekrar deneyin."); parti oluşmaz, istemci daha sonra aynı `requestId` ile yeniden dener |
| 400 | `Imports.MappingIncomplete` / `Imports.MappingUnknownColumn` / `Imports.MappingSourceReused` / `Imports.ValueMappingTargetInvalid` | Eşleme |
| 400 | `Imports.ClinicRequired` | Aşı tablosu var, `clinicId` yok |
| 404 | `Imports.BatchNotFound` | Parti yok veya başka kiracıya ait |
| 404 | `Clinics.NotFound` | Klinik yok/kiracıya ait değil (mevcut kod) |
| 403 | — | İzin yok; klinik yazma erişimi yok (`Vaccinations.*` mevcut kodlar) |
| 409 | `Imports.DuplicateFile` | Aynı içerik özeti aktif partide (`batchId` ile) |
| 409 | `Imports.RequestIdConflict` | Aynı `requestId`, farklı içerik |
| 409 | `Imports.AnotherJobRunning` | Kiracıda aktif iş (`Validating`, `Committing`, `RollingBack`; doğrulama kuyrukta beklese de aktif iştir) |
| 410 | `Imports.PayloadPurged` | Satır verisi saklama süresi sonunda temizlendi (`rows`, `errors`) |
| 409 | `Imports.InvalidState` | Durum bu işleme uygun değil |
| 409 | `Imports.ConcurrencyConflict` | Parti aynı anda başka istekle değişti (rowversion); yeniden okuyup deneyin |
| 409 | `Imports.TooManyOpenDrafts` | Kiracıda 5 açık taslak parti var |
| 400 | `Imports.ClinicContextMismatch` | `clinicId` aktif klinik bağlamıyla çelişiyor |
| 409 | `Imports.ValidationStale` | `validationId` güncel değil (eşleme değişti/yeniden doğrulandı) |
| 409 | `Imports.HasErrorRows` | `FailIfAny` ve hatalı satır var |
| 409 | `Imports.ReminderImpactChanged` | Onaylanan e-posta sayısı güncel değil (`extensions.emailsWithinReminderWindow` güncel sayı) |
| 409 | `Imports.CommitBlocked` | Önizlemedeki `canCommit` kuralı tutmuyor (`extensions.blockers`; `willCreate` = 0 ise `Imports.NoImportableRows`) |
| 403 | `Imports.AccessDenied` | Commit için ek `Clients.Create` / `Pets.Create` / `Vaccinations.Create` izni yok |
| 409 | `Imports.RollbackBlocked` | `Fail` politikasında engelli kayıt var, ya da silinebilir kayıt yokken engelli kayıt var (`extensions.blocked` sayılar, `extensions.blockedItems` en çok 50 öğe; bölüm 7.12) |
| 409 | `Imports.RequestIdConflict` | (geri alma) Aynı `requestId` farklı `blockedPolicy` ile |
| 409 | `Imports.RollbackWindowClosed` | Geri alma süresi (uygulamadan sonra 15 gün) doldu; aktarma kesinleşti (bölüm 9.1) |
| 403/409 | `Tenants.TenantInactive` / abonelik yazma koruması | Mevcut kiracı kodları |
| 500 | — | Beklenmeyen; parti `CommitFailed` olur, uygulanmış satırlar korunur ve geri alınabilir |

Uygulama (B4) satır düzeyi kodları (HTTP hatası değil; bölüm 6.5): `Imports.OwnerUnitFailed` (Error; aynı sahip biriminin başka satırı başarısız), `Imports.MatchedAtCommit` (Info; uygulama anında mevcut kayıtla eşleşti), `Imports.ApplyFailed` (Error; yeniden denemeye rağmen veritabanı çakışması), ayrıca mevcut komutların hata kodları aynen (`Clients.*`, `Pets.*`, `Vaccinations.*`, `VaccineDefinitions.*`, `Tenants.*`, abonelik kodları, `Validation.FluentValidation`) ve `Imports.MicrochipConflict`, `Imports.DuplicateClient`, `Imports.DuplicateVaccination`.

Satır düzeyi kodlar (`rows` çıktısında, HTTP hatası değil): **tam liste, önem derecesi ve kural bölüm 6.4'tedir** (kodda tek yerde: `ImportRules`). Dosya düzeyi (HTTP hatası değil, `preview.blockers`): `Imports.OwnerLinkUnavailable`, `Imports.PetLinkUnavailable`, `Imports.NoImportableRows`. Yükleme uyarısı: `Imports.EncodingSuspect`, `Imports.TableEmpty` (bölüm 7.2). Mevcut oluşturma kurallarından gelen kodlar (`Pets.BreedSpeciesMismatch`, `Pets.BirthDateInFuture`, `Vaccinations.AppliedAtMustNotBeFuture`, `Vaccinations.DueAtMustBeAfterAppliedAt`, `Vaccinations.DueTooFarInFuture`, `VaccineDefinitions.InvalidSpecies`) aynen taşınır.

## 9) Geri alma ve güvenli silme kuralı

Geri alma **yalnız bu partinin oluşturduğu** kayıtları siler (satır sonucu `Created` olanlar). `Matched` (mevcut) kayıtlar asla silinmez. Ürün kodu yeni silme yolu açmaz; silme yalnız geri alma işi içinde, aşağıdaki sırayla ve kurallarla yapılır: **aşı → hasta → müşteri**.

Bir kayıt **silinebilir** sayılır ancak ve ancak:

1. Aşı: partinin oluşturduğu aşı kaydıdır ve hiçbir muayeneye bağlı değildir (`ExaminationId` null; içe aktarma zaten böyle üretir, sonradan bağlandıysa engel).
2. Hasta: partinin oluşturduğudur ve kendisine bağlı **parti dışı** hiçbir kayıt yoktur: aşı (elle eklenmiş), randevu, geliş (`Visit`), muayene, tedavi, reçete, lab sonucu, yatış, uygulama kaydı (`Administration`), ücret, ödeme/tahsis. Kalan tek bağ partinin kendi aşıları olmalıdır.
3. Müşteri: partinin oluşturduğudur, **hiç güncellenmemiştir** (`UpdatedAtUtc` null), bağlı tüm hastaları da partinin oluşturduğu ve silinebilir olanlardır ve müşteriye bağlı ücret/ödeme/randevu/geliş yoktur.
4. Ödeme, ücret ve muayene içermediği garantisi **bağımlılık denetimiyle** sağlanır (varsayım değil): bu tablolardan biri kayda bağlıysa kayıt silinmez.

Silinmeyen kayıt `Kept` ve nedeni (kodlar aşağıdaki B5 tablosunda; taslaktaki `ManuallyAddedVaccination` → `HasOtherVaccinations`, `Matched` satırlar ise `Kept` olmaz, `Matched` kalır) satır sonucunda ve `rollback-preview` çıktısında görünür. Silinen müşteri/hasta için Query DB projeksiyon tarafında silme olayı üretilir (tasarım belgesi §9.4 seçenek (a); aşağıda). Geri alma audit'e yazılır (aktör, gerekçe, sayılar). `ReminderDispatchLog` kayıtları silinmez (gönderim tarihçesi).

**B5 uygulaması (kesin kural; kodda tek yer `ImportRollbackPlanner`, bağımlılık okuması `IImportRollbackDependencyReader`):**

| Kayıt | Silinir ancak ve ancak | Neden kodları (`Kept`) |
|-------|------------------------|------------------------|
| Aşı | Partinin oluşturduğu (`Created` satır) aşıdır, muayeneye bağlı değildir, uygulama kaydı (`Administration.VaccinationId`) yoktur ve sonradan düzenlenmemiştir (`UpdatedAtUtc` boş) | `LinkedToExamination`, `HasAdministration`, `VaccinationModified` |
| Hasta | Partinin oluşturduğu hastadır; randevu, geliş, muayene, tedavi, reçete, lab sonucu, yatış, uygulama kaydı, ücret (iptal edilmiş dahil), ödeme (iptal edilmiş dahil), bakım talimatı, vital ölçümü, ücret önerisi, portal yazışması yoktur; aşılarının tamamı bu partinin oluşturduğu **ve silinebilir** aşılardır | `HasAppointments`, `HasVisits`, `HasExaminations`, `HasTreatments`, `HasPrescriptions`, `HasLabResults`, `HasHospitalizations`, `HasAdministrations`, `HasCharges`, `HasPayments`, `HasCareInstructions`, `HasVitalMeasurements`, `HasChargeSuggestions`, `HasConversations`, `HasOtherVaccinations` (elle ya da başka partiyle eklenmiş aşı), `HasKeptVaccinations` |
| Müşteri | Partinin oluşturduğu müşteridir, hiç güncellenmemiştir (`UpdatedAtUtc` boş), ücret/ödeme (iptal edilmiş dahil)/satış/görüşme notu (silinmiş dahil)/portal yazışması yoktur ve tüm hastaları bu partinin oluşturduğu **ve silinebilir** hastalardır | `ClientModified`, `HasCharges`, `HasPayments`, `HasSales`, `HasContactNotes`, `HasConversations`, `HasOtherPets`, `HasKeptPets` |

- Birim içi ek neden: `OwnerUnitBlocked` (yalnız `Fail` politikasında, iş sırasında birimde engel doğduğu için birimin silinebilir kaydı da bırakıldı).
- Hedef kaydı zaten yoksa (önceki denemede silinmiş) satır `RolledBack` sayılır.
- **Birbirine bağlı partilerde geri alma sırası (Dilim T bulgusu, `IMPORT_PERFORMANCE_FINDINGS.md` §3.7):** sonraki bir parti önceki partinin oluşturduğu hastalara aşı eklediyse (ör. aşıların ikinci dosyası), önceki partinin bu hastaları `HasOtherVaccinations`, sahipleri `HasKeptPets` ile engellenir. Partiler **ters sırayla** (en son uygulanan önce) geri alınmalıdır; sonraki parti geri alınınca bu engeller kalkar. Kod sırayı zorlamaz ve kural değişmez (başka partinin aşısı, elle girilmiş aşı gibi korunur): önceki partiyi önce `Fail` ile geri almak `409 Imports.RollbackBlocked` döner; `DeleteUnblockedOnly` bağlı hasta/müşterileri `Kept` bırakır, sonraki parti geri alındıktan sonra önceki partiye yeni `requestId` ile tekrar geri alma bunları yeniden değerlendirir. Ön yüz `rollback-preview` engel nedenlerinde `HasOtherVaccinations` görürse "önce sonraki içe aktarmayı geri alın" yönlendirmesi gösterebilir.
- Aşının kendi bağı yoksa, hastası kalsa bile (`DeleteUnblockedOnly`) silinir; sonra hasta yalnız kendi bağları ve kalan aşıları üzerinden değerlendirilir.
- `Matched`/`Skipped`/`Failed` satırlar geri almada değişmez (eşleşen mevcut kayıt asla silinmez); yalnız `Created` (ve önceki kısmi geri almadan `Kept`) satırlar `RolledBack` veya `Kept` olur. `Kept` nedeni satır sorunlarına `Imports.RollbackKept` (Info; `value` = virgülle ayrılmış neden kodları) olarak eklenir (satır verisi temizlenmemişse; yeniden denemede önceki neden değiştirilir).
- **Silme yolu:** ürün kodunda müşteri/hasta/aşı silme komutu yoktur ve açılmaz; silme yalnız geri alma birim komutunda (`RollbackImportOwnerUnitCommand`) yapılır. Silinen müşteri için `client.deleted.v1` (`{ eventId, occurredAtUtc, clientId, tenantId }`), hasta için `pet.deleted.v1` (`{ eventId, occurredAtUtc, petId, tenantId }`) outbox olayı aynı işlemde yazılır; aşı için olay yoktur (aşı okuma modeli yok). Projeksiyon işleyicileri silme olayında okuma modeli satırını siler (olay okuma modelindeki son olaydan eskiyse yok sayılır; satır yoksa iş yapılmaz). Pilot ayarında hasta projeksiyonu kapalıdır (`PetProjection:Enabled = false`): `pet.deleted.v1` olayları `pet.created.v1` gibi kuyrukta bekler ve projeksiyon açıldığında sırayla işlenir; müşteri projeksiyonu açıktır.
- **Bilinen sınır:** denetim ve silme aynı işlemdedir (okuma kararlı/`READ COMMITTED`); ilgili tablolarda veritabanı yabancı anahtarı olmadığından, denetimden hemen sonra ve işlem bitmeden başka istekle eklenen bağlı kayıt (milisaniyelik pencere) tespit edilemez. Pilot hacminde kabul edildi; kesin güvence için `SERIALIZABLE` veya kilit ipucu ayrı iştir.

### 9.1 Geri alma süresi (2026-11-16, kullanıcı kararı)

Geri alma uygulamadan sonra **15 gün** açıktır (2026-11-17 kullanıcı kararı; ilk sürümde 30 gündü); süre dolunca aktarma **kesinleşir**. Amaç: aylar sonra, klinikte dokunulmamış binlerce kaydın tek tıkla silinememesi. Kural tek yerde: `ImportBatch.RollbackWindow`, `RollbackDeadlineUtc`, `CheckRollbackAllowed` (domain). Geri alma isteği, `rollback-preview` ve parti nesnesi (`canRollback`, `rollbackDeadlineUtc`) aynı kuralı okur. Parti nesnesindeki `rollbackWindowDays` süreyi gün olarak verir (uygulamadan önce "15 gün içinde geri alabilirsiniz" bilgisi için); istemci sayıyı sabit yazmaz.

- **Sayım:** `committedAtUtc`'den. Uygulaması yarıda kalan (`CommitFailed`) partiye uygulama anı yazılmaz; onda uygulamanın kabul edildiği son doğrulama anından (`validatedAtUtc`) sayılır. Uygulama doğrulamadan önce başlayamadığından süre en fazla o aradaki gün kadar erken kapanır, hiçbir zaman uzamaz.
- **Kapsam:** bütün geri alınabilir durumlar (`Committed`, `CommitFailed`, `PartiallyRolledBack`, `RollbackFailed`). Süre geçince `409 Imports.RollbackWindowClosed`; durum ve kayıtlar değişmez.
- **Yarım kalmış geri alma:** `PartiallyRolledBack` veya `RollbackFailed` parti süre dolduktan sonra **yeniden denenemez**. Gerekçe: kalan kayıtlar ya bağı olduğu için korunmuştur ya da süre boyunca klinikte kullanılmaya devam etmiştir; süre dolunca onları silmek tam da bu kuralın önlediği şeydir. Her sahip birimi tek işlemde silindiğinden kalan veri tutarlıdır (yarım müşteri/hasta kalmaz). Geri alma hatası genelde hemen fark edilip süre içinde yeniden denenir.
- **Başlamış iş biter:** süre yalnız yeni geri almanın başlatılmasını sınırlar. Süre dolmadan başlamış (`RollingBack`) iş, çökme sonrası devralma dahil, süre dolsa da tamamlanır.
- ~~Satır verisinin 30 günlük temizliği ayrı kuraldır~~ — **2026-11-17 ile değişti (bölüm 10.1, ADR-051 eki):** satırlar geri alma süresi dolunca silinir; süre tek sabittir (`RollbackWindow`).

## 10) Audit ve gizlilik

- Audit (`AuditBehavior`, `IAuditableRequest`): parti oluşturma, eşleme değişikliği, doğrulama (istek + arka plan `ImportBatch.ValidationCompleted`), uygulama, hatırlatma serbest bırakma, geri alma, taslak silme, hata raporu indirme. Payload'a **dosya içeriği ve satır verisi yazılmaz**; yalnız parti kimliği, sayılar, içerik özeti, durum.
- Satır verisi (kişisel veri) yalnız `ImportBatchRows` tablosunda tutulur; `Committed/RolledBack/Discarded/Expired` sonrası **30 gün** içinde `SourceJson`/`NormalizedJson` temizlenir (`payloadPurgedAtUtc`); sayılar ve sonuç özeti kalır `[K9]`. Temizlenmiş partide `rows`/`errors` uçları `410 Imports.PayloadPurged` döner. **B3 (saklama zamanlaması hazır, temizlik işi B5):** `ImportBatch.PayloadPurgeDueAtUtc` (hesaplanan alan; sütun yok) `Committed`, `RolledBack`, `PartiallyRolledBack` ve `Expired` partide son durum değişikliğinden (`updatedAtUtc`) **30 gün** sonrasıdır, temizlenmişse veya başka durumdaysa null; `Discarded` parti taslak silinirken zaten temizlenir. `ImportBatch.PurgePayload` `payloadPurgedAtUtc`'yi doldurur, `ImportBatchRow.PurgePayload` kaynak/normalize/sorun alanlarını (kişisel veri) boşaltır; süresi gelen partileri seçen sorgu (`ImportBatchesDuePayloadPurgeSpec`) B5 işçisi içindir. Süre `Imports` yapılandırmasına bağlanmadı: sabit 30 gün (K9; KVKK danışmanı farklı süre derse tek sabit değişir).
- **B5 (uygulandı) bakım işi** (`ImportMaintenanceHostedService`, `Imports:Maintenance`): her turda (varsayılan 60 dk; uygulama açılışından 1 dk sonra ilk tur) (1) **süresi dolan taslaklar**: `Uploaded|Mapped|Validated|ValidationFailed` ve son hareketten (`updatedAtUtc`, yoksa `createdAtUtc`) ≥ 7 gün → `Expired`; hazırlık satırları aynı işlemde **silinir** ve `payloadPurgedAtUtc` dolar (`Discarded` ile aynı; `Expired` partinin satırları hiçbir uçtan okunamadığı için 30 gün tutulmaz). `Validating` (iş sürüyor) süresi dolmaz. (2) **satır verisi temizliği**: saklanan son durumlar `Committed`, `RolledBack`, `PartiallyRolledBack` ve (B5 ile eklenen) `CommitFailed`, `RollbackFailed` — "işlem bitti" durumları; son durum değişikliğinden ≥ 30 gün geçmiş partilerin satırlarında `SourceJson`, `NormalizedJson`, `IssuesJson` boşaltılır (`ImportBatchRow.PurgePayload`, 500'lük parçalar), sonra `payloadPurgedAtUtc` yazılır (`ImportBatch.PurgePayload`). Satır kimliği, durumları ve hedef kayıt kimliği **kalır** (geri alma temizlenmiş partide de çalışır); sayaçlar ve özet kalır. `Expired` artık bu kümede değildir (süre dolarken temizlenir). Yarıda kesilen temizlik sonraki turda kaldığı yerden sürer (parti işaretlenmeden önce satırlar boşaltılır). Tur başına en çok `BatchSize` (varsayılan 20) parti / tür. Çok örnekli kurulumda iki örnek aynı partiyi işlerse rowversion ikinciyi reddeder; satır boşaltma tekrar zararsızdır. Audit: `ImportBatch.Expired` ve `ImportBatch.PayloadPurged` (aktör yok, hedef parti; payload yalnız satır sayısı). Günlüklere yalnız parti kimliği ve sayılar yazılır. **2026-11-17 ile (2) değişti ve (3) eklendi; güncel kural bölüm 10.1.**

### 10.1 Satır ve parti saklama (2026-11-17, ADR-051 eki; önceki 30 gün/boşaltma kuralının yerine)

Süre tek sabittir: geri alma süresi `ImportBatch.RollbackWindow` (bölüm 9.1). Ayrı saklama sabiti (`PayloadRetention`) ve `PayloadRetained` kümesi kalktı.

- **Aktarılmış parti** (`Committed`, `CommitFailed`, `PartiallyRolledBack`, `RollbackFailed`): `rollbackDeadlineUtc` geçince satırlar **tamamen silinir** (yalnız JSON boşaltma değil). Parti kaydı, `summary` sayaçları, `createdByUserId`, tarih alanları kalır; `payloadPurgedAtUtc` dolar. `ImportBatch.PayloadPurgeDueAtUtc` = `rollbackDeadlineUtc` (silinmişse null). Seçim sorgusu `ImportBatchesDuePayloadPurgeSpec`. `RollingBack` iken silinmez (başlamış geri alma biter, sonra yeni durumuna göre değerlendirilir).
- **Kapanmış parti** (`RolledBack`, `Discarded`, `Expired`): son hareketten (`updatedAtUtc`, yoksa `createdAtUtc`) `RollbackWindow` sonra **parti kaydı satırlarıyla birlikte silinir** (`ImportBatch.DeletionDueAtUtc`, seçim `ImportBatchesDueDeletionSpec`). Silmeden önce partiye `ImportBatchId` ile başvuran kayıt aranır (`Vaccinations`, `Charges` (iptal edilmiş dahil), `ClientCredits`, `ImportedClinicalRecords`, `ImportedAccountEntries`, `Appointments`); varsa parti **silinmez**, günlüğe uyarı ve sayı yazılır, sonraki turda yeniden denenir. Audit `ImportBatch.Deleted` silinmeden önce okunan kayıttan, silme başarılı olunca yazılır (aktör yok; payload: durum, kaynak program, klinik kimliği, oluşturan kullanıcı kimliği, oluşturma/uygulama/son hareket anı, tablo başına `total/created`; ad, dosya adı ve satır verisi yok). `ImportSourceLinks` bağları partiye yabancı anahtarla bağlı değildir, kalır.
- **Parçalı:** satırlar 500'lük parçalarla silinir (kimlik listesi + `DELETE … WHERE Id IN`), her parça ayrı kısa işlem; yarıda kalırsa sonraki tur kaldığı yerden sürer (parti en son işaretlenir/silinir). Tur başına en çok `BatchSize` parti / tür (değişmedi).
- **Uçlar (değişmedi):** satırı silinmiş partide `rows`/`errors` `410 Imports.PayloadPurged`, `preview` yalnız sayılar ve `payloadPurged = true`. `rollback-preview` çalışır ama süre dolduğu için `canRollback = false`; satır olmadığından sayılar 0'dır, ekran parti nesnesindeki `payloadPurgedAtUtc` ile "Bu aktarma kesinleşti, satır ayrıntısı saklanmıyor" der. Silinmiş partinin uçları `404 Imports.BatchNotFound` döner; liste onu göstermez.
- **Liste:** `RolledBack`, `Discarded`, `Expired` partiler yalnız `RollbackWindow` boyunca `includeClosed=true` ya da `status=` ile görünür; ekran filtre metninde bunu söyler.
- Audit eylemleri: `ImportBatch.PayloadPurged` (payload satır sayısı; artık silinen satır sayısı), yeni `ImportBatch.Deleted`. Bakım sonucu (`ImportMaintenanceResult`) `DeletedBatches` sayısını da verir.
- Günlüklere (Serilog) satır verisi, telefon, e-posta, ad yazılmaz; yalnız parti kimliği, tablo, satır numarası, kod.
- Ham dosya sunucuda **saklanmaz** (dosya deposu kodu yok); yükleme sırasında bellekte okunur, satırlar normalize edilmiş biçimde saklanır.
- **Geçiş desteği ve KVKK (TIER-021):** klinik eski programın dosyasını Vetinity personeline e-postayla **göndermez**; dosyayı kendisi bu sihirbazla panele yükler. Destek ekibi gerekirse kliniğin izniyle ekran paylaşımında yardım eder; dosyayı devralmaz. Yüklenen satır verisi bu bölümdeki saklama kuralına (bölüm 10.1; geri alma süresi) tabidir. Geçiş desteği talebi dosya ya da kişisel veri almaz (`CUSTOM_DEVELOPMENT_REQUESTS_API_CONTRACT.md` §11).

## 11) Geriye uyumluluk / etkilenen mevcut kodlar

- `Vaccination`: nullable `ImportBatchId` alanı eklenir (migration); mevcut sorgu/DTO değişmez (isteğe bağlı olarak okuma DTO'larına alan eklenebilir, ayrı karar).
- `ReminderProcessorService.ProcessVaccinationRemindersAsync`: aday sorgusuna "içe aktarılmış ve serbest bırakılmamış değil" koşulu eklenir (bölüm 6.3). **B4'te uygulandı.**
- Yeni: `ImportBatch`, `ImportBatchRow`, izinler, arka plan işçisi, silme olayı tipleri (Client/Pet).
- **B1 migration `AddDataImportBatches`** (tek migration): `ImportBatches`, `ImportBatchRows` tabloları, `Vaccinations.ImportBatchId` (nullable, filtreli indeks, `ImportBatches`'e `NO ACTION` FK). Veritabanı güvenceleri: `UX_ImportBatches_TenantId_RequestId`; `UX_ImportBatches_TenantId_ContentHash` (özet dolu ve durum `CommitFailed/RolledBack/Discarded/Expired` dışı); `UX_ImportBatches_TenantId_ActiveJob` (durum `Validating/Committing/RollingBack` iken kiracı başına tek satır); `UX_ImportBatchRows_BatchId_Table_RowNumber`; `ImportBatchRows.TargetEntityId` indeksi; `ImportBatches.RowVersion`.
- B1 audit eylemleri: `ImportBatch.Create` (hedef `RequestId`), `ImportBatch.Discard` (hedef `ImportBatchId`). Payload yalnız `requestId`, `name`, `clinicId` / parti kimliği taşır.
- B2 audit eylemleri: `ImportBatch.Create` (payload'a ek olarak `encoding`, `delimiter`; dosya içeriği ve satır verisi yok), `ImportBatch.Mapping` (hedef `ImportBatchId`; eşleme gövdesi yok). B2 migration gerektirmez: yeni alan yok, yalnız mevcut `ContentHash`, sayaç `Total` alanları ve `ImportBatchRows` kullanılır.
- B3 audit eylemleri: `ImportBatch.Validate` (hedef `ImportBatchId`; payload yalnız parti kimliği), `ImportBatch.ErrorReport` (hata raporu indirme; hedef `ImportBatchId`, `format`). B3 migration gerektirmez: satır sonuçları mevcut `ImportBatchRows` sütunlarına (`NormalizedJson`, `ValidationStatus`, `IssuesJson`), sayaçlar mevcut parti sayaç sütunlarına, kira `LeaseOwner`/`LeaseUntilUtc` sütunlarına yazılır. Değişen mevcut kod: `ImportBatch` (kira, saklama zamanlaması), `ImportBatchRow` (doğrulama sonucu, temizleme), `VaccinationDueAtWindow` (`MaxFutureYears` sabiti ortak).
- B4 audit eylemleri: `ImportBatch.Commit` (payload: `id`, `validationId`, `onErrors`), `ImportBatch.CommitCompleted` (arka plan; aktör ve rota yok, hedef `ImportBatchId`, payload yalnız durum + tablo başına `created/matched/skipped/failed`), `ImportBatch.ReleaseReminders` (payload: `id`, `confirmEmailCount`). Uygulama birim komutu ve içinden çağrılan müşteri/hasta/aşı komutları audit'lenmez (satır verisi = kişisel veri); günlüklere yalnız parti kimliği, birim sayısı, satır numarası ve kod yazılır. B4 migration gerektirmez. Değişen mevcut kod: `ReminderProcessorService` (aday sorgusu dışlaması), `TenantContext` (HTTP bağlamı yokken arka plan kiracı kapsamı; HTTP isteği varken davranış aynı), `Vaccination.CreateImported` (yeni fabrika), `ImportBatch` (commit kirası), `ImportBatchRow` (uygulama sonucu), önizleme (`reminderImpact` uygulama sonrası gerçek kayıtlardan). Yapılandırma `Imports:Commit`: `WorkerEnabled` (true), `PollIntervalSeconds` (2), `OwnersPerChunk` (50), `Backpressure:Enabled` (true), `Backpressure:HeadroomRatio` (0,6), `Backpressure:ProjectionPendingLimit` (200), `Backpressure:WaitSeconds` (2), `Backpressure:MaxWaitSeconds` (600).
- B5 audit eylemleri: `ImportBatch.Rollback` (payload: `id`, `requestId`, `reason`, `blockedPolicy`), `ImportBatch.RollbackCompleted` (arka plan; payload durum, politika, tablo başına `deleted`/`kept`), `ImportBatch.Expired`, `ImportBatch.PayloadPurged` (bakım işi; payload satır sayısı). Geri alma birim komutu audit'lenmez. B5 migration gerektirmez: geri alma isteği (`requestId`, `blockedPolicy`) parti `OptionsJson` belgesinde (`rollback` alanı) saklanır; satır sonucu mevcut `ApplyStatus` (`RolledBack`/`Kept`) ve `IssuesJson` sütunlarına yazılır. Yeni outbox olay tipleri `client.deleted.v1`, `pet.deleted.v1` (mevcut `Type` sütununa sığar; tüketici filtreleri tip listelerinden türediği için kendiliğinden kapsanır). Değişen mevcut kod: `ImportBatch` (geri alma kirası, `Expire` satır temizliği, `PayloadRetained` kümesi), `ImportBatchRow` (geri alma sonucu), müşteri/hasta projeksiyon işleyicileri (silme), `ImportOptionsDocument` (`rollback`), `GET .../progress` (geri alma fazı). Yapılandırma: geri alma işi `Imports:Commit` ayarlarını kullanır (`WorkerEnabled`, `PollIntervalSeconds`, `OwnersPerChunk`, `Backpressure:*`); bakım işi `Imports:Maintenance`: `Enabled` (true), `IntervalMinutes` (60), `BatchSize` (20).
- K13 (doğrulama arka planda): audit `ImportBatch.Validate` (istek; değişmedi) + `ImportBatch.ValidationCompleted` (arka plan; aktör yok, payload durum ve tablo başına `total/valid/warning/error`). **Migration gerektirmez:** `Validating` durumu (enum değeri 3), `LeaseOwner`/`LeaseUntilUtc` ve `UX_ImportBatches_TenantId_ActiveJob` B1'den beri vardır (`dotnet ef migrations has-pending-model-changes`: değişiklik yok). Değişen mevcut kod: `ImportBatch` (`StartValidation` kirasız kuyruğa alır; `ClaimValidationLease`/`RenewValidationLease`; `CanStartValidation` özellik oldu, sabit `ValidationLeaseOwner` ve `IsValidationLeaseExpired` kaldırıldı; `IsJobLeaseActive` doğrulamayı da kapsar), `ValidateImportBatchCommandHandler` (yalnız kuyruğa alır), yeni `ImportValidationRunner` (Application; kurallar), `ImportValidationProcessor` + `ImportValidationHostedService` (Infrastructure; iş), `GET .../progress` (doğrulama fazı). Yapılandırma: doğrulama işi `Imports:Commit:WorkerEnabled` ve `PollIntervalSeconds` ayarlarını kullanır (geri basınç yok).
- Ortak hata zarfı: `Error` değeri isteğe bağlı `Extensions` taşır; `ProblemDetails.extensions` alanına (örn. `batchId`) kopyalanır.
- **TIER-021 migration `AddDataMigrationSupport`:** `ImportBatches.SourceProfile int NOT NULL DEFAULT 0` (`Generic`); aynı migration `CustomDevelopmentRequests` geçiş desteği sütunlarını ekler. Yalnız yerel dev DB'ye uygulandı. Audit: `ImportBatch.Create` payload'ı `sourceProfile` alanını da taşır.
- Mevcut müşteri/hasta/aşı uçlarının sözleşmesi **değişmez**.

## 12) Tam geçiş (ADR-048; geriye uyumlu ekleme)

Ürün kararı: ürün deposu `decisions/ADR-048-tam-veri-gecisi.md` (T1–T9). Bölüm 1'deki "Yok" listesinden **klinik geçmiş (metin), açık bakiye, hesap hareketleri (salt okunur), gelecek randevular, ürün/hizmet kartları** çıkar. Yapılandırılmış muayene/reçete/lab, ödeme, stok miktarı, belge/ek, geçmiş randevu, yatış, satış ve kasa yine **yoktur**. Bölüm 1–11'in tüm kuralları (dosya biçimi, katlama, tarih, durum makinesi, arka plan işleri, kira, geri basınç, idempotency, saklama, audit) yeni tablolara aynen uygulanır; aşağıda yalnız farklar ve yeni kurallar yazılıdır.

### 12.1 Tablolar

| API anahtarı (`table`) | Enum (`ImportTable`) | XLSX sayfası (katlanmış takma adlar) | CSV alanı (`POST /imports/batches`) | Şablon CSV dosyası |
|---|---|---|---|---|
| `customers` | 1 | (değişmedi) | `customersFile` | (değişmedi) |
| `pets` | 2 | (değişmedi) | `petsFile` | (değişmedi) |
| `vaccinations` | 3 | (değişmedi) | `vaccinationsFile` | (değişmedi) |
| `clinicalRecords` | 4 | `KlinikGecmis`, `Muayeneler`, `Muayene`, `KlinikKayitlar`, `ClinicalRecords`, `Examinations` | `clinicalRecordsFile` | `vetinity-iceaktar-klinik-gecmis.csv` |
| `accountEntries` | 5 | `HesapHareketleri`, `Hareketler`, `CariHareketler`, `Tahsilatlar`, `AccountEntries` | `accountEntriesFile` | `vetinity-iceaktar-hesap-hareketleri.csv` |
| `appointments` | 6 | `Randevular`, `Randevu`, `Appointments` | `appointmentsFile` | `vetinity-iceaktar-randevular.csv` |
| `products` | 7 | `Urunler`, `Urun`, `Hizmetler`, `UrunHizmet`, `UrunlerHizmetler`, `Products` | `productsFile` | `vetinity-iceaktar-urunler.csv` |

- İşlem sırası (doğrulama ve uygulama): müşteri → hasta → aşı → klinik geçmiş → hesap hareketi → randevu → ürün (enum sırası).
- `GET /imports/template?format=csv&table=` yeni değerleri kabul eder; XLSX şablonu yedi sayfa + `Aciklama` taşır (sayfa adı tablodaki ilk ad).
- `GET .../rows?table=` ve hata raporu yeni tabloları kabul eder; hata raporu sayfa adları XLSX sayfa adlarıdır (`KlinikGecmis`, `HesapHareketleri`, `Randevular`, `Urunler`).
- **Klinik zorunluluğu (`clinicId`):** aşı, klinik geçmiş, hesap hareketi veya randevu tablosu içeren partide `clinicId` zorunludur (`400 Imports.ClinicRequired`, yüklemede). Müşteri tablosunda `AcikBakiye` eşlenmiş ve partide klinik yoksa doğrulama dosya düzeyinde durur (`blockers`: `Imports.ClinicRequired`; eşleme düzeyinde, satır okunmadan). Ürün tablosu kliniğe bağlı değildir (ürün kiracı geneli).
- Deneme kiracısında satır sınırı yoktur (2026-11-30; önceki 500 satır sınırı kalktı). Tablo başına ≤ 50.000 ve parti toplamı ≤ 100.000 (bölüm 4.1).

### 12.2 Parti nesnesi, sayaçlar, izinler

- `summary` yeni anahtarları **her zaman** taşır (tablo partide yoksa sıfırlar): `clinicalRecords`, `accountEntries`, `appointments`, `products`. Alanlar ve değişmezler bölüm 7.5 ile aynı.
- `GET .../progress` `total` yedi tablonun toplamıdır.
- Önizleme `reminderImpact` ek alanları bölüm 12.6'dadır.
- `POST .../commit` ek izinleri (tek yer `ImportWritePermissions`): klinik geçmiş → `Examinations.Create`; hesap hareketi veya müşteri tablosunda `AcikBakiye` eşlenmiş → `Charges.Create`; randevu → `Appointments.Create`; ürün → `Products.Create`. Eksikse `403 Imports.AccessDenied`. Geri alma aynı kuralı kullanır.

### 12.3 Kanonik alanlar

**Müşteri tablosu — yeni alanlar**

| Kanonik başlık | Zorunlu | Kural |
|---|---|---|
| `AcikBakiye` | Hayır | Müşterinin eski programdaki bakiyesi (TL, bölüm 12.4; artı borç, eksi alacak). `> 0` → müşteri **oluşturulursa** tek devir ücreti açılır (bölüm 12.5). `< 0` (alacak, 2026-11-11) → müşteri **oluşturulursa** mutlak değer kadar tek devir alacağı açılır (bölüm 12.5); satır kodu üretmez (eski `Imports.CreditBalanceNotImported` kaldırıldı). `0`/boş → yok. Ayrıştırılamayan / tavan aşan → uyarı `Imports.AmountInvalid`, tutar aktarılmaz (müşteri yine aktarılır). Satır mevcut müşteriyle eşleşir veya dosya içi mükerrerse tutar eklenmez → bilgi `Imports.BalanceNotAppliedToExisting` (mevcut veri ezilmez, K4). |
| `BakiyeTarihi` | Hayır | Bakiyenin hangi tarihteki durum olduğu (bölüm 4.4); yalnız devir ücreti açıklamasına yazılır. Ayrıştırılamayan veya gelecekte → uyarı `Imports.BalanceDateIgnored`, açıklamaya yazılmaz. |

**Klinik geçmiş (`clinicalRecords`)**: her satır bir salt okunur eski program kaydıdır (`ImportedClinicalRecord`).

| Kanonik başlık | Zorunlu | Kural |
|---|---|---|
| `HayvanNo` **veya** (`SahipAdSoyad` + `SahipTelefon` + `HayvanAdi` + `Tur`) | **Evet** (biri) | Hastaya bağlantı; aşı tablosuyla **aynı kural ve kodlar** (`Imports.PetNotFound`, `Imports.PetRowInvalid`, `Imports.ParentSkipped`, `Imports.PetLinkUnavailable`). |
| `Tarih` | **Evet** | Bölüm 4.4. Gelecekte olamaz (`Imports.DateInFuture`, hata); 1990-01-01'den eski olamaz (`Imports.DateOutOfRange`). Hastanın doğumundan önceyse uyarı `Imports.RecordBeforeBirth`. |
| `KayitTuru` | Hayır | Serbest metin ≤ 100 (`Muayene`, `Kontrol`, `Ameliyat`…); boşsa ekranda "Muayene". |
| `Sikayet` | Hayır | ≤ 2000. |
| `Anamnez` | Hayır | ≤ 4000. |
| `Bulgular` | Hayır | ≤ 8000. |
| `Tani` | Hayır | ≤ 2000. |
| `Tedavi` | Hayır | ≤ 4000. |
| `Recete` | Hayır | ≤ 4000. Metin; reçete kaydı, stok hareketi, defter kaydı **oluşmaz**. |
| `LabSonuc` | Hayır | ≤ 4000. Metin; lab sonuç kaydı oluşmaz. |
| `Not` | Hayır | ≤ 4000. |
| `Hekim` | Hayır | ≤ 200 serbest metin (kullanıcıyla eşlenmez). |
| `Kilo` | Hayır | Hasta `Agirlik` kuralı; geçersiz → uyarı `Imports.WeightInvalid`, boş. |
| `Ates` | Hayır | °C, ondalık virgül/nokta; 25–45 dışı veya sayı değil → uyarı `Imports.TemperatureInvalid`, boş. |

- `Sikayet`, `Anamnez`, `Bulgular`, `Tani`, `Tedavi`, `Recete`, `LabSonuc`, `Not` alanlarından **en az biri** dolu olmalı **ya da** geçerli `Kilo` (> 0) veya `Ates` olmalı. Aksi satır **boş muayene**dir (2026-11-16; tek yer `ImportValidationEngine.ResolveArrivals`):
  - Hastası ve tarihi okunduysa hasta o gün gelmiştir: satır **geliş kaydı** olarak aktarılır (bilgi `Imports.ClinicalRecordArrival`, eylem `Create`; klinik geçmiş kaydı `KayitTuru = Geliş`, tarih ve hekimle, içeriksiz; tek istisna `ImportedClinicalRecord.ArrivalRecordType`). Sayısı önizlemede `issueCounts` içinde ayrı görünür. Geri alma diğer klinik geçmiş kayıtları gibi siler.
  - Aynı hastanın aynı gün aktarılacak başka kaydı varsa (aşı, dolu klinik kaydı, randevu, sahibin hesap hareketi; daha önce içe aktarılmış klinik kaydı ya da aşı; aynı gün için önceki geliş satırı) geliş o kayıtla görünür: bilgi `Imports.BlankExaminationSameDay` ("Aynı gün başka kaydı var; geliş o kayıtla görünüyor."), eylem `Skip`. Daha önce aynı hekimle içe aktarılmış geliş `Imports.ClinicalRecordImportedBefore` alır.
  - Hastası ya da tarihi okunamayan boş satır bilgi `Imports.ClinicalRecordEmpty` ile **atlanır** (`Skip`, hata sayılmaz; diğer sorunları düşülür).
  - **Değişti (2026-11-16):** önceden her boş muayene atlanıyor, hastanın o gün geldiği bilgisi kayboluyordu.

  **Değişti (2026-11-12):** önceden hataydı; eski programda doldurulmamış muayene satırı aktarılacak bilgi taşımaz, kliniği hata listesiyle uğraştırmaz. **Değişti (2026-11-11):** önceden yalnız metin alanları sayılıyordu; eski programlarda muayenelerin çoğu yalnız tartım (E-vet yedeğinde 13.628 muayenenin ~10.100'ü metinsiz) ve bu ölçümler kilo geçmişidir. `Kilo = 0` ölçüm sayılmaz. Alan uzunluğu aşımı `Imports.FieldTooLong` (hata).
- Mükerrer: aynı hasta + aynı tarih + aynı içerik (sekiz metin alanı ve `Hekim` katlanmış, `Kilo` 2, `Ates` 1 ondalıkla; tek yer `ImportValidationEngine.ClinicalRecordKey`) → eylem `Skip`, neden ayrı: kiracıda **içe aktarılmış** bir kayıt olarak varsa bilgi `Imports.ClinicalRecordImportedBefore` ("Bu kayıt daha önceki bir aktarmada geldi; tekrar eklenmiyor."), dosyada önceden varsa `Imports.DuplicateClinicalRecord` ("Dosyada aynı satır iki kez var; biri aktarılıyor."). **Değişti (2026-11-16):** önceden anahtar yalnız metin alanlarıydı; aynı gün yalnız kilo taşıyan iki satır kilo farklı olsa da mükerrer sayılıp ikincinin kilosu kayboluyordu; iki neden tek kodla gösteriliyordu. Elle girilmiş muayenelerle karşılaştırılmaz (farklı tablo, farklı biçim).

**Hesap hareketleri (`accountEntries`)**: her satır bir salt okunur eski program hareketidir (`ImportedAccountEntry`); bakiyeyi etkilemez.

| Kanonik başlık | Zorunlu | Kural |
|---|---|---|
| `MusteriNo` **veya** (`SahipAdSoyad` + `SahipTelefon`) | **Evet** (biri) | Müşteriye bağlantı; hasta tablosuyla **aynı kural ve kodlar** (`Imports.OwnerNotFound`, `Imports.OwnerRowInvalid`, `Imports.OwnerLinkUnavailable`). |
| `Tarih` | **Evet** | Bölüm 4.4; gelecekte olamaz (`Imports.DateInFuture`), 1990 öncesi olamaz (`Imports.DateOutOfRange`). |
| `IslemTuru` | **Evet** | Katlanmış: `borc`, `ucret`, `fatura`, `satis`, `hizmet`, `debit`, `b` → `Debit` (borç); `tahsilat`, `odeme`, `alacak`, `makbuz`, `credit`, `a`, `t` → `Credit` (tahsilat). Tanınmayan → hata `Imports.EntryKindUnrecognized`. |
| `Tutar` | **Evet** | Bölüm 12.4; `> 0` olmalı. Ayrıştırılamayan / ≤ 0 / tavan aşan → hata `Imports.EntryAmountInvalid` (müşteri ve ürün tablosundaki `Imports.AmountInvalid` uyarıdır; kod önemi tek olduğundan ayrı kod). |
| `Aciklama` | Hayır | ≤ 500. |
| `OdemeSekli` | Hayır | ≤ 50 serbest metin (Nakit, Kart…); kasaya veya ödeme yöntemine **bağlanmaz**. |
| `BelgeNo` | Hayır | ≤ 50 (fatura/makbuz no). |
| `HastaAdi` | Hayır | ≤ 200 serbest metin; hastaya bağlanmaz. |

- Mükerrer: aynı müşteri + tarih + tür + tutar + katlanmış `BelgeNo` + katlanmış `Aciklama` dosyada önceden var ya da kiracıda içe aktarılmış hareket olarak var → bilgi `Imports.DuplicateAccountEntry`, eylem `Skip`.

**Randevular (`appointments`)**: yalnız gelecek randevu gerçek, planlı `Appointment` olur.

| Kanonik başlık | Zorunlu | Kural |
|---|---|---|
| `HayvanNo` **veya** (`SahipAdSoyad` + `SahipTelefon` + `HayvanAdi` + `Tur`) | **Evet** (biri) | Aşı tablosuyla aynı bağlantı kuralı. |
| `Tarih` | **Evet** | Bölüm 4.4. Hücre saat taşıyorsa (`yyyy-MM-ddTHH:mm:ss` veya `gg.aa.yyyy SS:dd`) ve `Saat` boşsa saat oradan alınır. |
| `Saat` | Hayır* | `SS:dd`, `SS.dd` (24 saat) veya Excel saat değeri. *Saat hiçbir yerden okunamıyorsa hata `Imports.TimeInvalid`. Europe/Istanbul yerel saati → UTC. |
| `Sure` | Hayır | Dakika, 5–240 (`Appointment` kuralı); boş → 30; geçersiz → uyarı `Imports.DurationInvalid`, 30. |
| `Hekim` | Hayır | Katlanmış ad, partinin kliniğinin **aktif hekimlerinden** (Bugün/geliş hekim listesiyle aynı kural: `IClinicVeterinarianReader`) **tek** birinin görünen adıyla eşleşirse `VeterinarianUserId`; eşleşmez/belirsizse bilgi `Imports.VeterinarianUnmatched` ve ad nota `Hekim: <ad>` olarak eklenir. |
| `Neden` | Hayır | Partinin kliniğinin aktif randevu nedeniyle katlanmış ad eşleşirse `ReasonId`; eşleşmezse bilgi `Imports.ReasonFreeText`, metin nota `Neden: <değer>` olarak eklenir. |
| `RandevuTuru` | Hayır | Katlanmış: `muayene` → Examination, `asi` → Vaccination, `kontrol` → Checkup, `ameliyat`/`operasyon` → Surgery, `bakim`/`tiras`/`kuafor` → Grooming, `danisma`/`konsultasyon` → Consultation; boş → Other; tanınmayan → bilgi `Imports.AppointmentTypeDefaulted`, Other. |
| `Not` | Hayır | Randevu notu sınırı (Hekim/Neden ekleriyle birlikte); aşım hata `Imports.FieldTooLong`. |

- Başlangıç anı işin çalıştığı andan önce veya eşitse satır atlanır: bilgi `Imports.PastAppointmentSkipped`, eylem `Skip` (hata değildir; tüm randevu dökümü yüklenebilir). Uygulama anında geçmişe düşen randevu da `Skipped` (aynı kod).
- Mükerrer: aynı hasta + aynı başlangıç anı dosyada veya kiracıda (iptal edilmemiş randevu) var → bilgi `Imports.DuplicateAppointment`, eylem `Skip`.
- Saat çakışması (aynı hekim / aynı saat) ve çalışma saati **engel değildir** (eski program zaten planlamıştı). Yazım yolu `CreateImportedAppointmentCommand`: durum `Scheduled`, `ImportBatchId` = parti, mevcut randevu olayları (outbox) aynen.

**Ürünler (`products`)**: ürün/hizmet kartı (`Product`); stok miktarı yok.

| Kanonik başlık | Zorunlu | Kural |
|---|---|---|
| `Ad` | **Evet** | Ürün adı sınırı (`Product`); aşım `Imports.FieldTooLong`. Noktasız ı onarımı (2026-11-23, `ProductNameSpelling`): küçük ı içeren ve sözlükte bulunan kelime düzeltilir ("Flexı" → "Flexi", "8ın1" → "8in1", "Ikılı" → "İkili"); doğru yazımı İ olan sözlük kelimesinde kalan büyük I da düzeltilir ("Ip" → "İp", "Iyot" → "İyot"; 2026-11-23 eki), tamamı büyük kelime ("IP") ve sözlükte olmayan kelime ("Irk", "Irak") değişmez; rakam, noktalama ve büyük/küçük harf korunur; doğru Türkçe kelime ("Açık", "Kırmızı") ve sözlükte olmayan kelime değişmez. Düzeltmeden sonra Türkçe olmayan biçimli ı'lı kelime kalırsa (ünlüye bitişik ı, q/w/x, `-ıne`/`-ıc`/`-ıng` gibi ek) uyarı `Imports.ProductNameSpellingSuspect`, ad olduğu gibi. Müşteri, hasta ve diğer alanlara uygulanmaz. Kayıtlı adlar: DbMigrator `fix-product-names --tenant <guid> [--dry-run]` aynı sözlüğü tek kiracıya uygular (tekrar çalıştırılabilir; satış anındaki ad kopyaları değişmez). |
| `UrunTuru` | Hayır | Katlanmış: `hizmet`, `islem`, `service` → Service; `ilac`, `medicine`, `drug` → Medicine; `asi`, `vaccine` → Vaccine; `diger`, `urun`, `mama`, `malzeme`, `other` → Other. Boş → Other; tanınmayan → uyarı `Imports.ProductKindDefaulted`, Other. |
| `Kategori` | Hayır | Kiracının aktif ürün kategorisiyle katlanmış ad eşleşirse kategori; eşleşmezse bilgi `Imports.CategoryUnmapped`, kategorisiz (yeni kategori oluşmaz; K6 ilkesi). |
| `Birim` | Hayır | Boş → `Adet`; ürün birim sınırı. |
| `SatisFiyati` | Hayır | Bölüm 12.4; ≥ 0; boş → 0; geçersiz → uyarı `Imports.AmountInvalid`, 0. |
| `Barkod` | Hayır | ≤ 100. |
| `StokKodu` | Hayır | ≤ 100 (`Sku`). |
| `Uretici` | Hayır | ≤ 200. |
| `Aciklama` | Hayır | ≤ 4000. |
| `KdvOrani` | Hayır | Ürün KDV oranı (2026-11-12): `20`, `%20`, `18,5` gibi; `TaxRatePercent` kuralı (0–100, en çok 2 ondalık). Boş → klinik varsayılanı (`null`); okunamayan ya da kural dışı → uyarı `Imports.VatRateInvalid`, boş. |
| `AlisFiyati` | Hayır | Birim alış fiyatı (2026-11-12), bölüm 12.4 biçimi; ≥ 0. Boş ya da 0 → boş; geçersiz → uyarı `Imports.PurchasePriceInvalid`, boş. Bilgi amaçlıdır (stok değeri değildir). |

- Eşleşme (K4 ilkesi): `Barkod` doluysa kiracıda aynı barkodlu ürün → `Match` (bilgi `Imports.MatchedExisting`); yoksa aynı katlanmış ad + aynı tür → `Match`. Mevcut ürünün alanları (fiyat dahil) **güncellenmez**. Dosyada aynı barkod ya da aynı ad + tür ikinci kez → `Imports.DuplicateInFile` (uyarı, `Skip`).
- Stok miktarı, parti/SKT ve narkotik sınıfı alınmaz (`ControlledClass = None`); açılış stoku mal kabulle girilir (ADR-048 T7).

### 12.4 Tutar biçimi

`1250`, `1250,5`, `1250.50`, `1.250,50`, `1,250.50`, `₺1.250,50`, `1250 TL` kabul edilir: para birimi işareti ve boşluk atılır; iki farklı ayırıcı varsa sondaki ondalık, öndeki binliktir; tek ayırıcı ve ardından tam 3 hane varsa binlik (`1.250` = 1250), aksi ondalık. En çok 2 ondalık; ≤ 9.999.999,99. Excel sayı hücresi değişmez kültürle okunur. Yalnız TRY; başka işaret (`$`, `€`, `USD`, `EUR`) → `Imports.AmountInvalid`.

### 12.5 Uygulama (B4 genişlemesi)

- **Sahip birimi** genişler: müşteri + devir ücreti + hesap hareketleri + hastalar + aşılar + klinik geçmiş + randevular. Birim yine **tek veritabanı işlemidir**; bir adım başarısız olursa birimin hiçbir kaydı kalmaz (`Imports.OwnerUnitFailed`). Mevcut müşteriye/hastaya (`db:`) bağlanan satırlar o sahibin birimindedir.
- **Ürün birimleri** sahipten bağımsızdır: her ürün satırı (mükerrerleriyle) kendi biriminde (`product:<satır>`), sahip birimlerinden **sonra** işlenir.
- **Devir ücreti:** `Charge` (hizmet satırı, miktar 1, birim fiyat = bakiye, KDV yok), müşteri, partinin kliniği, hasta/geliş/muayene yok; açıklama `Devir bakiyesi (eski program)` ya da `Devir bakiyesi (eski program, gg.aa.yyyy)`; `CreatedByUserId` = uygulamayı başlatan kullanıcı (commit isteğinde parti seçenek belgesine `committedByUserId` olarak yazılır; yoksa partiyi oluşturan); `ImportBatchId` = parti; `RequestId` = satır kimliği (tekrar güvenli). Yalnız müşteri satırı `Created` olduğunda açılır. Satırın hedefi müşteri kalır; devir ücreti `(ImportBatchId, ClientId)` ile bulunur.
- **Devir alacağı (2026-11-11):** `AcikBakiye < 0` iken devir ücreti yerine `ClientCredit` açılır: kaynak `OpeningBalance`, `SourcePaymentId = null`, tutar = bakiyenin mutlak değeri, müşteri, partinin kliniği, `ImportBatchId` = parti, `CreatedByUserId` devir ücretiyle aynı kural. Ödeme yazılmaz. Yalnız müşteri satırı `Created` olduğunda açılır; partide müşteri başına en çok bir devir alacağı vardır (filtreli benzersiz indeks `(ImportBatchId, ClientId)`). Açılış tarihi (`BakiyeTarihi`) kredide tutulmaz. Sonrası mevcut kredi akışıdır: mahsup, mahsubu geri alma, iade (`CLIENT_CREDIT_API_CONTRACT.md` §13). Yetki devir ücretiyle aynı: `AcikBakiye` eşlenmişse commit'te `Charges.Create`.
- Klinik geçmiş ve hesap hareketleri içe aktarma yolundan (`CreateImportedClinicalRecordCommand`, `CreateImportedAccountEntryCommand`) yazılır; audit'lenmez (satır verisi), outbox olayı üretmez (okuma modeli yok).
- Randevu: uygulama anında geçmişe düştüyse `Skipped` + `Imports.PastAppointmentSkipped`; aynı hasta + başlangıç arada oluştuysa `Skipped` + `Imports.DuplicateAppointment`.
- Ürün: mevcut ürün oluşturma yolu; uygulama anında barkod / ad + tür eşleşmesi yeniden çözülür (`Matched` + `Imports.MatchedAtCommit`).
- Satır `TargetEntityType`: `Client|Pet|Vaccination|ClinicalRecord|AccountEntry|Appointment|Product`.

### 12.6 Hatırlatma (K3 randevuya genişler)

- `Appointments.ImportBatchId`. Randevu hatırlatma aday sorgusu (tek yer `ReminderProcessorService`) `ImportBatchId` boş **veya** partisinin `RemindersReleasedAtUtc` değeri dolu randevuları alır (aşı kuralıyla aynı). İçe aktarılan randevu için varsayılan olarak hatırlatma **gitmez**.
- **Otomatik borç hatırlatıcısı** (TIER-003 kuralı, `ReminderProcessorService.AutomatedRules`) devir ücretini de aynı koşulla dışlar: parti serbest bırakılana kadar devir ücreti "ödenmemiş ücret" adayı değildir (eski programdan gelen yüzlerce borcun ilk günden toplu e-posta olmaması için; K3 ilkesi). Bu e-postalar `reminderImpact` sayılarına girmez (kural kliniğin kendi ayarı ve gün eşiğine bağlıdır; uygulama anında sayılamaz).
- `reminderImpact` ek alanları: `futureAppointments` (içe aktarılacak / aktarılmış gelecekteki planlı randevu), `appointmentEmailsWithinReminderWindow` (başlangıcı `(şimdi, şimdi + appointmentReminderWindowHours]` içinde ve sahibi e-postalı), `appointmentReminderWindowHours` (kiracı ayarı `AppointmentReminderHoursBefore`; kayıt yoksa ayarın varsayılanı), `tenantAppointmentRemindersEnabled`, `totalEmailsWithinReminderWindow` (aşı + randevu). Mevcut alanların anlamı değişmez (`emailsWithinReminderWindow` yalnız aşı).
- `POST .../release-reminders`: `confirmEmailCount` artık **`totalEmailsWithinReminderWindow`** ile karşılaştırılır (randevusuz partide aşı sayısına eşittir; geriye uyumlu). Serbest bırakma hem aşı hem randevu hatırlatmalarını açar. `409 Imports.ReminderImpactChanged` `extensions.totalEmailsWithinReminderWindow` da taşır.

### 12.7 Finans, kasa, e-belge ve defter yalıtımı

- `Charges.ImportBatchId` (nullable). Ciro ve gün sonu okuması (tek yer: `FinanceEvents` ücret kaynağı) `ImportBatchId` dolu ücreti **dışlar**; işletme performansı aynı kaynaktan geçtiği için kendiliğinden dışlar. Borç raporu, müşteri bakiyesi, sahip portalı bakiyesi ve Bugün ekranındaki müşteri borcu devir ücretini **içerir** (alacak gerçektir). Kasa sayımı ödemeden türer; içe aktarma ödeme yazmaz.
- **Devir alacağı** (`ClientCredits.ImportBatchId` dolu): kredinin oluşması hiçbir mali olay okuyucusuna girmez (krediler `FinanceEvents`'e yalnız iade olarak girer), bu yüzden ciro, gün sonu, kasa beklenen nakit, kasa sayımı ve e-belge etkilenmez. Müşteri bakiyesi (`creditBalance`) ve sahip portalı bakiyesi alacağı **içerir**. Borç raporu yalnız borçluları listeler; alacak orada yer almaz (diğer krediler gibi). Kalanın iadesi gerçek kasa çıkışıdır ve diğer kredi iadeleri gibi gün sonunda "Kredi iadesi" olarak görünür. Mahsup ödeme yazmaz; mahsup edilen ücretin e-belgesi ücretin kendi kuralıyla kesilir.
- E-belge (ADR-036) uygulandığında `ImportBatchId` dolu ücret için belge düzenlenmez (e-belge diliminin kabul koşulu; bu işte e-belge kodu yok).
- `ImportedClinicalRecords` ve `ImportedAccountEntries` hiçbir defter, rapor, finans, Bugün, arama veya sahip portalı sorgusuna girmez; kiracı veri dışa aktarmasına (`DataExportTables`: `eski-program-kayitlari.csv`, `eski-program-hareketleri.csv`; `ucretler.csv` ek sütunu `IceAktarmaPartisiId`) ve müşteri veri kopyasına (ADR-032; `GET /clients/{id}/data-export` ek bölümleri `importedClinicalRecords`, `importedAccountEntries`, aynı `{ items, isTruncated }` biçimi) girer.
- Ücret okuma DTO'suna `isImported` (bool) eklenir (ek alan; arayüz "Devir" etiketi gösterir).

### 12.8 Okuma uçları (yeni)

- `GET /api/v1/pets/{petId}/imported-clinical-records?page=&pageSize=` (`Examinations.Read`; yalnız çağıranın erişebildiği kliniklerin kayıtları; hasta yoksa/başka kiracı `404 Pets.NotFound`). Sıra `recordedOn` azalan, sonra `createdAtUtc`. Öğe: `{ id, recordedOn, recordType, complaint, history, findings, diagnosis, treatment, prescription, labResults, notes, veterinarianName, weightKg, temperatureC, clinicId, importBatchId, createdAtUtc }`. Sayfalama mevcut liste zarfı. `Cache-Control: no-store`.
- `GET /api/v1/clients/{clientId}/imported-account-entries?page=&pageSize=` (`Charges.Read`; aynı klinik kuralı). Öğe: `{ id, occurredOn, kind: "Debit|Credit", amount, currency, description, paymentMethod, documentNumber, petName, clinicId, importBatchId }`; zarf ek alanı `totals: { debit, credit }` (tüm erişilebilir kayıtlar; yalnız bilgi, bakiye değildir).
- Hasta zaman çizelgesi (`GET /pets/{id}/timeline`) yeni öğe türü `ImportedClinicalRecord`: başlık `KayitTuru` veya "Eski program kaydı", özet tanı (yoksa şikâyet) ilk 200 karakter; `Examinations.Read` izniyle (izin yoksa `omittedTypes` içinde); tarih `recordedOn` İstanbul 12:00 (`eventAtUtc` = gün 09:00 UTC); `status` `null`, `isVoided` `false`, `linkRef` `null` (öğe DTO'sunda `linkRef` artık nullable; diğer türlerde her zaman dolu). Varsayılan tür kümesine girer (`types` verilmezse gelir).

### 12.9 Geri alma (K7, ADR-048)

Bölüm 9 kuralları aynen; ek ve değişen satırlar (tek yer `ImportRollbackPlanner`, bağımlılık okuması `IImportRollbackDependencyReader`):

| Kayıt | Silinir ancak ve ancak | Neden kodları (`Kept`) |
|---|---|---|
| Klinik geçmiş kaydı | Partinin oluşturduğu kayıttır (salt okunur, başka kayıt bağlanamaz) | — (her zaman silinir; birimi `Fail` politikasında engelliyse `OwnerUnitBlocked`) |
| Hesap hareketi | Partinin oluşturduğu kayıttır | — (aynı) |
| Randevu | Partinin oluşturduğu randevudur, durumu hâlâ `Scheduled`, sonradan değiştirilmemiş ve hiçbir geliş/muayene ona bağlı değil | `AppointmentChanged`, `HasVisits`, `HasExaminations` |
| Ürün | Partinin oluşturduğu üründür, düzenlenmemiştir (`UpdatedAtUtc` boş) ve stok satırı/partisi/hareketi (mal kabul dahil), satış satırı, reçete satırı, uygulama kaydı, ücret önerisi, muayene şablonu satırı ona bağlı değil (ücret satırında ürün kimliği tutulmaz; aşı tanımı ürüne bağlanmaz) | `ProductModified`, `HasStock`, `HasSales`, `HasPrescriptions`, `HasAdministrations`, `HasChargeSuggestions`, `HasExaminationTemplates` |
| Hasta (değişen) | Önceki kural; **partinin kendi** klinik geçmiş kayıtları ve silinebilir randevuları bağ sayılmaz. Başka partinin klinik geçmiş kaydı ve kalan (`Kept`) randevu engeldir | ek: `HasOtherClinicalRecords`, `HasKeptAppointments` (`HasAppointments` artık yalnız parti dışı randevular) |
| Müşteri (değişen) | Önceki kural; **partinin kendi** devir ücreti (tahsis yok, iptal yok), devir alacağı (mahsup satırı yok, iade ve iptal yok) ve hesap hareketleri bağ sayılmaz ve müşteriyle birlikte silinir. Devir ücretine tahsilat bağlanmış veya ücret iptal edilmişse müşteri kalır. Devir alacağından mahsup yapılmışsa (sonradan geri alınmış olsa da) ya da alacak iade edilmişse müşteri kalır. Başka partinin hesap hareketi engeldir | ek: `OpeningBalanceChanged`, `HasOtherAccountEntries` (`HasCharges` artık yalnız parti dışı ücretler) |

- Birim içi silme sırası: aşı, klinik geçmiş, randevu → hasta → hesap hareketi, devir ücreti, devir alacağı → müşteri. Ürünler ayrı birimlerdir.
- **Müşterinin "değişti" sayılması (`ClientModified`, 2026-11-11 netleşti):** `UpdatedAtUtc` oluşturma anından **sonra** (`UpdatedAtUtc > CreatedAtUtc`). Oluşturma anında yazılan fatura kimliği (bölüm 13, `KimlikNo`) aynı anı taşır ve değişiklik sayılmaz; önceden bu müşteriler geri almayı engelliyordu.
- `rollback-preview` `deletable` / `blocked` / `rolledBack` nesneleri yeni anahtarlar taşır: `clinicalRecords`, `accountEntries`, `appointments`, `products`, `openingBalances` (devir ücreti ya da devir alacağı satır değil, müşterinin ekidir; müşteriyle aynı kararı alır; bir müşteride en çok biri olur). `rolledBack.openingBalances` **`null`**dur (silinen devir satır olarak izlenmez; silinen müşteri sayısı `rolledBack.clients`). Randevunun "değişti" sayılması: durumu `Scheduled` değil **veya** oluşturulduktan sonra değiştirilmiş (randevu mutasyon sırası > 1; saat, hekim, not değişikliği dahil). Silinen randevu için `appointment.deleted.v1` olayı silmeyle aynı işlemde yazılır (anlık görüntü silmeden önce). Ürünün silme olayı yoktur (ürün okuma modeli yok).

### 12.10 Veri modeli ve migration

Tek migration **`AddFullDataMigration`** (yalnız yerel dev DB'ye uygulanır; canlı için koordinatör onayı):
- `ImportBatches`: sayaç sütun grupları `ClinicalRecordCounts_*`, `AccountEntryCounts_*`, `AppointmentCounts_*`, `ProductCounts_*` (varsayılan 0).
- Yeni tablo `ImportedClinicalRecords` (`Id`, `TenantId`, `ClinicId`, `PetId`, `ClientId`, `ImportBatchId` FK NO ACTION, `RecordedOn date`, metin alanları, `WeightKg decimal(6,2)`, `TemperatureC decimal(4,1)`, `CreatedAtUtc`; indeks `(TenantId, PetId, RecordedOn)`, `(ImportBatchId)`).
- Yeni tablo `ImportedAccountEntries` (`Id`, `TenantId`, `ClinicId`, `ClientId`, `ImportBatchId`, `OccurredOn date`, `Kind`, `Amount decimal(18,2)`, `Currency`, `Description`, `PaymentMethod`, `DocumentNumber`, `PetName`, `CreatedAtUtc`; indeks `(TenantId, ClientId, OccurredOn)`, `(ImportBatchId)`).
- `Charges.ImportBatchId`, `Appointments.ImportBatchId` (nullable, filtreli indeks, FK NO ACTION).
- Yeni izin ve seed yok. Kiracı yalıtımı (ADR-040): iki yeni varlık `ITenantOwned`, global kiracı filtresine girer.
- Ek migration **`AddImportedClientCredits`** (2026-11-11, devir alacağı; yalnız yerel dev DB): `ClientCredits.SourcePaymentId` nullable olur (benzersiz `(TenantId, SourcePaymentId)` indeksi `SourcePaymentId IS NOT NULL` filtreli), `ClientCredits.ImportBatchId` (nullable, FK `ImportBatches` NO ACTION, filtreli benzersiz indeks `(ImportBatchId, ClientId)`), `CHECK` kuralı: kaynak `OpeningBalance` ise `SourcePaymentId IS NULL AND ImportBatchId IS NOT NULL`, değilse `SourcePaymentId IS NOT NULL`. Mevcut satırlar değişmez.

### 12.11 Netleştirmeler (frontend sorularına cevap)

- Yeni okuma uçlarında `page` varsayılan 1, `pageSize` varsayılan 20, 1–100 (aşım `400 Validation.FluentValidation`).
- Zaman çizelgesi `ImportedClinicalRecord` öğesinde `linkRef` **yoktur** (`null`); ayrıntı hasta ekranındaki eski program kayıtları listesinden okunur.
- `rollback-preview.kept` ek anahtarı `matchedProducts` (mevcut ürünle eşleşen satırlar; hiç silinmez).
- `GET .../rows` `values` yeni tablolar için normalize kaydın camelCase alanlarıdır (bölüm 7.7 kuralı); ekran kullanmak zorunda değildir.
- `GET /clients/{id}/balance` satırları (ücret satırı içeriyorsa) ve ücret DTO'su `isImported` taşır (ek alan); başka bakiye/ödeme DTO'su değişmez.

## 13) E-vet yedeği (2026-11-11; geriye uyumlu ekleme)

Pilot klinik E-vet SMART'tan geliyor. E-vet'in en zengin dışa aktarması **Genel > Yedek Al** Excel dosyasıdır (düz tablolar). Dosya ve raporlar gerçek dosyayla incelendi (kişisel veri depoya girmedi). `sourceProfile = EVet` iken sunucu yedeği **yükleme anında** kanonik tablolara çevirir; hazırlık satırları kanonik başlıklarla saklanır, eşleme `Exact` önerilir ve sonraki adımlar (doğrulama, uygulama, geri alma) bölüm 1–12 kurallarıyla aynen işler. Dönüştürücü tek yer: `Imports/Reading/EVet` (`EVetBackupConverter`, `EVetReports`, `EVetProductList`). Yalnız biçim ve E-vet'e özgü anlam orada çözülür; doğrulama kuralı oraya taşınmaz.

### 13.1 Girdi

| Form alanı | Dosya | Zorunlu | Kullanım |
|---|---|---|---|
| `file` | Genel > Yedek Al (`.xlsx`): **Müşteri, Hasta, Randevular, Muayene** işaretli; **Giriş Bilgileri işaretsiz** (kullanıcı bilgisi gerekmez) | Evet (E-vet yolu) | Sayfalar katlanmış adla tanınır: `Müşteri Listesi`, `Hasta Listesi`, `Randevu Listesi`, `Muayene Listesi`. Bunlardan hiçbiri yoksa çalışma kitabı genel okuyucuya gider (Vetinity şablonu E-vet profiliyle de yüklenebilir). |
| `evetPatientReportFile` | Rapor > Genel > Hasta Listesi (`.csv`, `;`) | Hayır (önerilir) | İç içe rapordan hasta protokolü → müşteri protokolü. Tanınmazsa `400 Imports.UnsupportedFile`. |
| `evetVaccineReportFile` | Rapor > Resmi > Aşı Bilgi (`.csv`; tarih aralığı E-vet'in kullanılmaya başlandığı tarihten bugüne) | Hayır | Aşı seri numarası ve ticari ürün adı. Tanınmazsa `400 Imports.UnsupportedFile`. |
| `productsFile` | Rapor > Depo > Ürün Listesi (`.csv`) | Hayır | Başlık satırı (`Ürün`, `Barkod-1`, `Satış Fiyatı`) tanınırsa gruplu rapor çözülür; tanınmazsa genel CSV okuyucusu (yedeksiz yüklemede de). |

- Raporlar yalnız `EVet` profilinde ve yedekle birlikte kabul edilir (bölüm 4.1). Tarihler yedekte tarih hücresi ya da Excel seri sayısı, raporlarda `gg.aa.yyyy[ SS:dd]` olarak okunur.
- İçerik özeti: yalnız yedek varsa yedeğin SHA-256'sı (önceki kural); rapor/ürün dosyası da varsa `file=<h>;products=<h>;evetPatientReport=<h>;evetVaccineReport=<h>` (verilenler) metninin SHA-256'sı.
- Tavanlar dönüştürülmüş tablolara uygulanır (bölüm 4.1); ham sayfa okunurken de aynı tablo tavanı geçerlidir. Deneme kiracısı için ayrı sınır yoktur (2026-11-30).

### 13.2 Dönüştürme

**Müşteri** (`Müşteri Listesi`): `Protokol No` → `MusteriNo`; `Müşteriler` → `AdSoyad`; `Gsm`, yoksa `Tel1` → `Telefon`; `Email` → `Eposta`; `Adres, Köy - Mahalle, İlçe / Şehir` → `Adres`; `Bakiye` 2 ondalığa yuvarlanır (kayan nokta artığı `0,0000001` sıfırdır) → `AcikBakiye` (artı borç devir ücreti, eksi alacak devir alacağı olur; bölüm 12.5); `Vergi No`, yoksa `Kimlik No` (yalnız rakam) → `KimlikNo`; `Vergi Dairesi`; `Durum`. Müşteri notu (`Not`, satır satır): `Açıklama`, `Bilgi`, `Meslek: …`, `Doğum tarihi: gg.aa.yyyy`, `İkinci telefon: …` (`Tel2`; `Tel1` telefon olarak kullanılmadıysa o da), `Eski programa kayıt: gg.aa.yyyy` (`Kayıt Tarihi`). Yalnız dolu olanlar yazılır.

**Hasta** (`Hasta Listesi`): `Protokol No` → `HayvanNo`. Sahip: Hasta Listesi raporundaki protokol eşlemesi (müşteri yedekte varsa), yoksa yedekteki sahip adıyla **tek** müşteri (`MusteriNo`); ikisi de yoksa `MusteriNo` boş kalır ve doğrulama ad kuralını uygular (aynı adlı müşteriler varsa `OwnerNotFound`). `Cinsiyet` hücresi ayrıştırılır: `Kısırlaştırılmış Dişi/Erkek` → cinsiyet + `Kisir = Evet`; `Kısır` → yalnız kısır; `Bilinmiyor` → boş. `Hasta Türü` → `Tur`, `Irk`, `Doğum Tarihi`, `Çip No` → `Mikrocip`, `Kart No` (küpe) → `KarneNo`, `Renk`, `Ağırlık` (0 = ölçülmedi, boş), `Alerjik Durumu` → `Alerji`. Not: `Bilgi`, `Açıklama`, `Kalıtsal hastalık: …`, `Kan grubu: …`, `Besin tipi: …`, `Eski programa kayıt: gg.aa.yyyy` (`Kayıt Tarihi`), işaretliyse `Eski programda çiftleştirilecek olarak işaretli`, `Eski programda sahiplendirilecek olarak işaretli`.
- **Mikroçip:** rakam dışı karakter içeren veya yedekte başka (sahip + ad olarak farklı) hastada da kayıtlı çip, hastanın notuna `Mikroçip (eski program): …` olarak yazılır, çip alanı boş kalır (ilk görülen hasta çipi tutar). Böylece hasta ve geçmişi düşmez, çip çakışması (K10) yayılmaz.
- **Durum:** `Ölü` → `Durum = Vefat`, `Ölüm Zamanı` → `VefatTarihi`, `Pasif Nedeni` nota (`Eski program vefat notu: …`). `Pasif` → Vetinity'de karşılığı yok: hasta **aktif** aktarılır, notuna `Eski programda pasif. <neden>` yazılır; bu hastalara sonraki aşı tarihi ve gelecek randevu yazılmaz (vefat edenlere de).
- **Aynı sahipte aynı ad + tür (2026-11-11):** Vetinity bir müşteride aynı ad + türde iki hasta açmaz (`Pets.DuplicatePet`); E-vet açar (gerçek yedekte 44 çift, çoğu ölmüş eski hayvan + yeni hayvan). Doğum tarihi, cinsiyet, renk ve durumu aynı ve en çok 7 gün arayla açılmış kayıt aynı hayvanın tekrarıdır: ilk kayıtla birleşir (`DuplicateInFile`). Aksi halde ayrı hayvandır: aktif olan, sonra en yeni kayıtlı adını korur; diğerlerinin adına E-vet protokolü eklenir (`Pamuk (E-vet 1234)`). Önceden ikinci hayvan birincisiyle birleşiyor ve geçmişi ona yazılıyordu.
- **Sahibi değişen hayvan (2026-11-14):** E-vet sahip değişiminde eski sahibin kartındaki kaydı `Durum = Ölü` (çoğunlukla `Ölüm Zamanı` boş) bırakır ve yeni sahipte **aynı protokol numarasıyla** yeni kayıt açar. Dışa aktarmada (yedek, raporlar) "sahibi değişti" işareti yoktur; E-vet bunu yalnız ekranında gösterir (gerçek yedekte 79 tekrar protokolün 61'i bu desen). Aynı hayvanın kayıtları (kural tek yerde: `EVetBackupConverter.MergeSameAnimals`, sırayla uygulanır, zincir A → B → A dahil):
  1. **Aynı protokol + tür:** diğer kayıtlar ölüm tarihsiz ölü/pasif olmalı (ölüm tarihi olan gerçek vefattır, birleşmez).
  2. **Aynı mikroçip (en az 9 hane) + tür:** mikroçip hayvana özgüdür; ölüm tarihine bakılmaz (yanlışlıkla vefat girilmiş kopya da birleşir).
  3. **Kopya:** aynı sahipte aynı ad + tür + **birebir aynı doğum tarihi**; ırk, renk, cinsiyet ve mikroçip çelişmez (aynı ya da biri boş). Yanlışlıkla ikinci kez açılmış kayıttır; vefat girilmiş kopya da, ikisi de aktif kopya da birleşir (2026-11-15: aynı adlı iki aktif kopyanın geçmişi "belirsiz" diye düşüyordu). Yalnız boş alanlara dayanan birleştirme yapılmaz; doğum tarihi boş ya da herhangi bir alanı çelişen kayıtlar ayrı kalır ve kayıtları doğrulama ekranında kullanıcıya sorulur (bölüm 13.4).
  - Hedef grubun **tek aktif** kaydıdır; aktif kayıt yoksa en son açılan kayıt. (1) ve (2)'de iki aktif kayıt varsa birleştirilmez; (3)'te en son açılan aktif kayıt hedeftir. Türü farklı grup birleşmez.
  - Birleşen kayıt hasta tablosuna yazılmaz; muayene ve görevleri hedefe bağlanır (eski sahip adıyla yazılmış olsalar da; aşı serisi de birleşir). Böylece aynı sahipte aynı adlı iki kayıttan doğan "Belirsiz" bağlantı da çözülür.
  - Hedefin notuna her birleşen kayıt için `E-vet'te önceki sahip kaydı: müşteri no <no>, hasta no <protokol>, kayıt: gg.aa.yyyy` (sahip bağlanamadıysa adı; aynı sahipteyse `E-vet'te aynı hayvanın eski kaydı, …`) ve eski kaydın bilgi/açıklaması (`Önceki kayıttaki not: …`) eklenir. Eski müşteri kaydı aynen aktarılır.
  - Hedef ölü görünüp vefat tarihi yoksa (aktif kaydı olmayan grup: hayvan son sahibinden de ayrılmış) vefat olarak gelmez; pasif hasta gibi aktarılır (gelecek iş yazılmaz), notuna nedeni yazılır.
  - Hasta Listesi raporu yalnız aktif hastaları listeler; tekrar eden protokolün tek aktif kaydının sahibi rapordan bağlanır.
  - Mikroçipsiz, protokolü ve sahibi farklı kayıtlar ad, tür ve doğum tarihiyle birleştirilmez: tahmini doğum tarihleri yüzünden yanlış birleştirme riski, iki kaydın ayrı kalmasından ağırdır. Mikroçipsiz tek ölü kayıt gerçek vefat sayılır.

**Muayene** (`Muayene Listesi`) → klinik geçmiş: hasta `(Hasta Sahibi, Hasta Adı)` çiftiyle hasta sayfasında **tek** hastaya bağlanırsa `HayvanNo`. Aynı hayvanın kayıtları önce birleşir (yukarıda; adaylar birleşen hastaya iner, eski sahip adıyla yazılmış kayıt da ona bağlanır). Çift hâlâ birden çok hastadaysa adaylar sırayla daraltılır, kimseyi bırakmayan adım atlanır, tek aday kalınca ona bağlanır (kural tek yerde: `EVetBackupConverter.PetIndex.Resolve`): (1) **yaşam aralığı**: kaydın tarihi adayın `Doğum Tarihi`nden ya da `Kayıt Tarihi`nden önce, `Ölüm Zamanı`ndan sonraysa aday elenir (doğum tarihi 2026-11-16); (2) **mikroçip** (aşı görevi, 2026-11-16): Aşı Bilgisi raporu yüklendiyse ve o gün bu çifte yazdığı uygulamaların tek bir çipi (en az 9 hane) varsa çipi aynı olan aday kalır; (3) **tür** (aşı görevi, 2026-11-16): aşı paketinin adında `kedi` ya da `köpek` geçiyorsa (`KEDİ KARMA`, `Yıllık Köpek Kuduz`; tek yer `ImportValueResolver.VaccineSpecies`), geçmiyorsa raporun o günkü tek `Tür` değeri; öbür türdeki aday elenir; (4) **kilo** (2026-11-16): muayenenin `Ağırlık`ı ya da aşı görevinin `Bilgi`/`Açıklama` notundaki tek kilo (`3.230gr`, `3,230 gr` = 3,23 kg; `850 gr`, `12 kg`; birden çok farklı değer ya da 50 g–120 kg dışı değer okunmaz, tek yer `EVetCells.NoteWeightKg`) açıkça uyuşmayan adayı eler: kedi 15 kg'dan ağır olamaz; kayıt tarihinde yetişkin (doğumdan en az bir yıl) adayın hasta kartındaki kilo kaydınkinin en az 3 katı ve 3 kg fazlaysa aday elenir (3 kg'lık kayıt 25 kg'lık yetişkin köpeğin olamaz). Kayıt kartınkinden ağırsa elenmez (kart kilosu yavruyken yazılmış olabilir); şüphede elenmez (tek yer `PetIndex.WeightRulesOut`); (5) kalanlardan E-vet'te **yalnız biri aktifse** o (2026-11-14; yanlışlıkla açılıp vefat girilmiş kopyanın döneminde yazılan kayıt aktif hastaya bağlanır). Yaşam aralığı önce gelir: ölmüş eski hayvanın kendi dönemindeki kaydı aynı adlı yeni hayvana yazılmaz. Kendiliğinden bağlanan ve ayırt edilemeyen satır sayısı yükleme uyarısında (`Imports.EVetConversion`) verilir. Yine ayırt edilemezse `HayvanNo = Belirsiz: <protokoller>` yazılır ve doğrulama satırı `PetNotFound` hatasıyla raporlar; mesaj "Aynı sahipte aynı adlı birden çok hasta var (E-vet <protokoller>); kaydın hangisine ait olduğu ayırt edilemedi." olur (yanlış hastaya yazılmaz; gerçek yedekte önce 156 aşı / 99 klinik geçmiş, birleştirme ve aktif kuralıyla 11 / 26). Çift hasta sayfasında hiç yoksa `HayvanNo` boş kalır ve doğrulama türsüz ad kuralını uygular (bölüm 6.4). `Tarih` → `Tarih` (gün), `KayitTuru = Muayene`, `Veteriner Hekim` → `Hekim`, `Ağırlık` → `Kilo` (0 boş), `Vücut Sıcaklığı` → `Ates` (1 ondalık), `Semptom` → `Sikayet`, `Hastalık Teşhisi` → `Tani`, `Anamnez`, `Tedavi Şekli` → `Tedavi`, `Açıklama` → `Not`, `Diğer Parametreler` (muayene bulgusu şablonu: genel durum, mukoza, lenf yumrusu, dehidrasyon…) yalnız dolu (`-` olmayan) öğeleriyle → `Bulgular`.

**Randevu Listesi** (görevler) → aşı, randevu ve klinik geçmiş:

| Görev | Sonuç |
|---|---|
| `Aşı Paketi` dolu ve `Durum = Tamamlandı` (görev tipi `Aşılama` ya da `Tamamlandı` olabilir) | **Aşı geçmişi**: `AsiAdi = Aşı Paketi` (katalog/değer eşleme, bölüm 5), `UygulamaTarihi`, `Uygulayan = Veteriner`, not `Ürün: …; Bilgi; Açıklama`. |
| `Aşı Paketi` dolu ve `Durum = Yapılacak` | Aynı hastanın aynı **aşı serisindeki** (bölüm 13.3) son uygulamasından sonraki en erken görev tarihi, görevin saatiyle birlikte (2026-11-18), o uygulamanın **`SonrakiAsiTarihi`** olur (geçmişte kalmışsa da: gecikmiş aşı). Seride hiç uygulama yoksa ve tarih gelecekteyse **randevu** (`RandevuTuru = Aşı`, not `Aşı: <paket>`); geçmişteyse ilk kayıt gecikmiş planlı aşı olur, kalanlar nedeniyle atlanacak satırdır (2026-11-30, bölüm 15.4). Seçim doz numarasına bakar: uygulaması olan seride sıradaki doz önce gelir, eski uygulamadan kalan plan atlanır; uygulaması olmayan seride sonraki dozun gelecek kaydı da randevu olur; uygulaması olan seride sonraki tarih geçmişte kaldıysa gelecekteki ilk görev de randevu olur (2026-12-02, bölüm 15.5). |
| Aşı paketi boş, görev tarihi geçmiş (`Durum = Tamamlandı`, ya da `Yapılacak` ve başlangıcı şimdiden önce = E-vet'te "Gelmedi") | **Klinik geçmiş** (2026-11-12, ADR-048 eki): `Tarih` görev günü, `KayitTuru = Görev Tipi` (ör. `Kısırlaştırma`, `TABURCU`), `Hekim = Veteriner`, `Not` = `E-vet görevi: Tamamlandı` ya da `E-vet görevi: Gelmedi` ; `Bilgi`; `Açıklama` (`; ` ile). Hasta bağlantısı muayeneyle aynı; vefat/pasif hastanın geçmiş görevi de alınır. `rowNumber = 1.000.000 + Excel satırı` (aynı tabloda muayene satırlarıyla çakışmasın). Mükerrer kuralı klinik geçmişinkidir (bölüm 12.3). |
| Diğer görev, `Yapılacak` ve gelecekte | **Randevu**: `Tarih`/`Saat` görev başlangıcı, `Hekim = Veteriner`, `Neden = Görev Tipi`, `Kontrol…` → `RandevuTuru = Kontrol`, not `Bilgi; Açıklama`. |
| Hastasız, `İptal`, hasta işi olmayan tür (`Maaş`, `BORÇ HATIRLATMA`, `ÖDEME SÖZÜ`, `Bilgi`, `Hatırlatma`, `Randevu Talep`), tarihi okunamayan görev, vefat/pasif hastanın gelecek işi | Aktarılmaz; sayıları nedenleriyle `warnings` içinde (`Imports.EVetConversion`). |

Görev → hasta bağlantısı muayeneyle aynıdır (`Müşteriler`, `Hastalar` çifti).

**Planlanandan erken tamamlanan görev (2026-11-14):** E-vet görevi erken yapılınca tarihini değiştirmez; `Durum = Tamamlandı` olduğu hâlde başlangıcı gelecekte kalır (gerçek yedekte 6 aşı ve 1 kontrol). Böyle görev, aşı ya da klinik geçmiş olarak **yükleme anının tarihiyle** yazılır (önceden gelecek tarih yüzünden `Vaccinations.AppliedAtMustNotBeFuture` / `Imports.DateInFuture` hatası alıyordu). Nota `E-vet'te planlanan tarih: gg.aa.yyyy; erken tamamlanmış` eklenir: klinik geçmişte görev sonucundan sonra, aşıda ürün ve SKT'den sonra. Sayısı yükleme uyarısında (`Imports.EVetConversion`) ayrıca verilir.

**Aşı Bilgisi raporu** (seri no): satır, aynı sahip + hasta + gündeki tamamlanmış aşıya bağlanır: o gün yedekte tek aşı ve raporda tek satır varsa doğrudan; birden çoksa raporun ürün adı aşı serisini içeriyorsa (`Rabisin ( Kuduz )` ↔ `KUDUZ`, `Felocell Cvr (Kedi Karma)` ↔ `KEDİ KARMA 1`) ve eşleşme tekse. Eşleşen aşıya `Seri` ve not `Ürün: …; SKT: gg.aa.yyyy` eklenir (S.K.T dolu ve okunabiliyorsa). Rapordaki fiyat/toplam aktarılmaz (ücret geçmişi değildir, bölüm 13.4). `Doğrudan Satış` satırları (hastaya yapılmamış satış) atlanır.

**Ürün Listesi raporu:** tür başlığı (yalnız ilk hücre dolu, ardından boş satır) → `Kategori` ve `UrunTuru` (`Aşı` → Aşı, `İlaç` → İlaç, `Hizmet` ve `Laboratuvar` → Hizmet, diğerleri → Diğer); alt grup/üretici başlığı (ardından boş satır yok) ve `Barkod-2` → `Aciklama` (`Grup: …; Barkod 2: …`); `Ürün` → `Ad`, `Barkod-1` → `Barkod`, `Satış Fiyatı` (`₺1.250,50`) → `SatisFiyati`, `Satış KDV` → `KdvOrani`, `Alış Fiyatı` → `AlisFiyati` (`₺0,00` boş sayılır). `Alış KDV`, alış fiyatı doluysa ve satış KDV'sinden farklıysa `Aciklama`'ya eklenir (`Alış KDV: %10`). Pasif ürün (`[-]`) aktarılmaz.

### 13.3 Aşı serisi ve katalog eşlemesi

Aşı serisi anahtarı (tek yer `ImportValueResolver.VaccineSeriesKey`): katlanmış addan baştaki/sondaki `yıllık`, sondaki doz numarası ve `N aylık`, baştaki `kedi`/`köpek` atılır (`YILLIK KEDİ KARMA` = `KEDİ KARMA 2` = `karma`; `İÇ PARAZİT 2 AYLIK` = `icparazit`). Değer çözücü (bölüm 5) aşı adında katalog/takma ad eşleşmesi bulamazsa aynı anahtarla bir kez daha dener; bu kural her profilde geçerlidir. Eşleşmeyen paketler (`İÇ+DIŞ PARAZİT`, `MANTAR`, ticari parazit ürünleri…) bölüm 5'teki değer eşlemesiyle kullanıcı tarafından eşlenir veya atlanır.

### 13.4 Belirsiz hasta seçimi (2026-11-15)

Dönüştürücü bir kaydı (aşı, klinik geçmiş, randevu) tek hastaya bağlayamazsa (`HayvanNo = Belirsiz: <a> / <b>`, bölüm 13.2) kullanıcıya sorulur. Gerçek yedekte birleştirme ve kurallardan sonra 18 grup kalır; bunların içinde dolu muayeneler de vardır.

**Önizleme (§7.6), geriye uyumlu ekleme:**
- `unmappedValues` içinde `kind = "pet"`, `source = "Belirsiz: a / b"`, `rowCount` (gruptaki satır sayısı), `blocking = true`. Seçilmeden aktarma başlamaz; `blockers` içinde `Imports.AmbiguousPet`.
- Yeni alan `petCandidates[]`: gruplardaki adaylar `{ petNo, rowNumber, name, ownerName, species, breed, color, gender, birthDate, status, registeredOn }`. Değerler hazırlık satırındaki gibidir; `registeredOn` E-vet kayıt tarihidir (`gg.aa.yyyy`). Grup yoksa liste boştur ve hasta satırları okunmaz.
- Yeni alan `petRows[]` (2026-11-16): grubun kayıtları, grup başına tarih sırasıyla en çok 5 satır (kalanı `rowCount`'tan anlaşılır) `{ reference, table, rowNumber, date, title, summary }`. `reference` grubun `source` değeri; `table` `vaccinations` | `clinicalRecords` | `appointments`; `date` `yyyy-aa-gg` (hazırlık satırındaki gibi); `title` aşıda aşı adı, klinik geçmiş ve randevuda kayıt türü / randevu türü; `summary` klinik geçmişte tanı, şikâyet, tedavi ya da notun, randevuda nedenin ilk 6 kelimesi (fazlası `…`), aşıda boş. Kullanıcı "hangisine ait?" sorusunu bu bilgiyle yanıtlar.

**Seçim (`PUT .../mapping`), geriye uyumlu ekleme:**
- Gövde alanı: `petChoices: [{ "reference": "Belirsiz: a / b", "petNo": "a" | null, "merge": false }]`.
  - `petNo`: gruptaki satırların bağlanacağı aday.
  - `null`: grubun satırları **atlanır** (`Imports.AmbiguousPetSkipped`, bilgi; hata sayılmaz).
  - `merge = true`: adaylar **tek hastadır**. Öbür adayın hasta satırı aktarılmaz (`Imports.PetMergedByChoice`, bilgi); o adaya doğrudan bağlı aşı ve kayıtlar da seçilen hastaya gider.
- Seçimler partide saklanır (eşleme belgesi `PetChoices`) ve yeniden doğrulamada uygulanır.
- Doğrulama: `reference` belirsiz grup biçiminde olmalı, `petNo` gruptaki adaylardan biri, `merge` için `petNo` zorunlu, her grup bir kez. Aksi `400 Imports.PetChoiceInvalid`.
- Kural tek yerde: `ImportValidationEngine.ResolvePetLink`.

### 13.5 Bilinen sınırlar

- Yedekte hesap hareketi yok; bakiye müşteri listesindeki `Bakiye` sütunundan gelir (ADR-048 T3). Rapor > Bakiyesi Olan Müşteriler yalnız karşılaştırma içindir, yüklenmez.
- Hasta yaş grubu aktarılmaz (doğum tarihinden türer); müşterinin "sahiplenmek ister" işareti ve görevin `Bölüm` alanı aktarılmaz. Ücret ve ödeme geçmişi yedekte yoktur (yalnız müşterinin net bakiyesi); Aşı Bilgisi raporundaki aşı fiyatı tek başına ücret geçmişi sayılmadığı için aktarılmaz.
- Seri numarası yalnız Aşı Bilgisi raporundaki aşılar için gelir (rapor ticari aşıları içerir; parazit ilaçlarını içermez).

## 14) Güncelleme aktarması: aynı programdan ikinci yedek (ADR-051, 2026-11-17; geriye uyumlu ekleme)

Klinik eski programdan bir yedekle geçer, birkaç gün daha eski programda çalışır ve yeni bir tam yedek yükler. İkinci yedek mükerrer kayıt üretmez; yalnız yenisi gelir.

### 14.1 Kaynak kimliği

- Uygulanan aktarmada **oluşan ya da eşleşen** müşteri ve hasta, dosyadaki kaynak numarasıyla (`MusteriNo`, `HayvanNo`) kalıcı eşleme tablosuna (`ImportSourceLinks`) bağlanır. Anahtar: kiracı + partinin kliniği + kaynak program (`sourceProfile`) + kayıt türü (`Client` | `Pet`) + kaynak numarası. Satır verisinin geri alma süresi dolunca silinmesi (bölüm 10.1) bağı silmez.
- Yalnız program profillerinde (`EVet`, `Kolayvet`) yazılır ve okunur; `Generic` şablonda kaynak numarası kalıcı kimlik sayılmaz. E-vet'te tekrar eden protokol no (`no#satır`, bölüm 13.2) için bağ yazılmaz.
- Eşleşme sırası: **önce kaynak kimliği**, bulunamazsa bugünkü kural (müşteri ad + telefon / ad + e-posta; hasta sahip + ad + tür). Kaynak kimliğiyle eşleşen kayıt adı, telefonu ya da sahibi değişmiş olsa da eşleşir; mevcut bilgiler değişmez. Bağın kaydı Vetinity'de yoksa (geri alınmış, silinmiş) bağ yok sayılır ve uygulamada yenilenir.
- `onDuplicateClient` seçeneği kaynak kimliğiyle eşleşmeye de uygulanır (`Match` varsayılan).
- Satır kodu: **`Imports.MatchedBySourceId`** (bilgi; `Imports.MatchedExisting` yerine): "Önceki aktarmadaki kayıtla (kaynak no) eşleşti; yeni kayıt oluşmayacak." Eylem `Match`, `targetId` eşleşen kayıt.
- Uygulama anında yeniden çözüm: oluşturulacak müşteri ve hasta önce kaynak kimliğiyle, sonra bugünkü kuralla yeniden aranır (`Imports.MatchedAtCommit`).
- Klinik kayıt, aşı ve randevu için yedekte kalıcı numara yoktur; içerik anahtarı kullanılır (14.2).
- Geriye dönük doldurma: migration `AddImportSourceLinks`, satır verisi temizlenmemiş partilerin `Created`/`Matched`/`Kept` müşteri ve hasta satırlarından bağ yazar.

### 14.2 Klinik kayıt mükerrer anahtarı

- Anahtar (değişmedi, bölüm 12.3): hasta + gün + içerik (içerik alanları, hekim, kilo, ateş; katlanmış). Kayıt türü bilerek anahtarda yoktur: aynı gün aynı içerikli türsüz ve türlü satır tek kayıttır (mevcut kural ve testi korunur).
- Önizleme: daha önce içe aktarılmış kayıt `Imports.ClinicalRecordImportedBefore` ile atlanır (değişmedi; artık kaynak kimliğiyle eşleşen hastalarda da çalışır). Sayısı `notImportedReasons` ve `overlap` içinde görünür.
- Uygulama: eşleşen hastada aynı anahtarlı kayıt uygulama anında da aranır; varsa satır `Skipped` + `Imports.ClinicalRecordImportedBefore` (aşıdaki `DuplicateVaccination` ile aynı desen).

### 14.3 Bakiye farkı

- Eşleşen müşteride (kaynak kimliği ya da bugünkü kural) `AcikBakiye` eşlenmişse dosyadaki bakiye (boş = 0) Vetinity'deki **net bakiye** ile karşılaştırılır. Net bakiye partinin kliniğinde: kalan ücret (ücret − tahsis) − bağlanmamış TRY ödeme − açık müşteri alacağı. Artı borç, eksi alacaktır (dosyadaki işaretle aynı).
- Fark varsa satır kodu **`Imports.BalanceDifference`** (uyarı): "Dosyadaki bakiye Vetinity'dekinden farklı; uygularken farkı devir olarak açabilir ya da atlayabilirsiniz." Fark yoksa kod yazılmaz. `Imports.BalanceNotAppliedToExisting` artık yalnız dosya içi mükerrer müşteri satırında çıkar.
- Önizleme yeni alan `balanceDifferences`:

```json
"balanceDifferences": {
  "count": 12,
  "totalIncrease": 4350.00,
  "totalDecrease": 820.50,
  "items": [ { "rowNumber": 41, "clientId": "guid", "clientName": "Ayşe Yılmaz", "currentBalance": 1200.00, "fileBalance": 1450.00, "difference": 250.00 } ],
  "truncated": false
}
```
  `items` en çok 200 öğe, `difference` azalan mutlak değere göre; `truncated` kesildiyse `true`. Fark yoksa `count = 0`, `items = []`. Satır verisi temizlenmiş partide boş.
- Commit gövdesine isteğe bağlı alan **`balanceDifferences`**: `"Skip"` (varsayılan) | `"Apply"`. İzinli küme dışı `400 Validation.FluentValidation`. Seçim parti seçeneklerinde saklanır; tekrar çağrı (aynı `validationId`) seçimi değiştirmez.
- `Apply`: her farklı müşteri için önizlemedeki fark tutarı açılır: fark artıysa devir ücreti (`Devir bakiyesi farkı (eski program[, gg.aa.yyyy])`), eksiyse devir alacağı. Yalıtım devir bakiyesiyle aynıdır (bölüm 12.7: ciro, gün sonu, kasa, e-belge dışı; `isImported = true`). Satır durumu `Matched` kalır.
- Audit `ImportBatch.Commit` payload'ına `balanceDifferences` eklenir.

### 14.4 Güncelleme özeti (önizleme)

Önizleme yeni alan `overlap`:

```json
"overlap": {
  "isUpdate": true,
  "matchedBySourceId": 4310,
  "tables": [
    { "table": "customers", "willCreate": 12, "alreadyExists": 4365 },
    { "table": "clinicalRecords", "willCreate": 140, "alreadyExists": 17233 }
  ]
}
```
- `alreadyExists`: `Match` eylemli satırlar + daha önce aktarıldığı için atlanacak satırlar (ilk atlama nedeni `DuplicateVaccination`, `ClinicalRecordImportedBefore`, `DuplicateAccountEntry` ya da `DuplicateAppointment`). `willCreate` tablo sayacıyla aynıdır.
- `isUpdate`: `alreadyExists` toplamı > 0 ve (`willCreate` + `alreadyExists`) toplamının en az yarısı. Ekran `true` iken en üstte "Bu dosya önceki aktarmayla büyük ölçüde örtüşüyor: X yeni müşteri, Y yeni hasta, Z yeni aşı… gelecek; geri kalanı zaten var" özetini gösterir.
- `matchedBySourceId`: `Imports.MatchedBySourceId` kodlu satır sayısı.
- `tables` yalnız satırı olan tablolar, doğrulama sırasıyla. Satır verisi temizlenmiş partide `isUpdate = false`, `tables = []`.

### 14.5 Geri alma

- Eşleşen kayıt (müşteri, hasta) geri almada **hiçbir zaman silinmez** (değişmedi).
- Partinin eşleşen müşteriye açtığı bakiye farkı hareketi (ücret ya da alacak) geri almada silinir; ücrete tahsis yapılmışsa ya da alacaktan mahsup edilmişse kalır. `rollback-preview` yanıtına `balanceAdjustments: { delete, keep }` eklendi (yalnız sayı).
- Kaynak bağları geri almada silinmez; hedefi silinen bağ sonraki aktarmada yok sayılır (14.1).

## 15) Kolayvet dışa aktarmaları (2026-11-28; geriye uyumlu ekleme)

Kolayvet'te tam yedek yok. Liste ekranlarındaki "Dışa Aktar" ekrandaki tabloyu `.xlsx` olarak verir; yalnız ekrandaki sayfa iner, tümü için sayfanın altındaki satır sayısından "Tümünü listele" seçilmelidir. Dosyalar gerçek bir Kolayvet hesabında (Standart paket) incelendi; kişisel veri depoya girmedi. `sourceProfile = Kolayvet` iken sunucu dosyaları **yükleme anında** kanonik tablolara çevirir; sonraki adımlar (doğrulama, uygulama, geri alma, güncelleme aktarması) bölüm 1–14 kurallarıyla aynen işler. Dönüştürücü tek yer: `Imports/Reading/Kolayvet` (`KolayvetExportConverter`, `KolayvetCells`, `KolayvetNotes`). Kolayvet aktarmasında ürün, muayene, satış ve tahsilat yoktur (ilk müşterinin hesabında kayıt yoktu; ayrı iş).

### 15.1 Girdi

Tek alan: `kolayvetFiles` (tekrarlanır, en çok 4, her biri `.xlsx`). Başka dosya alanıyla ya da başka profille gelirse `400 Imports.UnsupportedFile`. Dosya türü **dosya adından değil başlık satırından** tanınır (ilk 5 satırda aranır; 1. satır birleştirilmiş sayfa başlığıdır, örn. `Müşteri Listesi | Kolayvet`).

| Kolayvet menüsü | Tanıyan başlıklar | Zorunlu | Kullanım |
|---|---|---|---|
| Müşteriler > Müşteri Listesi > Entegrasyonlar > Dışa Aktar | `Müşteri NO`, `Müşteri Adı`, `Cep Telefonu` | Önerilir | Müşteriler |
| Hastalar > Hasta Listesi > Hızlı İşlemler > Dışa Aktar | `Müşteri NO`, `Hasta NO`, `Hasta Adı`, `Türü` | Önerilir | Hastalar (sahibe müşteri numarasıyla) |
| Aşı Takvimi > Tüm Aşılar > Hızlı İşlemler > Dışa Aktar | `Hasta NO`, `Aşı`, `Aşı Tarihi`, `Yapılma durumu` | Hayır | Aşı geçmişi, sonraki aşı tarihi, aşı randevusu |
| Raporlar > Hasta Raporları > Hasta Listesi (Detaylı) > Dışa Aktar > Excel Dosyası | `Müşteri Bilgileri`, `Hasta Bilgileri`, `Ek Bilgiler` | Hayır | Doğum tarihi, mikroçip, kayıt tarihi. Hasta Listesi olmadan `400` (rapor hasta numarası taşımaz) |

Tanınmayan dosya `400 Imports.UnsupportedFile` ("<dosya adı> Kolayvet dışa aktarması olarak tanınmadı"); aynı türden iki dosya `400`. İçerik özeti: `kolayvet=<sha256>` parçaları özetlerine göre sıralanıp `;` ile birleştirilir (yükleme sırası özeti değiştirmez).

### 15.2 Dönüştürme

**Müşteri:** `Müşteri NO` → `MusteriNo`; `Müşteri Adı` → `AdSoyad`; `Cep Telefonu` → `Telefon` (hücrede numara iki kez bitişik ve düğme metni var: ilk Türkiye cep numarası alınır); `Kalan bakiye` → `AcikBakiye` (2 ondalık, 0 boş; artı devir borcu, eksi devir alacağı — işaret gerçek dosyada sıfır olmayan bakiye görülmediği için doğrulanmadı); `TC Kimlik No` → `KimlikNo`. E-posta, adres ve notlar dışa aktarmada yoktur.

**Hasta:** `Hasta NO` → `HayvanNo`, `Müşteri NO` → `MusteriNo`, `Müşteri Adı` → `SahipAdSoyad`, `Hasta Adı`, `Türü` → `Tur`, `Irkı` → `Irk`, `Cinsiyet`, `Mikroçip` (gerçek dosyada hep boş). Detaylı rapor yüklendiyse satırı şöyle bağlanır: "Müşteri Bilgileri"nden ad ve `Tel:` → müşteri numarası (aynı adlı birden çok müşteride telefonla ayrılır; müşteri dosyası yoksa hasta listesindeki sahip adı), "Hasta Bilgileri"nin ilk parçası (`AD⏎Tür / Irk  Cinsiyet`) → o müşterideki ad + tür → tek hasta. Eklenenler: `DogumTarihi` (`Doğum tarihi:`), `Mikrocip` (`Mikroçip No:`, listede boşsa), `Not` satırları `Eski programa kayıt: gg.aa.yyyy` (`Kayıt tarihi:`) ve `Tarbil (eski program): …`. Bağlanamayan ya da birden çok hastaya uyan rapor satırı eklenmez ve notta sayılır. Gerçek dosyada 51 rapor satırının 51'i bağlandı.

**Aşı Takvimi:** tarih `gg Ay yyyy` (Türkçe ay adı) ya da `yyyy-aa-gg`.
- `Yapıldı` → aşı geçmişi: `UygulamaTarihi` = `Yapılma Tarihi` (boşsa `Aşı Tarihi`, notta söylenir), `AsiAdi` = `Aşı`, `Seri` = `Seri No`, hasta `Hasta NO`.
- `Yapılmadı` → E-vet'teki kural (tek yer `ImportVaccineSchedule`): aynı hastanın aynı aşı serisindeki son uygulamasından sonraki en erken kayıt o uygulamanın `SonrakiAsiTarihi`dir (geçmişte kalmışsa da: gecikmiş aşı); seride uygulama yoksa gelecekteki ilk kayıt **saat 10:00'da** aşı randevusu olur (`RandevuTuru = Aşı`, not `Aşı: <ad>; Kolayvet aşı takviminden, saat belirtilmemiş`); geçmişteyse ilk kayıt gecikmiş planlı aşı olur, kalanlar nedeniyle atlanacak satırdır (2026-11-30, bölüm 15.4). Seçim doz numarasına bakar; sonraki tarih geçmişte kaldıysa gelecekteki ilk kayıt da 10:00 randevusu olur (2026-12-02, bölüm 15.5).
- Aşı serisi anahtarı (`ImportValueResolver.VaccineSeriesKey`) doz numarasını `aşısı` ekinden sonra da atar: `Karma 1 Aşısı` = `Karma 2 Aşısı` = `karma`. Parazit ürünleri (`İç - Dış Parazit`) değer eşlemesinde kullanıcıya sorulur.
- `Lokasyon` müşterinin adresine yazılır (2026-11-30, bölüm 15.4); `Hasta Tür` (hep `null / null`), `Müşteri Telefon`, `TC Kimlik No` kullanılmaz; uygulayan hekim dışa aktarmada yoktur.

**Notlar** (`warnings[]`, kod `Imports.Kolayvet.*`): `PatientReport` (eklenen/eşleşmeyen), `PatientReportMissing` (rapor yok: doğum tarihi ve mikroçip gelmez), `PetsNotInReport` (bilgi: detaylı raporda olmayan hastalar, bölüm 15.5), `VaccineConversion`, `PlannedVaccinesNotNeeded` (bilgi: kuralın bilerek aktarmadığı yapılacak aşılar, nedenleriyle; bölüm 15.5), `VaccinesSkipped` (okunamayan satırlar, nedenleriyle: aşı adı boş, tarih okunamadı, durum tanınmadı), `PossiblyTruncated` (satır sayısı tam 10/20/50/100: "Tümünü listele" seçilmemiş olabilir), `MissingLinks` (hastanın müşterisi müşteri dosyasında, aşının hastası hasta dosyasında yok).

### 15.3 Bilinen sınırlar

- Dışa aktarmada olmayan: müşteri e-posta/adres/notlar, hasta renk/kısırlık/kilo/karne/alerji, uygulayan hekim, aşı dışı randevular, muayeneler (ayrı iş), ürünler, satış ve tahsilatlar, belgeler. Tam veri için klinik Kolayvet desteğinden döküm ister; dosya görülünce ayrı dönüştürücü.
- Detaylı rapor tüm hastaları listelemez: gerçek dosyada 61 hastanın 51'i vardı ve 51'inin de Tarbil durumu `Kayıtlı`ydı; eksik 10 hastanın hepsinin aşı kaydı vardı, çoğu bu yıl aşılanmıştı (aktif). Rapor büyük ihtimalle yalnız Tarbil'e kayıtlı hastaları listeliyor; eksik olmak vefat ya da pasif demek değildir. Kalanlar doğum tarihi ve mikroçipsiz, aktif gelir (bölüm 15.5). Kolayvet hasta durumunu dışa aktarmaz.
- Bakiye işareti (artı = borç) gerçek dosyada doğrulanamadı: bakiyelerin hepsi sıfırdı.

### 15.4 Denetim düzeltmeleri (2026-11-30; gerçek dosyayla karşılaştırma, geriye uyumlu)

Kural yerleri değişmedi: aşı takvimi `ImportVaccineSchedule` (E-vet ve Kolayvet ortak), mükerrer ve not kuralı `ImportValidationEngine` (bütün profiller).

- **Hiçbir satır sessizce düşmez.** Dönüştürücü aşı tablosuna iki yeni kanonik alan yazar; ikisi de yalnız dönüştürücülerindir (`ImportCanonicalField.ConverterOnly`: şablonda yok, genel yüklemede başlıktan önerilmez):
  - `Durum`: boş = yapılmış aşı; `Planlı` = yapılmamış aşı, tarihi `SonrakiAsiTarihi`, `UygulamaTarihi` boş. Geçmişteyse doğrulama `Imports.ScheduledVaccinationOverdue` (bilgi) yazar ve uygulama `Scheduled` aşı oluşturur (geçmiş vadeli: gecikmiş planlı aşı). Kiracıda aynı aşı plan günü ya da sonra yapılmış veya aynı güne planlıysa `Imports.PlannedVaccineCovered` ile atlanır.
  - `AktarilmamaNedeni`: dönüştürücünün aktarmadığı satırın nedeni. Doğrulama satırı `Imports.SourceRowNotTransferred` (mesaj = neden) ile atlar; satır §7.7 listesinde, §7.6 `notImportedReasons` içinde ve §7.8 `rows=skipped` dosyasında görünür.
- **Yapılmamış aşılar** (`ImportVaccineSchedule`, seri anahtarı §13.3): seride uygulama varsa son uygulamadan sonraki en erken kayıt sonraki aşı tarihidir (değişmedi). Seride uygulama yoksa **tarihi geçmiş ilk kayıt gecikmiş planlı aşı**, gelecekteki ilk kayıt randevu olur (önceden geçmiş kayıt aktarılmıyordu). Kalanlar nedeniyle satır olur: "plan karşılanmış" (seride bu tarihte ya da sonra uygulama var), "sonraki plan" (sonraki tarih daha erken kayıttan alındı), "fazla plan" (gecikmiş aşı ya da randevu daha erken kayıttan). Aşı adı boş, tarihi okunamayan ve durumu tanınmayan satırlar da nedeniyle gelir. Not `Imports.Kolayvet.VaccinesSkipped` satır incelemesine bağlanır (`target = rows`, `reason = Imports.SourceRowNotTransferred`); `VaccineConversion` notu gecikmiş planlı aşı sayısını ayrıca verir. **2026-12-02 ile değişti:** seçim doz numarasına bakar, bilerek atlanan planlar ayrı bilgi notunda (bölüm 15.5).
- **Aynı gün iki doz:** mükerrer anahtarına doz numarası girer (§6.1). Serinin sonraki tarihi aynı günün en büyük dozuna, doz da aynıysa dosyada ilk gelen satıra yazılır (atlanan tekrarla kaybolmaz).
- **Aynı güne düşen gelecek planlar** (aynı hasta) tek randevuda birleşir: not `Aşı: Kuduz Aşısı, Karma 1 Aşısı; …`.
- **Özgün aşı adı:** dosyadaki ad katalog adından farklıysa aşı notunun başına `Eski programdaki ad: Lösemi 2 Aşısı` yazılır (bütün profiller).
- **Lokasyon:** Aşı Takvimi `Lokasyon` (müşterinin il - ilçesi; `null` parçalar atılır) müşteri `Adres` alanına yazılır; müşteriye Hasta NO → Hasta Listesi Müşteri NO ile bağlanır, birden çok değerde en sık geçen.
- **Telefon:** cep olmayan numara (sabit hat, yurt dışı) telefon alanına girmez, müşteri notuna `Dosyadaki telefon: … (cep numarası değil, telefon alanına alınmadı)` yazılır (bütün profiller); Kolayvet hücresinde iki kez bitişik yazılmış numara bir kez alınır.
- **Mükerrer kart bakiyesi:** dosyada aynı ad + telefonlu ikinci kartın bakiyesi yeni oluşacak ilk kartın bakiyesine eklenir (`Imports.BalanceMergedFromDuplicate`, iki satıra tutarıyla). İlk kart mevcut müşteriyle eşleştiyse eklenmez (`BalanceNotAppliedToExisting`, değişmedi).
- **Türü bilinmeyen hasta:** türe göre farklı tanıma giden aşı adı (`Karma`) tür tahmin ettirmez, `Imports.VaccineUnmapped` ile kullanıcıya sorulur; adında tür geçen ad (`Kedi Karma`) o türle çözülür (`ImportValueResolver.ResolveVaccineForUnknownSpecies`).
- **Çok ileri sonraki tarih:** `Vaccinations.DueTooFarInFuture` artık uyarıdır; sonraki tarih alınmaz, yapılmış aşı gelir.
- **Deneme kiracısı sınırı kalktı** (kullanıcı kararı 2026-11-30): deneme ve ücretli kiracıda yalnız aynı teknik tavan (§4.1); `Trial.ImportLimitExceeded` kodu yok.
- **Aktarma sonu gecikmiş aşılar:** §7.16.
- **Devir toplamı (önizleme, §7.6, geriye uyumlu ekleme):** `openingBalances { debtCount, debtTotal, creditCount, creditTotal }`: yeni oluşacak (`Create`) müşterilere açılacak devir borcu (artı bakiye) ve devir alacağı (eksi bakiye) sayısı ve toplamı; mükerrer kartın bakiyesi ilk karta eklenmiş hâliyle. Eşleşen müşterinin farkı ayrıca `balanceDifferences`. Devir yoksa hepsi `0`.
- **Tür `Kemirgen`** (Kolayvet'in sabit tür listesi) yerleşik eş anlamla Küçük Kemirgen'e gider.
- **Detaylı rapor hasta adı** satır sonuna kadar alınır; adın içindeki `/` adı kesmez. Aynı ad + telefonlu birden çok müşteri kartında satır, kartların o ad + türdeki **tek** hastasına bağlanır.
- **Cinsiyet `Bilinmiyor`** (Kolayvet'in seçeneği) boş sayılır: uyarı ve not üretmez (bütün profiller).
- **Geçersiz kimlik / vergi no** fatura bilgisine girmez, müşteri notuna `Dosyadaki kimlik no: … (geçersiz, fatura bilgisine alınmadı)` yazılır (bütün profiller).
- **Özgün ırk adı:** katalog ırkına başka adla inen yazım (`Sarman`, `Tekir` → Ev Kedisi (Kısa Tüylü)) hasta notuna `Dosyadaki ırk: …` olarak yazılır; katalog adında geçen yazım not üretmez (bütün profiller).
- **Doğrulama işi geçici hatada bir kez yeniden dener** (K-35): SQL komut zaman aşımı ya da kilitlenme (`ImportValidationProcessor.IsTransient`) partiyi hemen `ValidationFailed` yapmaz; iş baştan bir kez daha çalışır (satır sonuçları her turda sıfırlanır), ikinci hatada `ValidationFailed`.

### 15.5 Aşı dozları ve detaylı rapor notu (2026-12-02; gerçek dosyayla karşılaştırma, geriye uyumlu)

Gerçek pilot dosyasında 22 yapılmamış aşı satırı "aktarılmayacak" görünüyordu; seri anahtarı doz numarasını attığı için (`Lösemi 1` = `Lösemi 2`) kural seride tek plan tutuyordu. Kural yeri değişmedi: `ImportVaccineSchedule` (E-vet ve Kolayvet ortak). API alanı ve satır kodu eklenmedi; yalnız seçim, satır nedeni metinleri ve Kolayvet notları değişti.

**Seride uygulama yoksa** planlar seri + doz numarasıyla gruplanır (`ImportValueResolver.VaccineDoseNumber`; numarasız ad 1. doz sayılır):
- En küçük doz grubunda değişmedi: tarihi geçmiş ilk kayıt gecikmiş planlı aşı, gelecekteki ilk kayıt randevu.
- Sonraki dozların (2., 3.) **gelecekteki ilk kaydı** da randevu olur (Kolayvet'te 10:00, E-vet'te görevin saati). Önceden 1. dozun planı varken kayboluyordu (gerçek dosyada 2 kayıt).
- Sonraki dozun **tarihi geçmiş** kaydı aktarılmaz: önceki doz yapılmamışken 2. dozu gecikmiş göstermek yanlış hatırlatma üretir. Satır nedeni: "Serinin önceki dozu henüz yapılmamış; önceki doz yapılınca bu doz planlanır (1. doz yapılınca 2. doz gibi). Tarihi geçmiş bu plan ayrıca aktarılmadı." (gerçek dosyada 12 kayıt).
- Grubun kalan kayıtları önceki gibi "fazla plan".

**Seride uygulama varsa** son uygulamadan sonraki kayıtlardan biri o uygulamanın `SonrakiAsiTarihi` olur; seçim sırası:
1. **Sıradaki doz:** son uygulamanın doz numarası `n` ise `n + 1` numaralı en erken kayıt (`Karma 1` yapılmış, açık `Karma 1` ve `Karma 2` planı → `Karma 2`).
2. **Eski uygulamadan kalan plan atlanır:** en erken kayıt, daha eski bir uygulamanın kendi sonraki tarihiyse (eski uygulama + `d` gün) ve son uygulama + `d` gün tarihli kayıt da varsa o tutulur (±1 gün, artık yıl). Gerçek dosyada aynı aşı iki kez yapılmış, iki uygulamanın 365 gün sonrası açık kalmıştı; önceki kural eskisini tutuyor, hatırlatma 5 ay erken çıkıyordu. Satır nedeni: "Aynı aşının daha eski bir uygulamasından kalan plan; sonraki tarih son uygulamanın planından alındı, bu plan aktarılmadı."
   - Tekrar zinciri istisnası: en erken kayıt son uygulamadan, son uygulamanın eski uygulamadan uzaklığı kadar sonraysa (±3 gün: ayla kurulan tekrar gün olarak değişir, 3 ay 89–92 gün; parazit gibi düzenli tekrar) eski plan sayılmaz. Gerçek E-vet yedeğinde 3 ayda bir yapılan Nexgard bu istisnayla doğru kalır (2026-12-02).
3. Diğer durumlarda **en erken kayıt** (değişmedi; önceden oluşturulmuş parazit tekrarları için doğru olan bu).
- **Geçmişte kalan sonraki tarih + gelecek plan (2026-12-02, Kolayvet karşılaştırması):** seçilen kayıt geçmişteyse (gecikmiş aşı) ve son uygulamadan sonra gelecekte kayıt da varsa, gelecekteki **ilk** kayıt ayrıca randevu olur (Kolayvet'te 10:00, E-vet'te görevin saati; seride uygulama yokken gelecek kaydın randevu olmasıyla aynı). Önceden bu kayıt "sonraki plan" diye atlanıyordu; yapılmamış tekrar zincirinde (gerçek dosyada 2 ayda bir parazit, son uygulama 24.02, planlar 24.04 … 24.12) ileride hatırlatma kalmıyordu. Aradaki geçmiş planlar "sonraki plan" olarak atlanmaya devam eder; sonraki tarih gelecekteyse değişiklik yok. Randevu, randevu kurallarından geçer (`Imports.DuplicateAppointment`, bölüm 15.4).
- Seçilmeyen kayıtlar: son uygulamadan önce ya da aynı gün → "plan karşılanmış" (değişmedi); sonra → "sonraki plan", metni "Aynı aşının sonraki tarihi başka bir yapılacak kayıttan alındı; bu plan aktarılmadı." (sıradaki doz daha geç olabileceği için "daha erken" ibaresi kalktı).

**Doğrulama ve uygulama** değişmedi: gelecek 2. doz randevusu randevu kurallarından geçer (aynı hasta + aynı an dosyada ya da kiracıda varsa `Imports.DuplicateAppointment`, güncelleme aktarmasında ikinci kez açılmaz); gecikmiş planlı aşı `Imports.PlannedVaccineCovered` ve dosya içi mükerrer kuralını korur (bölüm 15.4).

**Kolayvet notları:**
- `Imports.Kolayvet.PlannedVaccinesNotNeeded` (yeni, **bilgi**): kuralın bilerek aktarmadığı yapılacak aşılar (yukarıdaki nedenler; geçmiş tekrarlar, karşılanmış planlar, önceki dozu yapılmamış geçmiş dozlar). Satırlar önceki gibi aşı tablosunda nedeniyle `Imports.SourceRowNotTransferred` ile atlanır; "Bilerek atlanacak" listesinde ve §7.8 `rows=skipped` indirmesinde görünür (veri gizlenmez). Not `target = rows`, `reason = Imports.SourceRowNotTransferred`. Kullanıcıya iş bırakmaz.
- `Imports.Kolayvet.VaccinesSkipped` (aktarılmayacak): artık yalnız okunamayan satırlar (aşı adı boş, tarih okunamadı, yapılma durumu tanınmadı).
- `Imports.Kolayvet.PetsNotInReport` dikkatten **bilgiye** indi: "Hasta Listesi: N hastanın doğum tarihi ve mikroçipi Hasta Listesi (Detaylı) raporu içinde yoktu (raporda yalnız Tarbil'e kayıtlı hastalar var); hastalar aktarılır." Parantez, bağlanan rapor satırlarının hepsinde Tarbil durumu `Kayıtlı` ise yazılır. "Vefat ya da pasif olabilir" yorumu ve "Kolayvet'le karşılaştırın, vefat olarak işaretleyin" yönlendirmesi kalktı. Hasta notu: `Doğum tarihi ve mikroçip Kolayvet'in detaylı hasta raporunda yoktu`.

**E-vet:** aynı kural uygulanır. E-vet notları değişmedi (`Imports.EVet.TasksSkipped` atlanan yapılacak aşıları nedenleriyle saymaya devam eder); yalnız seçim ve satır nedeni metinleri ortak.
