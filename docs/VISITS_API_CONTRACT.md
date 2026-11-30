# Visit (geliş) ve Bugün API sözleşmesi

Backend tek doğruluk kaynağıdır. Kaynak karar: ADR-009 (vetinity-product), backlog CHECKIN-006/007. Tüm endpoint'ler `api/v1` altında, JSON gövde/query, standart `ProblemDetails` + `extensions.code` hata zarfı (bkz. `EXAMINATIONS_WORKSPACE_API_CONTRACT.md`).

> **Durum:** Sözleşme. Kararlar madde 12'de kayıtlı (D1 komut veritabanı okuması, K-A bağlama yok, S2 açık iş göstergeleri yalnız hesaplanır (`OPEN_ITEMS_API_CONTRACT.md`), S3 `isVoided`, S4 sorumlu hekim seçimi ve görünen ad (madde 3.1)). Uygulama bu sözleşmeye göre yapılır.

---

## 1) Kavramlar

- **Appointment** plandır ve **değişmez** (`Scheduled → Completed|Cancelled`). Bu işte Appointment varlığı, durumları ve slot kuralları değişmez.
- **Visit** gerçek gelişi temsil eder. Randevulu (`appointmentId` dolu) veya randevusuz (`appointmentId = null`) olabilir. Randevusuz geliş takvime randevu yazmaz.
- **Bakım durumu** (`careStatus`): `Waiting` (Bekliyor) → `InProgress` (Devam ediyor) → `Completed` (Tamamlandı). JSON'da **string** enum.
- **Ödeme göstergesi** ve **açık yatış göstergesi** bakım durumundan **ayrı** alanlardır; hiçbir zaman `careStatus` değerini etkilemez.
- **Yanlış geliş** (`isVoided`): Visit silinmez; gerekçeyle "yanlış geliş" işaretlenir ve kuyruktan/Bugün'den düşer. Bakım durumundan ayrı bir işarettir.

### Visit alanları (`VisitDto`)

| Alan | Tip | Not |
|------|-----|-----|
| `id` | guid | |
| `clinicId` | guid | |
| `petId` | guid | |
| `appointmentId` | guid? | Randevusuz geliş: `null` |
| `responsibleVeterinarianUserId` | guid? | Opsiyonel; verilirse o kliniğin aktif hekimi olmalı (madde 3.1). Verilmezse ve randevunun hekimi klinikte aktif hekimse randevunun hekimi yazılır (2026-11-19) |
| `responsibleVeterinarianName` | string? | Hekimin görünen adı; hekim yoksa `null` |
| `arrivedAtUtc` | datetime (UTC, `Z`) | Sunucu saatiyle atanır; istemci göndermez |
| `careStatus` | `Waiting` \| `InProgress` \| `Completed` | |
| `startedAtUtc` | datetime? | `InProgress`'e ilk geçiş |
| `completedAtUtc` | datetime? | `Completed`'a geçiş; düzeltmeyle geri alınırsa `null` |
| `isUrgent` | bool | Acil işareti (madde 4.4); varsayılan `false`. Triage skoru yoktur, yalnızca bayrak |
| `isVoided` | bool | |
| `voidReason` | string? | `isVoided` ise dolu |
| `createdByUserId` | guid | Geliş kaydını oluşturan kullanıcı |
| `createdAtUtc` | datetime | |
| `arrivalReason` | string? | Geliş hazırlığı (madde 4.5): resepsiyonun yazdığı geliş nedeni / şikâyet, en çok 500 |
| `preparedExaminationTemplateId` | guid? | Geliş hazırlığı (madde 4.5): gelişte seçilen muayene şablonu / tedavi paketi; **uygulanmaz** |

`tenantId` yanıtta döndürülmez (bağlamdan çözülür). Eşzamanlılık belirteci istemciye **açılmaz**; çakışma sunucuda çözülür (güncelleme çakışmasında durum yeniden okunur; hedef durum zaten sağlanmışsa başarı döner, aksi halde `Visits.ConcurrencyConflict`).

---

## 2) Yetkiler

| İşlem | Policy | Rol bağları (varsayılan seed) |
|-------|--------|-------------------------------|
| Geliş kaydı oluşturma | `Visits.Create` | Admin, Owner, ClinicAdmin, Veteriner, Sekreter |
| Durum geçişi (başlat/tamamla) | `Visits.Update` | Admin, Owner, ClinicAdmin, Veteriner, Sekreter |
| Okuma (detay, Bugün) | `Visits.Read` | Admin, Owner, ClinicAdmin, Veteriner, Sekreter |
| Düzeltme (durum düzeltme, yanlış geliş, yanlış gelişi geri alma) | `Visits.Correct` | Admin, Owner, ClinicAdmin |

- `Visits.Read` Bugün yanıtındaki randevu, ödeme ve yatış göstergelerini de kapsar; ayrıca `Appointments.Read`/`Payments.Read` aranmaz.
- Klinik kapsamı mevcut muayene/randevu kuralıyla aynıdır: JWT/header `clinic_id` ile istek `clinicId` uyumsuzsa `Visits.ClinicContextMismatch`; atanmamış klinik → `Clinics.AccessDenied`.
- Kiracı bağlamı yoksa `Tenants.ContextMissing`; pasif kiracı yazması `Tenants.TenantInactive` (403).

---

## 3) Geliş kaydı — `POST /api/v1/visits`

`Visits.Create`. İstek:

```json
{
  "clinicId": "guid?",
  "petId": "guid?",
  "appointmentId": "guid?",
  "responsibleVeterinarianUserId": "guid?",
  "isUrgent": false,
  "arrivalReason": "string?",
  "preparedExaminationTemplateId": "guid?"
}
```

Kurallar:

- **Hazırlık (opsiyonel, madde 4.5):** `arrivalReason` ve `preparedExaminationTemplateId` yalnızca **yeni** kayıtta uygulanır; idempotent tekrar mevcut kaydı döndürür ve hazırlığı değiştirmez (sonradan `PUT …/preparation`). Şablon kiracıya görünür (sistem veya kendi) ve aktif olmalı: yoksa `ExaminationTemplates.NotFound` (404), pasifse `Visits.Validation` (400).

- **Acil (opsiyonel):** `isUrgent` verilmezse `false`. Yalnızca **yeni** kayıtta uygulanır; idempotent tekrar mevcut kaydı döndürür ve `isUrgent` değerini değiştirmez (sonradan işaretleme madde 4.4).
- **Randevulu:** `appointmentId` dolu. `clinicId`/`petId` randevudan türetilir; gönderilirse randevu ile aynı olmalı, değilse `Visits.AppointmentPetClinicMismatch`. Randevu `Scheduled` olmalı: `NoShow` (gelmedi) randevu için geliş engellenmez, randevu aynı işlemde `Scheduled`'a döner ve normal akış sürer (`APPOINTMENT_NOSHOW_API_CONTRACT.md` madde 4); `Cancelled` → `Visits.AppointmentCancelled`; `Completed` ve o randevu için Visit yoksa → `Visits.AppointmentNotScheduled`.
- **Randevusuz:** `appointmentId` yok; `petId` ve aktif klinik (`clinicId` veya bağlam) zorunlu, aksi halde `Visits.Validation`. Randevu **oluşturulmaz**. Hayvanın bu klinikte bugün (İstanbul günü) gelişi beklenen randevusu (`Scheduled` ya da `NoShow`, o randevu için Visit yok) varsa geliş ona bağlanır (yanıtta `appointmentId` dolu), `NoShow` randevu aynı işlemde `Scheduled`'a döner; birden fazlaysa saati şimdiye en yakın olan seçilir (2026-11-29, süreç denetimi 11: hasta Bugün'de iki satırda kalıyor, Gelmedi sayısı yanlış çıkıyordu).
- Hayvan ve klinik kiracıya ait olmalı (`Pets.NotFound`, `Clinics.NotFound`, `Appointments.NotFound`).

### 3.1) Sorumlu hekim: seçim ve doğrulama

- **Opsiyonel** (randevulu ve randevusuz gelişte). Randevu hekim alanı taşımadığı için randevudan varsayılan türetilmez; seçilmezse `null` kalır.
- **Hekim tanımı:** kiracıdaki **aktif** kliniğe atanmış (`UserClinic`) ve `Veteriner` operasyon claim'ine sahip kullanıcı. Aynı kural hekim listesi, geliş doğrulaması ve görünen ad çözümünde kullanılır (tek yerde: `IClinicVeterinarianReader`).
- **Seçim listesi:** `GET /api/v1/clinics/{clinicId}/veterinarians` (any-of `Visits.Create`, `Appointments.Read`, `Appointments.Create`, `Appointments.Reschedule`, `Clinics.Read`, `Clinics.Update`; atanmamış klinik → `403 Clinics.AccessDenied`). Yanıt: `[{ "userId": "guid", "name": "string?" }]`, ada göre sıralı.
- **Doğrulama:** seçilen kullanıcı o klinikte aktif hekim değilse (rol yok, başka klinik, bilinmeyen kimlik) → `400 Visits.Validation`; geliş oluşmaz.
- **Görünen ad:** kullanıcının kayıtlı adı (`PUT /api/v1/me/display-name`, gövde `{ "displayName": "string?" }`, en çok 120 karakter, boş değer adı temizler, `204`); yoksa e-postadan türetilen ad (örn. `ali.veli@…` → `ali.veli`). Aynı kural `GET /me/account-summary` `displayName` alanında da geçerlidir.

### Idempotency (tekrar tıklama)

Aynı isteğin tekrarı ikinci Visit **üretmez**; mevcut Visit döner:

1. İstekteki `appointmentId` için **iptal edilmemiş** (yanlış geliş değil) Visit varsa (durumu `Completed` olsa bile) o Visit döner.
2. Aksi halde hayvanın **aktif** Visit'i varsa (`Waiting` veya `InProgress`, yanlış geliş değil) o Visit döner. Mevcut Visit'in `appointmentId` değeri istekten farklıysa da (ör. randevusuz kayıt açıkken o hayvanın randevusu için geliş denendi) yeni Visit açılmaz; istemci yanıttaki `appointmentId` ile farkı görür (bkz. madde 12, K-A).
3. Benzersizlik veritabanı düzeyinde de korunur (madde 5). Eşzamanlı iki istekten kaybeden, kısıt ihlalini yakalayıp kazanan Visit'i okur ve onu döndürür; istemciye hata gitmez.

Yanıt: `VisitCreateResultDto`

```json
{ "created": true, "visit": { /* VisitDto */ } }
```

- Yeni kayıt: **`201 Created`**, `created: true`, `Location` → `GET /visits/{id}`.
- Mevcut kayıt döndü: **`200 OK`**, `created: false`.

---

## 4) Durum geçişi

