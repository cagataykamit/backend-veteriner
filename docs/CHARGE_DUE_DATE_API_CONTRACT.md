# Borç vadesi ve vadesi geçen borçlar API sözleşmesi — M7

Backend tek doğruluk kaynağıdır. Kaynak: muhasebe eşik analizi M7 (ürün deposu `roadmap/MUHASEBE-ESIK-ANALIZI-2026-12.md`), backlog FIN-015 (ürün deposu). İlgili: `CHARGES_API_CONTRACT.md`, `CLIENT_BALANCE_API_CONTRACT.md`, `CLIENT_STATEMENT_API_CONTRACT.md`, `OUTSTANDING_BALANCE_REPORT_API_CONTRACT.md`, `AUTOMATED_REMINDERS_API_CONTRACT.md`. Hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** uygulandı, dal `feature/borc-vade`. Migration **`AddChargeDueDate`** (yalnız ekleyici: `Charges.DueDate date NULL` + filtreli indeks). **Yeni izin yok**, paket kapısı yok (her pakette açık). Ücretler Query DB'ye yansıtılmaz; okuma modeli etkilenmez.

---

## 1) Kararlar (ajan, rakip pratiğinden; 2026-12-08)

| # | Karar | Gerekçe |
|---|---|---|
| K1 | Vade **ücret düzeyinde**, isteğe bağlı, yalnız tarih (İstanbul takvim günü). Müşteri düzeyinde varsayılan vade günü yok | Ön muhasebe programlarında vade satış/fatura belgesindedir; klinikte vade büyük ameliyat ve yatış gibi belirli borçlara verilir, her ücrete değil |
| K2 | Vade verilirken **bugün ≤ vade ≤ bugün + 365 gün**. Vadeyi kaldırmak her zaman serbest. Açık tutarı kalmayan ücrete vade verilmez | Geçmiş tarihli vade anında gecikmiş borç üretir; bir yıldan uzun vade taksit planıdır (M9, kapsam dışı) |
| K3 | **Vadesi geçmiş** = vade **<** bugün ve açık tutar > 0. Vade günü gecikme sayılmaz. Gecikme günü = bugün − vade | Vade günü ödeme günüdür |
| K4 | Vade vermek ve değiştirmek `Charges.Create` ister (ücret yazan kişi vadeyi de verir); denetim kaydı tutulur | Rakiplerde satışı yapan vadeyi de girer; tutarı değiştirmediği için düzeltme yetkisi (`Charges.Correct`) istenmez |
| K5 | Borç hatırlatıcısı (`Debt`): **vadeli ücret** vadesi geçince (vadeden sonraki ilk gün) aday olur; **vadesiz ücret** eski kuralla (oluşturmadan N gün sonra). N yalnız vadesiz ücretlere uygulanır | Vade açık bir ödeme sözüdür; söz günü geçince hatırlatma beklenir |
| K6 | İletide vade tarihi yazılır, **tutar yazılmaz** (2026-11-08 kararı sürer) | Asgari veri |
| K7 | Vadesi geçen borçlar listesi **müşteri bazındadır** (tahsilat araması müşteriye yapılır); ayrıntı müşteri kartı ve ekstrededir | Borç raporuyla aynı yapı |

## 2) Ücret alanı

`ChargeDto` → **`dueDate`** (`yyyy-MM-dd` | `null`). Tüm ücret okuma uçlarında (`GET /charges`, `GET /charges/{id}`, oluşturma ve düzeltme yanıtları) döner.

### `POST /api/v1/charges` ve `POST /api/v1/charges/batch`

Gövdeye isteğe bağlı **`dueDate`** (`yyyy-MM-dd`). Toplu istekte tek alandır ve tüm satırlara yazılır. Verilmezse ücret vadesizdir. K2 sınırı dışında `Charges.DueDateInvalid` (400, toplu istekte `"1. satır: …"` ve hiçbir satır kaydedilmez).

### `PUT /api/v1/charges/due-date` — `Charges.Create`

Var olan ücretlere vade verir, değiştirir ya da kaldırır (ameliyat ve yatış ücretleri yazıldıktan sonra anlaşma yapılır).

```json
{ "chargeIds": ["guid", "guid"], "dueDate": "2027-01-15" }
```

