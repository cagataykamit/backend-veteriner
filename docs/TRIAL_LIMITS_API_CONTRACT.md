# Deneme (trial) kısıtları API sözleşmesi — TRIAL-004, TRIAL-006

Backend tek doğruluk kaynağıdır. Kaynak karar: ADR-001 madde 5 (trial hesabı günlük kullanımın büyük bölümünü deneyimler; gerçek dış sistem işlemleri kısıtlanır), backlog `TRIAL-004` (kısıtlar kullanıcıya açık gösterilir), ürün kararı (kullanıcı, 2026-10-24, "Standart" seviye). İlgili: `IMPORT_API_CONTRACT.md` §4.1, `REGISTERS_API_CONTRACT.md`, `DAILY_TRANSACTIONS_REPORT_API_CONTRACT.md`, `OUTSTANDING_BALANCE_REPORT_API_CONTRACT.md`, `BACKEND-CONTRACT-STANDARD.md` §27A.4 (rapor export tavanı), `AUTH_TENANT_CONTRACT.md` (abonelik durumu). Hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** Sözleşme (uygulandı). **Migration yok**, yeni izin yok, yeni uç yok (TRIAL-006 dahil); mevcut uçların deneme kiracısındaki davranışı değişir. Frontend bu belgeye göre sınır mesajlarını gösterir ve abonelik çağrısına yönlendirir.

---

## 1) Kararlar (kullanıcı, 2026-10-24)

| # | Karar |
|---|---|
| K1 | Kısıtlar yalnız **deneme** kiracısında geçerlidir. Deneme = abonelik kaydının saklanan durumu `Trialing`. Süresi bitmiş deneme (etkin durum `ReadOnly`, yazma zaten kapalı) da ücretli değildir; okuma/dışa aktarma kısıtı sürer. Kısıt **abonelikle kalkar** (`ActivatePaidPlan` → `Active`). Abonelik kaydı olmayan kiracı güvenli taraf olarak kısıtlı sayılır. |
| K2 | **Hatırlatma e-postası:** kiracı başına **UTC gün** içinde en fazla **20** e-posta kuyruğa alınır. Fazlası gönderilmez; dispatch log'a `Skipped` + neden `TrialDailyLimit` yazılır. |
| K3 | **Rapor dışa aktarımı (CSV/XLSX/PDF):** eşleşen satır **> 1.000** ise `422 Trial.ExportLimitExceeded` (PDF REPORT-007 ile eklendi, aynı kural; `REPORT_PDF_EXPORT_API_CONTRACT.md`). Ücretli kiracıda tavan `ReportsSharedLimits.MaxExportRows` (50.000) ve modülün kendi `*.ExportTooManyRows` kodu değişmeden kalır. |
| K4 | **İçe aktarma: deneme sınırı yok (kullanıcı kararı 2026-11-30; önceki 500 satır sınırı ve `Trial.ImportLimitExceeded` kalktı).** "Klinik deneme aşamasında böyle bir sorun yaşarsa kullanmaz." Deneme ve ücretli kiracıda yalnız aynı teknik tavan geçerlidir: `Imports:Limits` (dosya 10 MB, tablo başına 50.000, parti 100.000 satır; `Imports.TooManyRows` 400) ve arka plan işlerinin zaman aşımı. Kullanım kotası (K7) içe aktarmayı sınırlamaz (aşağıda). |
| K5 | HBS/e-belge ve ödeme sağlayıcı entegrasyonları üründe yok; kısıt gerekmez. SMS yok. |
| K6 | Kısıt kullanıcıya **açık** gösterilir: `code` `Trial.` önekli, `detail` "Deneme sürümünde … sınırı; abonelikle kalkar" biçiminde. |
| K7 | **Kullanım kotası (TRIAL-006, 2026-11-01; değerler P1 tamamlama turunda ajan önerisi, TRIAL-004 ile tutarlı):** deneme kiracısında toplam **müşteri 1.000**, **hasta 2.000**, silinmemiş **dosya depolama 500 MB**. Aşımda yeni kayıt/dosya `422` (`Trial.ClientQuotaExceeded`, `Trial.PetQuotaExceeded`, `Trial.StorageQuotaExceeded`); mevcut kayıtlar okunur ve düzenlenir, muayene/geliş/ödeme gibi günlük işler **sınırlanmaz**. Kullanıcı sayısı zaten plan koltuğuyla sınırlı (denemede seçilen paket; katalogla aynı: `Basic` = 3, `Pro` = 5, `Premium` = 15; `Subscriptions.UserLimitExceeded`). Aktif klinik sayısı da seçilen pakete göredir (**2026-11-08 kullanıcı kararı, ADR-035**; eski "denemede şube sayısı sınırlanmaz" istisnası kalktı): Temel ve Profesyonel denemede ikinci aktif klinik açılamaz (`403 Subscriptions.FeatureNotInPlan`), Kurumsal denemede açılır; çok şubeli değerlendirme Kurumsal denemesi ya da TRIAL-005 demo kanalıyla yapılır. Kararın öncesinden denemede iki kliniği olan kiracının klinikleri silinmez, yenisi açılamaz; ücretliye geçişte ve denemede paket değişiminde sığma kuralı uygulanır (`PLAN_FEATURES_API_CONTRACT.md` §4). Gerekçe: amaç kötüye kullanımı (ücretsiz kalıcı veri deposu, toplu kayıt) kesmek; 14 günlük denemede küçük klinik yüzlerce kayıt açar, içe aktarmanın tablo başına 500 satırı iki partiye sığar, tavan günlük deneyimi engellemez. **İçe aktarma kotaya bakmaz (kullanıcı kararı 2026-11-30, ADR-001 eki):** aktarmanın açtığı müşteri ve hasta (`CreateClientCommand`/`CreatePetCommand` `FromImport`, API gövdesinden okunmaz) sayım yapılmadan oluşur; elle açılan yeni kayıt kotada kalır. Kural tek yer `TrialQuotaGuard` (`fromImport`). |