Yalnızca ileri yönlü, tek adımlı: `Waiting → InProgress → Completed`. Atlama yok; geri alma yalnızca düzeltmeyle (madde 4.3).

### 4.1 Başlat — `POST /api/v1/visits/{id}/start` (`Visits.Update`)

`Waiting → InProgress`. Gövde yok.

### 4.2 Tamamla — `POST /api/v1/visits/{id}/complete` (`Visits.Update`)

`InProgress → Completed`. Gövde yok. Ödeme eksikliği veya açık yatış bu geçişi **engellemez**.

Her ikisi için:

- **Idempotent:** Visit zaten hedef durumdaysa `200` ve mevcut `VisitDto` (değişiklik/yan etki yok). Eşzamanlı çift istekte kaybeden de aynı sonucu alır.
- Diğer tüm uyumsuz durumlar → `Visits.InvalidStatusTransition` (400).
- Yanlış geliş işaretli Visit → `Visits.NotFound` (kuyrukta yok sayılır).
- Yanıt: `200` + `VisitDto`.

### 4.3 Muayeneyle otomatik başlama

`POST /examinations` isteğine opsiyonel `visitId` eklenir (madde 7). Muayene başarıyla oluşunca Visit `Waiting` ise `InProgress` olur (aynı işlem/transaction). `InProgress` ise değişmez.

### 4.4 Acil işareti — `PUT /api/v1/visits/{id}/urgency` (`Visits.Update`)

Gelişte (`POST /visits` `isUrgent`) veya sonradan işaretlenir/kaldırılır. Triage skoru yoktur; yalnızca bayrak. İstek:

```json
{ "isUrgent": true }
```

- **Yetki:** `Visits.Update` (geliş açan `Visits.Create` ile aynı roller zaten bu izne sahiptir; yeni izin yok).
- **Idempotent:** Değer zaten aynıysa `200` ve mevcut `VisitDto` (değişiklik yok). Eşzamanlı çift istekte kaybeden de başarı alır.
- Yalnızca açık (`Waiting`/`InProgress`) kayıt için değiştirilebilir; `Completed` kayıtta değer değişecekse `Visits.NotOpen` (409). Yanlış geliş işaretli kayıt → `Visits.NotFound`.
- `isUrgent` bakım durumunu değiştirmez; yalnızca Bugün sırasını etkiler (madde 9).
- Yanıt: `200` + `VisitDto`.

### 4.5 Geliş hazırlığı — `PUT /api/v1/visits/{id}/preparation` (`Visits.Update`) — CHECKIN-001/002/003

Rakip check-in sihirbazının (şikâyet, muayene notu şablonu, paket, fatura) Vetinity karşılığı; ağır form yerine iki isteğe bağlı alan (ADR-009 eki 2026-11-01). Bakım durumu modeli **değişmez**.

```json
{ "arrivalReason": "Kulak kaşıntısı, 3 gündür", "preparedExaminationTemplateId": "guid?" }
```

- **Tam yazım:** iki alan birlikte yazılır; `null`/boş alan temizler. Geliş nedeni kırpılır, en çok 500 karakter.
- **Şablon:** yeni seçilen şablon kiracıya görünür ve aktif olmalı (madde 3 ile aynı kural). Hazırlıkta zaten duran şablon sonradan pasifleşse de kalabilir (yalnız neden düzeltilirken engellenmez).
- **Şablon uygulanmaz:** stok, uygulama kaydı veya "ücret bekliyor" kalemi doğmaz. Hekim muayeneyi açınca istemci hazırlanan şablonu önerir; uygulama mevcut `POST /examinations/{id}/apply-template` ile ve onun izinleriyle olur (`EXAMINATION_TEMPLATE_API_CONTRACT.md` madde 7). Fiyatlı paketin tutarı istemcide **tahmini ücret** olarak gösterilebilir (teklif önizlemesi; kayıt değildir).
- **Geliş nedeni muayeneye sunucuda kopyalanmaz;** istemci yeni muayene formunda `visitReason` boşsa öneri olarak doldurur.
- Yalnızca açık (`Waiting`/`InProgress`) gelişte değiştirilebilir; `Completed` gelişte değer değişecekse `Visits.NotOpen` (409). Aynı değerler idempotent `200`. Yanlış geliş işaretli → `Visits.NotFound`.
- Yanıt: `200` + `VisitDto`.

---

## 5) Veritabanı düzeyinde benzersizlik

Aynı istek tekrarı ve eşzamanlı istekler iki Visit üretemez:

| Kural | Filtreli benzersiz indeks |
|-------|---------------------------|
| Hayvan başına tek **aktif** Visit | `(TenantId, PetId)` where `CareStatus <> Completed AND VoidedAtUtc IS NULL` |
| Randevu başına tek Visit | `(TenantId, AppointmentId)` where `AppointmentId IS NOT NULL AND VoidedAtUtc IS NULL` |

Yanlış geliş işaretlenen Visit iki kuralın dışına çıkar (aynı hayvan/randevu için yeniden geliş açılabilir).

---

## 6) Düzeltme — `POST /api/v1/visits/{id}/corrections`

`Visits.Correct`. Yanlış geliş veya yanlış durum düzeltmesi. **Gerekçe zorunlu.** İstek:

```json
{
  "reason": "string (zorunlu, 5-500 karakter, trim sonrası)",
  "targetCareStatus": "Waiting | InProgress | Completed | null",
  "markAsMistaken": false
}
```

Kurallar:

- `targetCareStatus` ve `markAsMistaken: true` **tam olarak biri** verilmeli; ikisi de ya da hiçbiri yoksa `Visits.Validation`.
- `targetCareStatus`: herhangi bir bakım durumuna (geri veya ileri) düzeltir. Mevcut durumla aynıysa `Visits.Validation`. `Completed`'dan geri alınırken hayvanın başka aktif Visit'i varsa `Visits.DuplicateActiveVisit` (409).
- `markAsMistaken`: Visit yanlış geliş olarak işaretlenir (`isVoided = true`, `voidReason = reason`); zaten işaretliyse `Visits.NotFound`.
- Yanlış geliş işaretli Visit'e bağlı muayene varsa `Visits.HasExaminations` (işaretleme reddedilir; muayene kaydı silinmez/ayrılmaz).
- Yanıt: `200` + `VisitDto`.
- **Audit:** komut `IAuditableRequest` uygular (`AuditAction = "Visit.Correct"`, hedef `VisitId=...`); istek yükü (gerekçe, hedef durum) audit kaydına yazılır, başarısız denemeler de kaydedilir.

### 6.1 Yanlış gelişi geri alma — `POST /api/v1/visits/{id}/restore`

`Visits.Correct`. Yanlışlıkla `isVoided` işaretlenen geliş kaydını kuyruğa geri getirir. **Gerekçe zorunlu.** İstek:

```json
{ "reason": "string (zorunlu, 5-500 karakter, trim sonrası)" }
```

Neden ayrı uç: `corrections` isteği "hedef durum veya yanlış geliş işareti, tam olarak biri" kuralıyla çalışır; üçüncü bir seçenek bu kuralı bulandırır. Geri alma kendi gövdesi, kendi audit eylemi ve kendi çakışma kuralı olan ayrı bir işlemdir.

Kurallar:

- Yalnızca `isVoided = true` kayıt geri alınır; zaten geçerli kayıt için `Visits.Validation` (400). Başka kiracı veya klinik bağlamı → `Visits.NotFound` (404; varlık sızdırılmaz); kullanıcıya atanmamış klinik → `Clinics.AccessDenied` (403, düzeltme ucuyla aynı).
- Geri alma `isVoided`/`voidReason` değerini temizler; **bakım durumu ve zaman damgaları olduğu gibi kalır** (kayıt, işaretlenmeden önceki durumuna döner). İşaretleme gerekçesi audit kaydında (`Visit.Correct`) korunur.
- **Çakışma (409):** Madde 5'teki filtreli benzersiz indeks kurallarıyla aynı koşullar geri alma anında kontrol edilir:
  - Kayıt `Completed` değilse ve hayvanın başka aktif Visit'i varsa → `Visits.DuplicateActiveVisit`.
  - Kaydın `appointmentId` değeri doluysa ve aynı randevu için başka (yanlış geliş olmayan) Visit varsa → `Visits.DuplicateAppointmentVisit`.
  - Kontrol ile kayıt arasında eşzamanlı bir geliş açılırsa filtreli benzersiz indeks işlemi reddeder; sonuç yine bu iki koddan biridir (bozulan kural yeniden okumayla belirlenir). İki kural hem uygulamada hem veritabanında korunur.
- Yanıt: `200` + `VisitDto` (`isVoided: false`).
- **Audit:** `AuditAction = "Visit.Restore"`, hedef `VisitId=...`; gerekçe audit yüküne yazılır, başarısız denemeler de kaydedilir.
- `GET /visits/{id}` yanlış geliş işaretli kaydı zaten döndürür (madde 8); istemci geri alma düğmesi için `isVoided` alanına bakar.

---

## 7) Muayene bağlantısı

- `Examination.VisitId` nullable eklenir; eski kayıtlar `null` kalır ve etkilenmez.
- `POST /examinations` isteğine opsiyonel `visitId`. Verilirse:
  - Visit kiracıya/kliniğe ait olmalı (`Visits.NotFound`); yanlış geliş işaretli veya `Completed` Visit'e muayene açılamaz (`Visits.NotOpen`, 409).
  - `petId` verilmişse Visit'in hayvanıyla aynı olmalı; verilmediyse Visit'ten alınır. `appointmentId` verilmişse Visit'in randevusuyla aynı olmalı; verilmediyse Visit'in randevusu kullanılır. Uyuşmazlık → `Examinations.VisitMismatch`.
  - Hasta tekrar seçilmez: yalnızca `visitId` + klinik içerik yeterlidir.
- `GET /examinations/{id}` ve liste yanıtlarına `visitId` (guid?) eklenir. `PUT /examinations/{id}` `visitId`'yi **değiştirmez** (appointmentId gibi).
- **K2-A korunur:** muayene bir randevuya bağlıysa ve randevu `Scheduled` ise muayene oluşturma randevuyu `Completed` yapmaya devam eder; Visit durumundan bağımsızdır. Randevu ile Visit durumları kısa süre ayrışabilir.
- Randevu başına tek muayene kuralı bu işte **yoktur** (K4). **Mevcut davranış (belgelenmiş, entegrasyon testiyle doğrulandı):** aynı Visit’e ikinci `POST /examinations` **engellenmez**; `201` döner, Visit `InProgress` kalır ve `GET /examinations?clinicId=…&visitId=…` her iki muayeneyi listeler. İstemci, Visit’in mevcut muayenesini bu filtreyle bulup yeni muayene yerine onu açmalıdır. Sunucu tarafı “Visit başına tek muayene” kuralı ürün kararı gerektirir (K4) ve eklenmemiştir.