- `dueDate: null` vadeyi kaldırır.
- `chargeIds` 1–100, tekrarsız (`Validation.FluentValidation`, 400). Tümü **aynı müşterinin** olmalı (`Charges.DueDateClientMismatch`, 400).
- Ücret yok, başka kiracının ya da iptal edilmiş → `Charges.NotFound` (404). Aktif klinik bağlamı varsa başka klinikteki ücret de `Charges.NotFound`; kullanıcıya atanmamış klinikteki ücret `Clinics.AccessDenied` (403; düzeltme ucuyla aynı).
- Vade verirken (null değil) açık tutarı 0 olan ücret → `Charges.DueDateNotOpen` (409, durum çakışması); iptal edilmiş ücret → `Charges.AlreadyVoided` (409); sınır dışı tarih → `Charges.DueDateInvalid` (400). Kaldırmada ikisi de aranmaz. Birden çok ücrette mesaj `"2. ücret (açıklama): …"` biçimindedir.
- Biri reddedilirse hiçbiri kaydedilmez. Aynı vade yeniden gönderilirse değişiklik sayılmaz (hata yok).
- Eşzamanlı tahsisle çakışma `Charges.ConcurrencyConflict` (409).
- Salt okunur kiracı ve pasif kiracı kuralları ücret yazmayla aynıdır.
- Yanıt **200** `{ "charges": [ChargeDto…] }` (istek sırasıyla). Denetim `Charge.SetDueDate`, hedef `Charges=n;DueDate=yyyy-MM-dd|-`.

## 3) Müşteri bakiyesi ve ekstre

- `GET /clients/{id}/balance` → `ClientBalanceDto`'ya **`overdueAmount`** (vadesi geçmiş ücretlerin açık toplamı, ≥ 0) ve **`oldestOverdueDueDate`** (`yyyy-MM-dd` | `null`; gecikme günü buradan hesaplanır). Açık ücret satırı (`ClientBalanceChargeDto`) → **`dueDate`**. Kapsam bakiye ucuyla aynıdır.
- `GET /clients/{id}/statement` → ücret satırında (`kind: "Charge"`) **`dueDate`**; diğer türlerde `null`. PDF'te ücret açıklamasının sonuna `· Vade gg.aa.yyyy` eklenir. Bakiye kuralı değişmez.

## 4) `GET /api/v1/reports/overdue-charges`

Yetki ve kapsam borç raporuyla aynıdır: `Charges.Read` + para raporu erişimi (`Reports_Finance`), klinik kapsamı `IClinicReadScopeResolver`, JWT `clinic_id` ≠ `clinicId` → `Context.ClinicConflict` (403; işleyicide `OverdueCharges.ClinicContextMismatch` 400 savunma). Anlık durumdur: tarih aralığı yoktur; "bugün" İstanbul takvim günüdür.

| Parametre | Tip | Not |
|---|---|---|
| `clinicId` | guid? | Klinik kapsamı |
| `minDaysOverdue` | int? | Yalnız en eski vadesi en az bu kadar gün geçmiş müşteriler. 1–3650; dışı → `OverdueCharges.MinDaysOverdueInvalid` (400). Boş = 1 (vadesi geçmiş her borç) |
| `search` | string? | Müşteri adı, e-posta veya telefon (`DailySearchTerm`) |
| `page`, `pageSize` | int | Varsayılan 1 / 50, en çok 200 |

Yanıt `OverdueChargesReportResultDto`: `currency` (`TRY`), `totalCount` (müşteri sayısı, tüm sayfalar), `totalOverdueAmount` (tüm sayfalar), `items`:

| Alan | Tip | Not |
|---|---|---|
| `clientId`, `clientName`, `phone` | guid, string, string? | Borç raporuyla aynı |
| `overdueAmount` | decimal | Vadesi geçmiş ücretlerin açık toplamı (> 0) |
| `overdueChargeCount` | int | Vadesi geçmiş ücret sayısı |
| `oldestDueDate` | date | En eski vadesi geçmiş ücretin vadesi |
| `daysOverdue` | int | bugün − `oldestDueDate` (≥ 1) |

Sıralama: `oldestDueDate` artan (en çok geciken üstte), `overdueAmount` azalan, `clientName`, `clientId`. Vadesiz ücret bu listeye girmez (yaşlandırma için borç raporundaki en eski açık ücret tarihi kullanılır).