## 2) Tek kaynak (kod)

- Sabitler ve mesajlar: `Application/Tenants/TrialLimits.cs` (`ReminderEmailsPerDay = 20`, `ExportMaxRows = 1_000`, `ReminderDailyLimitSkipReason = "TrialDailyLimit"`, `MaxClients = 1_000`, `MaxPets = 2_000`, `MaxStorageBytes` = 500 MB).
- Kota (TRIAL-006): `ITrialQuotaGuard` / `TrialQuotaGuard` (scoped): `EnsureCanAddClientAsync`, `EnsureCanAddPetAsync`, `EnsureCanStoreAsync(bytes)`; ücretli kiracıda sayım yapılmaz. Çağıranlar: `CreateClientCommandHandler`, `CreatePetCommandHandler` (hızlı kayıt ve içe aktarma birimi bu komutlardan geçer; içe aktarma `fromImport: true` ile kotadan muaftır), `UploadStoredFileCommandHandler`.
- Karar: `ITrialLimitPolicy` / `TrialLimitPolicy` (scoped; kiracı başına istek içinde tek sorgu). `IsTrialAsync(tenantId)`, `GetExportRowLimitAsync(tenantId)` → `ExportRowLimit(MaxRows, IsTrial)`; `ExportRowLimit.Ensure(total, paidErrorCode)` aşım hatasını üretir.
- Uygulama noktaları: rapor export pipeline'ları ve `RegisterReportRunner` (tavanı politikadan alır, okuyucuya `take` olarak da verir), `ReminderProcessorService` (günlük bütçe: o UTC gün `Status != Skipped` log sayısı).
- HTTP eşlemesi: `ResultExtensions.MapStatusCode` — `trial.*` → **422**.

## 3) Etkilenen uçlar ve kodlar

### 3.1 Rapor dışa aktarımı — `Trial.ExportLimitExceeded` (422)