---

## 8) Visit detayı — `GET /api/v1/visits/{id}`

`Visits.Read`. Yanıt `VisitDto`. Bulunamayan/yabancı kiracı/atanmamış klinik → `Visits.NotFound` (404; varlık sızdırılmaz). Yanlış geliş işaretli kayıt okunabilir (`isVoided: true`).

---

## 9) Bugün — `GET /api/v1/visits/today`

`Visits.Read`. Günlük aksiyon yüzeyidir; geçmişe dönük rapor değildir.

Query:

| Parametre | Tip | Not |
|-----------|-----|-----|
| `clinicId` | guid? | Klinik bağlamı yoksa zorunlu: `Visits.ClinicScopeRequired` |
| `localDate` | date? | İstanbul takvim günü; varsayılan bugün (İstanbul). Gün sınırı `Europe/Istanbul` → UTC `[start,end)` (muayene `examinedOnLocalDate` ile aynı) |
| `voided` | bool? | Varsayılan `false`. `true` ise **yalnızca** o günün yanlış geliş işaretli Visit'leri döner (madde 9.1) |
| `responsibleVeterinarianUserId` | guid? | "Benim hastalarım" filtresi: yalnızca sorumlu hekimi bu kullanıcı olan Visit satırları (madde 9.2) |

Yanıt `TodayDto`:

```json
{
  "date": "2026-10-10",
  "clinicId": "guid",
  "generatedAtUtc": "...",
  "items": [ /* TodayItemDto */ ],
  "activeHospitalizations": [ /* TodayHospitalizationDto */ ],
  "openItems": { /* açık iş özeti; voided=true görünümünde null */ }
}
```

### `TodayItemDto` — tek satır = tek hasta gelişi/randevusu

Randevulu Visit **tek satırdır** (randevu ayrıca satır üretmez). Satır kaynakları:

1. O güne ait, yanlış geliş işaretsiz **Visit**'ler (`arrivedAtUtc` gün aralığında).
2. **Devralınan** Visit'ler: yalnızca `localDate` = bugünse, önceki günlerden kalan `Waiting`/`InProgress` Visit'ler (`isCarriedOver: true`).
3. O gün için **Visit'i olmayan, iptal edilmemiş** randevular (`Scheduled`, ayrıca K2-A nedeniyle muayeneyle `Completed` olmuş ama Visit'i olmayanlar). `visitId = null`.

| Alan | Tip | Not |
|------|-----|-----|
| `visitId` | guid? | Planlı satırda `null` |
| `appointmentId` | guid? | Randevusuz Visit'te `null` |
| `petId`, `petName`, `speciesName` | | |
| `clientId`, `clientName`, `clientPhone?` | | |
| `scheduledAtUtc` | datetime? | Randevu varsa |
| `arrivedAtUtc` | datetime? | Visit varsa |
| `careStatus` | enum? | Visit varsa; planlı satırda `null` |
| `appointmentStatus` | `Scheduled` \| `Completed` \| `Cancelled` \| `NoShow`? | Randevu varsa; `NoShow` (gelmedi) satırı Visit'siz planlı satırdır ve sırada en sonda ("Gelmedi" grubu) yer alır |
| `responsibleVeterinarianUserId`, `responsibleVeterinarianName` | guid?, string? | Visit varsa gelişin sorumlu hekimi; planlı (Visit'siz) satırda randevunun hekimi (2026-11-19). Opsiyonel (madde 3.1) |
| `isCarriedOver` | bool | |
| `paymentIndicator` | `NoPaymentRecorded` \| `PaymentRecorded` | Aşağıya bakın |
| `hasActiveHospitalization` | bool | Hayvanın açık yatışı var mı |
| `isUrgent` | bool | Visit'in acil işareti; planlı (Visit'siz) satırda `false` |
| `isVoided` | bool | Yalnızca `voided=true` yanıtında `true` olabilir; normal Bugün'de her zaman `false` |
| `voidReason` | string? | `isVoided` ise dolu |
| `chargeIndicator` | enum? | **Açık iş:** `NoChargeableWork` \| `ChargeMissing` \| `PaymentPending` \| `PartiallyPaid` \| `Paid`; `Charges.Read` yoksa ve planlı satırda `null`. Ayrıntı: `OPEN_ITEMS_API_CONTRACT.md` |
| `chargeableWorkCount` | int? | Açık iş: ziyaretteki ücretlendirilebilir işlem sayısı (yalnız görünür türler) |
| `awaitingLabCount` | int? | Açık iş: ziyarete bağlı `Requested` lab sayısı; `LabResults.Read` yoksa `null` |
| `appointmentReasonName` | string? | Randevu nedeni (APPT-005); randevusuz satırda veya nedensiz randevuda `null`. Geliş diyaloğunda geliş nedenine varsayılan önerilir |
| `appointmentNotes` | string? | Randevu notu (2026-11-30, süreç denetimi 9). Geliş diyaloğu geliş nedenini "neden — not" olarak önerir (500 karakterde kesilir); randevusuz satırda `null` |
| `arrivalReason` | string? | Geliş hazırlığı (madde 4.5); planlı satırda `null` |
| `preparedExaminationTemplateId` | guid? | Geliş hazırlığı: hazırlanan şablon/paket |
| `preparedExaminationTemplateName` | string? | Hazırlanan şablonun adı (şablon sonradan pasifleşse de döner) |