### Dışa aktarma

`/export` (CSV, UTF-8 BOM, `;`), `/export-xlsx`, `/export-pdf`; parametreler aynı, sayfa yok; tavanlar ve deneme sınırı borç raporuyla aynıdır (`OverdueCharges.ReportExportTooManyRows`, `Trial.ExportLimitExceeded`). Kolonlar: `Müşteri`, `Telefon`, `Vadesi Geçen Tutar`, `Para Birimi`, `Vadesi Geçen Ücret Sayısı`, `En Eski Vade`, `Gecikme (Gün)`. Dosya adı `vadesi-gecen-borclar-yyyyMMdd.*`; PDF başlığı "Vadesi Geçen Borçlar".

## 5) Borç hatırlatıcısı (`Debt`) değişikliği

`AUTOMATED_REMINDERS_API_CONTRACT.md` §4 `Debt` satırının yerine:

| Konu | Kural |
|---|---|
| Aday ücret | Açık, iptal edilmemiş ücret; **vadeli** ise vadesi geçmiş (K3), **vadesiz** ise oluşturmadan N gün geçmiş |
| Müşteri başına | Aday ücretler içinde en eski oluşturulan tek ücret; ileti ücret başına bir kez (`debt:{chargeId}`), o ödenene kadar yinelenmez. Vade sonradan uzatılırsa aynı ücrete ikinci ileti gitmez |
| Birikmiş kayıt | Vadesiz: eskisi gibi. Vadeli: vadesi kuralın açıldığı günden önce olan ücrete ileti gitmez |
| Metin | Vadeli: "… hesabınızda {gg.aa.yyyy} vadeli ödenmemiş bakiye görünüyor …"; vadesiz: eski metin. Tutar yazılmaz |
| Diğer | Dışlamalar (bağlanmamış ödeme, açık kredi, tercih, vefat, devir partisi) değişmez |

Kural ekranındaki N açıklaması: "Vadesi girilmemiş borçta, ücretten kaç gün sonra". `GET/PUT …/rules` şekli değişmez.

## 6) Hata kodları

| Kod | HTTP |
|---|---|
| `Charges.DueDateInvalid`, `Charges.DueDateClientMismatch` | 400 |
| `Charges.DueDateNotOpen`, `Charges.AlreadyVoided`, `Charges.ConcurrencyConflict` | 409 |
| `OverdueCharges.MinDaysOverdueInvalid`, `OverdueCharges.ClinicContextMismatch`, `OverdueCharges.ReportExportTooManyRows` | 400 |
| `Charges.NotFound`, `Clinics.NotFound` | 404 |
| `Clinics.AccessDenied`, `Context.ClinicConflict` | 403 |

## 7) Uygulama notları

- Kural tek yer: `Charge.SetDueDate` (K2) ve `Charge.OverdueOn(today)` / `Charge.IsOverdueOn(today)` (K3). Rapor, bakiye ve hatırlatıcı bunları kullanır.
- İndeks: `IX_Charges_TenantId_DueDate` (`TenantId, DueDate` + `INCLUDE ClinicId, ClientId, Amount, AllocatedAmount`, filtre `DueDate IS NOT NULL AND VoidedAtUtc IS NULL`).
- Okuyucu `IOverdueChargesReportReader` / `OverdueChargesReportReader`; JSON ve üç dışa aktarma aynı çağrıyı kullanır.

## 8) Testler

- Domain: `ChargeDueDateTests` (sınırlar, kaldırma, kapalı ücret, iptal, vadesi geçmiş kuralı).
- Application: rapor süzgeç doğrulaması, CSV/XLSX başlıkları.
- Entegrasyon (LocalDB): `ChargeDueDateIntegrationTests` (oluşturmada ve toplu oluşturmada vade, `PUT due-date` verme/kaldırma/farklı müşteri/kapalı ücret/başka kiracı, bakiye ve ekstre alanları, rapor sırası ve toplamı, `minDaysOverdue`, ekran ≡ CSV, yetki), `AutomatedReminderRulesProcessorTests` (vadeli ücret vade geçmeden gitmez, geçince vadeli metinle gider, birikmiş vadeli kayıt gitmez, vadesiz eski davranış).