Tüm CSV/XLSX/PDF export uçları (`/export`, `/export-xlsx`, `/export-pdf`); JSON/sayfalı uçlar etkilenmez. PDF ücretli kiracıda ayrıca 5.000 satırla sınırlıdır (`ExportRowLimit.ForFormat`).

| Uç | Ücretli kod (değişmedi, 400) |
|---|---|
| `GET /reports/payments/export`, `/export-xlsx` | `Payments.ReportExportTooManyRows` |
| `GET /reports/appointments/export`, `/export-xlsx` | `Appointments.ReportExportTooManyRows` |
| `GET /reports/examinations/export`, `/export-xlsx` | `Examinations.ReportExportTooManyRows` |
| `GET /reports/vaccinations/export`, `/export-xlsx` | `Vaccinations.ReportExportTooManyRows` |
| `GET /reports/outstanding-balances/export`, `/export-xlsx` | `OutstandingBalances.ReportExportTooManyRows` |
| Defter export uçları (`/reports/registers/*/export`, `/export-xlsx`; muayene, reçete, aşı, ilaç, narkotik, aşı bilgi, HBS) | `Registers.ExportTooManyRows` |
| `GET /reports/daily-transactions/export`, `/export-xlsx` | `Registers.ExportTooManyRows` |

Kural: önce `Count`; deneme kiracısında eşleşen satır **> 1.000** → 422; satırlar belleğe çekilmez, dosya üretilmez. Kasa özeti (`/reports/cash-summary/*`) satır dışa aktarımı değildir, kısıt yoktur.

Yanıt (örnek):

```json
{
  "status": 422,
  "title": "İş kuralı ihlali",
  "detail": "Deneme sürümünde dışa aktarma en fazla 1000 satır sınırı; abonelikle kalkar. Filtreyi daraltın.",
  "type": "https://httpstatuses.io/422",
  "instance": "/api/v1/reports/payments/export",
  "code": "Trial.ExportLimitExceeded",
  "traceId": "...", "correlationId": "...", "timestampUtc": "..."
}
```

### 3.2 İçe aktarma — deneme kısıtı yok (2026-11-30)

`POST /imports/batches` deneme kiracısını sormaz; tavan aşımı her kiracıda `400 Imports.TooManyRows` (IMPORT_API_CONTRACT.md §4.1). `Trial.ImportLimitExceeded` kodu kalktı.

### 3.3 Hatırlatma e-postaları — HTTP hatası yok

Arka plan işleyicisi; API yanıtı yoktur. Görünürlük `GET /reminders/logs` üzerinden: atlanan kayıt `status = Skipped`, `lastError = "TrialDailyLimit"`. Sayaç: kiracının o **UTC gün** oluşturulmuş `Skipped` dışı dispatch log sayısı (kuyruğa alınan + gönderilen + gönderimi başarısız). Randevu ve aşı hatırlatmaları aynı günlük bütçeyi paylaşır; sıra: önce randevu, sonra aşı, her biri vade sırasına göre. Atlanan hatırlatma tekilleştirme anahtarı yazıldığı için **sonraki gün yeniden denenmez** (bilinen davranış, K2).

### 3.4 Kullanım kotası — `Trial.ClientQuotaExceeded` · `Trial.PetQuotaExceeded` · `Trial.StorageQuotaExceeded` (422)

| Uç | Davranış |
|---|---|
| `POST /clients`, `POST /clients/quick-register` | Kiracıda müşteri sayısı (arşivli dahil) **≥ 1.000** → 422 `Trial.ClientQuotaExceeded`; hızlı kayıtta hasta da oluşmaz |
| `POST /pets` (ve hızlı kayıt) | Hasta sayısı **≥ 2.000** → 422 `Trial.PetQuotaExceeded` |
| İçe aktarma işlemesi (`ApplyImportOwnerUnit`) | Kota dolduktan sonraki satırlar satır hatası olur (`code` yukarıdaki); diğer birimler aynı kuralla sürer |
| `POST /files` (görüntü/PDF yükleme) | Silinmemiş dosyaların toplamı + yeni dosyanın bildirilen boyutu **> 500 MB** → 422 `Trial.StorageQuotaExceeded`; dosya yazılmaz |