**Ödeme göstergesi dürüstlüğü:** Mevcut ödeme verisi yalnızca *alınan tahsilatı* tutar; borç/bakiye/fatura yoktur. Bu yüzden gösterge "ödendi/borçlu" **demez**: Visit'in randevusuna veya Visit'e bağlı muayenelerine bağlı ödeme kaydı varsa `PaymentRecorded`, yoksa `NoPaymentRecorded`. Bakiye göstergesi Aşama 3 (temel finans) sonrasıdır. Bu alan `careStatus`'u hiçbir koşulda etkilemez.

**Sıra (sunucu belirler):** `Waiting` (önce acil, sonra `arrivedAtUtc` artan) → `InProgress` (önce acil, sonra `arrivedAtUtc` artan) → planlı (`scheduledAtUtc` artan) → `Completed` (`arrivedAtUtc` azalan). İstemci gruplama kuralı: `careStatus` dolu ise o gruba; `null` ise "Planlı".

**Sınır:** Sayfalama yok; klinik/gün başına en fazla 500 satır. Aşılırsa fazlası kesilmez, `Visits.TodayLimitExceeded` (400) döner (gerçekçi olmayan senaryo; sessiz kesme yapılmaz).

### 9.1) Yanlış işaretlenenler — `GET /visits/today?voided=true`

Resepsiyonun yanlış işaretlediği kaydı bulup `POST /visits/{id}/restore` ile geri alması için görünüm.

- **Tasarım gerekçesi:** Aynı uç, aynı `TodayItemDto` satırı ve aynı sorgu işleyicisi yeniden kullanılır (istemci aynı satır bileşenini çizer); yeni uç/DTO eklenmez. `includeVoided` gibi bir karışım bayrağı **seçilmedi**: yanlış geliş kayıtlarını normal kuyruğa karıştırmak Bugün'ün aksiyon yüzeyi niteliğini ve sıra/gruplama kurallarını bozar. `voided=true` ayrı bir görünümdür.
- **Kapsam:** Yalnızca `arrivedAtUtc` seçilen gün aralığında olan, `isVoided = true` Visit'ler. Devralınan Visit yok, planlı (Visit'siz) randevu yok, `activeHospitalizations` her zaman boş liste.
- **Sıra:** `arrivedAtUtc` azalan (en son gelen üstte). Gruplama yoktur.
- **Yetki ve kapsam:** `Visits.Read`; klinik/kiracı kuralları normal Bugün ile aynıdır. Geri alma düğmesi `Visits.Correct` gerektirir (sunucu zaten 403 verir).
- `careStatus` işaretlenmeden önceki bakım durumunu gösterir. 500 satır sınırı aynen geçerlidir.

### 9.2) Benim hastalarım — `GET /visits/today?responsibleVeterinarianUserId={userId}`

Hekimin yalnızca kendine atanmış satırları görmesi için sorumlu hekim filtresi. Varsayılanı ("hekim rolünde varsayılan Benim hastalarım, tümünü göster seçeneği") istemci yönetir: filtreyi yollamak "benim hastalarım", yollamamak "tümü"dür. Sunucu rol çıkarımı yapmaz.