`detail` örnekleri: `"Deneme sürümünde en fazla 1000 müşteri kaydı sınırı doldu; abonelikle kalkar."`, `"Deneme sürümünde dosya depolama 500 MB sınırı doldu; abonelikle kalkar."`. Sayım kilitsizdir: eşzamanlı iki istek tavanı bir kayıt aşabilir (bilinçli; kötüye kullanım sınırı için yeterli).

## 4) Sınır tablosu

| Kısıt | Deneme | Ücretli | Kod (deneme) | HTTP |
|---|---|---|---|---|
| Hatırlatma e-postası / UTC gün / kiracı | 20 | sınırsız | log `TrialDailyLimit` | — |
| Export satır (CSV/XLSX) | 1.000 | 50.000 | `Trial.ExportLimitExceeded` | 422 |
| Export satır (PDF) | 1.000 | 5.000 | `Trial.ExportLimitExceeded` | 422 |
| İçe aktarma tablo başına satır | 50.000 (deneme sınırı yok, 2026-11-30) | 50.000 (`Imports:Limits`) | `Imports.TooManyRows` (her kiracıda) | 400 |
| Toplam müşteri | 1.000 | sınırsız | `Trial.ClientQuotaExceeded` | 422 |
| Toplam hasta | 2.000 | sınırsız | `Trial.PetQuotaExceeded` | 422 |
| Dosya depolama (silinmemiş) | 500 MB | sınırsız (dosya başına 15 MB her kiracıda) | `Trial.StorageQuotaExceeded` | 422 |
| Kullanıcı | plan koltuğu (Basic 3) | plan koltuğu | `Subscriptions.UserLimitExceeded` | 403 |

## 5) Frontend etkisi

- Export ve içe aktarma hata işleyicilerine `422` + `code` `Trial.*` dalı: `detail` metnini olduğu gibi göster, yanına "Aboneliğe geç" eylemi (abonelik özeti/checkout akışı). Mevcut `*.ExportTooManyRows` / `Imports.TooManyRows` (400) dalları değişmedi.
- Hatırlatma günlükleri ekranında `lastError = "TrialDailyLimit"` için okunur etiket: "Deneme günlük e-posta sınırı (20) doldu".
- Kota kodları (TRIAL-006) aynı `Trial.*` dalına düşer: müşteri/hasta formu, hızlı kayıt ve dosya yükleme `detail` + "Aboneliğe geç" gösterir; ek uç yok.
- Deneme kiracısı olduğu `GET /tenants/subscription/summary` (`status = Trialing`) ile bilinir; isteğe bağlı olarak export/içe aktarma ekranlarında önceden sınır bilgisi gösterilebilir.

## 6) Testler

- Unit: `TrialLimitPolicyTests` (Trialing/expired-trial → kısıtlı; Active → kısıtsız; kayıt yok → kısıtlı; istek içi tek sorgu; `ExportRowLimit.Ensure` kodları), `ExportAppointmentsReportQueryHandlerTests` (1.001 satır: deneme 422 kodu ve mesaj, ücretli geçer), `ImportUploadReaderTests` (deneme satır sınırı yok: 1.200 satır okunur; yalnız teknik tavan `Imports.TooManyRows`), `TrialQuotaGuardTests` (ücretlide sayım yok; 999 → geçer, 1.000 → `Trial.ClientQuotaExceeded`; hasta tavanı; depolamada gelen dosya dahil), `CreateClientCommandHandlerTests` (kota dolu → yazım yok).
- Entegrasyon: `ReportsEndpointTests` (deneme kiracısı 1.001 ödeme → CSV/XLSX 422 + `code` + `detail`; ücretli → 200, 1.001 satır), `ReminderProcessorServiceTests` (21 aday: deneme 20 kuyruk + 1 `Skipped/TrialDailyLimit`, ikinci turda yeni e-posta yok; ücretli 21 kuyruk).