- **Doğrulama (mevcut hekim kuralıyla aynı, tek yerde):** `userId`, aktif klinikte (`clinicId`) hekim olmalıdır: kiracıda o kliniğe atanmış aktif ve `Veteriner` operasyon claim'li kullanıcı (madde 3.1, `IClinicVeterinarianReader`). Değilse (rol yok, başka klinik, bilinmeyen kimlik, `Guid.Empty`) → `400 Visits.Validation`; boş liste dönmez, çünkü yanlış kimlik sessizce "kimsenin hastası yok" göstermemeli.
- **Kapsam:** `responsibleVeterinarianUserId` eşleşen Visit satırları (bugünün geliş kayıtları ve devralınanlar) ve **randevusunun hekimi bu kullanıcı olan planlı (Visit'siz) randevular** (2026-11-19; önceden planlı satırlar dışlanıyordu). Hekimi boş Visit'ler ve hekimsiz randevular dışlanır.
- `activeHospitalizations` filtreden **etkilenmez** (klinik düzeyinde aktif yatış listesidir; yatış kaydı sorumlu hekim taşımaz).
- `voided=true` ile birlikte kullanılabilir (yanlış işaretlenenler de aynı hekime göre süzülür). Diğer sıra/sınır kuralları aynen geçerlidir.
- Yetki: `Visits.Read`; klinik/kiracı kuralları normal Bugün ile aynıdır. Hekim listesi için mevcut `GET /clinics/{clinicId}/veterinarians` kullanılır.

### `TodayHospitalizationDto`

Kliniğin tarihten bağımsız **aktif** (`dischargedAtUtc = null`) yatışları: `hospitalizationId`, `petId`, `petName`, `clientName`, `admittedAtUtc`, `plannedDischargeAtUtc?`. Ayrı liste olarak döner; `items` içine karıştırılmaz.

### Açık iş göstergeleri (hesaplanan)

Satırdaki `chargeIndicator`, `chargeableWorkCount`, `awaitingLabCount` ve `TodayDto.openItems` özeti (`unchargedVisitCount`, `outstandingVisitCount`, `outstandingAmount`, `awaitingLabCount`, `incompleteVisitCount`) mevcut verilerden hesaplanır; tablo, migration ve izin eklenmedi. Tanımlar, kapsam (hangi işlem ücretlendirilebilir), izin süzmesi ve gün sonu (D6) ile ortak kural: **`OPEN_ITEMS_API_CONTRACT.md`** (tek doğruluk kaynağı). Özet klinik geneli ve güncel durumdur; `localDate` ve hekim süzgecinden etkilenmez. `chargedAmount/allocatedAmount/outstandingAmount` ziyarete muayene üzerinden bağlı ücretleri de kapsar.

### Kapsam dışı (bu sürüm)

- Tedavi ve reçete için "açık/kapalı" durum alanı yoktur, uydurulmaz; lab bekliyor `LabResult.status = Requested` ile türetilir (madde 12, S2).
- Mevcut dashboard ve randevu raporları değişmez.

---

## 10) Hata kodları

| Kod | HTTP | Durum |
|-----|------|-------|
| `Visits.Validation` | 400 | Alan/kural doğrulaması (gerekçe eksik/kısa, hedef durum belirsiz, petId yok vb.) |
| `Visits.ClinicContextMismatch` | 400 | İstek `clinicId` ile aktif klinik bağlamı uyuşmuyor |
| `Visits.ClinicScopeRequired` | 400 | Bugün için klinik belirlenemedi |
| `Visits.AppointmentPetClinicMismatch` | 400 | Randevu ile `petId`/`clinicId` uyuşmuyor |
| `Visits.AppointmentCancelled` | 400 | İptal edilmiş randevuya geliş |
| `Visits.AppointmentNotScheduled` | 400 | Tamamlanmış (Visit'siz) randevuya geliş |
| `Visits.InvalidStatusTransition` | 400 | İzin verilmeyen geçiş |
| `Visits.HasExaminations` | 400 | Muayeneli Visit yanlış geliş işaretlenemez |
| `Visits.TodayLimitExceeded` | 400 | Bugün satır sınırı aşıldı |
| `Visits.NotFound` | 404 | Visit yok / yabancı kiracı / yanlış geliş işaretli (geçiş uçlarında) |
| `Visits.DuplicateActiveVisit` | 409 | Düzeltme veya geri almayla aynı hayvanda ikinci aktif Visit oluşacaktı |
| `Visits.DuplicateAppointmentVisit` | 409 | Geri almayla aynı randevuda ikinci Visit oluşacaktı |
| `Visits.NotOpen` | 409 | Tamamlanmış/yanlış geliş Visit'e muayene açılmaya çalışıldı; tamamlanmış gelişin acil işareti veya hazırlığı değiştirilmek istendi |
| `ExaminationTemplates.NotFound` | 404 | Hazırlıkta seçilen şablon yok veya başka kiracının |
| `Visits.ConcurrencyConflict` | 409 | Eşzamanlı güncelleme çözülemedi; istek tekrarlanmalı |
| `Examinations.VisitMismatch` | 400 | Muayene isteği Visit'in hayvanı/randevusuyla uyuşmuyor |
| `Clinics.AccessDenied`, `Clinics.NotFound`, `Pets.NotFound`, `Appointments.NotFound`, `Tenants.ContextMissing`, `Tenants.TenantInactive` | mevcut eşleme | Ortak kodlar |

Yetki yoksa mevcut politika yanıtı (`403`). Doğrulama (FluentValidation) hataları mevcut `Validation.FluentValidation` zarfıyla döner.

---

## 11) Veri ve okuma modeli

- **Yazma ve okuma tek kaynaktan:** Visit **komut veritabanında** (`Visits` tablosu; filtreli benzersiz indeksler madde 5). Domain kuralları `Visit` aggregate'i içindedir. Bugün sorgusu da komut veritabanından okunur: `Visits`, `Appointments`, `Pets`, `Clients`, `Species`, `Payments`, `Examinations`, `Hospitalizations`.
- **Neden Query DB read modeli yok:** Mevcut Query DB hattı her ortamda bayrakla kapalıdır (`QueryReadModels:*` hepsi `false`; `PetProjection` ve `PaymentProjection` `Enabled: false`; Staging'de `QueryConnection` boş). Bugün'ü bu hatta bağlamak dört projeksiyonun (randevu, hayvan, sahip, ödeme) açılıp backfill edilmesini zorunlu kılar ve varsayılan yapılandırmada Bugün'ü çalışmaz bırakır. Mevcut okuma yüzeylerinin deseni gibi komut veritabanı varsayılan yoldur; Query DB yolu ayrı bir iş olarak bayrakla eklenir (okuyucu arayüzü bunu mümkün kılar).
- **Outbox olayı yok:** Visit bu sürümde projeksiyon tüketicisi olmadığı için outbox'a olay yazmaz (tüketicisiz olaylar `OutboxMessages` tablosunda işlenmeden birikir).
- **Tutarlılık:** Bugün yazma ile aynı veritabanından okuduğu için geliş kaydı anında görünür.

---

## 12) Kararlar

- **D1 — Bugün'ün okuma kaynağı: komut veritabanı.** Gerekçe madde 11. Query DB read modeli/projeksiyon (ADR-009 uygulama etkisi) bu işin kapsamından çıkarıldı; Query DB okuması açıldığında ayrı iş olarak eklenir. Not: muayene randevuyu `Completed` yaptığında randevu outbox olayının üretilmemesi mevcut bir hatadır (randevu Query DB read modeli `Scheduled` kalır); Bugün bundan etkilenmez, ayrıca ele alınmalıdır.
- **K-A — Farklı niyetli tekrar geliş:** Hayvanın randevusuz aktif Visit'i varken aynı hayvanın randevusu için geliş denenirse mevcut Visit döner; randevu bağlanmaz.
- **S2 — Açık iş göstergesi:** Tedavi/reçete kayıtlarında açık-kapalı durumu yok, uydurulmaz. Lab istem/durum modeli (`Requested`) geldikten sonra Bugün'e **hesaplanan** açık iş göstergeleri eklendi (D2, `OPEN_ITEMS_API_CONTRACT.md`).
- **S3 — Yanlış geliş modeli:** Bakım durumuna 4. durum eklenmez; ayrı `isVoided` işareti (ADR "bakım durumu sade 3 durum" ile uyumlu).
- **S4 — Sorumlu hekim:** Opsiyonel; kiracıdaki aktif kliniğe atanmış `Veteriner` rolündeki kullanıcı. Görünen ad için `User.DisplayName` eklendi (boşsa e-posta türevi). Ayrıntı madde 3.1.
- **S5 — Geliş yaşam döngüsü ve hazırlık (CHECKIN-001…005, ADR-009 eki 2026-11-01):** Rakip zinciri Booked → Checked In → In Room → Visit Complete → Check Out mevcut modele eşlenir: planlı randevu satırı → `Waiting` (geldi) → `InProgress` (muayenede; muayene açılınca otomatik) → `Completed`. Yeni bakım durumu **eklenmez**. "Muayene odası" verisi tutulmaz (oda modeli yok; sorumlu hekim yeter). Check Out = tahsilat orkestrasyonu, CHECKOUT-001 ayrı iştir; ödeme bakım durumunu değiştirmez (ADR-009 madde 2). Gelişte hazırlık iki isteğe bağlı alandır (madde 4.5); fatura/teklif belgesi yoktur (ADR-012: ücret satırı + bakiye), geliş sonrası "Ücret ekle" Visit'e bağlı ücret açar, fiyatlı paketin tutarı tahmini ücret olarak gösterilir.

---

## 13) Deploy notu

- **İzinler (seed adımı gerekir):** Yeni `Visits.Read`, `Visits.Create`, `Visits.Update`, `Visits.Correct` izinleri **API açılışında gelmez**: API ne migration ne seed çalıştırır. İzinler yalnızca `dotnet run --project src/Backend.Veteriner.DbMigrator -- seed` (veya `all`) ile `Permissions` tablosuna yazılır ve `RolePermissionBindingSeeder` ile varsayılan rollere (Admin, Owner, ClinicAdmin, Veteriner, Sekreter; madde 2) bağlanır. Seed idempotenttir (mevcut kayıtları çoğaltmaz). Mevcut **özel roller** bu izinleri otomatik almaz; yöneticiler elle atamalıdır.
- **Oturum:** İzinler JWT'ye giriş (login), token yenileme (refresh) ve klinik seçimi (select-clinic) anında DB'den okunarak `permission` claim'i olarak eklenir. Seed sonrası mevcut oturumlar yeni izni **görmez**; kullanıcı çıkış-giriş yapmalıdır (frontend `Visits.Read` claim'ini bu yüzden bulamaz).
- **Migration:** `AddVisits` (`Visits` tablosu, filtreli benzersiz indeksler, `Examinations.VisitId`), `AddUserDisplayName` (`Users.DisplayName`, nullable), `AddVisitUrgency` (`Visits.IsUrgent`, `bit NOT NULL`, mevcut kayıtlar `false`) ve `AddVisitPreparation` (`Visits.ArrivalReason nvarchar(500)` ve `Visits.PreparedExaminationTemplateId`, ikisi de nullable; mevcut kayıtlar boş) komut veritabanına uygulanmalıdır. Query DB şeması değişmez.
- **Yapılandırma:** Yeni bayrak veya ayar yoktur.

---

## 14) Bilinen eksikler

- **Açık iş göstergeleri sınırlı:** Yalnız hesaplanan göstergeler vardır (ücret yok, ödeme bekliyor, lab bekliyor, tamamlanmamış geliş); tedavi/reçete için açık durum yoktur, kalem düzeyi ücret D4'tür (`OPEN_ITEMS_API_CONTRACT.md` madde 9).
- **Randevu outbox olayı yok:** Muayene randevuyu `Completed` yaptığında `appointment.completed.v1` olayı üretilmez; Query DB randevu read modeli `Scheduled` kalır. Bugün komut veritabanından okuduğu için etkilenmez; Query DB okuması açılmadan önce düzeltilmelidir.
- **Query DB read modeli yok:** Visit için projeksiyon ve Query DB okuması bu sürümde yoktur (D1); bayrakla ayrı iş olarak eklenecektir.
- **Hekim adı ve seçimi:** Randevu hekim alanı taşımaz, bu yüzden randevudan varsayılan hekim türetilmez. Kullanıcıların gerçek adı yalnızca `PUT /me/display-name` ile girilir; girilmeyenlerde e-posta türevi ad görünür. Admin/davet akışında ad girişi yoktur. `GET /tenants/{id}/members` hâlâ e-posta türevi adı döner (bu işte değiştirilmedi).
- **Ödeme göstergesi:** Yalnızca tahsilat kaydının varlığını söyler; borç/bakiye temel finans (Aşama 3) sonrasıdır.
- **Visit başına çoklu muayene:** Aynı Visit’e (ve aynı randevuya) birden fazla muayene açılabilir; tek muayene kuralı ürün kararıdır (K4) ve eklenmemiştir. Çift kayıt riskini istemci `GET /examinations?visitId=` ile mevcut muayeneyi açarak azaltır.
