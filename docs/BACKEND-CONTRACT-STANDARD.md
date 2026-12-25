# Backend Contract Standardı

## 1) Amaç

Bu doküman, backend-frontend contract uyumunu kalıcı bir ekip standardına dönüştürmek için hazırlanmıştır.

Hedeflenen problemler:
- Endpoint, DTO, enum, validation ve hata sözleşmelerinde zamanla oluşan drift.
- Frontend’in backend davranışını tahmin ederek geliştirme yapmak zorunda kalması.
- OpenAPI çıktısının gerçek davranıştan ayrışması nedeniyle type-generation riskleri.

Bu standardın amacı:
- Backend’i tek doğruluk kaynağı haline getirmek.
- Contract değişikliklerini kontrollü, ölçülebilir ve geriye dönük yönetmek.
- Frontend etkisini sürümleme ve deprecate süreciyle güvenli yönetmek.

---

## 2) Temel İlkeler

1. **Backend contract tek doğruluk kaynağıdır.**  
   Endpoint path, HTTP method, request/response şeması, enum, validation ve error code backend tarafından belirlenir.

2. **Request/response canonical olmalıdır.**  
   Aynı iş için tek alan adı kullanılmalıdır; birden fazla isimle aynı alan taşınmamalıdır.

3. **Generic `BadRequest` yaklaşımı kullanılmamalıdır.**  
   Hatalar mümkün olduğunca `Result/Result<T> + ToActionResult` ile standardize edilmelidir.

4. **Route ID source-of-truth kuralı zorunludur.**  
   `PUT/PATCH/DELETE /{id}` akışlarında route id esas kaynaktır.

5. **Enum contract açık ve tekil olmalıdır.**  
   Enum’ların JSON temsili (numeric/string) net olmalı, OpenAPI’da doğru görünmelidir.

6. **Context alanları context-first yönetilmelidir.**  
   `tenant_id` ve `clinic_id` gibi alanlar öncelikle request context’ten çözülmelidir.

7. **Swagger/OpenAPI gerçek davranışı yansıtmalıdır.**  
   Required/nullability, response tipleri ve hata sözleşmeleri kodla birebir olmalıdır.

8. **Her contract değişikliğinde frontend etki analizi zorunludur.**  
   Etkilenen endpoint, DTO, enum, validation ve smoke test maddeleri dokümante edilmelidir.

---

## 3) Kısa Ekip Kuralları

### 3.1 DTO İsimlendirme
- Body modelleri: `CreateXxxBody`, `UpdateXxxBody`
- Response modelleri: `XxxDetailDto`, `XxxListItemDto`, `XxxCreatedDto`
- Command/Query: API sözleşmesini yansıtan açık ve tek anlamlı alan adları

### 3.2 Request/Response Ayrımı
- API body modeli ile uygulama komutları gerektiğinde ayrıştırılmalıdır.
- Controller mapping açık olmalı; gizli alias dönüşümlerinden kaçınılmalıdır.

### 3.3 Result / ProblemDetails Standardı
- Controller dönüşleri mümkün olduğunca `Result` tabanlı olmalıdır.
- `ProblemDetails` içinde business kodu (`extensions.code`) bulunmalıdır.
- Aynı hata türü modüller arasında aynı envelope yapısıyla dönmelidir.

### 3.4 `*.RouteIdMismatch` Standardı
- Update akışlarında:
  - Route id yoksa istek geçersizdir.
  - Body id boşsa route id command’e enjekte edilir.
  - Body id dolu ve route ile farklıysa `*.RouteIdMismatch` döndürülür.

### 3.5 Enum Standardı
- Proje genelinde enum JSON temsili tek olmalıdır (şu an: numeric).
- OpenAPI enum şeması bu kararı net göstermelidir.
- Enum parse/validation davranışı list/query akışlarında da tutarlı olmalıdır.

### 3.6 Alias Alan Yönetimi
- Yeni alias eklenmez.
- Mevcut alias’lar için deprecate planı zorunludur:
  1) duyur,
  2) ölç (telemetri/log),
  3) kaldır.

### 3.7 `clinicId` / `tenantId` Ownership
- `tenantId`: context-first.
- `clinicId`: context-first.
- Body’de varsa yalnızca uyumsuzluk kontrolü için kullanılır; context ile çelişirse açık hata kodu döndürülür.

### 3.8 Yeni permission kodları ve JWT
- `PermissionCatalog`’a eklenen kodlar uygulama açılışında `PermissionSeeder` + (Admin için) `AdminClaimSeeder` ile DB ve rol bağlarına yansır.
- Access token içindeki `permission` claim’leri **login / refresh / select-clinic** sırasında DB’den okunur; deploy sonrası veya seed sonrası **eski token’da yeni kodlar yoktur** — kullanıcıların **refresh veya yeniden login** ile token alması gerekir (403 Forbidden, policy eksik).
- `IntegrationTests` ortamında `CustomWebApplicationFactory`, production ile aynı Admin permission zincirini uygular (`PermissionSeeder` + `AdminClaimSeeder`); aksi halde test admin’i yalnızca dar Outbox claim’ine sahip kalır.

---

## 4) Modül Bazlı Mevcut Durum Özeti

| Modül | Mevcut durum | Riskli alanlar | Gerekli standardizasyon | Öncelik | Frontend etkisi |
|---|---|---|---|---|---|
| Auth | `Result` + `ToActionResult` + açık DTO (`LoginResultDto`, `AuthActionResultDto`); logout akışı da aynı hatta | Eski istemciler `ProblemDetails.title` metninde değişiklik görebilir (`ResultExtensions`) | Faz 0: auth endpoint’leri tek sözleşmeye alındı; drift için bu doküman §9 | Tamamlandı (Faz 0) | Orta (title gösterimi) |
| Clinics | CRUD + list (§16.6 Appointments dışındaki core); klinik ayarları update/activate/deactivate (§25); `Clinics.Update` permission | Create response yalnız `Guid` | Create response DTO standardı | P2 | Düşük |
| Clients | CRUD + liste (§18.5); `recent-summary` + `payment-summary` (§19) | Düşük | CRUD contract Sprint 2 ile netleştirildi | P2 | Düşük |
| Pets | CRUD + liste (§16.5); `history-summary` (§17) | Create yanıtı çıplak `Guid` (§16.5) | Create DTO standardı P2 | P2 | Düşük |
| Appointments | CRUD + liste/lifecycle (§16.6) | Null-body ve bazı hata dallarında envelope farklılaşma riski | Appointments contract Sprint 2 ile netleştirildi | P1 | Orta |
| Examinations | Kanonik `visitReason`; yazmada opsiyonel legacy `complaint` (Faz 0 / Adım 3; §11); muayene detay `related-summary` (§18) | — | İstemciler `visitReason` kullanmalı | Tamamlandı (Faz 0) | Orta (alias kaldırma takvimi) |
| Vaccinations | Clinic context entegrasyonu var | `clinicId` ownership algısı modüller arası tutarsız | Context-first kuralını açık ve tek hale getirme | P1 | Orta |
| Payments | Create/update/list/detail DTO + `PaymentsContractSchemaFilter` ile OpenAPI hizalı (Faz 0 / Adım 4; §12) | İş kuralı: clinic/müşteri/hayvan tutarlılığı | Context-first klinik uyumu operasyonel | Tamamlandı (Faz 0) | Orta (typegen) |
| Treatments | List/detail/create/update DTO + `TreatmentsContractSchemaFilter`; muayene ile isteğe bağlı ilişki (§13) | Examination clinic/pet tutarlılığı; tarih penceresi | Examinations ile aynı liste/search örüntüsü | Tamamlandı (v1 omurga) | Orta (typegen) |
| Prescriptions | List/detail/create/update DTO + `PrescriptionsContractSchemaFilter`; isteğe bağlı examination + treatment (§14) | İkili referansta examination–treatment tutarlılığı; tarih penceresi | Treatments ile aynı liste/search örüntüsü | Tamamlandı (v1 omurga) | Orta (typegen) |
| Lab Results | List/detail/create/update DTO + `LabResultsContractSchemaFilter`; isteğe bağlı examination (§15); tek kayıt (satır analiz yok) | Examination clinic/pet tutarlılığı; `resultDateUtc` penceresi | Prescriptions/treatments ile aynı liste/search örüntüsü | Tamamlandı (v1 omurga) | Orta (typegen) |
| Hospitalizations | List/detail/create/update + discharge; `HospitalizationsContractSchemaFilter` (§16); isteğe bağlı examination; aktif yatış tekilliği | Aynı pet+klinikte çift aktif yatış; taburcu sonrası update yok; tarih/plan kuralları | LabResults ile aynı liste/search; `activeOnly` filtresi | Tamamlandı (v1 omurga) | Orta (typegen) |
| Dashboard | `summary` + `finance-summary` (§19); contract + klinik scope kuralları (§27) | Klinik seçiliyken Client/Pet alanları Appointment üzerinden çözümlenir; mixed-currency finans henüz yok | Dashboard contract (§27), OpenAPI required alanları ve klinik scope semantiği | P2 | Düşük (aktif klinik değiştiğinde toplamlar daralır) |
| Reports (Payments) | `GET …/reports/payments` + `…/export` CSV + `…/export-xlsx` XLSX (§28); `Payments.Read` | Dashboard ile birleştirilmez; ortak tavanlar §27A | Filtre kümesi `PaymentsFiltered*`; UTC aralığı §28 | Tamamlandı (6C.1 + XLSX) | Orta (yeni panel ekranı) |
| Reports (Appointments) | `GET …/reports/appointments` + `…/export` CSV + `…/export-xlsx` XLSX (§29); `Appointments.Read` | Dashboard ile birleştirilmez; ortak tavanlar §27A | Filtre kümesi `AppointmentsReport*`; semantik §29 | Tamamlandı (6C.2) | Orta (ikinci panel raporu) |
| Reports (Examinations) | `GET …/reports/examinations` + `…/export` CSV + `…/export-xlsx` XLSX (§30); `Examinations.Read` | Dashboard ile birleştirilmez; ortak tavanlar §27A | Filtre kümesi `ExaminationsReport*`; semantik §30 | Tamamlandı (6C.3) | Orta (üçüncü panel raporu) |
| Reports (Vaccinations) | `GET …/reports/vaccinations` + `…/export` CSV + `…/export-xlsx` XLSX (§31); `Vaccinations.Read` | Dashboard ile birleştirilmez; ortak tavanlar §27A; rapor tarih ekseni §31 | Filtre kümesi `VaccinationsReport*`; semantik §31 | Tamamlandı (6C.4) | Orta (dördüncü panel raporu) |
| Tenants | `subscription-summary` (§20); `POST …/invites` (§22); `GET …/members` + `GET …/invites` listeleri (§22.6); invite detail/cancel/resend (§22.7); üye detayı `GET …/members/{memberId}` (§22.8); üye rol atama/çıkarma `POST/DELETE …/members/{memberId}/roles/{operationClaimId}` (§22.9); üye klinik atama/çıkarma `POST/DELETE …/members/{memberId}/clinics/{clinicId}` (§22.10); tenant paneli üye adı display fallback (§22.11); tenant-scoped kurum ayarları `PUT …/settings` (§26); kiracı başına `TenantSubscriptions` + `TenantInvites` | `Tenants.InviteCreate`; plan `maxUsers` + koltuk sayımı; whitelist rol atama | Davet/limit drift; token URL encoding; kalıcı `User.Name` alanı eksikliği (§22.11) | P1 | Orta (join ekranı + tenant panel üye/davet listesi + davet yaşam döngüsü + üye detayı + rol/klinik atama + kurum adı düzenleme + üye adı display fallback) |
| Species | CRUD + liste (§16.4) | Düşük | Dokümantasyon drift riski | P3 | Düşük |
| Breeds | CRUD + liste (§16.4.1) | Düşük | Dokümantasyon drift riski | P3 | Düşük |

**Clients (müşteri detay özeti):** `GET /api/v1/clients/{id}/recent-summary` — `Clients.Read`; tek yanıtta `ClientRecentSummaryDto` (`recentAppointments`, `recentExaminations`). Kayıtlar yalnız route’taki müşterinin **pet’lerine** aittir; sıra en yeni tarih önce; her blok en fazla **10** kayıt (`ClientRecentSummaryConstants`). Aktif klinik bağlamı (`IClinicContext`) varsa randevu ve muayene listeleri bu **kliniğe** indirgenir. Müşteri tenant dışı / yoksa `Clients.NotFound`. OpenAPI: `ClientsContractSchemaFilter`.

**Clients (müşteri ödeme özeti — Finance+ v1):** `GET /api/v1/clients/{id}/payment-summary` — `Clients.Read`; `ClientPaymentSummaryDto` (`totalPaymentsCount`, `totalPaidAmount`, `currencyTotals`, `lastPaymentAtUtc`, `recentPayments`). Yalnız route’taki **müşterinin** ödemeleri; `recentPayments` en fazla **10** (`ClientPaymentSummaryConstants`); sıra `paidAtUtc` en yeni önce. `totalPaidAmount` tek para birimi olduğunda o birimin toplamı; aksi halde **0** — çoklu birim için `currencyTotals` esas. Aktif klinik bağlamı varsa ödemeler bu kliniğe indirgenir. Müşteri yoksa `Clients.NotFound`. Ayrıntı §19.

**Pets (CRUD + liste):** `POST/PUT/GET /api/v1/pets` ve sayfalı liste — sözleşme özeti **§16.5** (DTO farkları, hata kodları, `POST` gövdesi `Guid`, abonelik yazma notu).

**Pets (hayvan detay geçmiş özeti):** `GET /api/v1/pets/{id}/history-summary` — `Pets.Read`; tek yanıtta `PetHistorySummaryDto` (`recentAppointments`, `recentExaminations`, `recentTreatments`, `recentPrescriptions`, `recentLabResults`, `recentHospitalizations`, `recentPayments`) + üst düzey `petId`, `petName`, `clientId`, `clientName`. Kayıtlar yalnız route’taki **pet**’e aittir; sıra en yeni tarih önce; her blok en fazla **10** kayıt (`PetHistorySummaryConstants`). Aktif klinik bağlamı (`IClinicContext`) varsa tüm bloklar bu **kliniğe** indirgenir; yoksa tenant içindeki tüm klinikler. Pet tenant’ta yoksa `Pets.NotFound`. OpenAPI: `PetsContractSchemaFilter`. Ayrıntı §17.

---

## 5) Öncelikli Refactor Backlog

### P0 (hemen)
- **Auth:** ~~Controller dönüşlerini tek `Result/ProblemDetails` hattına çekmek.~~ (Faz 0 / Adım 1 tamamlandı; ayrıntı §9.)
- **Examinations:** ~~`complaint` alias’ı için deprecate planı ve kaldırma takvimi.~~ (Faz 0 / Adım 3: `visitReason` canonical + istekte `complaint` kabul; §11.)
- **Payments:** ~~OpenAPI required/nullability sözleşmesini gerçek validation ile birebir eşitlemek.~~ (Faz 0 / Adım 4 — §12.)
- **Cross-module:** `clinicId` ownership standardını tek kurala bağlamak (context-first).

### P1
- Appointments / Vaccinations / Payments / Examinations hata envelope’unu modüller arası tekilleştirmek.
- List/query validator’larında enum ve boş GUID edge-case’lerini netleştirmek.
- Context-body mismatch hata kodlarını modüller arasında isimlendirme standardına bağlamak.

### P2
- Create endpoint dönüşlerinde `Guid` yerine anlamlı response DTO standardı.
- Swagger response örnekleri ve hata kodu dokümantasyonunu güçlendirmek.

### P3
- Düşük riskli naming ve dokümantasyon tutarlılığı iyileştirmeleri (Species/Breeds vb.).

---

## 6) OpenAPI / Type-Generation Readiness

### Hazır (yakın)
- Clients (liste + `recent-summary` + `payment-summary`: `ClientsContractSchemaFilter` — §19)
- Species (§16.4)
- Breeds (§16.4.1)
- Dashboard (`summary` + `finance-summary`: `DashboardContractSchemaFilter` — §19)
- Payments (Faz 0: §12 — şema/required/nullability)
- Treatments (§13 — şema/required/nullability)
- Prescriptions (§14 — şema/required/nullability)
- Lab Results (§15 — şema/required/nullability)
- Hospitalizations (§16 — şema/required/nullability)
- Pets (CRUD/liste §16.5 + pet detay `history-summary` §17: `PetsContractSchemaFilter`)
- Examinations (liste + muayene detay `related-summary`: `ExaminationsContractSchemaFilter` — §18)

### Kısmi Hazır
- Clinics
- Appointments
- Vaccinations

### Önce Contract Temizliği Gerekli
- ~~Auth~~ (Faz 0: login/refresh/select-clinic/logout hattı standardize; §9)
- ~~Examinations~~ (Faz 0: `visitReason` / `complaint` §11)
- ~~Payments~~ (Faz 0: §12)

### Neden modül modül geçiş?
- Her modülün sözleşme olgunluğu farklıdır.
- Tek seferde type-generation, düşük olgun modüllerde kırılma riskini büyütür.
- Modül bazlı geçişte her adımda contract doğrulama + smoke test yapılabilir.

---

## 7) Önerilen Çalışma Süreci

### 7.1 Contract değişikliğinde zorunlu yazılacaklar
- Değişen endpoint(ler)
- Request/response alan farkları
- Error code farkları
- Enum etkisi
- Geriye dönük uyumluluk notu (var/yok)

### 7.2 Frontend impact dokümantasyonu
- Etkilenen ekran/modül listesi
- Değişen type alanları
- Mapping veya validasyon değişiklikleri
- Rollout/deprecate tarihi

### 7.3 Smoke test maddeleri
- Başarılı senaryo (happy path)
- Route/body mismatch senaryosu
- Validation hata senaryosu
- ProblemDetails alanları (`status/title/detail/code`) doğrulaması
- Enum parse/doğrulama senaryosu

### 7.4 Release / Deprecate / Remove sırası
1. **Release:** Yeni canonical contract eklenir, eski kullanım izlenir.
2. **Deprecate:** Eski alan/akış için resmi deprecate ilanı.
3. **Remove:** Süre dolunca alias/eski alan kaldırılır.

---

## 8) Kısa Sonuç

Bu doküman, backend contract kararlarının ekip genelinde tek referans metin üzerinden yönetilmesini sağlar.  
Öncelikli uygulanması gereken kararlar:
- Auth hata/response standardizasyonu,
- ~~Examinations alias deprecate planı~~ (Faz 0 / Adım 3 — §11),
- ~~Payments OpenAPI doğruluğu~~ (Faz 0 / Adım 4 — §12),
- Context-first `clinicId/tenantId` ownership kuralının modüller arası tekilleştirilmesi.

Doküman, yeni endpoint geliştirmelerinde ve mevcut endpoint refactorlarında zorunlu checklist olarak kullanılmalıdır.

---

## 9) Auth modülü — kanonik sözleşme (API v1)

**Başarı (200):** Tüm token üreten uçlar aynı gövde şemasını kullanır: `LoginResultDto` → JSON alanları `accessToken`, `refreshToken`, `expiresAt`, `resolvedTenantId`, `tenantMembershipCount` (login’de sayım; refresh/select-clinic’te çoğunlukla `null`).

| Endpoint | Başarı gövdesi | Not |
|----------|----------------|-----|
| `POST .../auth/login` | `LoginResultDto` | FluentValidation / boş JSON → `ValidationProblemDetails` veya controller `Auth.Validation.*` + `Result` |
| `POST .../auth/refresh` | `LoginResultDto` | Eksik `refreshToken` → `Auth.Validation.RefreshTokenRequired`. Oturumdaki klinik pasifse ya da kullanıcının o kliniğe ataması kalktıysa (tenant-wide roller hariç; `select-clinic` ile aynı kural) → `400 Auth.ClinicSelectionRequired`, token üretilmez |
| `POST .../auth/select-clinic` | `LoginResultDto` | Geçersiz gövde → `Auth.Validation.SelectClinicRequestInvalid` |
| `POST .../auth/logout` | `AuthActionResultDto` (`success`, isteğe bağlı `message`) | Boş/eksik refresh → idempotent başarı + açıklayıcı `message` |
| `POST .../auth/logout-all` | `AuthActionResultDto` | |

**İş kuralı / yetki hataları (`Result` → `ToActionResult`):** `application/problem+json`; `extensions.code` (ör. `Auth.Unauthorized.*`, `Tenants.NotFound`), `traceId`, `correlationId`, `timestampUtc`, `instance`. `title` HTTP durumuna ve koda göre ayarlanır (doğrulama kodları: «Doğrulama hatası»; 401: «Yetkisiz erişim»; vb.) — ayrıntı: `ResultExtensions.MapFailure`.

**Validation (FluentValidation / model state):** `ValidationProblemDetails`; `extensions.code` = `Validation.FluentValidation` veya `Validation.ModelStateInvalid`; alan hataları `errors` sözlüğünde.

**Throttle (429):** Rate limiter `ProblemDetails`; `extensions.code` = `RateLimit.Exceeded`; `retryAfterSeconds` (varsa).

**Önemli iş kodları (örnek):** `Auth.Unauthorized.InvalidCredentials`, `Auth.Unauthorized.RefreshTokenNotFound`, `Auth.Unauthorized.RefreshTokenExpired`, `Auth.Unauthorized.RefreshTokenReused`, `Auth.ClinicNotFound`, `Auth.UserClinicNotAssigned`, `Tenants.TenantInactive`, `Auth.UserMultipleTenantsForbidden`.

Ayrıntılı alan ve iş kuralları için bkz. `docs/AUTH_TENANT_CONTRACT.md`.

---

## 10) Liste endpoint’leri — `search` (Faz 0 / Adım 2)

**Ortak kurallar**

- Kanonik query parametre adı: **`search`**. `PageRequest` ile bağlanan listelerde ayrıca **`page.search`** kullanılabilir; **üst düzey `search` doluysa** (trim sonrası) o değer kullanılır (`PageRequestQuery.WithMergedSearch`).
- Normalizasyon: `ListQueryTextSearch.Normalize` (trim, max 200 karakter); SQL `LIKE` için `%term%` ve joker kaçışı (`ListQueryTextSearch.BuildContainsLikePattern`).
- **Sort/order:** Çoğu listede `PageRequest.Sort` / `Order` **işlenmez** (controller özetlerinde belirtilir). **Klinik listeler** (randevu, muayene, aşı, tedavi, reçete, lab, yatış) **beyaz liste** uygular (`ListSortCatalog`, kural tek yerde):
  - `sort` büyük/küçük harf duyarsız; listede olmayan değer → **400** (`Validation.FluentValidation`). `order` yalnız `asc` | `desc`, diğer değer → 400; `sort` dolu ve `order` boşsa `desc`.
  - `sort` **boşsa** liste bugünkü varsayılan sırasını aynen korur ve `order` yok sayılır.
  - Eşitlikte `id` aynı yönde kırıcıdır.

  | Liste | İzinli `sort` | Varsayılan (sort yok) |
  |---|---|---|
  | `GET /api/v1/appointments` | `scheduledAtUtc` | `scheduledAtUtc` azalan |
  | `GET /api/v1/examinations` | `examinedAtUtc` (eş ad: `examinationDateUtc`) | `examinedAtUtc` azalan |
  | `GET /api/v1/vaccinations` | `dueAtUtc` (eş ad: `nextDueAtUtc`), `appliedAtUtc` — seçilen tarihi boş kayıtlar **her iki yönde sonda** | birleşik tarih (`AppliedAtUtc ?? DueAtUtc`) azalan |
  | `GET /api/v1/treatments` | `treatmentDateUtc` | `treatmentDateUtc` azalan (`active=true` iken: `followUpDateUtc` artan) |
  | `GET /api/v1/prescriptions` | `prescribedAtUtc` | `prescribedAtUtc` azalan |
  | `GET /api/v1/lab-results` | `requestedAtUtc` | `requestedAtUtc` azalan |
  | `GET /api/v1/hospitalizations` | `admittedAtUtc` | `admittedAtUtc` azalan |

  Eş adlar (`examinationDateUtc`, `nextDueAtUtc`) frontend panosunun (dashboard) bugün gönderdiği değerlerle geriye uyumluluk içindir; yeni istemciler kanonik adı kullanmalıdır.
- **Müşteri süzgeci (`clientId`):** Randevu, muayene ve aşı listelerinde opsiyonel `clientId` — yalnız o müşterinin (kiracı içindeki) hayvanlarına ait kayıtlar (`ClientListPetIds`; randevu Query read-model yolunda satırdaki `ClientId`). Diğer süzgeçler ve `search` ile **AND**. Müşterinin hayvanı yoksa / müşteri başka kiracıdaysa **boş sayfa** (200, hata değil). `Guid.Empty` → 400.
- **Kiracı:** `ITenantContext.TenantId` zorunlu; klinik bağlamı olan listelerde `clinicId` istek parametresi ile JWT/header clinic uyumsuzluğunda iş kuralı hatası.

| Modül | GET endpoint | `search` | Metin hangi alanlarda |
|--------|----------------|----------|------------------------|
| Clients | `GET /api/v1/clients` | Evet | `FullName`, `Email`, `Phone`, `PhoneNormalized` |
| Pets | `GET /api/v1/pets` | Evet | Hayvan: `Name`, `Breed`, `Species.Name`, `BreedRef.Name`; müşteri metni: `ClientsByTenantTextSearchSpec` ile eşleşen sahiplerin petleri. **AND** `clientId`, `speciesId` filtreleri. |
| Appointments | `GET /api/v1/appointments` | Evet | Randevu `Notes`; pet id’ler: müşteri metni + hayvan metin alanları (`PetsByTenantTextFieldsSearchSpec` ile hayvan listesi ile aynı küme). **AND** `clinicId`, **`clientId`**, `petId`, `status`, tarih aralığı. **Sıralama:** `sort`/`order` yalnızca `ScheduledAtUtc` + `asc`/`desc`; sort yoksa en yeni üstte. |
| Examinations | `GET /api/v1/examinations` | Evet | `VisitReason`, `Findings`, `Assessment`, `Notes`; pet id’ler: müşteri + hayvan metin (yukarıdaki gibi). **AND** `clinicId`, **`clientId`**, `petId`, **`appointmentId`** (randevuya bağlı muayene), `visitId`, `dateFromUtc`, `dateToUtc` (hepsi AND). **Sıralama:** yukarıdaki beyaz liste. |
| Vaccinations | `GET /api/v1/vaccinations` | Evet | `VaccineName`, `Notes`; pet id’ler: müşteri + hayvan metin. **AND** klinik/**müşteri**/pet/durum/tarih filtreleri (birleşik `dateFromUtc`/`dateToUtc` dahil, §11.2). **Sıralama:** yukarıdaki beyaz liste. |
| Payments | `GET /api/v1/payments` | Evet | `Notes`, `Currency`; eşleşen `ClientId` / `PetId` ön kümesi (müşteri metni + `PetsByTenantTextFieldsSearchSpec`). **AND** klinik, müşteri, hayvan, yöntem, ödeme tarihi. |
| Treatments | `GET /api/v1/treatments` | Evet | `Title`, `Description`, `Notes`; pet id’ler: müşteri + hayvan metin (examinations ile aynı `ListSearchPetIds` örüntüsü). **AND** `clinicId`, `petId`, `dateFromUtc`, `dateToUtc`, `active` (liste query). |
| Prescriptions | `GET /api/v1/prescriptions` | Evet | `Title`, `Content`, `Notes`; pet id’ler: müşteri + hayvan metin (`ListSearchPetIds`). **AND** `clinicId`, `petId`, `dateFromUtc`, `dateToUtc`. |
| Lab Results | `GET /api/v1/lab-results` | Evet | `TestName`, `ResultText`, `Interpretation`, `Notes`; pet id’ler: müşteri + hayvan metin (`ListSearchPetIds`). **AND** `clinicId`, `petId`, `dateFromUtc`, `dateToUtc` (`requestedAtUtc` üzerinden, §15). |
| Hospitalizations | `GET /api/v1/hospitalizations` | Evet | `Reason`, `Notes`; pet id’ler: müşteri + hayvan metin (`ListSearchPetIds`). **AND** `clinicId`, `petId`, **`activeOnly`** (`true` = yalnız açık yatış, `false` = yalnız taburcu), `dateFromUtc`, `dateToUtc` (`admittedAtUtc` üzerinden). |

**Performans notu:** `LIKE '%...%'` ve çok kiracılı indeks kullanımı; arama terimi uzunluğu üst sınırlı; pet tarafında ön liste id’leri ile `Contains` birleşimi kullanılır.

---

## 11) Examinations — `visitReason` / `complaint` (Faz 0 / Adım 3)

**Kanonik alan:** `visitReason` (domain, komutlar, yanıt DTO’ları, liste/detay). Türkçe ürün adı: başvuru nedeni.

**Legacy (yalnızca istek gövdesi):** JSON property `complaint` — eski istemciler için kabul edilir. Çözümleme: `ExaminationVisitReasonResolver.Resolve(visitReason, complaint)`:

- `visitReason` doluysa (trim sonrası) **yalnızca bu** kullanılır; `complaint` yok sayılır.
- `visitReason` boş/whitespace ve `complaint` doluysa `complaint` (trim) kullanılır.
- İkisi de boşsa validasyon (`VisitReason` zorunlu, max 2000) devreye girer.

**Yanıt:** `ExaminationDetailDto` / `ExaminationListItemDto` yalnızca **`visitReason`** döner; `complaint` **yok**.

**OpenAPI:** `CreateExaminationBody` / `UpdateExaminationBody` şemasında her iki property görünür; `complaint` açıklamasında DEPRECATED. Kaldırma **hedefi:** en az 12 ay uyarı sonrası veya iki major API sürümü (ör. 2027-Q1 — ekip sprint planına göre netleştirilir); kaldırılmadan önce istemci telemetri/usage kontrolü önerilir.

**Frontend:** Form ve state tek alan: `visitReason`. Eski `complaint` gönderen kodlar kademeli kaldırılabilir; yeni kod yalnızca `visitReason` kullanmalı.

**Liste `GET /api/v1/examinations`:** `PageRequest` (`page`, `pageSize`, `search` / `page.search`), opsiyonel `clinicId`, **`clientId`** (müşterinin hayvanları; §10), `petId`, **`appointmentId`** (`Examination.AppointmentId` eşitliği; randevu detayından doğrudan muayene listesi için), `dateFromUtc`, `dateToUtc`. Tüm yapılandırılmış filtreler birbiri ile **AND**; `search` doluysa mevcut metin + pet kümesi kuralları bu filtrelerle **AND** birleşir. `sort=examinedAtUtc` (eş ad `examinationDateUtc`) + `order=asc|desc`; sort yoksa en yeni üstte (§10 beyaz liste). Boş GUID filtre değerleri 400 (validasyon).

### 11.1) Examinations — CRUD / list / detail / update sözleşmesi

**Endpoint ve yetki:**

- `POST /api/v1/examinations` → `Examinations.Create`, başarı `201 Created`, gövde **çıplak `Guid`** (oluşan `id`).
- `PUT /api/v1/examinations/{id}` → `Examinations.Update`, başarı `204 NoContent`.
- `GET /api/v1/examinations/{id}` → `Examinations.Read`, başarı `200` + `ExaminationDetailDto`.
- `GET /api/v1/examinations` → `Examinations.Read`, başarı `200` + `PagedResult<ExaminationListItemDto>`.
- `GET /api/v1/examinations/{id}/related-summary` → `Examinations.Read`, başarı `200` + `ExaminationRelatedSummaryDto` (ilişkili tedavi/reçete/lab/yatış/ödeme özetleri).

**Kanonik/legacy alanlar:**

- Kanonik request/response alanı `visitReason`.
- Legacy `complaint` yalnızca request body’de kabul edilir; `visitReason` doluysa `complaint` yok sayılır.
- Response DTO’ları (`ExaminationDetailDto`, `ExaminationListItemDto`) yalnızca `visitReason` döner; `complaint` dönmez.

**Create/Update iş kuralları (davranış):**

- `tenantId` yalnızca `ITenantContext` üzerinden çözülür; context yoksa `Tenants.ContextMissing`.
- `appointmentId` varsa `clinicId` ve `petId` randevu ile tutarlı olmalıdır; aksi `Examinations.AppointmentPetClinicMismatch`.
- `appointmentId` yoksa create tarafında `clinicId` + `petId` zorunlu (`Examinations.Validation`).
- Aktif clinic context varsa ve request `clinicId` ile çakışıyorsa `Examinations.ClinicContextMismatch`.
- Create/Update yolunda `clinicId`/`petId` tenant içinde bulunamazsa sırasıyla `Clinics.NotFound` / `Pets.NotFound`.
- `appointmentId` bulunamaz veya tenant dışıysa `Appointments.NotFound`.
- **Appointment auto-complete (Create):** `appointmentId` doluyken muayene başarıyla oluşturulursa, aynı uygulama çağrısında bağlı randevu otomatik tamamlanır. Durum matrisi: `Scheduled → Completed`, `Completed → no-op`, `Cancelled → fail (`Examinations.AppointmentCancelled`)` — iptal edilmiş randevuya muayene oluşturulmasına izin verilmez. Ayrıntılar için bkz. §16.6 "Muayene oluşturulunca otomatik tamamlanma". Ödeme akışı (`POST /api/v1/payments`) randevu durumuna dokunmaz.

**UTC normalization ve examined window:**

- `ExaminedAtUtc` `DateTimeKind` ne olursa olsun önce UTC’ye normalize edilir (`ToUniversalTime` / `SpecifyKind`).
- Pencere kuralı (`ExaminationExaminedAtWindow`): en fazla **7 gün geçmiş**, en fazla **2 yıl ileri**.
- İhlal kodları: `Examinations.ExaminedTooFarInPast`, `Examinations.ExaminedTooFarInFuture`.

**List/Detail DTO farkları:**

- Liste öğesi `ExaminationListItemDto`: özet alanlar (`id`, `clinicId`, `petId`, `petName`, `clientId`, `clientName`, `appointmentId`, `examinedAtUtc`, `visitReason`).
- Detay `ExaminationDetailDto`: liste alanlarına ek olarak `tenantId`, `findings`, `assessment`, `notes`, `createdAtUtc`, `updatedAtUtc`.
- Pet/client lookup bulunamazsa isim alanları boş string fallback ile döner (davranış korunur).

**Update route/body kuralı:**

- `PUT` body içindeki `id` opsiyoneldir; doluysa route `id` ile aynı olmalıdır.
- Uyumsuzlukta `409 Conflict` + `extensions.code = Examinations.RouteIdMismatch`.

**ProblemDetails / hata kodları:**

- Validasyon (FluentValidation/model state) → `400 ValidationProblemDetails`.
- İş kuralı hataları `Result` üzerinden `ProblemDetails` + `extensions.code` ile döner.
- Sık kodlar: `Examinations.NotFound`, `Examinations.Validation`, `Examinations.ClinicContextMismatch`, `Examinations.AppointmentPetClinicMismatch`, `Examinations.AppointmentCancelled`, `Appointments.NotFound`, `Clinics.NotFound`, `Pets.NotFound`, `Tenants.TenantInactive`.

### 11.2) Vaccinations — CRUD / list / detail / update sözleşmesi

**Endpoint ve yetki:**

- `POST /api/v1/vaccinations` → `Vaccinations.Create`, başarı `201 Created`, gövde **çıplak `Guid`** (oluşan `id`). **Opsiyonel `productId` (+ `quantity`, `batchId`, `requestId`) verilirse** aynı işlemde stoktan düşen uygulama da yazılır ve ayrıca `Administrations.Create` gerekir; yanıt `{ created, id, administration, stock }` olur, `requestId` tekrarında 200. Kurallar ve iptal tutarlılığı: `ADMINISTRATIONS_API_CONTRACT.md` bölüm 9.
- `PUT /api/v1/vaccinations/{id}` → `Vaccinations.Update`, başarı `204 NoContent`.
- `GET /api/v1/vaccinations/{id}` → `Vaccinations.Read`, başarı `200` + `VaccinationDetailDto`.
- `GET /api/v1/vaccinations` → `Vaccinations.Read`, başarı `200` + `PagedResult<VaccinationListItemDto>`. Opsiyonel süzgeç `examinationId` (Guid): yalnız `Vaccination.ExaminationId` bu değere eşit kayıtlar; kiracı ve klinik kapsamı süzgeçten bağımsız uygulanır (başka kiracı/klinik muayene kimliği boş sayfa döner, hata değil). Diğer süzgeçlerle AND. `clientId`, birleşik `dateFromUtc`/`dateToUtc` ve `sort`/`order` için aşağıdaki liste bölümüne bakın.

**Canonical alan notu:**

- Vaccinations request/response alanları canonical ve tekildir; Examinations tarafındaki `visitReason/complaint` benzeri bir legacy alias **yoktur**.
- Status enum sözleşmesi backend’de `Scheduled`, `Applied`, `Cancelled` olarak taşınır; ürün dili eşlemesi sırasıyla planlı/uygulandı/iptal edildi olarak okunur.

**Route / body id kuralı:**

- `PUT` body `id` opsiyoneldir; doluysa route `id` ile aynı olmalıdır.
- Uyumsuzlukta `400` + `extensions.code = Vaccinations.RouteIdMismatch`.

**Create/Update ilişki ve context kuralları:**

- Tenant yalnızca `ITenantContext` ile çözülür; context yoksa `Tenants.ContextMissing`.
- Aktif clinic context varsa ve request `clinicId` farklıysa `Vaccinations.ClinicContextMismatch`.
- `clinicId` tenant içinde yoksa `Clinics.NotFound`; `petId` tenant içinde yoksa `Pets.NotFound`.
- `examinationId` doluysa muayene tenant içinde bulunmalı (`Examinations.NotFound`) ve muayenenin `ClinicId` + `PetId` değerleri istekle birebir eşleşmelidir (`Vaccinations.ExaminationPetClinicMismatch`).

**Status/date rule matrisi (davranış değişmeden):**

| Status | AppliedAtUtc | DueAtUtc | Kural | Kod |
|--------|--------------|----------|-------|-----|
| `Scheduled` | **olamaz** | **zorunlu** | Planlı kayıtta uygulama tarihi girilmez, vade zorunlu | `Vaccinations.ScheduledMustNotHaveAppliedAt`, `Vaccinations.ScheduledRequiresDueAt` |
| `Applied` | **zorunlu** | opsiyonel | Uygulanan kayıtta uygulama tarihi zorunlu | `Vaccinations.AppliedRequiresAppliedAt` |
| `Cancelled` | **olamaz** | opsiyonel | İptal kayıtta uygulama tarihi girilmez | `Vaccinations.CancelledMustNotHaveAppliedAt` |

**UTC normalization ve pencere kuralları:**

- `AppliedAtUtc` ve `DueAtUtc` değerleri `DateTimeKind` ne olursa olsun UTC’ye normalize edilir (`ToUniversalTime` / `SpecifyKind`).
- `AppliedAtUtc` penceresi: en fazla **7 gün geçmiş**, en fazla **2 yıl ileri**.
  - Kodlar: `Vaccinations.AppliedTooFarInPast`, `Vaccinations.AppliedTooFarInFuture`.
- `DueAtUtc` penceresi: en fazla **10 yıl geçmiş**, en fazla **5 yıl ileri**.
  - Kodlar: `Vaccinations.DueTooFarInPast`, `Vaccinations.DueTooFarInFuture`.

**List/filter/search/pagination:**

- Query: `page`, `pageSize`, `search`/`page.search`, `clinicId`, `clientId`, `petId`, `status`, `onlyOverdue`, `onlyReceivingCare`, `examinationId`, `dateFromUtc`, `dateToUtc`, `dueFromUtc`, `dueToUtc`, `appliedFromUtc`, `appliedToUtc`, `sort`, `order`.
- Tüm yapısal filtreler birbiriyle **AND** birleşir.
- `onlyReceivingCare` (bool, varsayılan `false`): `true` ise bakım dışı (vefat eden) hayvanların aşıları çıkmaz; koşul `Pet.ReceivesCare` (ADR-020 S5), kiracı içinde çözülür. Verilmezse **tümü** (geçmiş kayıtlar görünür; önceki davranış değişmedi). Pano "yaklaşan aşılar" kartı içindir. `onlyOverdue=true` bu dışlamayı zaten her zaman uygular (`PET_STATUS_CLIENT_CONTACT_API_CONTRACT.md`).
- `onlyOverdue` (bool) + `overdueScope` (`Recent` varsayılan | `All`; ADR-028 eki 2026-11-30): `All` ile bugünün İstanbul gün başından önceki **bütün** gecikmişler. Varsayılan `Recent`: planlı (`Scheduled`) ve `dueAtUtc` **son 1 takvim ayı içinde ve bugünün İstanbul gün başından önce** olan aşılar: bugün T ise `T.AddMonths(-1) gününün başı ≤ dueAtUtc < T gününün başı`. Bugün vadeli aşı saati geçse de gecikmiş sayılmaz, ertesi gün gecikmiş olur (ADR-028); vadesi 1 aydan eski planlı aşı gecikmiş listesine girmez, aşı listesinde durumuyla (Planlandı) kalır (2026-11-21 kararı; takvim ayı, ay sonu kırpılır: 31 Mart → 28/29 Şubat). Açıkken `status` yok sayılır. Tanım tek yerde: `VaccinationDueRule.OverdueWindow` / `OverdueVisibleMonths` (pano `overdueVaccinationsCount`, Rapor Merkezi `overdueVaccinationCount`, hasta özeti `isOverdue`, hasta "Yapılacaklar", portal, takvim ve AI araması aynı kural).
- `clientId`: yalnız o müşterinin (kiracı içindeki) hayvanlarının aşıları; müşterinin hayvanı yoksa / başka kiracıdaysa boş sayfa (hata değil); `Guid.Empty` → 400.
- **Birleşik tarih aralığı (`dateFromUtc`/`dateToUtc`, liste ekranının tek “Başlangıç/Bitiş” süzgeci):** kayıt tarihi durum **Uygulandı** (`Applied`) ise `AppliedAtUtc`, değilse (`Scheduled`/`Cancelled`) `DueAtUtc`; iki uç **dahil** (`>=`, `<=`); tarihi boş kayıt aralığa girmez. Aşı raporu (§31) ile aynı eksen; varsayılan liste sırasının dayandığı `AppliedAtUtc ?? DueAtUtc` ile domain kuralları gereği aynı değerdir (Applied’da `AppliedAtUtc` zorunlu, diğerlerinde yasak). `dateFromUtc > dateToUtc` → 400.
- `dueFromUtc`/`dueToUtc` ve `appliedFromUtc`/`appliedToUtc` **geriye uyumluluk** için korunur (ayrı alanlarda, iki uç dahil); birleşik aralıkla birlikte verilirse hepsi AND.
- `search` doluysa `VaccineName`, `Notes` ve müşteri+hayvan metninden türetilen pet kümesi üzerinden eşleşme yapılır.
- Sıralama (§10 beyaz liste): `sort=dueAtUtc` (eş ad `nextDueAtUtc`) veya `appliedAtUtc`, `order=asc|desc`; seçilen tarih alanı boş olan kayıtlar her iki yönde **sonda**, eşitlikte `Id` aynı yönde. `sort` yoksa sıra değişmedi: `AppliedAtUtc ?? DueAtUtc` azalan, sonra `Id` azalan.
- Handler `page >= 1`, `pageSize 1..200` clamp uygular.

**Liste/detay DTO farkı:**

- `VaccinationListItemDto`: özet alanlar (`id`, `petId`, `petName`, `clientId`, `clientName`, `clinicId`, `examinationId`, `vaccineName`, `appliedAtUtc`, `dueAtUtc`, `status`, `administrationId`).
- `VaccinationDetailDto`: liste alanlarına ek olarak `tenantId`, `notes`, `createdAtUtc`, `updatedAtUtc` ve bağlı uygulama varsa `administrationId`, `productId`, `productName`, `quantity`, `unit`, `batchId`, `lotNumber`, `expiryDate` (bağlı değilse `null`).
- Uygulamaya bağlı aşı kaydında `PUT` yalnız `notes` ve `dueAtUtc` değiştirebilir (`Vaccinations.LinkedToAdministration`, 409).
- Pet/client lookup bulunamazsa isimler boş string fallback ile döner (davranış korunur).

**Hata kodları:**

- İş kuralları `Result` → `ProblemDetails` + `extensions.code` ile döner.
- Sık kodlar: `Vaccinations.NotFound`, `Vaccinations.ClinicContextMismatch`, `Vaccinations.ExaminationPetClinicMismatch`, `Vaccinations.RouteIdMismatch`, `Vaccinations.LinkedToAdministration`, `Vaccinations.ProductRequiresAppliedStatus`, status/date kural kodları, `Tenants.TenantInactive`, `Clinics.NotFound`, `Pets.NotFound`, `Examinations.NotFound`.
- FluentValidation/model state hataları `400 ValidationProblemDetails`.

---

## 12) Payments — request/response ve OpenAPI (Faz 0 / Adım 4)

**Create** `POST /api/v1/payments` gövdesi: `CreatePaymentCommand`.

| Alan | Zorunlu | Nullable (OpenAPI) | Not |
|------|---------|---------------------|-----|
| `clinicId` | Evet | Hayır | JWT clinic ile uyumsuzsa `Payments.ClinicContextMismatch` |
| `clientId` | Evet | Hayır | |
| `petId` | Hayır | Evet | Doluysa müşterinin hayvanı olmalı |
| `appointmentId` | Hayır | Evet | İş kuralı tutarlılığı handler’da |
| `examinationId` | Hayır | Evet | İş kuralı tutarlılığı handler’da |
| `amount` | Evet | Hayır | &gt; 0 |
| `currency` | Evet | Hayır | ISO 4217 alpha-3 |
| `method` | Evet | Hayır | Enum: Cash, Card, Transfer |
| `paidAtUtc` | Evet | Hayır | `default` kabul edilmez; pencere `PaymentPaidAtWindow` |
| `notes` | Hayır | Evet | Max 4000 |

**Update** `PUT /api/v1/payments/{id}` gövdesi: `UpdatePaymentBody` (route id esas).

| Alan | Zorunlu | Nullable |
|------|---------|----------|
| `id` (body) | Hayır | Evet | Doluysa route ile aynı olmalı |
| `clinicId`, `clientId`, `amount`, `currency`, `method`, `paidAtUtc` | Evet | Hayır (value types / currency string) |
| `petId`, `appointmentId`, `examinationId`, `notes` | Hayır | Evet |

**Yanıtlar:** `PaymentDetailDto` (detayda `tenantId`, `appointmentId`, `examinationId`, `notes` null olabilir; `petName` string, hayvan yoksa `""`). `PaymentListItemDto` (`petId` null olabilir; `petName` boş string olabilir).

**Hatalar:** FluentValidation → 400 `ValidationProblemDetails`; iş kuralları → `Result` → `ProblemDetails` + `extensions.code` (ör. `Payments.NotFound`, `Clients.NotFound`, `Tenants.TenantInactive`).

**Swagger:** `PaymentsContractSchemaFilter` — `required` dizisi runtime zorunlularla uyumlu; opsiyonel referans alanlarda `nullable: true`; alan açıklamaları ISO/enum/tutarlılık için doldurulur.

### 12.1) Payments — CRUD / list / detail / update operasyonel sözleşme

**Endpoint ve yetki:**

- `POST /api/v1/payments` → `Payments.Create`, başarı `201 Created`, gövde **çıplak `Guid`** (oluşan `id`).
- `PUT /api/v1/payments/{id}` → `Payments.Update`, başarı `204 NoContent`.
- `GET /api/v1/payments/{id}` → `Payments.Read`, başarı `200` + `PaymentDetailDto`.
- `GET /api/v1/payments` → `Payments.Read`, başarı `200` + `PagedResult<PaymentListItemDto>`.

**Status alanı notu:**

- Payments aggregate içinde `status` alanı yoktur; tahsilat kaydı tek olay anını (`paidAtUtc`) ve yöntemi (`method`) taşır.
- Bu nedenle backend sözleşmesinde `PaymentMethod` enum’u (`Cash`, `Card`, `Transfer`) vardır; “pending/failed/refunded” benzeri bir lifecycle status bu modülün kapsamı dışındadır.

**Route / body id kuralı:**

- `PUT` body `id` opsiyoneldir; doluysa route `id` ile aynı olmalıdır.
- Uyumsuzlukta `400` + `extensions.code = Payments.RouteIdMismatch`.

**Amount / currency / method / paidAt kuralları:**

- `amount > 0` zorunlu; ihlal `Payments.InvalidAmount`.
- `currency` ISO 4217 alpha-3 (3 harf) olmalıdır; domain tarafında `Trim().ToUpperInvariant()` normalize edilir.
- `method` enum doğrulaması zorunludur (`Cash`, `Card`, `Transfer`).
- `paidAtUtc` önce UTC’ye normalize edilir (`PaymentPaidAtWindow.ToUtc`, ayrıntı §12.5), sonra pencere doğrulanır (`PaymentPaidAtWindow.Validate`):
  - en fazla **7 gün geçmiş** → aksi `Payments.PaidTooFarInPast`
  - en fazla **2 yıl ileri** → aksi `Payments.PaidTooFarInFuture`

**Tenant / clinic / entity ilişki kuralları:**

- `tenantId` yalnızca context’ten çözülür; context yoksa `Tenants.ContextMissing`.
- Aktif clinic context varsa ve request clinic farklıysa `Payments.ClinicContextMismatch`.
- `clinicId`, `clientId`, `petId` tenant içinde bulunamazsa sırasıyla `Clinics.NotFound`, `Clients.NotFound`, `Pets.NotFound`.
- `petId` doluysa pet’in `clientId` ile eşleşmesi zorunlu: `Payments.PetClientMismatch`.

**Relationship error code matrisi:**

| Alan | Doğrulama | Kod |
|------|-----------|-----|
| `appointmentId` | Tenant içinde bulunmalı | `Appointments.NotFound` |
| `appointmentId` | Appointment clinic = payment clinic | `Payments.AppointmentClinicMismatch` |
| `appointmentId` | Appointment pet -> client, payment client ile aynı olmalı | `Payments.AppointmentClientMismatch` |
| `appointmentId` + `petId` | Appointment pet = seçilen pet | `Payments.AppointmentPetMismatch` |
| `examinationId` | Tenant içinde bulunmalı | `Examinations.NotFound` |
| `examinationId` | Examination clinic = payment clinic | `Payments.ExaminationClinicMismatch` |
| `examinationId` | Examination pet -> client, payment client ile aynı olmalı | `Payments.ExaminationClientMismatch` |
| `examinationId` + `petId` | Examination pet = seçilen pet | `Payments.ExaminationPetMismatch` |

**Appointment + examination birlikte doluysa mevcut davranış (değiştirilmedi):**

- Her referans kendi içinde clinic/client/(varsa pet) kurallarına göre **ayrı ayrı** doğrulanır.
- `petId` gönderilmediği durumda appointment ve examination’ın aynı pet’e işaret etmesi için ek bir çapraz doğrulama yoktur; bu mevcut davranış bilinçli olarak korunmuştur.

**List/filter/search/pagination:**

- Query: `page`, `pageSize`, `search`, `clinicId`, `clientId`, `petId`, `method`, `paidFromUtc`, `paidToUtc`.
- Yapısal filtreler (`clinic/client/pet/method/date`) birbiriyle **AND** birleşir.
- `search` doluysa şu alanlar OR ile taranır: `notes`, `currency`, aramaya uyan müşteri kimlikleri, aramaya uyan pet kimlikleri.
- `search` normalize edilir (`trim`, max uzunluk), whitespace-only arama yok sayılır.
- Sıralama sabittir: `paidAtUtc desc`, ardından `id desc`; `sort/order` desteklenmez.
- Sayfalama handler içinde clamp edilir (`page >= 1`, `pageSize 1..200`).

**Liste / detay DTO farkları:**

- `PaymentListItemDto`: `id`, `clinicId`, `clientId`, `clientName`, `petId`, `petName`, `amount`, `currency`, `method`, `paidAtUtc`.
- `PaymentDetailDto`: listeye ek olarak `tenantId`, `appointmentId`, `examinationId`, `notes` içerir.
- `petId` null olabilir; bu durumda `petName` boş string dönebilir (mevcut davranış).

### 12.5) Payments — `paidAtUtc` timezone semantiği (TR yerel saat)

`PaymentPaidAtWindow.ToUtc` gelen `DateTime` değerini üç `Kind` durumuna göre normalize eder; dashboard finance summary (§27) pencerelerinin (**`[start, end)` UTC**) ödemeyi doğru İstanbul takvim gününde yakalaması bu normalizasyona bağlıdır:

| `DateTime.Kind` | Davranış | Örnek |
|------------------|----------|-------|
| `Utc` | Olduğu gibi alınır. | Frontend ISO8601 ile `Z` gönderirse (`"2026-04-17T20:30:00Z"`) → kayıt `20:30Z`. |
| `Local` | `ToUniversalTime()` ile sunucu yerelinden UTC’ye çevrilir. | Sunucu yereli çözülmüş bir değer için mevcut davranış; container’da sunucu TZ genellikle UTC olduğundan bu dal production’da nadirdir. |
| `Unspecified` | **Europe/Istanbul** yerel saat olarak yorumlanır ve UTC’ye çevrilir. | Frontend TZ bilgisi olmadan `"2026-04-17T23:30:00"` gönderirse → `2026-04-17T20:30:00Z` (UTC+3). |

**Neden Europe/Istanbul?** TR pazarı için datepicker/HTML `<input type="datetime-local">` çıktısı ISO8601 olsa da çoğunlukla **timezone bilgisi içermez** (`Kind=Unspecified`). Bu değeri sessizce "UTC etiketi" olarak kaydetmek, akşam geç saatte yapılan ödemelerin (ör. 23:30 İstanbul) dashboard **bugün** penceresinin (`[yerel-gün-başı-UTC, yerel-gün-sonu-UTC)`) dışına düşmesine ve `todayTotalPaid = 0` görünmesine yol açar. Bu yüzden Unspecified girdiler İstanbul yerel kabul edilir ve doğru UTC’ye çevrilir.

**Frontend sözleşmesi (önerilen):**

- Tercih edilen: ISO8601 UTC (örn. `new Date().toISOString()` → `"…Z"`).
- Kabul edilen: ISO8601 offset’li (örn. `"2026-04-17T23:30:00+03:00"`) — parser `Kind=Local` üretir, `ToUniversalTime()` ile çevrilir.
- Kabul edilen: ISO8601 TZ’siz (örn. `"2026-04-17T23:30:00"`) — **Europe/Istanbul** kabul edilir.

**Display tarafı (frontend notu):** Listelerde `paidAtUtc` daima UTC döner (`Kind=Utc` ISO). Kullanıcıya gösterirken **Europe/Istanbul**’a çevrilmelidir (ör. `toLocaleString('tr-TR', { timeZone: 'Europe/Istanbul' })`). Ham UTC’yi doğrudan göstermek "06:03’te oluşturulan ödeme 03:03 görünüyor" gibi görünür asimetriye yol açar; bu **display** katmanının sorumluluğudur, backend kaydı doğru UTC’dir.

**Troubleshooting — dashboard finance boş görünüyor:**

1. Ödeme listesinde görünen kayıtların `paidAtUtc` değerleri **gerçekten bugünkü İstanbul takvim günü**nde mi? Liste bile TZ olmayan ham UTC gösteriyorsa önce §12.5 display notuyla frontend’i hizalayın.
2. Ödeme `clinicId`’si dashboard’daki `_clinicContext.ClinicId` ile eşleşiyor mu? Aktif klinik farklıysa dashboard boş gelir — bu **beklenen** davranıştır (§27.6).
3. `recentPayments` dolu ama `todayTotalPaid/weekTotalPaid/monthTotalPaid = 0` ise önce şunlar ayırt edilir: **`paidAtUtc` ilgili İstanbul penceresi dışında mı?** (§27.6 / §27.11). `recentPayments` pencere filtresizdir; `weekTotalPaid` **ISO haftası** (Pzt→Pzt), **son 7 gün değil** (onun için `last7DaysPaid` kullanın). **Ay başı köşe durumu (düzeltildi):** Önceki uygulama yalnızca “bu ay” İstanbul penceresindeki satırlardan bugün/hafta toplamlarını üretiyordu; önceki takvim ayında kalan ama hâlâ **aynı ISO haftası** içindeki ödemeler haftalık toplamdan düşüyordu (liste + `recentPayments` dolu, hafta sıfır). Güncel backend tek birleşim UTC penceresi (gün ∪ hafta ∪ ay ∪ son 7 gün) ile tek sorgu yapar — §27.5 notu.
4. Yukarıdakiler net ise ve hâlâ sapma varsa: `GetDashboardFinanceSummaryQueryHandler` log’u `FinanceWindowUtc={…}`, `DayWindowUtc={…}`, `WeekWindowUtc={…}`, `MonthWindowUtc={…}`, `FinanceWindowRows={…}` ile sorgulanabilir.

---

## 13) Treatments — request/response ve OpenAPI

**Liste** `GET /api/v1/treatments` query: `PageRequest` (`page`, `pageSize`, `search` / `page.search` birleşimi), isteğe bağlı `clinicId`, `petId`, `dateFromUtc`, `dateToUtc`. JWT/header clinic ile `clinicId` uyumsuzsa `Treatments.ClinicContextMismatch`. `sort=treatmentDateUtc` + `order=asc|desc` (§10 beyaz liste; diğer sort → 400); sort yoksa en yeni üstte.

**Aktif tedavi (ADR-025 madde 2):** `active=true` (varsayılan `false` = tümü) yalnız **takip tarihi (`followUpDateUtc`) Europe/Istanbul günüyle bugün veya sonrası** olan tedavileri döndürür; takip tarihi olmayan tedavi aktif sayılmaz, takip günü geçince kendiliğinden düşer (elle kapatma yok). Sınır: isteğin anındaki İstanbul gününün başlangıcı (UTC; `OperationDayBounds`). Diğer süzgeçlerle AND; `sort` verilmezse en yakın takip önce (`followUpDateUtc` artan, sonra `id`), `sort=treatmentDateUtc` verilirse o uygulanır. **Tanım tek yerde:** `Application/Treatments/ActiveTreatmentRule.cs`; hasta kartı, muayene hasta bağlamı ve olası sayaçlar bu süzgeci kullanır, sayaç = yanıttaki `totalItems` (istemci yerel hesap yapmaz). Yeni izin yok (`Treatments.Read`), migration yok.

**Create** `POST /api/v1/treatments` gövdesi: `CreateTreatmentCommand`.

| Alan | Zorunlu | Nullable (OpenAPI) | Not |
|------|---------|---------------------|-----|
| `clinicId` | Evet | Hayır | Context clinic ile uyumsuzsa `Treatments.ClinicContextMismatch` |
| `petId` | Evet | Hayır | Kiracı kapsamında mevcut pet (`PetByIdSpec`); opsiyonel muayene doluysa clinic/pet tutumu muayene ile doğrulanır |
| `examinationId` | Hayır | Evet | Doluysa tenant’ta muayene; clinic ve pet tedavi ile eşleşmeli (`Treatments.ExaminationClinicMismatch`, `Treatments.ExaminationPetMismatch`) |
| `treatmentDateUtc` | Evet | Hayır | `TreatmentDateUtcWindow` — en fazla 7 gün geçmiş, en fazla 2 yıl ileri (examinations `ExaminedAtUtc` ile aynı) |
| `title` | Evet | Hayır | Max 500 |
| `description` | Evet | Hayır | Max 8000 |
| `notes` | Hayır | Evet | Max 4000 |
| `followUpDateUtc` | Hayır | Evet | Tedavi tarihinden önce olamaz (`Treatments.FollowUpBeforeTreatment`) |

**Update** `PUT /api/v1/treatments/{id}` gövdesi: `UpdateTreatmentBody` (route id esas; body `id` dolu ve farklıysa `Treatments.RouteIdMismatch`). Alanlar create ile aynı zorunluluk/validasyon seti.

**Detay** `GET /api/v1/treatments/{id}` yanıtı: `TreatmentDetailDto` (`tenantId`, `examinationId`, `notes`, `followUpDateUtc`, `updatedAtUtc` null olabilir).

**Liste öğesi:** `TreatmentListItemDto` — `examinationId`, `followUpDateUtc` null olabilir; `petName` / `clientName` boş string olabilir.

**Başarı kodları:** Create → `201 Created` gövde `Guid` (yeni id); Update → `204 NoContent`.

**Hatalar:** FluentValidation → 400 `ValidationProblemDetails`; iş kuralları → `Result` → `ProblemDetails` + `extensions.code` (ör. `Treatments.NotFound`, `Pets.NotFound`, `Examinations.NotFound`, `Tenants.TenantInactive`).

**Swagger:** `TreatmentsContractSchemaFilter` — create command, update body, detail/list DTO required/nullability ile hizalı.

**Operasyonel notlar (davranış değişikliği değildir; mevcut API sözleşmesinin netleştirilmesi):**

- **Detay maskeleme:** `GET /api/v1/treatments/{id}` için JWT/header ile aktif klinik bağlamı varken, kayıt başka bir kliniğe aitse yanıt **404** ve `Treatments.NotFound` ile maskelenir. Klinik bağlamı yoksa bu maskeleme uygulanmaz.
- **Liste vs detay:** `TreatmentListItemDto` özet taşır (`id`, `clinicId`, `petId`, `petName`, `clientId`, `clientName`, `treatmentDateUtc`, `title`, `examinationId`, `followUpDateUtc`). **`description`**, **`notes`**, **`tenantId`**, **`createdAtUtc`**, **`updatedAtUtc`** yalnız **`TreatmentDetailDto`** içindedir.
- **Create yanıtı:** `201 Created`, gövde yalnızca yeni **`Guid`** (id); ek sarmalayıcı yok.
- **Canonical / legacy alias:** Create gövdesi doğrudan `CreateTreatmentCommand`. Update’te route id esas; gövde `UpdateTreatmentBody` → `UpdateTreatmentCommand`. **İkinci bir legacy JSON alan adı veya eş anlamlı alias yoktur.**
- **Tip / durum alanı:** Tedavi **türü veya iş akışı durumu** için ayrı şema alanı **yoktur** (`treatmentType`, `status` vb.). İçerik **`title`**, **`description`**, isteğe bağlı **`notes`** ile metin olarak taşınır. Bu not **yeni alan ekleme talebi değildir**; mevcut sözleşme korunur.

---

## 14) Prescriptions — request/response ve OpenAPI

**Liste** `GET /api/v1/prescriptions` query: `PageRequest` (`page`, `pageSize`, `search` / `page.search` birleşimi), isteğe bağlı `clinicId`, `petId`, `dateFromUtc`, `dateToUtc`. JWT/header clinic ile `clinicId` uyumsuzsa `Prescriptions.ClinicContextMismatch`. `sort=prescribedAtUtc` + `order=asc|desc` (§10 beyaz liste; diğer sort → 400); sort yoksa en yeni üstte.

**Create** `POST /api/v1/prescriptions` gövdesi: `CreatePrescriptionCommand`.

| Alan | Zorunlu | Nullable (OpenAPI) | Not |
|------|---------|---------------------|-----|
| `clinicId` | Evet | Hayır | Context clinic ile uyumsuzsa `Prescriptions.ClinicContextMismatch` |
| `petId` | Evet | Hayır | Tenant’ta pet; clinic/pet uyumu handler’da |
| `examinationId` | Hayır | Evet | Doluysa tenant’ta muayene; clinic ve pet reçete ile eşleşmeli (`Prescriptions.ExaminationClinicMismatch`, `Prescriptions.ExaminationPetMismatch`) |
| `treatmentId` | Hayır | Evet | Doluysa tenant’ta tedavi; clinic ve pet eşleşmeli (`Prescriptions.TreatmentClinicMismatch`, `Prescriptions.TreatmentPetMismatch`); yoksa `Treatments.NotFound` |
| `prescribedAtUtc` | Evet | Hayır | `PrescribedAtUtcWindow` — en fazla 7 gün geçmiş, en fazla 2 yıl ileri (treatment/examination ile aynı pencere) |
| `title` | Evet | Hayır | Max 500 |
| `content` | Evet | Hayır | Max 8000 (tek metin alanı; ilaç satırları yok) |
| `notes` | Hayır | Evet | Max 4000 |
| `followUpDateUtc` | Hayır | Evet | Reçete tarihinden önce olamaz (`Prescriptions.FollowUpBeforePrescription`) |

**Çift referans:** `examinationId` ve `treatmentId` birlikte doluysa tedavinin `ExaminationId` değeri, reçetenin `examinationId` ile aynı olmalı; aksi halde `Prescriptions.ExaminationTreatmentMismatch`.

**Update** `PUT /api/v1/prescriptions/{id}` gövdesi: `UpdatePrescriptionBody` (route id esas; body `id` dolu ve farklıysa `Prescriptions.RouteIdMismatch`). Alanlar create ile aynı zorunluluk/validasyon seti.

**Detay** `GET /api/v1/prescriptions/{id}` yanıtı: `PrescriptionDetailDto` (`tenantId`, `examinationId`, `treatmentId`, `notes`, `followUpDateUtc`, `updatedAtUtc` null olabilir).

**Liste öğesi:** `PrescriptionListItemDto` — `examinationId`, `treatmentId`, `followUpDateUtc` null olabilir; `petName` / `clientName` boş string olabilir.

**Başarı kodları:** Create → `201 Created` gövde `Guid` (yeni id); Update → `204 NoContent`.

**Hatalar:** FluentValidation → 400 `ValidationProblemDetails`; iş kuralları → `Result` → `ProblemDetails` + `extensions.code` (ör. `Prescriptions.NotFound`, `Pets.NotFound`, `Examinations.NotFound`, `Treatments.NotFound`, `Tenants.TenantInactive`).

**Swagger:** `PrescriptionsContractSchemaFilter` — create command, update body, detail/list DTO required/nullability ile hizalı.

**Operasyonel notlar (davranış değişikliği değildir; mevcut API sözleşmesinin netleştirilmesi):**

- **Detay maskeleme:** `GET /api/v1/prescriptions/{id}` için JWT/header ile aktif klinik bağlamı varken, kayıt başka bir kliniğe aitse yanıt **404** ve `Prescriptions.NotFound` ile maskelenir (yetki sızıntısı olmaması için gerçek varlık varlığı ifşa edilmez). Klinik bağlamı yoksa (yalnızca tenant ile sorgu) bu maskeleme uygulanmaz.
- **Canonical / legacy alias:** Reçete modülünde **ek bir legacy alan adı veya alias** (ör. eski isimle aynı anlama gelen ikinci bir JSON alanı) **yoktur**. İstemci ve entegrasyonlar **`title`**, **`content`**, isteğe bağlı **`notes`**, isteğe bağlı **`followUpDateUtc`** ve route/body’deki canonical alanları kullanmalıdır.
- **Takip tarihi / reçete tarihi:** `followUpDateUtc` doluysa, **UTC normalizasyonundan sonra** reçete tarihi (`prescribedAtUtc`) ile karşılaştırılır; takip tarihi reçete tarihinden **önce** olamaz (`Prescriptions.FollowUpBeforePrescription`). Reçete tarihi ayrıca `PrescribedAtUtcWindow` ile sınırlıdır (geçmiş/ileri pencere; treatments/examinations ile aynı mantık).
- **Metin tabanlı model:** İlaç satırları, adet, doz, frekans vb. için **ayrı şema alanları yoktur**; klinik içerik **`title`** (özet başlık), **`content`** (ana metin; ilaç ve kullanım tarifinin yazıldığı tek blok) ve isteğe bağlı **`notes`** üzerinden taşınır. Bu dokümantasyon **yeni alan talebi veya şema genişletmesi anlamına gelmez**; mevcut sözleşme korunur.

---

## 15) Lab Results — request/response ve OpenAPI

**Liste** `GET /api/v1/lab-results` query: `PageRequest` (`page`, `pageSize`, `search` / `page.search` birleşimi), isteğe bağlı `clinicId`, `petId`, `dateFromUtc`, `dateToUtc`. `dateFromUtc` / `dateToUtc` **istem tarihi** (`requestedAtUtc`) üzerinden süzer, iki uç dahil; sonuç tarihi (`resultDateUtc`) süzgece ve sıralamaya girmez (sonucu henüz gelmemiş istemler de aralıkta görünür). Liste ekranı iki tarihi ayrı sütunda gösterir ("İstem tarihi", "Sonuç tarihi"). JWT/header clinic ile `clinicId` uyumsuzsa `LabResults.ClinicContextMismatch`. `sort=requestedAtUtc` + `order=asc|desc` (§10 beyaz liste; diğer sort → 400); sort yoksa istem tarihine göre en yeni üstte. Boş `clinicId` / `petId` GUID filtreleri liste validator’ünde reddedilir.

**Create** `POST /api/v1/lab-results` gövdesi: `CreateLabResultCommand`.

| Alan | Zorunlu | Nullable (OpenAPI) | Not |
|------|---------|---------------------|-----|
| `clinicId` | Evet | Hayır | Context clinic ile uyumsuzsa `LabResults.ClinicContextMismatch` |
| `petId` | Evet | Hayır | Kiracı kapsamında mevcut pet (`PetByIdSpec`); opsiyonel muayene doluysa clinic/pet tutumu muayene ile doğrulanır |
| `examinationId` | Hayır | Evet | Doluysa tenant’ta muayene; clinic ve pet lab sonucu ile eşleşmeli (`LabResults.ExaminationClinicMismatch`, `LabResults.ExaminationPetMismatch`) |
| `resultDateUtc` | Evet | Hayır | `ResultDateUtcWindow` — en fazla 7 gün geçmiş, en fazla 2 yıl ileri (prescriptions/treatments ile aynı) |
| `testName` | Evet | Hayır | Max 500 |
| `resultText` | Evet | Hayır | Max 8000 (tek metin; analiz satırları yok) |
| `interpretation` | Hayır | Evet | Max 4000 |
| `notes` | Hayır | Evet | Max 4000 |

**Update** `PUT /api/v1/lab-results/{id}` gövdesi: `UpdateLabResultBody` (route id esas; body `id` dolu ve farklıysa `LabResults.RouteIdMismatch`). Alanlar create ile aynı zorunluluk/validasyon seti.

**Detay** `GET /api/v1/lab-results/{id}` yanıtı: `LabResultDetailDto` (`tenantId`, `examinationId`, `interpretation`, `notes`, `updatedAtUtc` null olabilir). Aktif klinik bağlamı varsa ve kayıt farklı klinikteyse `LabResults.NotFound` (Prescriptions ile aynı gizleme örüntüsü).

**Liste öğesi:** `LabResultListItemDto` — `examinationId` null olabilir; `petName` / `clientName` boş string olabilir.

**Başarı kodları:** Create → `201 Created` gövde `Guid` (yeni id); Update → `204 NoContent`.

**Hatalar:** FluentValidation → 400 `ValidationProblemDetails`; iş kuralları → `Result` → `ProblemDetails` + `extensions.code` (ör. `LabResults.NotFound`, `LabResults.DateTooFarInPast`, `Pets.NotFound`, `Examinations.NotFound`, `Tenants.TenantInactive`).

**Swagger:** `LabResultsContractSchemaFilter` — create command, update body, detail/list DTO required/nullability ile hizalı.

**Operasyonel notlar (davranış değişikliği değildir; mevcut API sözleşmesinin netleştirilmesi):**

- **Detay maskeleme:** `GET /api/v1/lab-results/{id}` için JWT/header ile aktif klinik bağlamı varken, kayıt başka bir kliniğe aitse yanıt **404** ve `LabResults.NotFound` ile maskelenir. Klinik bağlamı yoksa bu maskeleme uygulanmaz.
- **Liste vs detay:** `LabResultListItemDto` özet taşır (`id`, `clinicId`, `petId`, `petName`, `clientId`, `clientName`, `resultDateUtc`, `testName`, `examinationId`). **`resultText`**, **`interpretation`**, **`notes`**, **`tenantId`**, **`createdAtUtc`**, **`updatedAtUtc`** yalnız **`LabResultDetailDto`** içindedir.
- **Create yanıtı:** `201 Created`, gövde yalnızca yeni **`Guid`** (id); ek sarmalayıcı yok.
- **Canonical / legacy alias:** Create gövdesi doğrudan `CreateLabResultCommand`. Update’te route id esas; gövde `UpdateLabResultBody` → `UpdateLabResultCommand`. **İkinci bir legacy JSON alan adı veya eş anlamlı alias yoktur.**
- **Sonuç durumu / tip alanı:** Laboratuvar kaydı için **ayrı `status` veya `resultType` enum şema alanı yoktur**; yorum ve sınıflama ihtiyacı **`interpretation`** ve serbest metin alanlarıyla taşınır. Bu not **yeni alan talebi değildir**; mevcut sözleşme korunur.
- **Tek kayıt / tek metin modeli:** API **tek bir lab sonuç kaydı** döner; çok satırlı analiz tablosu veya satır bazlı sonuç koleksiyonu **şemada yoktur**. Ölçüm özeti **`testName`** + zorunlu **`resultText`** (tek blok metin) ve isteğe bağlı **`interpretation`** / **`notes`** ile temsil edilir.

---

## 16) Hospitalizations — request/response ve OpenAPI

**Liste** `GET /api/v1/hospitalizations` query: `PageRequest` (`page`, `pageSize`, `search` / `page.search` birleşimi), isteğe bağlı `clinicId`, `petId`, **`activeOnly`** (`true` → yalnız `dischargedAtUtc == null`; `false` → yalnız taburcu edilmiş; **omit** → tümü), `dateFromUtc`, `dateToUtc` (**`admittedAtUtc`** alanına göre). JWT/header clinic ile `clinicId` uyumsuzsa `Hospitalizations.ClinicContextMismatch`. `sort=admittedAtUtc` + `order=asc|desc` (§10 beyaz liste; diğer sort → 400); sort yoksa en yeni üstte. Boş `clinicId` / `petId` GUID filtreleri liste validator’ünde reddedilir.

**Create** `POST /api/v1/hospitalizations` gövdesi: `CreateHospitalizationCommand`.

| Alan | Zorunlu | Nullable (OpenAPI) | Not |
|------|---------|---------------------|-----|
| `clinicId` | Evet | Hayır | Context clinic ile uyumsuzsa `Hospitalizations.ClinicContextMismatch` |
| `petId` | Evet | Hayır | Kiracı kapsamında mevcut pet (`PetByIdSpec`); opsiyonel muayene doluysa clinic/pet tutumu muayene ile doğrulanır |
| `examinationId` | Hayır | Evet | Doluysa muayene clinic/pet ile eşleşmeli (`Hospitalizations.ExaminationClinicMismatch`, `Hospitalizations.ExaminationPetMismatch`) |
| `admittedAtUtc` | Evet | Hayır | `AdmittedAtUtcWindow` — en fazla 7 gün geçmiş, en fazla 2 yıl ileri |
| `plannedDischargeAtUtc` | Hayır | Evet | Varsa `admittedAtUtc`’den önce olamaz (`Hospitalizations.PlannedDischargeBeforeAdmission`) |
| `reason` | Evet | Hayır | Max 2000 |
| `notes` | Hayır | Evet | Max 4000 |

**Tek aktif yatış:** Aynı `tenantId` + `clinicId` + `petId` için `dischargedAtUtc` null ikinci kayıt oluşturulamaz (`Hospitalizations.ActiveHospitalizationExists`); DB’de filtreli unique indeks ile de korunur.

**Update** `PUT /api/v1/hospitalizations/{id}` gövdesi: `UpdateHospitalizationBody` (route id esas; body `id` dolu ve farklıysa `Hospitalizations.RouteIdMismatch`). Taburcu edilmiş kayıt güncellenemez (`Hospitalizations.AlreadyDischarged`). Pet/klinik değişiminde başka aktif yatış çakışması yine `Hospitalizations.ActiveHospitalizationExists`.

**Discharge** `POST /api/v1/hospitalizations/{id}/discharge` gövdesi: `DischargeHospitalizationBody`. Yetki: `Hospitalizations.Discharge`. `dischargedAtUtc` zorunlu; `admittedAtUtc`’den önce olamaz (`Hospitalizations.DischargedBeforeAdmission`). Zaten taburcu ise `Hospitalizations.AlreadyDischarged`. **`notes`:** JSON’da property **yok** veya `null` → mevcut notlar değişmez; **dolu** (boş string dahil) → not alanı trim sonrası güncellenir (boş string → `null`).

**Detay** `GET /api/v1/hospitalizations/{id}` yanıtı: `HospitalizationDetailDto` (`examinationId`, `plannedDischargeAtUtc`, `dischargedAtUtc`, `notes`, `updatedAtUtc` null olabilir; `isActive` = `dischargedAtUtc == null`). Aktif klinik bağlamı varsa ve kayıt farklı klinikteyse `Hospitalizations.NotFound`.

**Liste öğesi:** `HospitalizationListItemDto` — `isActive` dahil; opsiyonel tarih alanları null olabilir.

**Başarı kodları:** Create → `201 Created` gövde `Guid`; Update / Discharge → `204 NoContent`.

**Hatalar:** FluentValidation → 400 `ValidationProblemDetails`; iş kuralları → `Result` → `ProblemDetails` + `extensions.code` (ör. `Hospitalizations.NotFound`, `Tenants.TenantInactive`, `Examinations.NotFound`).

**Swagger:** `HospitalizationsContractSchemaFilter` — create, update body, discharge body, detail/list DTO required/nullability ile hizalı.

**Operasyonel notlar (davranış değişikliği değildir; mevcut API sözleşmesinin netleştirilmesi):**

- **Detay maskeleme:** `GET /api/v1/hospitalizations/{id}` için JWT/header ile aktif klinik bağlamı varken, kayıt başka bir kliniğe aitse yanıt **404** ve `Hospitalizations.NotFound` ile maskelenir.
- **Discharge maskeleme:** `POST /api/v1/hospitalizations/{id}/discharge` için aktif klinik bağlamı varken, kayıt satırının `clinicId`’si bağlamdan farklıysa yanıt **404** ve `Hospitalizations.NotFound` ile maskelenir (detay ile aynı güvenlik örüntüsü). Klinik bağlamı yoksa bu maskeleme uygulanmaz.
- **Liste vs detay:** `HospitalizationListItemDto` özet taşır; **`tenantId`**, **`notes`**, **`createdAtUtc`**, **`updatedAtUtc`** yalnız **`HospitalizationDetailDto`** içindedir. Her iki şemada da **`isActive`** = `dischargedAtUtc == null` (türetilmiş; ayrı kalıcı alan yok).
- **Create yanıtı:** `201 Created`, gövde yalnızca yeni **`Guid`** (id); ek sarmalayıcı yok.
- **Canonical / legacy alias:** Create `CreateHospitalizationCommand`; update `UpdateHospitalizationBody` → `UpdateHospitalizationCommand`; taburcu `DischargeHospitalizationBody`. **İkinci bir legacy JSON alan adı veya eş anlamlı alias yoktur.**
- **Ayrı status enum:** Şemada **`HospitalizationStatus` benzeri ayrı bir enum alanı yoktur**; “aktif / taburcu” durumu **`dischargedAtUtc`** (null = aktif yatış) ve DTO’daki **`isActive`** ile türetilir.
- **Tek aktif yatış:** Aynı `tenantId` + `clinicId` + `petId` için aynı anda yalnızca **bir** `dischargedAtUtc == null` kaydına izin verilir (`Hospitalizations.ActiveHospitalizationExists`; EF filtreli unique indeks ile uyumlu).
- **Discharge `notes` semantiği:** Komutta `notes` **`null`** (property yok veya JSON `null`) → taburcu sırasında **mevcut notlar değişmez**; **`null` olmayan** (boş string dahil) → `applyNotes` ile not alanı trim sonrası güncellenir (boş string → `null`).

---

## 16.4) Species — global katalog (CRUD)

**Veri modeli:** `Species` **global referans kataloğudur**; satırda **`TenantId` yoktur** (tüm kiracılar aynı `Species` tablosunu paylaşır). Sıralama alanı kanonik olarak **`DisplayOrder`** (`sortOrder` adı kullanılmaz).

### Endpoint ve yetki

| Method | Path | Policy | Başarı yanıtı |
|--------|------|--------|----------------|
| `POST` | `/api/v1/species` | `Species.Create` | **`201 Created`**; gövde yalnızca **`Guid`** (yeni `speciesId`); `Location` → `GET .../species/{id}`. |
| `PUT` | `/api/v1/species/{id}` | `Species.Update` | **`204 No Content`** |
| `GET` | `/api/v1/species/{id}` | `Species.Read` | `SpeciesDetailDto` |
| `GET` | `/api/v1/species` | `Species.Read` | `PagedResult<SpeciesListItemDto>` |

### Liste: sayfalama ve `isActive`

- Query: `page`, `pageSize` (handler içinde **1** ve **200** clamp), opsiyonel **`isActive`** (`bool?`).
- **`isActive` yok (`null`):** filtre uygulanmaz (aktif + pasif).
- **`isActive=true` / `false`:** yalnız ilgili `IsActive` değerine kayıtlar.
- **`PageRequest.search`**, **`sort`**, **`order` işlenmez** (`SpeciesController` XML ile uyumlu; §10 genel tablo ile çelişirse bu endpoint için bu bölüm esastır).

### Detay vs liste DTO

- **`SpeciesListItemDto`** ve **`SpeciesDetailDto`** aynı alan setini taşır: `Id`, `Code`, `Name`, `IsActive`, **`DisplayOrder`**.
- **`GET` detay** pasif türü de döndürebilir (yönetim / referans). **Pet oluşturma-güncellemede** pasif tür seçilemez → `Pets.SpeciesNotFound` (§16.5 tablo).

### Yazma kapısı: create vs update (mevcut davranış)

- **`POST` (Create):** `ITenantContext` zorunludur; ardından **`TenantSubscriptionEffectiveWriteEvaluator`** ile abonelik yazma izni değerlendirilir (kiracı bağlamı yoksa veya abonelik yazmayı engelliyorsa `Result` hatası).
- **`PUT` (Update):** Bu evaluator **çağrılmaz**; güncelleme yalnızca entity ve duplicate kuralları ile yapılır (Pets §16.5’teki create/update farkına paralel **bilinçli ürün/engine ayrımı**; tekilleştirme ayrı onay + iş kuralı değişikliği gerektirir).

### Route / body id (`Species.RouteIdMismatch`)

- `PUT` için route `id` esas kaynaktır (§3.4). Body’de `UpdateSpeciesCommand.Id` dolu ve route ile farklıysa → **`400`**, `extensions.code`: **`Species.RouteIdMismatch`**.

### İş kuralı ve doğrulama hataları (`Result` → `ProblemDetails` + `extensions.code`)

| Kod | HTTP (tipik) | Koşul |
|-----|----------------|--------|
| `Tenants.ContextMissing` | `400` | Create: kiracı bağlamı yok |
| `Tenants.NotFound` / `Tenants.TenantInactive` | `404` / `403` | Tenant yok / pasif (evaluator) |
| `Subscriptions.NotFound` | `404` | Abonelik kaydı yok |
| `Subscriptions.TenantReadOnly` | `403` | Trial bitmiş salt okunur vb. (evaluator) |
| `Subscriptions.TenantCancelled` | `403` | Abonelik iptal |
| `Subscriptions.WriteNotAllowed` | `403` | Yazma desteklenmiyor |
| `Species.DuplicateCode` | `409` | Kod çakışması |
| `Species.DuplicateName` | `409` | Ad çakışması (büyük/küçük harf duyarsız) |
| `Species.NotFound` | `404` | GetById / Update’te yok |
| `Species.RouteIdMismatch` | `400` | PUT route ≠ body id |

FluentValidation → `400` `ValidationProblemDetails` (`Validation.ModelStateInvalid`).

---

## 16.4.1) Breeds — global katalog (CRUD)

**Veri modeli:** `Breed` **global referans kataloğudur**; satırda **`TenantId` yoktur**. Her ırk **`SpeciesId`** ile bir **Species** satırına bağlıdır (FK). Irk için ayrı bir **`code`** veya **`displayOrder`** alanı yoktur; kanonik alanlar **`SpeciesId`**, **`Name`**, **`IsActive`**.

### Endpoint ve yetki

| Method | Path | Policy | Başarı yanıtı |
|--------|------|--------|----------------|
| `POST` | `/api/v1/breeds` | `Breeds.Create` | **`201 Created`**; gövde yalnızca **`Guid`** (yeni `breedId`); `Location` → `GET .../breeds/{id}`. |
| `PUT` | `/api/v1/breeds/{id}` | `Breeds.Update` | **`204 No Content`** |
| `GET` | `/api/v1/breeds/{id}` | `Breeds.Read` | `BreedDetailDto` |
| `GET` | `/api/v1/breeds` | `Breeds.Read` | `PagedResult<BreedListItemDto>` |

### Create vs update body (DTO farkları)

- **Create (`CreateBreedCommand`):** **`speciesId`** + **`name`** — yeni ırk ilgili türe bağlanır.
- **Update (`UpdateBreedCommand`):** **`id`** + **`name`** + **`isActive`** — **`speciesId` yoktur**; güncelleme **türü değiştirmez** (ırkın türü **immutable**).

### Liste: sayfalama, `isActive`, `speciesId`, `search`

- Query: `page`, `pageSize` (handler içinde **1** ve **200** clamp), opsiyonel **`isActive`** (`bool?`), opsiyonel **`speciesId`** (`Guid?`), opsiyonel **`search`** (`PageRequest.Search` / query `search`); tüm dolu filtreler **AND** ile birleşir.
- **`search`:** boş veya yalnız whitespace ise **uygulanmaz**. Aksi halde **büyük/küçük harf duyarsız** alt-dize eşlemesi: **`Breed.Name`** veya **`Species.Name`** (içerir / `Contains`).
- **`sort`** ve **`order` işlenmez**; sıralama sabittir: tür adı → ırk adı → `Id` (`BreedsPagedSpec`).

### Detay vs liste DTO

- **Liste (`BreedListItemDto`):** `Id`, `SpeciesId`, **`SpeciesName`**, `Name`, `IsActive` — **`SpeciesCode` yok**.
- **Detay (`BreedDetailDto`):** ayrıca **`SpeciesCode`** (`Species.Code`) ve **`SpeciesName`** — tür kodu **yalnız detayda** döner.
- **Pet oluşturma/güncellemede** pasif ırk seçilemez → `Pets.BreedNotFound` (§16.5 tablo).

### Yazma kapısı: create vs update (mevcut davranış)

- **`POST` (Create):** `ITenantContext` zorunludur; **`TenantSubscriptionEffectiveWriteEvaluator`** ile abonelik yazma izni; ardından `SpeciesByIdSpec` ile tür varlığı (`Breeds.SpeciesNotFound`); aynı tür altında isim tekilliği (`Breeds.DuplicateName`).
- **`PUT` (Update):** Abonelik evaluator **çağrılmaz**; yalnızca ırk bulunabilirlik + aynı tür altında isim tekilliği.

### Route / body id (`Breeds.RouteIdMismatch`)

- `PUT` için route `id` esas kaynaktır (§3.4). Body `UpdateBreedCommand.Id` dolu ve route ile farklıysa → **`400`**, `extensions.code`: **`Breeds.RouteIdMismatch`**.

### İş kuralı ve doğrulama hataları (`Result` → `ProblemDetails` + `extensions.code`)

| Kod | HTTP (tipik) | Koşul |
|-----|----------------|--------|
| `Tenants.ContextMissing` | `400` | Create: kiracı bağlamı yok |
| `Tenants.NotFound` / `Tenants.TenantInactive` | `404` / `403` | Tenant yok / pasif (evaluator) |
| `Subscriptions.NotFound` | `404` | Abonelik kaydı yok |
| `Subscriptions.TenantReadOnly` | `403` | Trial bitmiş salt okunur vb. |
| `Subscriptions.TenantCancelled` | `403` | Abonelik iptal |
| `Subscriptions.WriteNotAllowed` | `403` | Yazma desteklenmiyor |
| `Breeds.SpeciesNotFound` | `404` | Create: tür yok |
| `Breeds.DuplicateName` | `409` | Aynı `SpeciesId` altında aynı ad (büyük/küçük harf duyarsız) |
| `Breeds.NotFound` | `404` | GetById / Update’te yok |
| `Breeds.Inconsistent` | `400` | Detayda tür navigasyonu yüklenemedi (`Species` null) |
| `Breeds.RouteIdMismatch` | `400` | PUT route ≠ body id |

FluentValidation → `400` `ValidationProblemDetails` (`Validation.ModelStateInvalid`).

---

## 16.5) Pets — CRUD ve liste

**Kapsam:** Kiracıya ve müşteriye bağlı hayvan kayıtları. Tüm okuma/yazma **JWT / context `tenant_id`** (`ITenantContext`) ile sınırlıdır; müşteri `ClientByIdSpec(tenantId, clientId)` ile doğrulanır. Tür (`SpeciesId`) ve isteğe bağlı katalog **ırk** (`BreedId`) global katalog tablolarına bağlıdır (`SpeciesByIdSpec`, `BreedByIdWithSpeciesSpec`).

### Endpoint ve yetki

| Method | Path | Policy | Başarı yanıtı |
|--------|------|--------|----------------|
| `POST` | `/api/v1/pets` | `Pets.Create` | **`201 Created`**; gövde **`Guid`** (yeni `petId`); `Location` → `GET .../pets/{id}`. Anlamlı wrapper DTO **yok** (P2 backlog; typegen/istemci `Guid` beklemelidir). |
| `PUT` | `/api/v1/pets/{id}` | `Pets.Create` | Ayrı `Pets.Update` yok; oluşturma ile aynı policy. **`204 No Content`** |
| `GET` | `/api/v1/pets/{id}` | `Pets.Read` | `PetDetailDto` |
| `GET` | `/api/v1/pets` | `Pets.Read` | `PagedResult<PetListItemDto>` |

Controller `TryGetResolvedTenant` ile tenant çözülmezse işlem başlamaz (diğer modüllerle aynı).

### Route / body id (`Pets.RouteIdMismatch`)

- `PUT` için route `id` **esas kaynak** (§3.4). Body `UpdatePetCommand.Id` boş (`Guid.Empty`) ise route id ile doldurulur. Body id dolu ve route ile **farklıysa** → `400`, `extensions.code`: **`Pets.RouteIdMismatch`**.

### Liste: sayfalama, arama, filtre

- Query: `page`, `pageSize` (handler içinde **1** ve **200** clamp), `search` ve/veya `page.search` — üst düzey `search` doluysa **önceliklidir** (`PageRequestQuery.WithMergedSearch`).
- Opsiyonel **`clientId`**, **`speciesId`** (`Guid?`); doluysa `PetsByTenantCountSpec` / `PetsByTenantPagedSpec` ile **AND** filtre.
- **`sort` / `order` işlenmez** (controller XML ile uyumlu).
- **`search` dolu ve anlamlıysa:** önce müşteri metni `ClientsByTenantTextSearchSpec` → eşleşen müşterilerin pet id’leri `PetsByTenantForClientIdsSpec`; ardından hayvan alanları (`Name`, serbest `Breed`, `Species.Name`, `BreedRef.Name`) ve bu pet id kümesi **OR** ile birleştirilir (§10 arama tablosu ile uyumlu).

### Detay vs liste DTO farkları

| Alan / konu | `PetDetailDto` (GET `{id}`) | `PetListItemDto` (GET liste) |
|-------------|-----------------------------|------------------------------|
| Müşteri özeti | `ClientName`, `ClientPhone`, `ClientEmail` | Yok (yalnız `ClientId`) |
| `BirthDate`, `BreedId`, `Gender`, `Notes` | Var | Yok |
| `Weight` | `decimal?` (null = bilinmiyor) | `decimal` — kaynak `Weight` **null ise `0`** atanır (`?? 0`). **Liste ile detay arasında “ağırlık yok” vs “sıfır kg” ayrımı yoktur**; istemci tam ayrım için detay endpoint’ine bakmalıdır. |
| `SpeciesName` | Tür ilişkisinden | `Species?.Name ?? ""` |

### Abonelik / yazma kapısı (davranış değişmedi — not)

- **`POST` (Create):** `TenantSubscriptionEffectiveWriteEvaluator` ile kiracı **salt okunur** vb. durumda yazma engellenebilir (evaluator sonucu `Result` hatası).
- **`PUT` (Update):** Bu evaluator **çağrılmaz**; güncelleme yolu kiracı aktif + entity doğrulamaları ile devam eder. **Bilinçli ürün/engine farkı olabilir**; tekilleştirme ayrı onay + iş kuralı değişikliği gerektirir. Bu doküman yalnızca mevcut davranışı kaydeder.

### İş kuralı hataları (`Result` → `ProblemDetails` + `extensions.code`)

| Kod | HTTP (tipik) | Koşul |
|-----|----------------|--------|
| `Tenants.ContextMissing` | `400` | Kiracı bağlamı yok |
| `Tenants.NotFound` / `Tenants.TenantInactive` | `404` / `403` | Tenant yok / pasif |
| `Clients.NotFound` | `404` | Müşteri yok veya tenant’a ait değil |
| `Pets.SpeciesNotFound` | `400` | Tür yok veya pasif |
| `Pets.BreedNotFound` / `Pets.BreedSpeciesMismatch` | `400` | Irk yok/pasif veya tür ile uyumsuz |
| `Pets.ColorNotFound` | `400` | Renk yok veya pasif |
| `Pets.BirthDateInFuture` | `400` | Doğum tarihi gelecekte |
| **`Pets.DuplicatePet`** | **`409`** | Aynı müşteri + aynı isim (Türkçe duyarlı, aksan duyarsız anahtar; `Pet.NormalizeNameForDuplicateCheck`) + aynı `SpeciesId` (create/update; update’te kendi `id` hariç) |
| `Pets.NotFound` | `404` | Pet yok veya tenant dışı |
| **`Pets.Inconsistent`** | **`400`** | Detayda tür navigasyonu yüklenemedi (`Species` null) |
| `Pets.RouteIdMismatch` | `400` | PUT route ≠ body id |

FluentValidation → `400` `ValidationProblemDetails`.

### Özet endpoint (değişmedi)

`GET .../history-summary` için **§17** geçerlidir.

---

## 16.6) Appointments — CRUD, liste ve lifecycle

**Kapsam:** Randevular tenant bazlıdır (`ITenantContext`). Klinik etkisi context-first çalışır (`IClinicContext` varsa istek `clinicId` ile uyumlu olmalıdır). Bu bölüm `POST/PUT/GET list/detail` ve `cancel/complete/reschedule` davranışlarını tek yerde toplar.

### Endpoint, yetki ve yanıt şekli

| Method | Path | Policy | Başarı yanıtı |
|--------|------|--------|----------------|
| `POST` | `/api/v1/appointments` | `Appointments.Create` | **`201 Created`**; gövde **çıplak `Guid`** (`appointmentId`), `Location` → `GET .../appointments/{id}` |
| `PUT` | `/api/v1/appointments/{id}` | `Appointments.Reschedule` | `204 NoContent` |
| `GET` | `/api/v1/appointments/{id}` | `Appointments.Read` | `AppointmentDetailDto` |
| `GET` | `/api/v1/appointments` | `Appointments.Read` | `PagedResult<AppointmentListItemDto>` |
| `POST` | `/api/v1/appointments/{id}/cancel` | `Appointments.Cancel` | `200 OK` `{ undoWindowSeconds }` (bkz. `APPOINTMENT_CANCEL_UNDO_API_CONTRACT.md`) |
| `POST` | `/api/v1/appointments/{id}/cancel/revert` | `Appointments.Cancel` | `204 NoContent`; iptalden sonra kısa süre ("Geri al") |
| `POST` | `/api/v1/appointments/{id}/complete` | `Appointments.Complete` | `204 NoContent` |
| `POST` | `/api/v1/appointments/{id}/reschedule` | `Appointments.Reschedule` | `204 NoContent` |
| `POST` | `/api/v1/appointments/{id}/no-show` | `Appointments.NoShow` | `204 NoContent` (bkz. `APPOINTMENT_NOSHOW_API_CONTRACT.md`) |
| `POST` | `/api/v1/appointments/{id}/no-show/revert` | `Appointments.NoShow` | `204 NoContent` |

### Enum contract (numeric)

- `AppointmentStatus` JSON’da **numeric int**: `Scheduled=0`, `Completed=1`, `Cancelled=2`, `NoShow=3`.
- `AppointmentType` JSON’da **numeric int**: `Examination=0`, `Vaccination=1`, `Checkup=2`, `Surgery=3`, `Grooming=4`, `Consultation=5`, `Other=6`.
- Create’te `status` opsiyoneldir; verilmezse `Scheduled` kabul edilir.
- Update’te `status` zorunludur (`UpdateAppointmentCommand`).

### Route/body id, context ve ilişki doğrulaması

- `PUT /appointments/{id}` için route `id` kaynaktır; body `id` dolu ve farklıysa `Appointments.RouteIdMismatch` (`400`).
- Clinic context kuralı:
  - Liste/create/update’da istek `clinicId` + aktif context clinic uyuşmazsa `Appointments.ClinicContextMismatch`.
  - Detail/lifecycle’da clinic uyuşmazlığında kaynak gizleme için `Appointments.NotFound`.
- Create/update’da `petId` tenant içinde doğrulanır (`Pets.NotFound`).
- Create/update’da clinic tenant içinde ve aktif olmalıdır (`Clinics.NotFound`, `Clinics.Inactive`).
- Create’te `clinicId` gönderilmezse: tek aktif klinik otomatik seçilir; birden fazla aktif klinikte `Clinics.ClinicSelectionRequired`.

### UTC normalization, schedule window ve conflict semantiği

- `scheduledAtUtc` create/update/reschedule’da normalize edilir:
  - `Utc` → olduğu gibi
  - `Local` → `ToUniversalTime()`
  - `Unspecified` → `DateTimeKind.Utc` varsayımı ile işlenir
- Schedule window yalnız `Scheduled` statüsünde uygulanır:
  - en fazla 7 gün geçmiş (`Appointments.ScheduledTooFarInPast`)
  - en fazla 2 yıl gelecek (`Appointments.ScheduledTooFarInFuture`)
- Conflict kuralları yalnız `Scheduled` için uygulanır:
  - aynı clinic + aynı timestamp (`Appointments.ClinicSlotDuplicate`)
  - aynı pet + aynı timestamp (`Appointments.PetSlotDuplicate`)
- **Conflict semantiği timestamp-equality’dir**: interval/overlap hesaplaması yoktur.

### Liste davranışı (filter/search/paging/sort)

- Query: `page`, `pageSize`, `search`/`page.search`, `clinicId`, `clientId`, `petId`, `status`, `dateFromUtc`, `dateToUtc`.
- `search` metin kümesi:
  - randevu `notes`
  - pet metni (`name`, `species`, `breed`) + müşteri metni ile eşleşen pet id kümesi (`ListSearchPetIds`)
- Filtreler (`clinicId/clientId/petId/status/date`) birbirleri ile **AND** uygulanır. `clientId`: müşterinin hayvanlarının randevuları (Command DB: `ClientListPetIds`; `QueryReadModels:AppointmentsEnabled` açıkken read-model satırındaki `ClientId` — aynı küme).
- Sort yalnızca `scheduledAtUtc` + `asc|desc`; sort boşsa varsayılan **desc** (en yeni önce).
- `page/pageSize` handler içinde clamp edilir (`1..200`).

### DTO/response shape netliği

- Create response gövdesi `Guid` (wrapper DTO yok).
- `AppointmentListItemDto` ve `AppointmentDetailDto` alanları paraleldir:
  `clinicId/name`, `petId/name`, `clientId/name`, `speciesId/name`, `appointmentType`, `scheduledAtUtc`, `status`, `notes`.
- Detail’de ilişki kayıtları bulunamazsa bazı string alanlar boş (`""`) dönebilir (örn. `clientName`, `speciesName`).

### Lifecycle ve status geçişleri

- `cancel`, `complete`, `reschedule` yalnız `Scheduled` randevuda geçerlidir; aksi `Appointments.InvalidStatusTransition`.
- Update (`PUT`) domain `ApplyWriteUpdate` ile status geçişini uygular:
  - `Scheduled` -> detay güncelle
  - `Scheduled` -> `Completed` / `Cancelled` kabul
  - `Completed/Cancelled` -> sadece aynı statü no-op; başka statü reddedilir

### Muayene oluşturulunca otomatik tamamlanma (operasyonel kural)

- **Akış:** `POST /api/v1/examinations` isteğinde `appointmentId` doluysa, bağlı randevu erken resolve edilir; Cancelled guard geçerse muayene oluşturulur ve aynı uygulama çağrısı içinde randevu otomatik tamamlanır. Frontend ikinci bir `POST /appointments/{id}/complete` çağrısı göndermemelidir.
- **Durum matrisi (`appointmentId` doluyken):**
  - `Scheduled` → `Completed` (otomatik; aynı `SaveChanges` transaction’ında).
  - `Completed` → no-op (idempotent; muayene yine oluşturulur).
  - `Cancelled` → **fail** `Examinations.AppointmentCancelled` (HTTP `400`). Muayene oluşturulmaz, randevu durumu değişmez, `SaveChanges` çağrılmaz, klinik/pet resolve adımları bile atlanır.
- **`appointmentId` yoksa:** Hiçbir randevu etkilenmez; manuel muayene yaratımı yan etki doğurmaz.
- **Ödeme akışı:** `POST /api/v1/payments` hiçbir koşulda randevu durumunu değiştirmez. Finansal akış (ödeme) ile operasyonel akış (randevu lifecycle) birbirinden ayrıktır; ödeme modülü randevuyu yalnız doğrulama için okur (`IReadRepository<Appointment>`), write yüzeyi yoktur.
- **Durum enum’u:** Bu fazda `InProgress` eklenmemiştir; başarılı muayene = randevu `Completed` kabul edilir.
- **Hata yayılımı:** Domain `Complete()` başarısız olursa handler `Appointments.InvalidStatusTransition` ile başarısız döner; yarım kayıt oluşmaz (`SaveChanges` çağrılmamıştır).

### Gate / standard sapması notları (davranış değişmedi)

- **Gate farkı:** Create akışında `tenant.IsActive` kontrolü vardır; update/lifecycle handler’larında tenant aktiflik gate’i yoktur. Bu doküman mevcut davranışı kaydeder; değişiklik business onayı gerektirir.
- **Reschedule null-body sapması:** Controller’da `body is null` dalı doğrudan `Problem(...)` döner; `Result -> ToActionResult` standardından sapar. Bu sprintte davranış değişikliği yapılmamıştır; teknik borç olarak izlenir.

### Hata kodları (özet)

| Kod | HTTP (tipik) | Koşul |
|-----|--------------|-------|
| `Tenants.ContextMissing` | `400` | Tenant bağlamı yok |
| `Tenants.NotFound` / `Tenants.TenantInactive` | `404` / `403` | Create akışında tenant yok/pasif |
| `Appointments.RouteIdMismatch` | `400` | PUT route id ≠ body id |
| `Appointments.ClinicContextMismatch` | `400` | Query/body clinic aktif context ile çelişir |
| `Clinics.NotFound` / `Clinics.Inactive` | `404` / `400` | Klinik yok/pasif |
| `Clinics.ClinicSelectionRequired` | `400` | Create’te clinicId yok + birden fazla aktif klinik |
| `Pets.NotFound` | `404` | Pet yok / tenant dışı |
| `Appointments.ScheduledTooFarInPast/Future` | `400` | Schedule window ihlali |
| `Appointments.ClinicSlotDuplicate` / `Appointments.PetSlotDuplicate` | `409` | Timestamp-equality slot conflict |
| `Appointments.InvalidStatusTransition` | `400` | Geçersiz lifecycle/status geçişi |
| `Appointments.NotFound` | `404` | Kayıt yok veya clinic context nedeniyle gizlendi |
| `Appointments.Validation` | `400` | Enum/alan validasyonu |

---

## 17) Pets — `history-summary` (pet detay timeline)

**Endpoint:** `GET /api/v1/pets/{id}/history-summary` — yetki: `Pets.Read` (pet detay ile aynı).

**Amaç:** Pet detay ekranında birden fazla modül listesini ayrı ayrı çağırmak yerine, ilgili pet’in son klinik kayıtlarını tek yanıtta sunmak.

**Yanıt:** `PetHistorySummaryDto` — üst düzey `petId`, `petName`, `clientId`, `clientName` ve şu bloklar: `recentAppointments`, `recentExaminations`, `recentTreatments`, `recentPrescriptions`, `recentLabResults`, `recentHospitalizations`, `recentPayments`. Her blok öğesi ilgili modülün özet alanlarını taşır (klinik adı `clinicName` ile birlikte `clinicId`).

**`administrations` bloğu (ADR-013, uygulama kaydı):** muayeneye bağlı (`ExaminationId`) **iptal edilmemiş** ve **aşı kaydına bağlı olmayan** uygulamalar (iptaller bu blokta gösterilmez; iptal edilenler `GET /api/v1/administrations?examinationId=…&includeVoided=true` ile alınır). Öğe alanları: `id`, `administeredAtUtc`, `clinicId`, `clinicName`, `productName`, `unit`, `quantity`, `addedAfterFinalization` (kesinleştirmeden sonra eklendi rozeti), `lateEntryReason` (yalnız rozetli kayıtta dolu). Yetki bloğu için ek izin aranmaz (diğer bloklarla aynı: `Examinations.Read`). Sıralama `administeredAtUtc` en yeni önce; blok başına en fazla 10 (diğer bloklarla aynı).

**Sıralama ve limit:** Her blok kendi tarih alanına göre **en yeni önce** (`scheduledAtUtc`, `examinedAtUtc`, `treatmentDateUtc`, `prescribedAtUtc`, `resultDateUtc`, `admittedAtUtc`, `paidAtUtc`); blok başına en fazla **10** kayıt (`PetHistorySummaryConstants.RecentItemsTake`).

**Klinik bağlamı:** `IClinicContext.ClinicId` doluysa tüm bloklar yalnız bu klinikteki kayıtlarla sınırlıdır; boşsa tenant içindeki tüm kliniklerdeki ilgili pet kayıtları dahil edilir (client `recent-summary` ile aynı yaklaşım).

**Hatalar:** Tenant bağlamı yoksa `Tenants.ContextMissing`; pet yok / tenant dışıysa `Pets.NotFound`. FluentValidation (boş route id) → 400.

**Swagger:** `PetsContractSchemaFilter` — `PetHistorySummaryDto` ve alt öğe DTO’ları required/nullability ile hizalı.

---

## 18) Examinations — `related-summary` (muayene detay ilişkili kayıtlar)

**Endpoint:** `GET /api/v1/examinations/{id}/related-summary` — yetki: `Examinations.Read` (muayene detay ile aynı).

**Amaç:** Muayene detay ekranında bu muayeneye bağlı tedavi, reçete, lab, yatış ve ödemeleri ayrı liste endpoint’leri yerine tek yanıtta sunmak.

**Yanıt:** `ExaminationRelatedSummaryDto` — üst düzey `examinationId`, `petId`, `petName`, `clientId`, `clientName` ve şu bloklar: `treatments`, `prescriptions`, `labResults`, `hospitalizations`, `administrations`, `vaccinations`, `imaging`, `payments`. Her blok öğesi ilgili modülün özet alanlarını taşır (`clinicName` ile birlikte `clinicId`). Tedavi öğelerinde `examinationId` tekrarlanmaz (route’taki muayene zaten bağlamdır).

**Sıralama ve limit:** Her blok kendi tarih alanına göre **en yeni önce** (`treatmentDateUtc`, `prescribedAtUtc`, `resultDateUtc`, `admittedAtUtc`, `paidAtUtc`; `vaccinations` için `appliedAtUtc`, yoksa `dueAtUtc`; `imaging` için `performedAtUtc`); blok başına en fazla **10** kayıt (`ExaminationRelatedSummaryConstants.RelatedItemsTake`).

**`vaccinations` bloğu:** `Vaccination.ExaminationId` bu muayeneye eşit aşı kayıtları (tüm durumlar: `Scheduled`, `Applied`, `Cancelled`; `status` alanı ile ayrılır). Öğe: `id`, `vaccineName`, `status` (string enum), `appliedAtUtc` (null olabilir), `dueAtUtc` (null olabilir), `clinicId`, `clinicName`. Blok yalnız çağıranın `Vaccinations.Read` izni varsa dolar; izin yoksa `[]` döner (diğer bloklarla aynı izin süzmesi). Uygulamaya bağlı aşı (`ADMINISTRATIONS_API_CONTRACT.md` bölüm 9) yalnız burada aşı satırı olarak görünür, `administrations` bloğunda yoktur.

**`imaging` bloğu:** `ImagingRecord.ExaminationId` bu muayeneye eşit görüntüleme kayıtları (tüm durumlar: `Active`, `Cancelled`; `status` alanı ile ayrılır, aşı bloğuyla aynı kural). Öğe: `id`, `performedAtUtc`, `modality` (string enum: `XRay`, `Ultrasound`, `CT`, `MRI`, `Endoscopy`, `ClinicalPhoto`, `Other`), `description` (null olabilir), `status`, `addedAfterFinalization` ("kesinleştirmeden sonra eklendi" rozeti; `addedAfterExaminationFinalization` ile aynı değer), `clinicId`, `clinicName`. Blok yalnız çağıranın `Imaging.Read` izni varsa dolar; izin yoksa `[]` döner. Detay rotası `/panel/imaging/{id}` (`IMAGING_API_CONTRACT.md`).

**Klinik bağlamı:** `IClinicContext.ClinicId` doluysa önce muayenenin kendisi bu klinikte olmalıdır (aksi halde `Examinations.NotFound`, `GET /api/v1/examinations/{id}` ile aynı gizleme); ardından her blok yalnız bu klinikteki ve `ExaminationId` bu muayeneye eşit kayıtları içerir. Bağlam yoksa tenant içindeki tüm kliniklerde bu muayeneye bağlı kayıtlar dahildir (pet `history-summary` ile uyumlu yaklaşım).

**Frontend için değişenler (additive, kırıcı değil):** yanıta `vaccinations` dizisi eklendi (her zaman mevcut, izin yoksa `[]`); `GET /vaccinations?examinationId=` süzgeci eklendi. Muayene çalışma alanı aşı satırlarını artık oturum dışı da buradan okuyabilir.

**Frontend için değişenler (additive, kırıcı değil) — görüntüleme:** yanıta `imaging` dizisi eklendi (her zaman mevcut, izin yoksa `[]`). Muayene çalışma alanı "İşlemler" listesi görüntülemeyi ayrı liste ucu çağırmadan buradan okur.

**Hatalar:** Tenant bağlamı yoksa `Tenants.ContextMissing`; muayene yok / tenant dışı / aktif klinik ile uyumsuzsa `Examinations.NotFound`. FluentValidation (boş route id) → 400.

**Swagger:** `ExaminationsContractSchemaFilter` — `ExaminationRelatedSummaryDto` ve alt öğe DTO’ları required/nullability ile hizalı.

---

## 18.5) Clients — CRUD ve liste

**Kapsam:** Müşteri (hayvan sahibi) oluşturma, güncelleme, detay ve sayfalı liste. Tüm kayıtlar **kiracı (`tenant_id`)** kapsamındadır; müşteri **klinik bazlı değildir** (`ClientsController` + handler’lar `ITenantContext`).

### Endpoint ve yetki

| Method | Path | Policy | Not |
|--------|------|--------|-----|
| `POST` | `/api/v1/clients` | `Clients.Create` | `201 Created` + `ClientCreatedDto`; `Location` → `GET .../clients/{id}` |
| `PUT` | `/api/v1/clients/{id}` | `Clients.Create` | **Ayrı `Clients.Update` permission yok**; oluşturma ile aynı policy (ürün kararı). `204 No Content` |
| `GET` | `/api/v1/clients` | `Clients.Read` | Sayfalı liste `PagedResult<ClientListItemDto>` |
| `GET` | `/api/v1/clients/{id}` | `Clients.Read` | `ClientDetailDto` |

Controller, tenant çözülemezse `TryGetResolvedTenant` ile **işleme girmeden** hata döner (diğer modüllerle aynı).

### Route / body id (`Clients.RouteIdMismatch`)

- `PUT` isteğinde **route `id` esas kaynaktır** (§3.4).
- Body’deki `UpdateClientCommand.Id` **boş (`Guid.Empty`)** ise route id ile doldurulur.
- Body id **dolu** ve route id ile **farklıysa** → `400`, `extensions.code`: **`Clients.RouteIdMismatch`**.

### DTO farkları (yanıt şekli değiştirilmez)

| DTO | Amaç | Alanlar (özet) |
|-----|------|----------------|
| `ClientCreatedDto` | `POST` başarı gövdesi | `Id`, `TenantId`, `FullName`, `Email`, `Phone` — **Address, CreatedAtUtc yok** (tam alan için `GET` detay) |
| `ClientListItemDto` | Liste satırı | `Id`, `TenantId`, `CreatedAtUtc`, `FullName`, `Email`, `Phone` — **Address, UpdatedAtUtc yok** |
| `ClientDetailDto` | `GET` detay | `Id`, `TenantId`, `CreatedAtUtc`, `UpdatedAtUtc`, `FullName`, `Email`, `Phone`, `Address` |

### Liste: sayfalama ve arama

- Query: `page`, `pageSize` (1–200, handler içinde **clamp**), `search` ve/veya `page.search` — üst düzey `search` doluysa **önceliklidir** (`PageRequestQuery.WithMergedSearch`, Payments ile aynı).
- **Sıralama:** `PageRequest.Sort` / `Order` alanları **işlenmez**; liste `FullName` sonra `Id` ile sabit sıralıdır (`ClientsByTenantPagedSpec`).
- **Arama:** Normalize edilmiş terim `LIKE %...%` ile `FullName`, `Email`, `Phone`, `PhoneNormalized` üzerinde (§10 arama tablosu ile uyumlu).

### İş kuralı hataları (`Result` → `ProblemDetails` + `extensions.code`)

| Kod | HTTP | Koşul |
|-----|------|--------|
| `Tenants.ContextMissing` | `400` | JWT / context’te kiracı yok |
| `Tenants.NotFound` | `404` | Kiracı satırı yok |
| `Tenants.TenantInactive` | `403` | Pasif kiracıda oluşturma/güncelleme |
| `Clients.NotFound` | `404` | Bu kiracıda müşteri yok / yanlış id |
| **`Clients.DuplicateClient`** | **`409`** | Aynı kiracıda **(1)** normalize **ad + e-posta** (e-posta dolu) veya **(2)** normalize **ad + telefon** (telefon dolu); ad `Trim` + küçük harf ile karşılaştırılır. **Yalnızca** aynı e-posta, **yalnızca** aynı telefon veya **e-posta+telefon ama farklı ad** tek başına engel değildir (create/update; güncellemede kendi `id` hariç) |
| `Clients.RouteIdMismatch` | `400` | `PUT` route id ≠ body id |

FluentValidation (validator’lar) → `400` `ValidationProblemDetails` (Mediator pipeline).

### Özet endpoint’ler (değişmedi)

`GET .../recent-summary` ve `GET .../payment-summary` için §19 ve mevcut §4/§19 maddeleri geçerlidir.

---

## 19) Finance+ v1 — `payment-summary` & `finance-summary`

### 19.1 Clients — `GET /api/v1/clients/{id}/payment-summary`

**Yetki:** `Clients.Read` (müşteri detay ile aynı).

**Yanıt:** `ClientPaymentSummaryDto` — `clientId`, `clientName`, `totalPaymentsCount`, `totalPaidAmount`, `currencyTotals[]` (`currency`, `totalAmount`), `lastPaymentAtUtc` (yoksa null), `recentPayments[]` (`id`, `paidAtUtc`, `clinicId`, `clinicName`, `petId`, `petName`, `amount`, `currency`, `method`, `notes`).

**Klinik bağlamı:** `IClinicContext.ClinicId` doluysa yalnız bu klinikteki ödemeler; boşsa tenant içindeki tüm kliniklerdeki bu müşterinin ödemeleri.

**Hatalar:** Tenant yok → `Tenants.ContextMissing`; müşteri yok → `Clients.NotFound`. FluentValidation (boş route id) → 400.

**Swagger:** `ClientsContractSchemaFilter` — `ClientPaymentSummaryDto` ve alt DTO’lar.

### 19.2 Dashboard — `GET /api/v1/dashboard/finance-summary`

**Yetki:** `Dashboard.Read` (`GET /dashboard/summary` ile aynı).

**Yanıt:** `DashboardFinanceSummaryDto` — `todayTotalPaid`, `weekTotalPaid`, `monthTotalPaid`, `todayPaymentsCount`, `weekPaymentsCount`, `monthPaymentsCount`, `recentPayments[]` (`id`, `paidAtUtc`, `clientId`, `clientName`, `petId`, `petName`, `amount`, `currency`, `method`).

**Tarih pencereleri:** İstanbul takvimine göre **bugün** (`OperationDayBounds` ile aynı gün kutusu); **hafta** Pazartesi 00:00–Pazartesi 00:00 (bitiş hariç); **ay** ayın 1’i 00:00–sonraki ayın 1’i 00:00 (bitiş hariç). `PaidAtUtc` bu aralıklarda `[start, end)` kuralıyla filtrelenir.

**Toplamlar:** Aynı penceredeki ödemelerin `amount` değerleri toplanır; **kur dönüşümü yok** (farklı para birimleri aynı toplama eklenir — KPI yorumu için `currencyTotals` yok; ileri sürümde ayrılabilir).

**Klinik bağlamı:** Aktif klinik varsa tüm metrikler ve `recentPayments` yalnız bu klinik için.

**Hatalar:** `Tenants.ContextMissing`.

**Swagger:** `DashboardContractSchemaFilter` — `DashboardFinanceSummaryDto`, `DashboardFinanceRecentPaymentDto`.

---

## 20) Tenants — `subscription-summary` (kiracı abonelik özeti, Faz 1)

**Endpoint:** `GET /api/v1/tenants/{tenantId}/subscription-summary`

**Yetki:** `Subscriptions.Read` **veya** `Tenants.Read`. JWT’deki `tenant_id` ile route `tenantId` aynı olmalıdır; **başka kiracının** özetini yalnızca `Tenants.Read` (platform) ile görebilirsiniz. Aksi halde `Tenants.AccessDenied` (`403`).

**Amaç:** Kiracıya bağlı plan kataloğu, abonelik durumu, trial tarihleri ve kalan gün bilgisini tek yanıtta sunmak (ödeme entegrasyonu yok; Faz 1 salt okunur özet).

**Yanıt:** `TenantSubscriptionSummaryDto` — `tenantId`, `tenantName`, `planCode` (string API kodu: `Basic` / `Pro` / `Premium`), `planName`, `status` (**effective** `TenantSubscriptionStatus`; JSON **numeric**: `Trialing=0`, `Active=1`, `ReadOnly=2`, `Cancelled=3`), `trialStartsAtUtc`, `trialEndsAtUtc` (opsiyonel), `daysRemaining` (yalnız `Trialing` ve `trialEndsAtUtc` varken; aksi halde null), `isReadOnly`, `canManageSubscription` (**`Tenants.Create`** — **checkout yetkisi değil**; ayrıntı **§20.1**), `currentPeriodStartUtc`, `currentPeriodEndUtc`, `billingCycleAnchorUtc`, `nextBillingAtUtc`, `pendingPlanChange`, `availablePlans[]` (`code`, `name`, `description`, `maxUsers`, `monthlyPriceMinor`, `yearlyPriceMinor`; fiyatlar WEB-007, `SUBSCRIPTION_PLAN_CATALOG_API_CONTRACT.md`).

**Veri:** `TenantSubscriptions` tablosu kiracı ile 1:1 (`TenantId` PK). Yeni kiracı oluşturma (`POST /tenants`) sonrası varsayılan olarak Basic plan + Trialing + 14 gün trial (`SubscriptionTrialDefaults.TrialDays`) yazılır. Eski kiracılar için migration ile backfill uygulanır.

**Hatalar:** Kiracı bağlamı yok → `Tenants.ContextMissing`; abonelik satırı yok → `Subscriptions.NotFound`; tenant yok → `Tenants.NotFound`; izin yok → `Auth.PermissionDenied` veya `Tenants.AccessDenied`. FluentValidation (geçersiz route `tenantId`) → `400`.

**Swagger:** Controller `ProducesResponseType(typeof(TenantSubscriptionSummaryDto), 200)`; enum şeması OpenAPI’da `TenantSubscriptionStatus` olarak görünür.

### 20.1) Settings / Subscription — özet contract (tek kaynak)

**Kapsam:** Panel “ayarlar / abonelik” ekranı; uçlar `TenantsController` (`/api/v1/tenants/{tenantId}/…`) ve anonim billing uçları (`BillingCallbacksController`, `BillingWebhooksController`). Sağlayıcı soyutlaması: `BillingProvider`, `IBillingCheckoutProvider`, `ISubscriptionCheckoutActivationService` (ayrıntı **§24**).

#### Yetki matrisi (özet okuma vs yönetim)

| İşlem | Policy / kontrol | Not |
|--------|------------------|-----|
| `GET …/subscription-summary` | Handler: `Subscriptions.Read` **veya** `Tenants.Read`; JWT `tenant_id` = route **veya** platform `Tenants.Read` | Controller’da tek policy yok; yetki handler’da. |
| Checkout başlat / durum / finalize; plan değişikliği (downgrade schedule, pending, cancel) | `Subscriptions.Manage` + `TryGetResolvedTenant` | Abonelik **yönetimi** dar yetki. |
| `canManageSubscription` (özet DTO) | **`Tenants.Create` claim’i** ile hesaplanır | **Checkout yönetimi değildir.** Gerçek checkout/plan işlemleri için **`Subscriptions.Manage`** gerekir; UI bu iki bayrağı karıştırmamalıdır. |

#### `TenantSubscriptionSummaryDto` (özet)

- Kimlik: `tenantId`, `tenantName`.
- Plan: `planCode`, `planName` (API string kodları: `Basic` / `Pro` / `Premium` — `SubscriptionPlanCatalog.ToApiCode`).
- Durum: `status` (**effective** status: trial bitişi sonrası `Trialing` bile olsa effective `ReadOnly` olabilir), `trialStartsAtUtc`, `trialEndsAtUtc`, `daysRemaining`, `isReadOnly`.
- Dönem: `currentPeriodStartUtc`, `currentPeriodEndUtc`, `billingCycleAnchorUtc`, `nextBillingAtUtc`.
- UI bayrakları: `canManageSubscription` (**yukarıdaki tablo**).
- `pendingPlanChange` (`PendingSubscriptionPlanChangeDto` veya null), `rejectedPlanChange` (dönem sonunda sığmadığı için uygulanmayan son düşürme ve bugünkü `fit`; yoksa null, `PLAN_FEATURES_API_CONTRACT.md` §4), `availablePlans[]` (`SubscriptionPlanOptionDto`: `code`, `name`, `description`, `maxUsers`, `monthlyPriceMinor`, `yearlyPriceMinor`; fiyat kilidi varsa kilitli fiyat; `discountedMonthlyPriceMinor`, `discountedYearlyPriceMinor`: kiracının indirim kodu bir sonraki ödemeye uygulanacaksa indirimli tutar, yoksa `null`, 2026-12-01, `SALES_PARTNER_DISCOUNT_API_CONTRACT.md` §10), `complimentaryUntilUtc`, `priceLockedUntilUtc` ve `paidPeriodStartsAtUtc` (kurucu klinik, 2026-11-30; `SALES_PARTNER_DISCOUNT_API_CONTRACT.md` §9).

#### `SubscriptionCheckoutSessionDto` (checkout oturumu)

- `checkoutSessionId`, `tenantId`, `currentPlanCode`, `targetPlanCode`, `status` (`BillingCheckoutSessionStatus`), `provider` (`BillingProvider`), `checkoutUrl`, `canContinue`, `expiresAtUtc`.
- Opsiyonel proration: `chargeCurrencyCode`, `proratedChargeMinor`, `prorationRatio` (upgrade ve fiyat yapılandırması varsa).

#### Callback vs webhook vs finalize (kodla uyumlu akış)

- **Iyzico callback** — `POST /api/v1/billing/iyzico/callback` (`AllowAnonymous`, form POST): kullanıcıyı panel subscription URL’sine yönlendirir (`checkout=processing`, `provider=iyzico`, `checkoutSessionId`). Yönlendirmeden önce oturum (form kimliği ya da `token` ile bulunur) **iyzico'ya sorulur**; ödeme alınmışsa abonelik `BillingActivationSource.ProviderVerified` ile hemen etkinleşir. Formdaki veriye güvenilmez, doğrulama sağlayıcı sorgusudur; sorgu başarısız olsa da yönlendirme yapılır. Webhook ayrıca işler, tamamlanmış oturumda tekrar işlem yapmaz.
- **Webhook** — `POST /api/v1/webhooks/billing/stripe` | `…/iyzico`: ham gövde + imza; `ProcessBillingWebhookCommand` → idempotent aktivasyon hattı.
- **Finalize** — `POST /api/v1/tenants/{tenantId}/subscription-checkout/{checkoutSessionId}/finalize` (`Subscriptions.Manage`): **`BillingActivationSource.Manual`** ile `ISubscriptionCheckoutActivationService.TryActivateAsync`; read-only tenant için guard **muafiyeti** **§24.4**.
- **Vazgeçme** — `POST /api/v1/tenants/{tenantId}/subscription-checkout/{checkoutSessionId}/cancel` (`Subscriptions.Manage`, gövde yok, **204**): panel sağlayıcıdan iptal dönüşü (`checkout=cancel`) alınca çağırır. Açık (`Pending`/`RedirectReady`) oturum `Cancelled` olur; sağlayıcı o sayfanın token'ını geçersiz kıldığı için oturum açık kalırsa sonraki başlatma ölü sayfayı (iyzico "Geçersiz token") yeniden kullanırdı. Kapalı oturumda işlem yapmaz, yine **204**; bilinmeyen oturum **404** `Subscriptions.CheckoutSessionNotFound`. Read-only tenant için guard muafiyeti finalize ile aynıdır.
- **Doğrulanmış ödeme ve periyodik uzlaştırma** — `Webhook` ya da `ProviderVerified` kaynaklı etkinleştirme, oturum kapanmış olsa da (süresi dolmuş, iptal, başarısız deneme) yapılır: para sağlayıcıda alınmıştır (`MarkCompletedByVerifiedPayment`, uyarı loglanır). `Manual` (panel finalize) yalnız açık Manual oturumu tamamlar (BILL-002). Arka plan işi (`Billing:CheckoutReconciliation`, varsayılan 5 dk, son 180 dk) Manual olmayan, tamamlanmamış oturumları sağlayıcıya sorar ve ödenmiş olanı etkinleştirir. Callback ucu IP başına dakikada 20 istekle sınırlıdır (`billing-callback`); dönüşte tamamlanmamış oturum kapalı olsa da sağlayıcıya sorulur. Bir oturum etkinleşince kiracının diğer açık oturumu `Cancelled` olur.
- **Çift ödeme (BILL-005)** — Doğrulanmış ödeme gelen oturum açıldıktan **sonra** kiracının başka bir oturumu tamamlanmışsa iki ödeme aynı denemeye aittir (ör. paket değiştirilip eski sayfa da ödendi): ilk işlenen geçerlidir, bu ödeme paketi değiştirmez. Oturum `RefundStatus = Pending` olur (açıksa `Cancelled`); webhook **200** döner (`Billing.DuplicatePayment` işlenmiş sayılır). Oturum açılmadan önce tamamlanmış ödeme ayrı satın almadır. Arka plan işi her turda bekleyen iadeleri sağlayıcıda geri verir: iyzico'da önce iptal (`Cancel`), olmazsa tutar bazlı iade; 3 başarısız denemeden ya da otomatik iadesi olmayan sağlayıcıda (Stripe) `ManualRequired`. `GET …/subscription-checkout/{id}` yanıtında `refundStatus` (`Pending` | `Refunded` | `ManualRequired`, olağan oturumda `null`).
- **Çift ödeme yönetimi (platform yöneticisi)** — `GET /api/v1/admin/billing/duplicate-payments` (en fazla 200 satır; `ManualRequired` önce, sonra en yeni tespit): `checkoutSessionId`, `tenantId`, `tenantName`, `targetPlanCode`, `billingPeriod`, `provider`, `amountMinor` (çekilen, kuruş), `currencyCode`, `detectedAtUtc`, `refundStatus`, `refundAttemptCount`, `refundFailureReason` (sağlayıcının ham hata metni), `refundedAtUtc`. `POST …/duplicate-payments/{checkoutSessionId}/mark-refunded` → **204** (iade sağlayıcı panelinden yapıldı; `Refunded` ise de 204), `Pending` için **409** `Billing.DuplicatePaymentRefundInProgress`, bulunamazsa **404** `Billing.DuplicatePaymentNotFound`. Klinik rolleri **403**.
- **Açık oturumun uzlaştırılması** — `POST …/subscription-checkout` en başta, kiracının açık oturumu varsa (hedef ne olursa olsun) sağlayıcıya sayfa durumunu sorar (`ICheckoutPaymentReconciler`; iyzico'da CheckoutForm retrieve). Ödeme alınmışsa oturum `ProviderVerified` ile etkinleşir ve **409** `Subscriptions.CheckoutAlreadyPaid` döner, istek başka hiçbir şeye dokunmaz (ödenmiş oturum iptal edilmez). Aynı hedef ve dönemde ödenebilir sayfa aynı oturumla döner; diğer durumlarda oturum `Cancelled` olur ve yenisi açılır. Panel "Ödemeye devam et"te saklı adrese doğrudan gitmez, bu ucu çağırır. iyzico eşlemesi (sandbox gözlemi): `5122` ve `FAILURE` ödenebilir, `success`+`SUCCESS` ödenmiş.

#### Read-only tenant

- Yazma çoğu mutation’da **§23** ile engellenir; **checkout komutları ve webhook işleme** kontrollü muafiyet ile çalışır (**§24.4**). Özet okuma (`subscription-summary`) read-only kiracıda da **açıktır** (**§23.1**).

---

## 21) Public — `owner-signup` (Faz 2 public onboarding)

**Endpoint:** `POST /api/v1/public/owner-signup`

**Yetki:** `AllowAnonymous` (public endpoint). Mevcut panel içi onboarding/tenant setup akışının yerine geçmez; ayrı use-case.

**Amaç:** İlk müşterinin tek çağrıda seçtiği paket ile owner hesabı, tenant, ilk klinik ve üyelik bağlarını kurmak.

**Request body:** `planCode`, `tenantName`, `clinicName`, `clinicCity`, `email`, `password`.

**İş akışı (tek command transaction sınırı):**
- `planCode` katalog doğrulaması (`Basic`, `Pro`, `Premium`).
- `email` duplicate kontrolü (`Users.DuplicateEmail`).
- `tenantName` duplicate kontrolü (`Tenants.DuplicateName`).
- owner user oluşturma + `Admin` role.
- tenant + seçilen plan ile `TenantSubscription.StartTrial(...)`.
- ilk clinic oluşturma + `UserTenant` / `UserClinic` üyelikleri.
- `Admin` operation-claim bağlantısı (login/refresh permission claim zinciri ile uyumlu).

**Response:** `PublicOwnerSignupResultDto` — `tenantId`, `clinicId`, `userId`, `planCode`, `trialStartsAtUtc`, `trialEndsAtUtc`, `canLogin`, `nextStep` (`login`).

**Hatalar:** FluentValidation → `400 ValidationProblemDetails`; iş kuralı hataları `Result` + `ProblemDetails` (`extensions.code`) döner. Örnek kodlar: `Subscriptions.PlanCodeInvalid`, `Users.DuplicateEmail`, `Tenants.DuplicateName`, `Clinics.DuplicateName`, `Auth.AdminClaimMissing`.

**Out-of-scope (Faz 2):** ödeme entegrasyonu, invite/join, trial sonrası read-only enforcement.

---

## 22) Tenants — davet / join (Faz 3) + kullanıcı kotası

### 22.1 Kullanıcı limiti (ürün kararı)

- **Kotanın kaynağı:** `SubscriptionPlanCatalog` içindeki `MaxUsers` (Basic **3**, Pro **5**, Premium **15**). Mevcut üye sayısı sınırın üstündeyse (eski kiracı) üyeler kalır, yalnız yeni davet ve kabul reddedilir. Paket değişimi (planlı düşürme, denemede değişim, ücretliye geçiş) hedef pakete sığmıyorsa 409 `Subscriptions.PlanLimitsExceeded` (üye + bekleyen davet ve aktif klinik; `PLAN_FEATURES_API_CONTRACT.md` §4, ADR-035 2026-11-08).
- **Sayım tanımı:** Belirli bir `tenantId` için **`UserTenants` satır sayısı** = o kiracıdaki aktif üyelik sayısı (slot).
- **Bekleyen davetler:** Süresi dolmamış ve `Pending` durumundaki `TenantInvites` kayıtları da slot rezervasyonu sayılır (davet oluştururken `üye + bekleyen davet + 1 ≤ maxUsers` kuralı).
- **İki noktada kontrol:** (1) `POST …/invites` oluşturma, (2) kabul (`accept` / `signup-and-accept`) — araya giren yeni üyeler için kabul anında tekrar `üye sayısı < maxUsers` doğrulanır.
- **Kota aşımı kodu:** `Subscriptions.UserLimitExceeded` → HTTP **403** (`ResultExtensions`).

**Tek-kiracı kullanıcı modeli:** `UserTenants` üzerinde kullanıcı başına tek satır (mevcut indeks). Davet kabulü, kullanıcının zaten **başka bir kiracıda** üyeliği varsa reddedilir (`Invites.UserBelongsToAnotherTenant`).

### 22.2 Abonelik / tenant durumu

Davet **oluşturma ve kabul** için: kiracı **aktif** olmalı; abonelik **Trialing** veya **Active** olmalı. Ancak **trial tarihi geçmişse** (status hâlâ `Trialing` olsa bile) abonelik **effective ReadOnly** sayılır ve davet akışları engellenir.

- **Engelleme kodları (Faz 4):**
  - `Subscriptions.TenantReadOnly` → HTTP **403**
  - `Subscriptions.TenantCancelled` → HTTP **403**

### 22.3 Endpoint’ler

**A) Davet oluştur** — `POST /api/v1/tenants/{tenantId}/invites`

- **Yetki:** `Tenants.InviteCreate`; JWT `tenant_id` route `tenantId` ile aynı olmalı (`TryGetResolvedTenant`).
- **Body:** `email`, `clinicId`, `operationClaimId`, isteğe bağlı `expiresAtUtc` (yoksa **7 gün**).
- **Response:** `CreateTenantInviteResultDto` — `inviteId`, `token` (ham, yalnızca bu yanıtta), `email`, `tenantId`, `clinicId`, `expiresAtUtc`.

**B) Davet doğrula (public)** — `GET /api/v1/public/invites/{token}`

- **Yetki:** `AllowAnonymous`.
- **Response:** `PublicTenantInviteDetailDto` — `inviteToken`, `tenantId`, `tenantName`, `clinicId`, `clinicName`, `email`, `expiresAtUtc`, `isExpired`, `isPending`, `canJoin`, `requiresLogin`, `requiresSignup`.

**C) Mevcut kullanıcı kabul** — `POST /api/v1/public/invites/{token}/accept`

- **Yetki:** `[Authorize]` (access token).
- Oturumdaki kullanıcının e-postası davetteki `email` ile eşleşmeli (`Invites.EmailMismatch`).

**D) Kayıt + kabul** — `POST /api/v1/public/invites/{token}/signup-and-accept`

- **Yetki:** `AllowAnonymous`; **body:** `password`.
- Davet e-postası ile hesap zaten varsa `Invites.RequiresLogin` (login + `accept` kullanılmalı).

### 22.4 `subscription-summary` plan seçenekleri

`SubscriptionPlanOptionDto` alanları: `code`, `name`, `description`, **`maxUsers`** (panelde kota gösterimi için), `monthlyPriceMinor` ve `yearlyPriceMinor` (kuruş, KDV hariç; yapılandırılmamışsa `null`; WEB-007). Aynı katalog ve fiyat anonim `GET /api/v1/public/subscription-plans` ile tanıtım sitesine açıktır (`SUBSCRIPTION_PLAN_CATALOG_API_CONTRACT.md`).

### 22.5 Davet — atanabilir operation claim (rol) listesi

**Endpoint:** `GET /api/v1/tenants/{tenantId}/assignable-operation-claims`

**Yetki:** `Tenants.InviteCreate`; JWT `tenant_id` route `tenantId` ile aynı (`TryGetResolvedTenant`).

**Amaç:** Davet oluşturma ekranındaki rol dropdown’unu beslemek. Liste **kullanıcının sahip olduğu claim’lerden değil**, **`OperationClaims` tablosundaki whitelist’li kiracı-üyelik rollerinden** üretilir; dönen `operationClaimId` değerleri doğrudan `POST /api/v1/tenants/{tenantId}/invites` gövdesindeki `operationClaimId` ile aynı olmalıdır.

**Ürün kararı:** Tüm `OperationClaim` kayıtları expose edilmez; uygulama tarafında `InviteAssignableOperationClaimsCatalog.NamesInDisplayOrder` **whitelist** (ör. `Admin`, `ClinicAdmin`, `Veteriner`, `Sekreter`). Teknik/internal roller bu listede yoksa API’de görünmez. Startup’ta `InviteAssignableOperationClaimsSeeder` eksik claim satırlarını idempotent oluşturur (permission matrisi bu seeder’da bağlanmaz; yalnız satır vardır).

**Yanıt:** `AssignableOperationClaimForInviteDto[]` — `operationClaimId`, `operationClaimName` (sıra whitelist görüntü sırasıyla uyumlu).

**Invite create ile ilişki:** `POST …/invites` hem kaydın `OperationClaims` içinde varlığını hem de adının whitelist’te olduğunu doğrular; whitelist dışı id için `Invites.OperationClaimNotAssignable` (`403`).

### 22.5.1 Davet rolü — permission matrisi (read-only)

**Endpoint:** `GET /api/v1/tenants/{tenantId}/assignable-role-permission-matrix`

**Yetki:** `Tenants.InviteCreate` (§22.5 ile aynı çizgi); JWT `tenant_id` route `tenantId` ile aynı (`TryGetResolvedTenant` + handler tenant eşlemesi).

**Amaç:** Tenant panelinde (veya dokümantasyonda) **whitelist** rollerinin (`InviteAssignableOperationClaimsCatalog`) veritabanındaki `OperationClaimPermission` → `Permission` bağlarını **okunur** şekilde göstermek. **Yazma yok**; global admin `OperationClaimPermissions` yönetim API’sinin yerini almaz.

**Yanıt:** `TenantAssignableRolePermissionMatrixRowDto[]` — sıra §22.5 ile aynı. Her satır: `operationClaimId`, `operationClaimName`, `permissions[]` (`code`, `description`, `group`). Bağlı permission yoksa `permissions` boş dizidir (rol satırı yine döner).

**Not:** Efektif permission kümesi `RolePermissionBindingSeeder` ve operasyonel admin atamalarıyla DB’de evrilir; bu uç canlı bağları yansıtır.

### 22.6 Tenant paneli — üye listesi ve davet listesi (tenant-scoped)

**Amaç:** Tenant panelinde kullanılacak **kiracıya özgü** listeler; platform geneli `GET /api/v1/admin/users` ile karıştırılmamalıdır (farklı yetki modeli ve veri sınırı).

**Ortak kurallar**

- **Yetki:** `Tenants.InviteCreate` (davet oluşturma / assignable claims ile aynı çizgi).
- **Tenant eşlemesi:** JWT `tenant_id` route `tenantId` ile aynı olmalı (`TryGetResolvedTenant` + handler’da `jwtTenantId == tenantId`). Aksi: `Tenants.AccessDenied` veya bağlam yoksa `Tenants.ContextMissing`.
- **Sayfalama:** `PageRequest` — `page` (1 tabanlı), `pageSize` (1–200 clamp).
- **Arama:** `search` → e-posta üzerinde **contains** (trim + küçük harf; büyük/küçük harf duyarsız).
- **Sıralama:** `sort` / `order` **işlenmez**; sabit sıra: üyelerde e-posta artan; davetlerde `createdAtUtc` azalan.

**E) Kiracı üyeleri** — `GET /api/v1/tenants/{tenantId}/members`

- **Kaynak:** `UserTenants` + `User` (yalnızca `TenantId == tenantId` satırları).
- **Yanıt:** `PagedResult<TenantMemberListItemDto>` — `userId`, `email`, `name?` (display fallback; detay §22.11), `emailConfirmed`, `createdAtUtc` (kullanıcı kaydı).

**F) Kiracı davetleri** — `GET /api/v1/tenants/{tenantId}/invites`

- **Kaynak:** `TenantInvites` (yalnızca ilgili `tenantId`).
- **Opsiyonel sorgu:** `status` — `TenantInviteStatus` (`Pending`, `Accepted`, `Revoked`).
- **Yanıt:** `PagedResult<TenantInviteListItemDto>` — `id`, `email`, `clinicId`, `clinicName` (varsa), `operationClaimId`, `operationClaimName` (varsa), `status`, `isExpired` (`Pending` ve `expiresAtUtc` geçmişse `true`), `expiresAtUtc`, `createdAtUtc`.

### 22.7 Tenant paneli — davet yaşam döngüsü yönetimi (detail / cancel / resend)

**Amaç:** Tenant panelinden **tek davetin** yönetimi — detay görüntüleme, iptal (`Revoked`), yeniden gönderim (token + expiry yenileme). Davet `create` (`POST …/invites`) ve **public accept/signup** akışları **değişmez**.

**Ortak kurallar**

- **Yetki:** `Tenants.InviteCreate` (davet oluşturma ile aynı çizgi; ayrı permission açılmadı).
- **Tenant eşlemesi:** JWT `tenant_id` route `tenantId` ile aynı olmalı (`TryGetResolvedTenant` + handler’da `jwtTenantId == tenantId`). Aksi: `Tenants.AccessDenied` / bağlam yoksa `Tenants.ContextMissing`.
- **Tenant-scoped okuma:** Davet `TenantInviteByTenantAndIdSpec` (`TenantId + Id`) ile çözülür; farklı kiracının daveti **asla** görünmez → bulunamazsa `Invites.NotFound` (**404**).
- **Abonelik guard’ı:** Detail **Query** olduğu için etkilenmez. Cancel ve Resend **Command** olduğundan §23.2 merkezi write-guard kapsamındadır (`Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled`, **403**).
- **Ham token:** Yalnızca create ve resend yanıtında **bir kez** döner; detail asla ham token döndürmez; depoda sadece hash tutulur.

**G) Davet detayı** — `GET /api/v1/tenants/{tenantId}/invites/{inviteId}`

- **Yanıt:** `TenantInviteDetailDto` — `id`, `tenantId`, `email`, `clinicId`, `clinicName` (varsa), `operationClaimId`, `operationClaimName` (varsa), `status`, `isExpired`, `expiresAtUtc`, `createdAtUtc`, `acceptedAtUtc?`, `acceptedByUserId?`, **`canCancelInvite`**, **`canResendInvite`**.
- **`canCancelInvite` / `canResendInvite`:** Yalnızca `status === Pending` iken `true` (iptal ve resend komutlarıyla aynı önkoşul; süresi dolmuş bekleyen davetlerde de `true` — komutlar geçerli). `Accepted` / `Revoked` için `false` (UI yanlış CTA göstermesin diye açık bayrak).
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Invites.NotFound` (**404**).

**H) Daveti iptal et** — `POST /api/v1/tenants/{tenantId}/invites/{inviteId}/cancel`

- **Gövde:** yok.
- **Yanıt:** `CancelTenantInviteResultDto` — `inviteId`, `status` (işlem sonrası), `alreadyCancelled` (idempotency).
- **Durum makinesi:**
  - `Pending` → `Revoked` (kaydedilir; `alreadyCancelled = false`).
  - `Revoked` → **idempotent success**: kaydetmez, `alreadyCancelled = true` döner.
  - `Accepted` → `Invites.InvalidState` (iş kuralı hatası; kabul edilmiş davet geri alınamaz).
- **Tenant inactive / abonelik kapalı:** guard önce çalışır (`Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled`).

**I) Daveti yeniden gönder** — `POST /api/v1/tenants/{tenantId}/invites/{inviteId}/resend`

- **Gövde (opsiyonel):** `{ "expiresAtUtc": "..." }` — verilmezse `utcNow + InviteDefaults.DefaultExpiryDays` uygulanır.
- **Davranış:** Aynı davet kaydı üzerinde **yeni token hash** + **yeni `expiresAtUtc`** yazılır. **`Id` korunur**, **`CreatedAtUtc` korunur** (audit amaçlı ilk oluşturma tarihi). Duplicate-pending kuralı aynı kayıt üzerinde olduğu için tetiklenmez.
- **Yanıt:** `ResendTenantInviteResultDto` — `inviteId`, `token` (ham; yalnız bu yanıtta), `email`, `tenantId`, `clinicId`, `expiresAtUtc`.
- **Durum makinesi:** Yalnızca `Pending` davet için çalışır. `Accepted` / `Revoked` için `Invites.InvalidState`. Geçmişteki `expiresAtUtc` için `Invites.ExpiryInvalid`.
- **Koltuk sayımı:** Resend kayıt eklemediği için `Pending` sayısı değişmez; `Subscriptions.UserLimitExceeded` tetiklenmez.
- **Kapsam dışı (bu fazda):** Davet üzerinde clinic/operationClaim değiştirme, davet emailini değiştirme, toplu (bulk) resend. Bu amaçlarla yeni davet oluşturun (mevcut `POST …/invites`).

### 22.8 Tenant paneli — üye detayı (Faz 3A, read-only)

**Amaç:** Tenant panelinden **tek üye detayı** — email/onay durumu, kiracıya katılım tarihi, whitelist’teki roller ve bu kiracı içindeki klinik üyelikleri. **Mutation açmaz** (atama/çıkarma Faz 3B kapsamındadır). Global `admin/users/{id}` yüzeyi tenant panelinde **kullanılmaz**.

**Endpoint** — `GET /api/v1/tenants/{tenantId}/members/{memberId}`

- **Yetki:** `Tenants.InviteCreate` (mevcut tenant-members listesi ile aynı çizgi; yeni permission açılmadı).
- **Tenant eşlemesi:** JWT `tenant_id` route `tenantId` ile aynı olmalı (`TryGetResolvedTenant` + handler’da `jwtTenantId == tenantId`). Aksi: `Tenants.AccessDenied` / bağlam yoksa `Tenants.ContextMissing`.
- **Tenant-scoped çözümleme:** Üye `UserTenantByMemberSpec` (`TenantId + UserId`) ile çözülür; farklı kiracının kullanıcısı **asla** görünmez → bulunamazsa `Members.NotFound` (**404**). Kullanıcının sistemde başka kiracıda var olup olmadığı tenant panelinden gözlemlenemez (sızma maskelemesi).
- **Yanıt:** `TenantMemberDetailDto`
  - `userId`, `email`, `name?` (display fallback; detay §22.11), `emailConfirmed`
  - `createdAtUtc` — **`UserTenant.CreatedAtUtc`** (kiracıya katılım zamanı; kullanıcı oluşturma değil).
  - `roles: TenantMemberRoleDto[]` — **yalnız** `InviteAssignableOperationClaimsCatalog.NamesInDisplayOrder` whitelist’ini (`Admin`, `ClinicAdmin`, `Veteriner`, `Sekreter`) içerir. `Admin.Diagnostics` gibi teknik/internal claim’ler tenant panelinde **gizlenir**.
  - `clinics: TenantMemberClinicDto[]` — `IUserClinicRepository.ListAccessibleClinicsAsync(userId, tenantId, null)` sonucundan map edilir (`clinicId`, `name`, `isActive`).
  - **`isCurrentUser`:** Oturumdaki kullanıcı (`IClientContext.UserId`) bu `memberId` ile aynıysa `true`. UI, self-servis rol/klinik kaldırma düğmelerini gizleyebilir (sunucu yine `Invites.SelfRoleRemoveForbidden` / `Clinics.SelfClinicRemoveForbidden` ile korur).
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Members.NotFound` (**404**).
- **Şema etkisi:** yok (migration / model değişikliği açılmadı).
- **Kapsam dışı (bu fazda):** Üyeye tenant-scoped rol/claim atama-çıkarma (Faz 3B), klinik üyelik yazma (ekleme/çıkarma), üye devre dışı bırakma, global admin `/api/v1/admin/users/{id}` yüzeyinin tenant panelinde kullanımı.

### 22.9 Tenant paneli — üyeye rol atama / çıkarma (Faz 3B)

**Amaç:** Tenant adminin, kendi kiracısındaki üyelere **whitelist içinden** rol (OperationClaim) atayıp/çıkarabilmesi. Global `/api/v1/admin/users/{userId}/operation-claims/{claimId}` ve `/api/v1/admin/users/{userId}/claims/{claimId}` yüzeyleri **tenant panelinde kullanılmaz**.

**Ortak kurallar**

- **Yetki:** `Tenants.InviteCreate` (Faz 3A ve davet oluşturma ile aynı çizgi; yeni permission açılmadı).
- **Tenant eşlemesi:** `TryGetResolvedTenant` + handler'da `jwtTenantId == request.TenantId`. Aksi: `Tenants.AccessDenied` / bağlam yoksa `Tenants.ContextMissing`.
- **Member tenant doğrulaması:** `IUserTenantRepository.ExistsAsync(memberId, tenantId)`. Üye bu kiracıda değilse **404 `Members.NotFound`** (§22.8 ile aynı maskeleme çizgisi; farklı kiracının kullanıcısı bu koda düşer, sızma yok).
- **Claim doğrulaması:**
  - Claim bulunamazsa `Invites.OperationClaimNotFound`.
  - Whitelist (`InviteAssignableOperationClaimsCatalog`) dışı claim için `Invites.OperationClaimNotAssignable` — teknik/internal claim'ler (ör. `Admin.Diagnostics`) tenant panelinden **atanamaz veya çıkarılamaz**; bunlar yalnız global admin yüzeyinden yönetilir.
- **Subscription guard:** Command olduğundan §23.2 merkezi `TenantSubscriptionWriteGuardBehavior` bu istekleri önce değerlendirir; `ReadOnly`/`Cancelled` tenantta `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**).
- **Permission cache:** Başarılı atama/çıkarma sonrası yalnız ilgili üye için `IPermissionCacheInvalidator.InvalidateUser(memberId)` çağrılır. Idempotent yanıtlarda **cache düşürülmez**.
- **Şema etkisi:** yok (migration / model değişikliği açılmadı). `UserOperationClaim` tekil kayıt modeli korunur.
- **Clinic membership yazma:** Bu fazda **kapsam dışı** (ekleme/çıkarma/re-assign yok).

**J) Rol ata** — `POST /api/v1/tenants/{tenantId}/members/{memberId}/roles/{operationClaimId}`

- **Gövde:** yok.
- **Yanıt:** `AssignTenantMemberRoleResultDto` — `userId`, `operationClaimId`, `operationClaimName`, `alreadyAssigned`.
- **Durum makinesi:**
  - İlişki **yok** → `UserOperationClaim` eklenir, commit edilir, cache düşürülür; `alreadyAssigned = false`.
  - İlişki **var** → **idempotent success**: yazım yapılmaz, cache düşürülmez; `alreadyAssigned = true`.
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Members.NotFound` (**404**), `Invites.OperationClaimNotFound`, `Invites.OperationClaimNotAssignable`, `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**).

> **Klinik yöneticisi kapsamı (2026-12-25):** rol ata/çıkar ve üye silmede klinik yöneticisi yalnız bütün klinikleri kendi kliniklerinden olan üyeyle işlem yapar; aksi hâlde **403** `Members.ClinicAccessDenied`. Başka klinikte de çalışan üyeyi yalnız kendi kliniğinden çıkarabilir (madde M).

**K) Rol çıkar** — `DELETE /api/v1/tenants/{tenantId}/members/{memberId}/roles/{operationClaimId}`

- **Gövde:** yok.
- **Yanıt:** `RemoveTenantMemberRoleResultDto` — `userId`, `operationClaimId`, `alreadyRemoved`.
- **Self-protect:** Çağıran kendi `userId` üzerinden rol çıkaramaz → `Invites.SelfRoleRemoveForbidden` (kilitlenme/son-yönetici riskini minimal maliyetle azaltır; başka üyeyi değiştirmek için başka yönetici eylemi gerekir). Self-assign kısıtı bu fazda **açılmadı** (mevcut business rule'a dokunma ilkesi).
- **Durum makinesi:**
  - İlişki **var** → `UserOperationClaim` silinir, commit edilir, cache düşürülür; `alreadyRemoved = false`.
  - İlişki **yok** → **idempotent success**: silme çağrılmaz, cache düşürülmez; `alreadyRemoved = true`.
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Invites.SelfRoleRemoveForbidden`, `Members.NotFound` (**404**), `Invites.OperationClaimNotFound`, `Invites.OperationClaimNotAssignable`, `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**).

**Kapsam dışı (bu fazda):** Kullanıcı-klinik üyeliği yazma (`UserClinic`, §22.10'da açılmıştır), son-admin koruması (tenant başına en az bir `Admin` zorunluluğu), toplu (bulk) rol atama, tenant-scoped permission assign/remove (permission catalog düzeyi), global admin yüzeyi değişiklikleri.

### 22.10 Tenant paneli — üyeye klinik atama / çıkarma (Faz 4B)

**Amaç:** Tenant adminin, kendi kiracısındaki üyelere bu kiracıya ait klinik üyeliği (`UserClinic`) ekleyip/çıkarabilmesi. Faz 4A kapsamındaki read yüzeyi **§22.8 üye detayının `clinics[]`** alanıyla zaten karşılanır; bu fazda yeni read endpoint açılmaz. Global `/api/v1/admin/users/...` ve `/api/v1/clinics/...` yüzeyleri **tenant panelinde kullanılmaz**.

**Ortak kurallar**

- **Yetki:** `Tenants.InviteCreate` (Faz 3B/§22.9 ile aynı çizgi; yeni permission açılmadı). `Clinics.*` permission seti bu uç için kullanılmaz — bunlar global klinik yönetimine aittir.
- **Tenant eşlemesi:** `TryGetResolvedTenant` + handler'da `jwtTenantId == request.TenantId`. Aksi: `Tenants.AccessDenied` / bağlam yoksa `Tenants.ContextMissing`.
- **Member tenant doğrulaması:** `IUserTenantRepository.ExistsAsync(memberId, tenantId)`. Üye bu kiracıda değilse **404 `Members.NotFound`** (§22.8/§22.9 ile aynı maskeleme çizgisi; farklı kiracının kullanıcısı bu koda düşer, sızma yok).
- **Klinik doğrulaması:** Klinik `ClinicByIdSpec(tenantId, clinicId)` ile çözülür; kiracıya ait değilse `Clinics.NotFound` (404 envelope).
- **Subscription guard:** Command olduğundan §23.2 merkezi `TenantSubscriptionWriteGuardBehavior` bu istekleri önce değerlendirir; `ReadOnly`/`Cancelled` tenantta `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**). Namespace `Tenants.Commands.*` (Auth dışı) — guard çizgisine uyar.
- **Permission cache:** Remove sonrası `IPermissionCacheInvalidator` çağrılır (SEC-002): üyenin eldeki erişim token'ı geçersiz sayılır.
- **Session / refresh:** Yenileme, oturumdaki klinik için atamayı yeniden denetler; ataması kalkan üye `Auth.ClinicSelectionRequired` alır (yeniden giriş, sonra klinik seçimi). Yeni `select-clinic` akışı `Auth.UserClinicNotAssigned` ile doğrular.
- **Son-klinik koruması:** Bu fazda **kapsam dışı**. Son kliniği kaldırılan üye `select-clinic` yapamaz; UI uyarı / yönetici aksiyonu sorumluluğundadır.
- **Şema etkisi:** yok (migration / model değişikliği açılmadı). `UserClinic(UserId, ClinicId)` tekil kayıt modeli korunur.
- **Repository yazım çizgisi:** `IUserClinicRepository.AddAsync/RemoveAsync` eklenmiştir; implementasyon **SaveChanges çağırmaz**, commit sınırı handler'da `IUnitOfWork.SaveChangesAsync` ile yönetilir (§ `IUserOperationClaimRepository` ile aynı kurumsal çizgi).

**L) Klinik ata** — `POST /api/v1/tenants/{tenantId}/members/{memberId}/clinics/{clinicId}`

- **Gövde:** yok.
- **Yanıt:** `AssignTenantMemberClinicResultDto` — `userId`, `clinicId`, `clinicName`, `alreadyAssigned`.
- **Ön koşullar:** Klinik **aktif** olmalı — pasifse `Clinics.Inactive` (**400**; mevcut `Clinics.Inactive` çizgisiyle tutarlı).
- **Durum makinesi:**
  - İlişki **yok** → `UserClinic` eklenir, commit edilir; `alreadyAssigned = false`.
  - İlişki **var** → **idempotent success**: yazım yapılmaz; `alreadyAssigned = true`.
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Members.NotFound` (**404**), `Clinics.NotFound` (**404**), `Clinics.Inactive` (**400**), `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**).

**M) Klinik çıkar** — `DELETE /api/v1/tenants/{tenantId}/members/{memberId}/clinics/{clinicId}`

- **Gövde:** yok.
- **Yanıt:** `RemoveTenantMemberClinicResultDto` — `userId`, `clinicId`, `alreadyRemoved`.
- **Self-protect:** Çağıran kendi `userId` üzerinden klinik üyeliği çıkaramaz → `Clinics.SelfClinicRemoveForbidden` (kendi kendini oturum dışına atma riskini azaltır; §22.9 `Invites.SelfRoleRemoveForbidden` ile aynı desen).
- **Pasif klinik:** Remove akışını engellemez (yanlış atamaları temizlemek mümkün olmalı).
- **Durum makinesi:**
  - İlişki **var** → `UserClinic` silinir, commit edilir; `alreadyRemoved = false`.
  - İlişki **yok** → **idempotent success**: silme çağrılmaz; `alreadyRemoved = true`.
- **Hatalar:** `Auth.PermissionDenied`, `Tenants.ContextMissing`, `Tenants.AccessDenied`, `Clinics.SelfClinicRemoveForbidden`, `Members.NotFound` (**404**), `Clinics.NotFound` (**404**), `Subscriptions.TenantReadOnly` / `Subscriptions.TenantCancelled` (**403**).

**Kapsam dışı (bu fazda):** Son-klinik koruması, session/refresh revoke, bulk atama/çıkarma, `TenantMemberClinicDto` alan genişletme (ör. `city`, `createdAtUtc`), global admin yüzeyi değişiklikleri, permission cache invalidation, yeni read endpoint.

### 22.11 Tenant paneli — üye adı (`name`) display fallback

**Amaç:** Tenant panelinde üye listesi ve üye detayı sözleşmesinde **görünen ad** alanını açmak. Bu sayede frontend üyeleri yalnız e-posta yerine okunabilir bir etiketle gösterebilir.

**Domain gerçeği (dürüst durum):** Bugün `User` aggregate’inde `Name` / `FullName` / `DisplayName` türünde **güvenilir bir ad alanı yoktur**. Signup, owner-signup ve davet kabul akışları yalnız e-posta + şifre toplar. Bu nedenle kalıcı bir ad kaynağı eklenene kadar geçici bir **display fallback** kullanılır.

**Derivasyon kuralı** (`Backend.Veteriner.Application.Tenants.Common.TenantMemberDisplayName`)

- `email` trim edilir; `@` bulunursa öncesindeki **local-part** döner, yeniden trim edilir.
- `@` yoksa değerin kendisi (trim) döner.
- `email` `null`/whitespace ise veya local-part boşa düşerse **`null`** döner (güvenli fallback).
- Karakter dönüşümü yapılmaz: **case/nokta/tire/alt çizgi korunur** (frontend istediği gibi biçimlendirebilir; backend “kanonik ad” iddia etmez).
- Unicode / non-ASCII karakterler korunur.

**Uygulandığı DTO’lar**

- `TenantMemberListItemDto.name: string?` — `GET /api/v1/tenants/{tenantId}/members` öğeleri için.
- `TenantMemberDetailDto.name: string?` — `GET /api/v1/tenants/{tenantId}/members/{memberId}` için.
- `TenantMemberDetailDto.isCurrentUser: bool` — aynı uç; oturum kullanıcısı ile üye eşleşmesi (§22.8).

**Sözleşme kuralları**

- Alan **nullable** tutulur (`string?`); kırıcı olmayan additive bir genişletmedir.
- Frontend güvenli gösterim uygulamalıdır: `displayName = name ?? email`.
- Backend bu değerden **iş mantığı** (auth, yetki, arama) türetmez; arama ve sıralama bugünkü çizgisinde **e-posta** üzerinden kalır.
- Değer **deterministiktir**: aynı e-posta hep aynı `name`’i üretir; ayrı bir alanda saklanmaz.

**Yol haritası** (bilgi amaçlı, bu fazda değişiklik yok)

- Domain’e kalıcı `User.Name` / `User.DisplayName` alanı eklendiğinde, handler’lar `TenantMemberDisplayName.DeriveFromEmail` yerine domain alanını okur; **DTO sözleşmesi değişmez** (alan zaten `string?`).
- Kalıcı ad alanı geldiğinde liste arama/sıralama da ada doğru genişletilebilir; bu **bu fazın kapsamı dışındadır**.

**Kapsam dışı (bu fazda):** Yeni şema/migration, yeni permission, `name` üzerinden arama/sıralama, global admin `users` yüzeyinin genişletilmesi, e-posta dışı başka kaynaktan (ör. davet metadatası) türetme, kanonik isim biçimlendirme (noktaları boşluğa çevirme, title-case vb.).

### 22.12 Tenant paneli — kullanıcı / davet / yetki omurgası (özet)

**Zaten açık olan yüzeyler:** `GET/POST …/members`, `GET …/members/{id}`, rol ve klinik ata/kaldır, `GET …/invites`, `GET …/invites/{id}`, `POST …/invites`, iptal, resend, `GET …/assignable-operation-claims`, `PUT …/settings` (§22, §26 ile hizalı). Tenant eşlemesi ve `Tenants.InviteCreate` çizgisi korunur.

**Bu pakette eklenen / sıkılaştırılan:** `GET …/assignable-role-permission-matrix` (rol → permission read matrisi), davet detayında `canCancelInvite` / `canResendInvite`, üye detayında `isCurrentUser`.

**Kasıtlı kapsam dışı / backlog:** Tenant-scoped üye profil güncelleme (ör. kalıcı `User.Name`), kullanıcı pasif/kilit/owner–staff ayrımı için ayrı domain modeli, generic “capability engine”, tenant üyeleri için `Tenants.InviteCreate` dışında yeni permission, davet kaydında e-posta veya atanmış rolü değiştirme, toplu (bulk) davet işlemleri.

---

## 23) Subscription / Trial sonrası read-only enforcement (Faz 4)

### 23.1 Ürün kararı (write kapatma)

- **Write açık statüler:** `Trialing`, `Active`
- **Write kapalı statüler:** `ReadOnly`, `Cancelled`
- **Trial bitişi:** `TrialEndsAtUtc` geçmişse, saklanan status `Trialing` olsa bile **effective status = `ReadOnly`** kabul edilir.
- **Read açık kalır:** List/detail/summary/dashboard ve `subscription-summary`; ayrıca auth akışları: **login**, **refresh**, **select-clinic**.

### 23.2 Merkezi enforcement noktası

- **Uygulama katmanı Mediator pipeline** içinde, tenant context çözümlenen tüm `*Command` (mutation) istekleri için merkezi write-guard çalışır.
- **Kapsam:** create/update/delete/discharge gibi tüm mutation command’lar; davet akışları (`POST …/invites`, `accept`, `signup-and-accept`) dahil.
- **İstisnalar:** `Backend.Veteriner.Application.Auth.*` altındaki command’lar (login/refresh/select-clinic vb.) enforcement dışıdır.

### 23.3 Subscription yoksa davranış

- Tenant için subscription kaydı yoksa write işlemi **engellenir** ve `Subscriptions.NotFound` döner (HTTP **404**).
- Public owner signup akışı bu guard’dan etkilenmez (tenant context henüz yoktur; tenant oluşturma sırasında subscription zaten yaratılır).

### 23.4 Hata sözleşmesi

- **Hata kodu:** `Subscriptions.TenantReadOnly` (trial bitmiş / read-only) → HTTP **403**
- **Hata kodu:** `Subscriptions.TenantCancelled` (iptal) → HTTP **403**
- Envelope: `Result` → `ProblemDetails` (`extensions.code` ile).

---

## 24) Subscription checkout / aktivasyon omurgası (Faz 5)

### 24.1 Amaç ve tasarım

- Trial/read-only omurgası üzerine, owner/admin'in bilinçli plan aktivasyonu için provider-agnostic checkout session modeli eklendi.
- **Manual** provider’da otomatik tahsilat yok; ödeme sinyali **panel finalize** ile tamamlanır. **Iyzico** (production default) ve **Stripe** gerçek checkout hazırlığı sağlar; aktivasyon webhook-first modelle tamamlanır.
- Sağlayıcı bağımlılığı tek noktada tutuldu: `BillingProvider` enum (`None`, `Manual`, `Stripe`, `Iyzico`).
- Uygulama / altyapı sınırı: `IBillingCheckoutProvider` (checkout hazırlığı), `IBillingWebhookSignatureVerifier` + `IBillingWebhookPayloadParser` (webhook), `ISubscriptionCheckoutActivationService` (ortak aktivasyon; idempotent).
- Varsayılan checkout sağlayıcısı: `Billing:DefaultCheckoutProvider` — `Manual`, `Stripe`, `Iyzico`, `Auto` veya boş string.
  - **`Manual`:** Her zaman manuel/test akışı; provider önkoşulları aranmaz.
  - **`Iyzico`:** Production akış; ApiKey / SecretKey / BaseUrl / CallbackUrl / tüm katalog planları için `PlanPricesTry` eksikse checkout **başlamaz** (`Billing.IyzicoConfigurationIncomplete`, **503**).
  - **`Stripe`:** Stripe zorunlu; SecretKey / SuccessUrl / CancelUrl / tüm katalog planları için `SubscriptionPriceIds` eksikse checkout **başlamaz** (`Billing.StripeConfigurationIncomplete`, **503**).
  - **`Auto` veya boş:** öncelik **Iyzico → Stripe**; hiçbiri hazır değilse **503** (`Billing.ProviderConfigurationIncomplete`) — sessizce `Manual`e düşülmez.
  - Geçersiz değer: `Billing.InvalidCheckoutProvider` (**400**).
  - `appsettings.Development.json` şablonu: `Manual`; `appsettings.Production.json` şablonu: `Iyzico`.

### 24.2 Checkout session modeli

- Yeni entity: `BillingCheckoutSession`
  - Alanlar: `id`, `tenantId`, `currentPlanCode`, `targetPlanCode`, `status`, `provider`, `externalReference`, `checkoutUrl`, `expiresAtUtc`, `completedAtUtc`, `failedAtUtc`, `createdAtUtc`, `updatedAtUtc`
- Status enum: `Pending`, `RedirectReady`, `Completed`, `Failed`, `Expired`, `Cancelled`
- Açık session tanımı: `Pending`/`RedirectReady` ve `expiresAtUtc` geçmiş değil.
- Açık session politikası:
  - Aynı tenant + aynı hedef plan için açık session varsa **mevcut session döner**.
  - Farklı hedef plan için açık session varsa önce **Cancelled** yapılır, sonra yeni session açılır.

### 24.3 Endpoint’ler

**A) Checkout başlat** — `POST /api/v1/tenants/{tenantId}/subscription-checkout`

- **Yetki:** `Subscriptions.Manage`
- **Body:** `targetPlanCode`
- **Yanıt:** `SubscriptionCheckoutSessionDto`
  - `checkoutSessionId`, `tenantId`, `currentPlanCode`, `targetPlanCode`, `status`, `provider`, `checkoutUrl`, `canContinue`, `expiresAtUtc`
- **Kurallar:**
  - `targetPlanCode` katalogda olmalı (`Subscriptions.PlanCodeInvalid`)
  - Aynı plan zaten aktifse reddedilir (`Subscriptions.SamePlanAlreadyActive`, `409`)
  - ReadOnly tenant checkout başlatabilir
  - Cancelled tenant checkout başlatamaz (`Subscriptions.TenantCancelled`, `403`)
- **Stripe provider (`DefaultCheckoutProvider` = `Stripe` veya `Auto` ve Stripe önkoşulları tam):**
  - `PrepareCheckout` Stripe’da **subscription** Checkout Session açar; dönen `checkoutUrl` DTO’da döner, `externalReference` = Stripe `cs_...` id’si `BillingCheckoutSession` üzerine yazılır.
  - Stripe oturum metadata (ve `SubscriptionData.Metadata`): `billing_checkout_session_id`, `tenant_id`, `target_plan_code`, `current_plan_code` — webhook çözümlemesi ile uyumlu.
  - Yapılandırma: `Billing:Stripe:SecretKey`, `SuccessUrl` (isteğe bağlı `{CHECKOUT_SESSION_ID}`), `CancelUrl`, `SubscriptionPriceIds` (plan API kodu → recurring `price_...`). Para birimi/tutar **Stripe Price** kaydındadır.
  - Eksik secret/URL/price veya Stripe API hatası: handler iç session silinir; kodlar `Billing.StripeSecretMissing` / `Billing.StripeCheckoutUrlsMissing` / `Billing.StripePriceNotConfigured` (**503**), `Billing.StripeApiError` (**502**).
- **Iyzico provider (`DefaultCheckoutProvider` = `Iyzico` veya `Auto` ve Iyzico önkoşulları tam):**
  - `PrepareCheckout` Iyzico Checkout Form initialize çağrısı yapar; `paymentPageUrl` DTO `checkoutUrl` alanına döner.
  - `CallbackUrl` bir **backend POST endpoint** olmalıdır (SPA route değil): `POST /api/v1/billing/iyzico/callback`.
  - `conversationId` ve `basketId` olarak dahili `billing_checkout_session_id` (GUID) kullanılır; webhook çözümlemesi `paymentConversationId` üzerinden yapılır.
  - `externalReference` olarak Iyzico `token` (fallback `conversationId`) yazılır.
  - `buyerEmail` kaynağı: checkout başlatan authenticated kullanıcı (`IClientContext.UserId` -> `User.Email`). Boş/format dışı email Iyzico'ya gitmeden fail-fast (`Billing.IyzicoBuyerEmailMissing` / `Billing.IyzicoBuyerEmailInvalid`, **400**).
  - Yapılandırma: `Billing:Iyzico:ApiKey`, `SecretKey`, `MerchantId`, `BaseUrl`, `CallbackUrl`, `ReturnSuccessUrl`, `ReturnFailureUrl`, `PlanPricesTry`, `WebhookSecret`.
  - Eksik yapılandırma/fiyat veya provider API hatası: handler iç session silinir; kodlar `Billing.IyzicoConfigurationIncomplete` / `Billing.IyzicoPlanPriceNotConfigured` (**503**), `Billing.IyzicoApiError` (**502**).

### 24.3.1 Iyzico callback bridge

- Endpoint: `POST /api/v1/billing/iyzico/callback` (`application/x-www-form-urlencoded`, anonim).
- Amaç: Iyzico hosted checkout sonrası gelen POST'u backend'de karşılamak, `token` ile `CheckoutForm.Retrieve` yapmak ve kullanıcıyı frontend subscription sayfasına yönlendirmek.
- Redirect:
  - success: `Billing:Iyzico:ReturnSuccessUrl?checkout=success&provider=iyzico&checkoutSessionId=...`
  - fail/cancel: `Billing:Iyzico:ReturnFailureUrl?checkout=cancel&provider=iyzico&reason=...`
- Güvenlik:
  - callback payload'daki token frontend'e ham haliyle taşınmaz.
  - retrieve sonucu başarılı ve `PaymentStatus=SUCCESS` ise ortak aktivasyon servisi çağrılır (idempotent); webhook ile yarış durumunda yan etki üretmez.

**B) Checkout durumu** — `GET /api/v1/tenants/{tenantId}/subscription-checkout/{checkoutSessionId}`

- **Yetki:** `Subscriptions.Manage`
- Session bulunduğunda `SubscriptionCheckoutSessionDto` döner.
- Açık ama süresi geçmiş session okunurken `Expired` işaretlenir.

**C) Checkout finalize / activate** — `POST /api/v1/tenants/{tenantId}/subscription-checkout/{checkoutSessionId}/finalize`

- **Yetki:** `Subscriptions.Manage`
- **Body (opsiyonel):** `externalReference`
- **Etki:**
  - Checkout session `Completed`
  - `TenantSubscription.ActivatePaidPlan(targetPlanCode, utcNow)` çağrılır:
    - `planCode = targetPlanCode`
    - `status = Active`
    - `activatedAtUtc` set edilir
- Kapanmış/expired/cancelled session finalize edilemez (`Subscriptions.CheckoutSessionNotOpen`, `409`).

### 24.4 Read-only guard ilişkisi

- Faz 4 merkezi write guard korunur.
- Billing checkout komutları (`StartSubscriptionCheckout`, `FinalizeSubscriptionCheckout`) ve **`ProcessBillingWebhook`** kontrollü şekilde guard muafiyet marker'ı ile çalışır (`IIgnoreTenantWriteSubscriptionGuard`).
- Bu sayede read-only tenant panel finalize ile aktivasyon akışına girebilir; webhook ise JWT’siz çalışır ancak imza doğrulaması zorunludur.

### 24.5 Provider webhook’ları ve idempotency

- **Stripe** — `POST /api/v1/webhooks/billing/stripe`
  - **Auth:** Yok (`AllowAnonymous`); güvenlik `Stripe-Signature` + `Billing:Stripe:WebhookSecret` ile `Stripe.EventUtility.ConstructEvent` doğrulamasından gelir.
  - **Gövde:** Ham JSON (imza için değiştirilmemiş).
  - **Normalize olaylar:** `checkout.session.completed` → ödeme başarılı; `checkout.session.async_payment_failed` → session açıksa `Failed`; diğer tipler işlenmez (`Ignored`).
  - **Korelasyon:** `StripeBillingCheckoutProvider` Checkout Session + `SubscriptionData` üzerinde `billing_checkout_session_id`, `tenant_id`, `target_plan_code`, `current_plan_code` metadata’sını yazar; webhook bu alanlardan `billing_checkout_session_id` ile iç session’ı çözer.
- **İyzico** — `POST /api/v1/webhooks/billing/iyzico`
  - **Auth:** Yok (`AllowAnonymous`); güvenlik `X-IYZ-SIGNATURE-V3` doğrulamasından gelir.
  - **İmza doğrulama:** HPP / Direct / Subscription formatları için docs.iyzico.com V3 HMAC-SHA256 kuralıyla (`WebhookSecret` fallback `SecretKey`).
  - **Normalize olaylar:** `status=SUCCESS` veya `subscription.order.success` → `PaymentSucceeded`; `status=FAILURE` veya `subscription.order.failure` → `PaymentFailed`; diğerleri `Ignored`.
  - **Korelasyon:** `paymentConversationId` alanı GUID ise doğrudan `BillingCheckoutSessionId` olarak çözülür.
- **Yanıt (başarı):** `BillingWebhookAckDto` — `duplicate`, `processed`, `providerEventId`.
  - Aynı `(Provider, ProviderEventId)` ikinci kez gelirse `duplicate: true`, `processed: false`, HTTP **200** (sağlayıcı yeniden denemeleri için güvenli).
- **Idempotency tablosu:** `BillingWebhookReceipt` — benzersiz indeks `(Provider, ProviderEventId)`.
- **Çakışma kuralları:**
  - Webhook aktivasyonu yalnızca session `Provider` değeri webhook sağlayıcısı ile eşleşiyorsa çalışır (`Billing.ProviderMismatch`, **403**).
  - Panel finalize `provider` eşlemesi zorunlu tutulmaz (`providerMustMatch: null`).
  - Aynı session için finalize tekrarı: session zaten `Completed` ve abonelik hedef planda **Active** ise başarılı yanıt (yan etki yok).
- **Hata eşlemesi (özet):** `Billing.WebhookSignatureInvalid` / `Billing.WebhookSignatureMissing` → **401**; `Billing.ProviderMismatch` → **403**; `Billing.StripeWebhookNotConfigured` / `Billing.IyzicoWebhookNotConfigured` / `Billing.StripeSecretMissing` / `Billing.StripeCheckoutUrlsMissing` / `Billing.StripePriceNotConfigured` / `Billing.IyzicoConfigurationIncomplete` / `Billing.ProviderConfigurationIncomplete` / `Billing.IyzicoPlanPriceNotConfigured` → **503**; `Billing.StripeApiError` / `Billing.IyzicoApiError` → **502**; payload hataları → **400**; iş kuralı (session kapalı vb.) → mevcut `Subscriptions.*` kodları (çoğu **409**).

### 24.6 State geçişleri (özet)

- **Completed:** `ActivatePaidPlan` + `MarkCompleted` (manuel veya webhook `PaymentSucceeded`).
- **Failed:** `TryMarkFailedIfOpen` (webhook `PaymentFailed`; terminal session’da no-op).
- **Expired:** Okuma veya finalize denemesinde açık session için süre dolmuşsa `MarkExpired`.
- **Cancelled:** Yeni checkout’ta farklı hedef plan için önceki açık session iptal.

### 24.7 Scheduled downgrade lifecycle (stabilizasyon notu)

- Aynı plan seçimi her durumda reddedilir (active/trialing fark etmeksizin checkout veya downgrade schedule açılamaz).
- Downgrade hiçbir koşulda checkout akışına girmez; yalnız schedule edilir.
- Pending downgrade varken yeni downgrade gelirse mevcut pending kayıt iptal edilip yenisi açılır (replace).
- Pending downgrade varken upgrade checkout başlatılırsa pending downgrade otomatik iptal edilir.
- `GET /api/v1/tenants/{tenantId}/subscription-plan-change/pending` endpoint’i pending yoksa **200 OK + `null`** döner.
- Scheduled apply idempotent çalışır: abonelik zaten hedef planda aktifse plan tekrar yazımı no-op kalır, change kaydı `Applied` durumuna alınır.
- `EffectiveAt` önceliği: modelde mevcut gerçek dönem sonu verisi (`trialEndsAtUtc`) -> aktivasyon bazlı dönem sonu yaklaşımı -> kontrollü fallback (`utcNow + 1 gün`).

### 24.8 Model A (membership transition)

- **Aynı plan** her durumda reddedilir (active/trial/read-only fark etmez).
- **Upgrade** immediate uygulanır; billing cycle anchor korunur, yeni dönem başlatılmaz.
- **Downgrade** checkout'a gitmez; bir sonraki dönem başlangıcına schedule edilir.
- **Pending downgrade** görüntülenebilir / iptal edilebilir; yeni downgrade geldiğinde replace edilir.
- Pending downgrade varken upgrade checkout başlatılırsa pending kayıt otomatik iptal edilir.
- Pending endpoint davranışı: kayıt yoksa `200 OK + null`.

Proration hesabı dönem oranı ile yapılır:

- `remaining = CurrentPeriodEndUtc - now`
- `totalPeriod = CurrentPeriodEndUtc - CurrentPeriodStartUtc`
- `prorationRatio = remaining / totalPeriod`
- `priceDiff = newPlanPriceMinor - currentPlanPriceMinor`
- `proratedChargeMinor = round(priceDiff * prorationRatio)`

Notlar:

- Tüm tarih/zaman alanları UTC'dir.
- Parasal hesaplar minor unit (TRY için kurus) ile yapılır.
- Plan fiyatları `Billing:PlanPricesMinor` üzerinden okunur (`appsettings.json`); yoksa Iyzico `PlanPricesTry` değerlerinden türetilir. Tek okuyan kod `SubscriptionPlanPrices` (checkout, panel özeti, public paket kataloğu; `SUBSCRIPTION_PLAN_CATALOG_API_CONTRACT.md`).

---

## 25) Clinics — klinik ayarları CRUD / activation (Faz 5A)

"Kurum / Klinik Ayarları" ekranının blocker'ı olan klinik güncelleme + aktif/pasif akışı.
Mevcut `POST /api/v1/clinics`, `GET /api/v1/clinics`, `GET /api/v1/clinics/{id}` contract'ları **değişmez**; yeni yüzey bunların yanına eklenir. Domain metotları (`Clinic.UpdateDetails`, `Clinic.Activate`, `Clinic.Deactivate`) önceden vardı; bu fazda dış yüzey açıldı.

### 25.1 Permission kararı

- Yeni permission: **`Clinics.Update`** (`PermissionCatalog.Clinics.Update`).
- Klinik güncelleme **ve** aktif/pasif değişimi **aynı** permission altında yürür. Ayrı "Deactivate" permission açılmaz.
- `Clinics.Read` ve `Clinics.Create` davranışı değişmez; Create yanıtı çıplak `Guid` olarak kalır (bu faz DTO zenginleştirme yapmaz).
- **Rol bağlaması (seed/backfill):** `Clinics.Update` şu rollere idempotent olarak bağlanır:
  - **`Admin`** — tüm permission'ları zaten `AdminClaimSeeder` üzerinden otomatik alır; ayrıca `RolePermissionBindings.Map` içinde de explicit listelenir (niyet belgesi + seeder sırası sigortası).
  - **`ClinicAdmin`** — bu rol davet whitelist'inde sadece isim olarak açılırdı; `Clinics.Update` ona `RolePermissionBindingSeeder` tarafından bağlanır.
  - `Veteriner` ve `Sekreter` bu fazda klinik ayarlarına dokunamaz (operasyonel olarak admin paneli üzerinden özel olarak atanabilir).
- Seed yolu: `dotnet run --project src/Backend.Veteriner.DbMigrator -- seed` (veya `all`). Pipeline sırası: `PermissionSeeder → DataSeeder → AdminClaimSeeder → InviteAssignableOperationClaimsSeeder → RolePermissionBindingSeeder`. Tekrar çalıştırma duplicate bağ üretmez.
- Cache notu: Etkin kullanıcının permission seti `PermissionReader` tarafından 10 dk + jitter TTL ile cache'lenir. Seed sonrası yeni binding'ler, kullanıcı bazlı cache süresi dolduğunda veya API yeniden başlatıldığında etkinleşir; re-login zorunlu değildir ancak immediate etki için en temiz yol login'dir.

### 25.2 PUT `/api/v1/clinics/{id}`

- Auth: `Clinics.Update`.
- Request body: `UpdateClinicBody` (`{ id?, name, city }`); route id kaynak doğrudur. Body `id` doluysa route id ile eşleşmelidir (aksi halde `Clinics.RouteIdMismatch` / 400).
- Validation: `name` 2–300 karakter, `city` 2–200 karakter (FluentValidation).
- İlçe (sonradan eklendi): `district` isteğe bağlı, en çok 100 karakter, kırpılır, boşsa `null`. `POST /api/v1/clinics` gövdesinde de aynı kuralla alınır; `ClinicDetailDto` ve `ClinicListItemDto` `district` döner. Güncel liste şekli: `docs/AUTH_TENANT_CONTRACT.md` "Klinik listesi".
- Tenant bağlamı zorunlu; `ClinicByIdSpec(tenantId, id)` ile çözümlenir. Başka kiracının kliniği 404 `Clinics.NotFound` olarak maskelenir.
- Aynı kiracı altında **case-insensitive** aynı isim → 409 `Clinics.DuplicateName`. Kendi `Id`'si duplicate sayılmaz (sadece case değişikliği / aynı isim geçerli no-op).
- Başarılı yanıt: **200 OK + `ClinicDetailDto`** (`{ id, tenantId, name, city, isActive }`). Yanıt şekli `GET /api/v1/clinics/{id}` ile hizalıdır — client round-trip gerektirmez.
- Subscription: `UpdateClinicCommand` `Application.Clinics.Commands.Update` namespace'i altında; merkezi `TenantSubscriptionWriteGuardBehavior` ReadOnly/Cancelled tenant için otomatik keser. Custom handler guard yazılmaz.

### 25.3 POST `/api/v1/clinics/{id}/deactivate`

- Auth: `Clinics.Update`.
- Request body: yok.
- Tenant bağlamı zorunlu; `ClinicByIdSpec(tenantId, id)` ile çözümlenir. Başka kiracının kliniği 404 `Clinics.NotFound`.
- Başarılı yanıt: **200 OK + `DeactivateClinicResultDto`** (`{ clinicId, alreadyInactive }`).
- Idempotent: klinik zaten pasifse `alreadyInactive = true` döner, DB yazımı yapılmaz, merkezi write-guard da tetiklenir ama iş açısından no-op.
- Subscription: merkezi guard otomatik keser.

### 25.4 POST `/api/v1/clinics/{id}/activate`

- Auth: `Clinics.Update`.
- Request body: yok.
- Tenant bağlamı zorunlu; `ClinicByIdSpec(tenantId, id)` ile çözümlenir. Başka kiracının kliniği 404 `Clinics.NotFound`.
- Başarılı yanıt: **200 OK + `ActivateClinicResultDto`** (`{ clinicId, alreadyActive }`).
- Idempotent: klinik zaten aktifse `alreadyActive = true` döner, DB yazımı yapılmaz.
- Subscription: merkezi guard otomatik keser.

### 25.5 Tenant-scoped isolation

- Her üç endpoint de **yalnız** JWT `tenant_id` ile çözümlenmiş kiracının klinikleri üzerinde çalışır.
- Başka kiracının klinik Id'si verildiğinde 404 `Clinics.NotFound` döner; 403 leak edilmez, kayıt varlığı sızdırılmaz.
- Global admin yüzeyine (ör. `Tenants.Read`) kaymayı özellikle önlemek için `Clinics.Update` ayrı bir permission olarak tanımlıdır.

### 25.6 Hata kodları (özet)

| Kod | HTTP | Bağlam |
|---|---|---|
| `Auth.PermissionDenied` | 401/400 | Handler-level guard; controller-level `[Authorize(Policy=Clinics.Update)]` zaten 403 verir. |
| `Tenants.ContextMissing` | 400 | JWT `tenant_id` yok. |
| `Clinics.NotFound` | 404 | Klinik yok veya başka kiracıya ait. |
| `Clinics.DuplicateName` | 409 | Aynı kiracıda aynı isimde başka klinik var (Update). |
| `Clinics.RouteIdMismatch` | 400 | Body `id` doluysa route ile eşleşmeli (Update). |
| `Tenants.TenantSubscriptionReadOnly` / `Tenants.TenantSubscriptionCancelled` | 403 | Merkezi `TenantSubscriptionWriteGuardBehavior` tarafından eklenir (§23). |

### 25.7 Out-of-scope (Faz 5A)

- **Last-active-clinic protection**: Tenant'ta en az 1 aktif klinik kalsın kuralı bu fazda eklenmez. Deactivate akışı tenant'ın tüm kliniklerini pasife alabilir. Bu kural ileri bir fazda `Clinics.LastActiveForbidden` kodu ile gelecek.
- **Clinic DTO zenginleştirme**: `ClinicDetailDto`/`ClinicListItemDto` şekli değiştirilmez; `address`, `phone` vb. yeni alanlar şema/migration gerektireceği için bu fazda yok. (Sonradan `ClinicListItemDto`'ya `phone`, `email`, `district` ve `shortAddress` eklendi; güncel şekil: `docs/AUTH_TENANT_CONTRACT.md` "Klinik listesi".)
- **Bulk işlem**: Toplu activate/deactivate veya bulk update endpoint'i açılmaz.
- **Clinic create response formatı**: `POST /api/v1/clinics` yanıtı çıplak `Guid` olarak kalır.
- **Permission cache invalidation**: Klinik update/activate/deactivate kullanıcı permission setini etkilemez; refresh/session revocation tetiklenmez.

---

## 26) Tenants — tenant-scoped kurum ayarları (Faz 5B)

Tenant adminin kendi kurumunun adını güncelleyebileceği minimal yüzey. Global admin `POST /api/v1/tenants` ve `GET /api/v1/tenants/{id}` yüzeylerine **dokunmaz**; bu fazda yalnızca **tenant-scoped** yazım açılır.

### 26.1 Permission kararı

- **Yeni permission açılmaz.** `Tenants.InviteCreate` reuse edilir (Faz 3B/4B ile aynı çizgi: tenant panel tarafındaki idari yazımlar bu permission altındadır).
- Global admin yüzeyine (`Tenants.Create`, `Tenants.Read`) kaymayı özellikle önlemek için route tenant-scoped (`/tenants/{tenantId}/settings`) olarak tasarlanmıştır.

### 26.2 PUT `/api/v1/tenants/{tenantId}/settings`

- Auth: `Tenants.InviteCreate` (controller-level `[Authorize(Policy=…)]` + handler-level `ICurrentUserPermissionChecker` — defense-in-depth).
- Request body: `UpdateTenantSettingsBody` (`{ tenantId?, name }`). Route `tenantId` kaynak doğrudur; body `tenantId` doluysa route ile eşleşmelidir (aksi halde `Tenants.RouteIdMismatch` / 400).
- Validation: `name` 2–300 karakter, non-empty (FluentValidation). `TenantId` boş olamaz.
- Tenant bağlamı zorunlu (`TryGetResolvedTenant`): JWT `tenant_id` yoksa 400 `Tenants.ContextMissing`; JWT `tenant_id` ≠ route `tenantId` ise 403 `Tenants.AccessDenied`.
- Tenant bulunamazsa (silinmiş ya da başka tenant) 404 `Tenants.NotFound`.
- Aynı ada sahip başka tenant (case-insensitive) varsa 409 `Tenants.DuplicateName`. **Kendi `Id`'si duplicate sayılmaz** — sadece case değişikliği (örn. `Acme Vet` → `ACME VET`) izinli no-op'tur.
- Domain: `Tenant.Rename(name)` çağrılır (trim + boş kontrolü domain içinde).
- Başarılı yanıt: **200 OK + `TenantDetailDto`** (`{ id, name, isActive, createdAtUtc }`). Yanıt şekli `GET /api/v1/tenants/{id}` ile hizalıdır — frontend ek round-trip yapmadan güncel kurum adını alır.
- Subscription: `UpdateTenantSettingsCommand` `Application.Tenants.Commands.UpdateSettings` namespace'i altında; merkezi `TenantSubscriptionWriteGuardBehavior` ReadOnly/Cancelled tenant için otomatik keser (`Tenants.TenantSubscriptionReadOnly` / `Tenants.TenantSubscriptionCancelled`). Custom handler guard yazılmaz.

### 26.3 Tenant-scoped isolation

- Endpoint yalnız JWT `tenant_id` ile çözümlenmiş kiracı üzerinde çalışır. Başka kiracıya yazma denemesi `Tenants.AccessDenied` ile kesilir — kayıt varlığı sızdırılmaz.
- `GET /api/v1/tenants`, `GET /api/v1/tenants/{id}` ve `POST /api/v1/tenants` **global admin** yüzeyleridir (okuma: `Platform_Admin` politikası, kiracı yöneticisine **403**, 2026-12-25; oluşturma: `Tenants.Create`); tenant admin için ayrı "settings" yüzeyi açılmıştır.

### 26.4 Hata kodları (özet)

| Kod | HTTP | Bağlam |
|---|---|---|
| `Auth.PermissionDenied` | 401/400 | Handler-level guard; controller-level `[Authorize(Policy=Tenants.InviteCreate)]` zaten 403 verir. |
| `Tenants.ContextMissing` | 400 | JWT `tenant_id` yok. |
| `Tenants.AccessDenied` | 403 | JWT `tenant_id` route `tenantId` ile uyuşmuyor (cross-tenant yazma denemesi). |
| `Tenants.NotFound` | 404 | Kiracı bulunamadı. |
| `Tenants.DuplicateName` | 409 | Aynı isimde başka kiracı var (case-insensitive; kendi Id hariç). |
| `Tenants.RouteIdMismatch` | 400 | Body `tenantId` doluysa route ile eşleşmeli. |
| `Tenants.Settings.Validation.InvalidRequestBody` | 400 | İstek gövdesi boş veya hatalı JSON. |
| `Tenants.TenantSubscriptionReadOnly` / `Tenants.TenantSubscriptionCancelled` | 403 | Merkezi `TenantSubscriptionWriteGuardBehavior` tarafından eklenir (§23). |

### 26.5 Out-of-scope (Faz 5B)

- **Activate/Deactivate tenant**: Tenant seviyesinde aktif/pasif geçişi bu fazda açılmaz; global admin akışı değişmez.
- **Ek kurum alanları**: `address`, `taxNumber`, `phone`, `logoUrl` vb. alanlar bu fazda yok (şema/migration gerektirir).
- **Tenant create contract**: `POST /api/v1/tenants` body/response şekli değişmez.
- **Global tenant CRUD genişletmesi**: `GET /api/v1/tenants`, `GET /api/v1/tenants/{id}` gibi uçlar olduğu gibi kalır.
- **Permission cache invalidation**: Kurum adı güncellemesi permission setini değiştirmez; re-login/session revocation tetiklenmez.

---

## 27) Dashboard — özet & finans özeti (Faz 6A / 6B)

Dashboard modülü bir kiracıya ait özet sayıları ve finansal metrikleri **iki okuma ucu** üzerinden sağlar. Bu bölüm sözleşmeyi, klinik scope semantiğini, zaman pencerelerini ve bilerek kapsam dışı bırakılan alanları sabitler. Karşılaştırma/delta/export/top-list hâlâ kapsam dışıdır (aşağı bkz.); Faz 6B ile yalnızca **mini trend** (son 7 gün) eklenmiştir (§27.11).

### 27.1 Permission kararı

- **Her iki uç için tek permission**: `Dashboard.Read`.
- Global admin yüzeyleriyle karıştırılmaz; uçlar yalnız JWT `tenant_id` ile çözümlenmiş kiracı verisi döner. Cross-tenant okuma mümkün değildir.

### 27.2 Uçlar

- **GET `/api/v1/dashboard/summary`** — operasyonel özet (randevu + müşteri/hayvan toplamları + yaklaşan randevu listesi + son müşteri/hayvan listesi).
- **GET `/api/v1/dashboard/finance-summary`** — finansal özet (gün/hafta/ay toplamları + adet + son ödemeler).

Her iki uç da `200 OK + DTO` döner; hata dallarında `ProblemDetails` + `extensions.code` çizgisi korunur (`Tenants.ContextMissing`, `Auth.PermissionDenied`, …).

### 27.3 İstanbul zaman pencereleri

Tüm zaman bazlı filtreler **Europe/Istanbul** operasyon takvimine göre hesaplanır, depolama UTC kalır. Sınırlar `[start, end)` (start dahil, end hariç):

| Pencere | Yardımcı | Hesaplama |
|---|---|---|
| Bugün | `OperationDayBounds.ForUtcNow` | İstanbul 00:00 → ertesi İstanbul 00:00 (UTC'ye çevrilmiş). |
| Hafta | `OperationPeriodBounds.WeekForUtcNow` | İstanbul Pazartesi 00:00 → sonraki Pazartesi 00:00. |
| Ay | `OperationPeriodBounds.MonthForUtcNow` | İstanbul ayın 1'i 00:00 → sonraki ayın 1'i 00:00. |
| Aşı gecikmiş / yaklaşan 7 gün (`operational-alerts`) | `VaccinationDueRule` | Gecikmiş: planlı ve `dueAtUtc <` bugünün başı. Yaklaşan: planlı ve `dueAtUtc` ∈ [bugünün başı, bugün + 7 günün başı) — bugün dahil 7 takvim günü (ADR-028). Vefat edenler sayılmaz. Liste karşılığı: `status=0&onlyReceivingCare=true&dateFromUtc=<bugün 00:00>&dateToUtc=<bugün+6 23:59:59.999>`. Randevu sayaçları (`overdueScheduledAppointmentsCount`, 24 saat) saat bazlı kalır. |
| Son 7 gün (trend) | `OperationPeriodBounds.Last7DaysForUtcNow` | Bugün dahil 7 ardışık İstanbul takvim günü; her gün için yerel tarih + UTC `[start, end)` bucket. DST geçişlerinde her bucket bağımsız hesaplanır. |

### 27.4 `GET /api/v1/dashboard/summary` — `DashboardSummaryDto`

| Alan | Tip | Scope | Açıklama |
|---|---|---|---|
| `todayAppointmentsCount` | `int` | **Klinik-dar** (aktif klinik varsa), aksi halde tenant-geniş | Bugün `ScheduledAtUtc` ∈ [dayStart, dayEnd). Sadece `Scheduled` statüsü. |
| `upcomingAppointmentsCount` | `int` | Aynı | `ScheduledAtUtc >= dayStart` tüm gelecek `Scheduled` randevular (liste değil, toplam sayı). |
| `completedTodayCount` | `int` | Aynı | Bugün pencere; `Completed`. |
| `cancelledTodayCount` | `int` | Aynı | Bugün pencere; `Cancelled`. |
| `upcomingAppointments` | `DashboardAppointmentItemDto[]` | Aynı | Sıra `ScheduledAtUtc` ASC, en fazla **10** kayıt. |
| `totalClientsCount` | `int` | **Klinik-dar** (aktif klinik varsa) | Aktif klinik yoksa tenant geneli Client sayısı. Aktif klinik seçiliyken: "en az bir randevusu olan Pet'ların sahibi" olan distinct Client sayısı (Appointment üzerinden). |
| `totalPetsCount` | `int` | **Klinik-dar** (aktif klinik varsa) | Aktif klinik yoksa tenant geneli Pet sayısı. Aktif klinik seçiliyken: o klinikte en az bir randevusu olan distinct Pet sayısı. |
| `recentClients` | `DashboardRecentClientDto[]` | **Klinik-dar** (aktif klinik varsa) | Tenant-geniş yolda `Client.Id DESC`, klinik-dar yolda o klinikteki **en güncel randevu zamanına** göre DESC. En fazla **5** kayıt. |
| `recentPets` | `DashboardRecentPetDto[]` | **Klinik-dar** (aktif klinik varsa) | Tenant-geniş yolda `Pet.Id DESC`, klinik-dar yolda o klinikteki en güncel randevu zamanına göre DESC. En fazla **5** kayıt. |
| `last7DaysAppointments` | `DashboardDailyCountDto[]` | Aynı | Son 7 İstanbul takvim günü (bugün dahil) için `ScheduledAtUtc` penceresine düşen randevu sayıları; **tüm statüler** sayılır. Bkz. §27.11. |

Notlar:

- `Client` ve `Pet` entity'lerinde `ClinicId` **yoktur** (tenant-level). Klinik-dar sonuç bu yüzden `Appointment` üzerinden kurulur (`IDashboardClinicScopedReader`). Aktif klinik yoksa mevcut tenant-geniş fallback aynen korunur; bu fallback özellikle bir klinik seçmemiş tenant admin görünümü için önemlidir.
- Sözleşme (DTO şekli) klinik seçiminden etkilenmez; yalnız içerik daralır.
- Upcoming list 10, recent list 5 kayıt sabittir; frontend paging yoktur.

### 27.5 `GET /api/v1/dashboard/finance-summary` — `DashboardFinanceSummaryDto`

| Alan | Tip | Scope | Açıklama |
|---|---|---|---|
| `todayTotalPaid` / `todayPaymentsCount` | `decimal` / `int` | **Klinik-dar** (aktif klinik varsa) | `Payment.PaidAtUtc` ∈ bugün penceresi. |
| `weekTotalPaid` / `weekPaymentsCount` | `decimal` / `int` | Aynı | `PaidAtUtc` ∈ hafta penceresi. |
| `monthTotalPaid` / `monthPaymentsCount` | `decimal` / `int` | Aynı | `PaidAtUtc` ∈ ay penceresi. |
| `recentPayments` | `DashboardFinanceRecentPaymentDto[]` | Aynı | `PaidAtUtc` DESC, `Id` DESC; en fazla **10** kayıt (`DashboardFinanceSummaryConstants.RecentPaymentsTake`). Her satır `clientName` + (varsa) `petName` ile zenginleştirilir; `petId` null olabilir. |
| `last7DaysPaid` | `DashboardDailyTotalDto[]` | Aynı | Son 7 İstanbul takvim günü (bugün dahil) için `PaidAtUtc` penceresine düşen ödeme tutarlarının günlük toplamı. Mixed-currency çizgisi §27.6 ile aynıdır. Bkz. §27.11. |

Notlar:

- Aktif klinik varsa **tüm** finans alanları ilgili `Payment.ClinicId` ile daraltılır — `PaymentsPaidAtAmountInWindowSpec` ve `PaymentsForDashboardRecentSpec` `clinicId` parametresini uygular.
- **Sorgu penceresi:** Bugün (İstanbul günü), mevcut ISO haftası, mevcut İstanbul takvim ayı ve son 7 gün trendinin **UTC birleşim aralığı** (`min(start)…max(end)`) tek `PaymentsPaidAtAmountInWindowSpec` çağrısıyla yüklenir; `today` / `week` / `month` toplamları bu kümeden `[start,end)` kurallarıyla bellek içinde ayrılır. Ay başında önceki aya düşen `PaidAtUtc`’li ödemeler artık haftalık toplamdan düşmez. `last7DaysPaid` satırları aynı birleşim sorgusundan süzülür (ayrı ikinci finans sorgusu yok). Ödeme hacmi çok büyük kiracılarda ileri fazda aggregate-side optimizasyonu değerlendirilir (kapsam dışı).
- **`PaidAtUtc` TZ bağımlılığı (Faz 6C)**: Pencereler İstanbul takvim günlerine göre UTC `[start, end)` olarak kurulur. Bu yüzden `PaidAtUtc` değerinin create/update akışında **doğru UTC**’ye normalize edilmesi kritiktir — frontend TZ bilgisi olmadan (`Kind=Unspecified`) yerel saat gönderirse backend bunu **Europe/Istanbul** olarak yorumlar (§12.5). Aksi halde özellikle akşam geç saatte yapılan ödemeler **bugün** penceresinin dışına düşer ve `todayTotalPaid = 0` görünür.

### 27.6 Mixed-currency davranışı (mevcut çizgi)

- `Payment.Currency` field mevcutken, finans özeti toplamları **para birimine bakmadan** aynı sayıyla toplanır (legacy davranış). Tek kiracıda birden çok currency kullanılıyorsa toplam yanıltıcı olabilir.
- Bu faz kapsamında **davranış değişmez**; sözleşmeye çoklu-para birimi alanı eklenmez. Ürün kararı olarak ileride `currencyTotals` gibi bir alan §19 clients payment-summary yaklaşımıyla hizalı eklenebilir (backlog).

### 27.7 OpenAPI / Swagger

`DashboardContractSchemaFilter` (§`Backend.Veteriner.Api/Swagger/ConfigureSwaggerOptions.cs`) aşağıdaki alanları **required** olarak işaretler:

- `DashboardSummaryDto`: tüm sayısal alanlar + 3 liste (`upcomingAppointments`, `recentClients`, `recentPets`) + `last7DaysAppointments`.
- `DashboardAppointmentItemDto`: `id`, `clinicId`, `petId`, `scheduledAtUtc`, `status`.
- `DashboardRecentClientDto`: `id`, `fullName`; `phone` nullable.
- `DashboardRecentPetDto`: `id`, `clientId`, `name`, `species`.
- `DashboardDailyCountDto`: `date` (yyyy-MM-dd, İstanbul yerel), `count`.
- `DashboardFinanceSummaryDto`: 3 toplam + 3 adet + `recentPayments` + `last7DaysPaid`.
- `DashboardFinanceRecentPaymentDto`: `id`, `paidAtUtc`, `clientId`, `clientName`, `petName`, `amount`, `currency`, `method`; `petId` nullable.
- `DashboardDailyTotalDto`: `date` (yyyy-MM-dd, İstanbul yerel), `totalAmount`.

### 27.8 Hata kodları (özet)

| Kod | HTTP | Bağlam |
|---|---|---|
| `Tenants.ContextMissing` | 400 | JWT `tenant_id` yok. |
| `Auth.PermissionDenied` | 401/400/403 | `Dashboard.Read` yoksa controller-level `[Authorize]` 403 verir. |

Diğer tüm "kayıt bulunamadı" senaryoları dashboard için gündemde değil (özet yüzey; boş liste `200 OK + []` olarak döner).

### 27.9 Telemetri

Her iki handler aşağıdaki log alanlarını üretir: `TenantId`, `ClinicId`, `QuerySteps`, `SlowestStep`, `SlowestStepMs`, `TotalElapsedMs`. Summary handler ayrıca `ClinicScope` (`"clinic"` / `"tenant"`) alanını yazar — klinik-dar yol tüketildiğinde log parse tarafında ayırt edilebilsin diye.

### 27.10 Out-of-scope (Faz 6A / 6B)

- **Uzun zaman serisi / karşılaştırma**: Son 7 gün **mini trend** (§27.11) dışında zaman serisi yok; bir önceki döneme göre karşılaştırma (%Δ), haftalık/aylık trend, chart ekseni parametreleri yok.
- **Top-list'ler**: En çok kazanan klinik / en aktif veteriner / en çok kullanılan ödeme yöntemi gibi sıralamalar yok.
- **Dashboard export**: Dashboard uçlarında PDF/CSV/Excel yok. **Ödeme**, **randevu**, **muayene** ve **aşı** raporları ayrı `reports` uçlarıdır — bkz. **§27A, §28–§31**. Rapor zamanlaması / e-posta dağıtımı hâlâ kapsam dışı.
- **Mixed-currency aggregation**: Para birimine göre kırılım (`currencyTotals`) bu fazda eklenmez; §19 clients payment-summary pattern'i ileride reuse edilebilir. Trend (`last7DaysPaid`) da mixed-currency notunu aynen miras alır.
- **Upcoming vaccinations / hospitalizations / outstanding receivables**: Operasyonel ve alacak özeti blokları bu fazda yok.
- **Filtre / periyot seçici**: Dashboard uçları parametresizdir; period / dateFrom / dateTo parametreleri yok. Müşteri tarafı filtreleme raporlama paketine kalır.
- **Permission cache / re-login**: `Dashboard.Read` rol binding'leri değişmez.

### 27.11 Mini trend — son 7 gün (Faz 6B)

Dashboard'daki sparkline/küçük chart bileşenlerini beslemek için iki mevcut uca **additive** iki yeni alan eklendi. Yeni endpoint açılmadı, mevcut DTO şekli kırılmadı.

**Alanlar**

| Uç | DTO alanı | Tip | Açıklama |
|---|---|---|---|
| `GET /api/v1/dashboard/summary` | `last7DaysAppointments` | `DashboardDailyCountDto[]` | Son 7 günün günlük randevu sayıları. |
| `GET /api/v1/dashboard/finance-summary` | `last7DaysPaid` | `DashboardDailyTotalDto[]` | Son 7 günün günlük tahsilat toplamları. |

**Pencere**

- **Tam 7 eleman**; döngü iliği `OperationPeriodBounds.Last7DaysForUtcNow(utcNow)`.
- **Europe/Istanbul** yerel takvim gününe göre, **bugün dahil** (yani 6 gün öncesi → bugün).
- Sıralama **oldest → newest** (ASC); UI sparkline soldan sağa eski→yeni akar.
- Her bucket bağımsız UTC `[start, end)` penceresiyle hesaplanır — DST geçişlerinde 23/25 saatlik günler doğru eşlenir.
- `date` alanı `DateOnly` (JSON'da `yyyy-MM-dd`); UTC yoktur, UI timezone dönüşümü yapmaz.
- Boş günler **0** (count) / **0m** (totalAmount) ile doldurulur; array uzunluğu kiracı aktivitesinden bağımsızdır.

**Scope davranışı (klinik seçiliyse)**

- `last7DaysAppointments`: aktif klinik varsa `Appointment.ClinicId` ile daraltılır; yoksa tenant-geniş. Aynı klinik-scope kararı `todayAppointmentsCount` ve diğer randevu alanlarıyla tutarlıdır.
- `last7DaysPaid`: aktif klinik varsa `Payment.ClinicId` ile daraltılır (diğer finans alanlarıyla tutarlı).

**Statü semantiği (`last7DaysAppointments`)**

- Trend **tüm statüleri** sayar: `Scheduled` + `Completed` + `Cancelled`. `ScheduledAtUtc` alanı üzerinden bucket'a düşer.
- Bu **bilinçli** bir ayrılıktır: `todayAppointmentsCount` yalnız `Scheduled` statüsünü sayar (hâlâ bekleyen randevular). Trend ise "o gün için planlanmış kayıtların hacmini" gösterir; geçmiş günler için `Scheduled` çoktan `Completed`/`Cancelled`'a geçmiş olacağından yalnız `Scheduled` sayılsaydı trend anlamlı olmazdı.
- İki alanın semantiği birbirini kırmaz; UI kutularla sparkline aynı anda gösterilebilir.

**Mixed-currency uyarısı (`last7DaysPaid`)**

- Mevcut `todayTotalPaid` / `weekTotalPaid` / `monthTotalPaid` davranışıyla **birebir aynı**: farklı `Payment.Currency` değerleri aynı `decimal` toplamına eklenir; kur dönüşümü yok.
- Tek kiracıda birden çok para birimi kullanılıyorsa günlük toplam yanıltıcı olabilir. Bu sınırlama §27.6'da kayıtlıdır ve bu fazda çözülmez; `currencyTotals` benzeri kırılım **backlog**'tadır.

**Uygulama ayrıntıları**

- Summary tarafında `DashboardAppointmentScheduledAtInWindowSpec` yalnız `ScheduledAtUtc` projeksiyonunu çeker (entity materialize edilmez, `AsNoTracking`).
- Finance tarafında mevcut `PaymentsPaidAtAmountInWindowSpec` 7 günlük pencere için **ayrı** çağrılır — ay penceresi 7-gün penceresini her zaman kapsamaz (ör. ayın 3'ünde trend önceki aya taşar), bu yüzden `monthPayments` listesi üzerinden bucket'lamaz, yeni bir pencere sorgusu yapar.
- Bucket'lama in-memory yapılır, 7 bucket × N ödeme/randevu doğrusal O(N*7) ≈ O(N). Pratikte son 7 gün içindeki satır sayısı binli aralığın altındadır; ileride aggregate-side (`GROUP BY date_trunc('day', ...)`) optimizasyonu için backlog notu.
- Logging: mevcut telemetri çizgisi korunur; iki handler `last7DaysAppointments` / `last7DaysPaid` step'lerini `QuerySteps` sayımına dahil eder, en yavaş step tespiti etkilenmez.

---

## 27A) Reports — ortak kurallar (Faz 6D)

Bu bölüm **§28–§31** altındaki dört panel raporu için ortak çerçeveyi özetler. Tarih **ekseni** (hangi alan üzerinden `from`/`to`) ve DTO ayrıntıları her modül §’sinde kalır.

### 27A.1 Route ve permission

| Alan | Ortak kural |
|------|-------------|
| Base path | `/api/v1/reports/...` (`ReportsController`) |
| JSON | `GET …/reports/{payments\|appointments\|examinations\|vaccinations}` |
| CSV | `GET …/{...}/export` |
| XLSX | `GET …/{...}/export-xlsx` |
| Policy | Modül liste okuması ile aynı: `Payments.Read`, `Appointments.Read`, `Examinations.Read`, `Vaccinations.Read`. **`Reports.*` veya ayrı export policy yok.** |

### 27A.2 Tenant ve klinik

- Controller: `TryGetResolvedTenant`; JWT `tenant_id` yoksa `Tenants.ContextMissing`.
- `effectiveClinicId = clinicId ?? IClinicContext.ClinicId`. İstek `clinicId` ile JWT’deki aktif klinik çelişirse modül önekli `*.ClinicContextMismatch`.
- Etkin klinik tenant’ta yoksa `Clinics.NotFound`. Veri erişimi repository + spec ile tenant-scoped kalır.

### 27A.3 Tarih aralığı (dörtlü ortak)

- `from`, `to` zorunlu **UTC**; `default` (`0001-01-01`) geçersiz.
- `from <= to`; aksi `*.ReportDateRangeInvalid`.
- Kapalı aralık süresi `(to - from).TotalDays` ≤ **93** (`ReportsSharedLimits.MaxRangeDays` / modül `*ReportConstants.MaxRangeDays`); aşım `*.ReportRangeTooLong`.

**Filtre ekseni (JSON UTC):** §28 `PaidAtUtc` · §29 `ScheduledAtUtc` · §30 `ExaminedAtUtc` · §31 status bazlı rapor tarihi (`effectiveReportDateUtc` ile uyumlu).

### 27A.4 Sayfalama ve export satır tavanı

- JSON: `page`, `pageSize`; üst sınır **200** (`ReportsSharedLimits.MaxPageSize`).
- CSV/XLSX: **sayfa yok**; önce `Count`; eşleşen satır **>** **50.000** (`ReportsSharedLimits.MaxExportRows`) ise `*.ReportExportTooManyRows`.
- **Deneme kiracısı (TRIAL-004):** tavan **1.000**; aşımda `Trial.ExportLimitExceeded` (**422**) — tüm rapor/defter export uçlarında aynı; bkz. `TRIAL_LIMITS_API_CONTRACT.md`.

### 27A.5 JSON vs kullanıcı dışa aktarım

| | JSON rapor | CSV / XLSX |
|--|------------|------------|
| Kimlik alanları | İş mantığı için `Guid` / enum / UTC anları kullanılabilir | Teknik **ID kolonları yok** (dörtlüde aynı ilke) |
| Tarih/saat | UTC anları | **Europe/Istanbul**, okunur biçim (`dd.MM.yyyy HH:mm` veya XLSX tarih biçimi) |
| CSV teknik | — | UTF-8 **BOM**, ayırıcı **`;`** |
| Dosya adı | — | `{alan}-raporu-{from:yyyyMMdd}-{to:yyyyMMdd}.{csv\|xlsx}` (ör. `tahsilat-raporu-…`, §28–§31) |

### 27A.6 HTTP içerik tipleri (export yanıtı)

- CSV: `text/csv; charset=utf-8` (`ReportFileContentTypes.CsvUtf8`).
- XLSX: `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` (`ReportFileContentTypes.Xlsx`).

### 27A.7 Dashboard ve kapsam dışı

- Bu raporlar dashboard özet uçlarından **ayrı**dır (§27.10). Zamanlanmış rapor, PDF, ek analitik/trend bu pakette yok.

---

## 28) Reports — Payments (Faz 6C.1)

Dashboard’dan **ayrı** paket: parametreli ödeme raporu, CSV ve **XLSX** dışa aktarımı. İzin: **`Payments.Read`** (ayrı export permission yok). **Ortak çerçeve: §27A.**

### 28.1 Uçlar

| Method | Path | Açıklama |
|--------|------|----------|
| `GET` | `/api/v1/reports/payments` | Sayfalı JSON raporu: `totalCount`, `totalAmount`, `items`. |
| `GET` | `/api/v1/reports/payments/export` | Aynı filtrelerle **tam liste** CSV (UTF-8 BOM; ayırıcı `;`); sayfa parametresi yok. |
| `GET` | `/api/v1/reports/payments/export-xlsx` | Aynı filtrelerle **tam liste** XLSX (biçimli hücreler); sayfa parametresi yok. |

Tüm rapor uçları `[Authorize]` + çözümlenmiş tenant (`TryGetResolvedTenant`) gerektirir; JWT `tenant_id` zorunlu.

### 28.2 Sorgu parametreleri

**Zorunlu:** `from`, `to` — **UTC anları**; filtre `Payment.PaidAtUtc` üzerinde **kapalı aralık** `[from, to]` (her iki uç dahil). Payment list endpoint’indeki `paidFromUtc` / `paidToUtc` ile aynı mantık; **Europe/Istanbul takvim gününe çevrilmez** (dashboard finance pencerelerinden farklıdır; bkz. §27.3).

**Opsiyonel:** `clinicId`, `method`, `clientId`, `petId`, `search`, `page`, `pageSize` (yalnız JSON raporda; **CSV/XLSX export’ta `page` / `pageSize` yok**).

- **Klinik çözümleme:** `effectiveClinicId = clinicId ?? IClinicContext.ClinicId`. İstekte `clinicId` varsa ve JWT’de aktif klinik farklıysa: `Payments.ClinicContextMismatch`. Etkin klinik varsa ilgili kayıt tenant’ta doğrulanır; yoksa `Clinics.NotFound`.
- **`search`:** Payment list ile aynı çözüm (`ListQueryTextSearch` + müşteri/pet eşleşmesi + `Notes` / `Currency` LIKE).

### 28.3 Tarih ve güvenlik tavanları

Sayısal tavanlar `ReportsSharedLimits` / `PaymentsReportConstants` üzerinden dörtlü ile hizalıdır (**§27A.3–§27A.4**).

- `from <= to`; aksi: `Payments.ReportDateRangeInvalid`.
- Kapalı aralık süresi: `(to - from)` en fazla **93 gün** (`PaymentsReportConstants.MaxRangeDays`); aşım: `Payments.ReportRangeTooLong`.
- **CSV/XLSX export:** eşleşen satır sayısı **50.000**’i aşarsa `Payments.ReportExportTooManyRows` (işlem yapılmadan önce `Count` ile kontrol; CSV ile aynı tavan ve mesaj).

### 28.4 JSON yanıt — `PaymentReportResultDto`

| Alan | Açıklama |
|------|----------|
| `totalCount` | Filtreyle eşleşen satır sayısı (tüm sonuç kümesi). |
| `totalAmount` | Aynı kümedeki tutarların toplamı (sayfa dışındaki satırlar dahil; mixed-currency §12 / dashboard ile aynı **toplama** çizgisi — kur dönüşümü yok). |
| `items` | Sayfa (`page`, `pageSize`; üst sınır `MaxPageSize = 200`). |

Satır: `PaymentReportItemDto` — `paymentId`, `paidAtUtc`, `clinicId`, `clinicName`, `clientId`, `clientName`, `petId`, `petName`, `amount`, `currency`, `method` (enum JSON’da **numeric**, §3.5), `notes`.

### 28.5 CSV — klinik içi tahsilat raporu

**JSON rapor (§28.4) contract’ı değişmez** — `PaymentReportItemDto` tam alanlarla kalır. **Yalnızca** `/reports/payments/export` çıktısı iş odaklıdır; eski ham teknik CSV kolonlarını parse eden otomasyon kırılır — migration: yeni başlık/satır biçimine uyum.

- İçerik: `text/csv; charset=utf-8`, **UTF-8 BOM**. **Ayırıcı: noktalı virgül (`;`)** — Türkiye Excel için virgül ondalık ayırıcısı ile uyumlu açılış (locale).
- Başlıklar (sırayla): **Tarih**, **Klinik**, **Müşteri**, **Hayvan**, **Tutar**, **Para Birimi**, **Ödeme Yöntemi**, **Not** (Türkçe).
- **Tarih:** `PaidAtUtc` → **Europe/Istanbul**, format **`dd.MM.yyyy HH:mm`** (ham UTC ISO değil).
- **Teknik ID yok:** `paymentId`, `clinicId`, `clientId`, `petId` kolonları export’ta yer almaz.
- **Tutar:** `tr-TR` sayı biçimi (`0.##`), Excel’de sayı olarak kullanılabilir niyetinde (ondalık ayırıcı virgül).
- **Ödeme yöntemi:** enum sayısı değil metin — **Nakit** / **Kart** / **Havale-EFT** / (bilinmeyen) **Diğer**.
- Boş not / boş hayvan adı: gereksiz tırnak üretilmez; alanlar boş bırakılır. Özel karakter/noktalı virgül içeren metinlerde RFC tarzı tırnak kaçışı uygulanır.
- Dosya adı örneği: `tahsilat-raporu-yyyyMMdd-yyyyMMdd.csv`.

**Ham teknik CSV / API alan birebir dışa aktarım** bu fazda yoktur (gerekirse ayrı uç veya opsiyon ileride ele alınır — backlog).

### 28.5.1 XLSX — biçimli Excel (`export-xlsx`)

- **Content-Type:** `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`
- **Dosya adı örneği:** `tahsilat-raporu-yyyyMMdd-yyyyMMdd.xlsx`
- **Kütüphane:** ClosedXML (Application projesi); veri yükleme CSV ile **aynı** `PaymentsReportExportPipeline` + `PaymentReportItemMapping` çizgisi.
- **Sayfa adı:** `Odemeler`
- **Kolonlar / anlam:** CSV §28.5 ile aynı (Tarih … Not); teknik ID yok.
- **Fark (neden XLSX):** Hücre türü ve biçimi — **Tarih** sütunu gerçek tarih/saat (Europe/Istanbul duvar saati, Excel `dd.MM.yyyy HH:mm`), **Tutar** sayısal (`#,##0.00`), başlık satırı kalın, **otomatik filtre**, **ilk satır dondurulmuş**, sütun genişliği `AdjustToContents` (üst sınır ile). UTF-8 metin; Türkçe karakter sorunu beklenmez.
- **Out-of-scope:** PDF; çoklu sheet; zengin conditional styling, grafik, makro.

### 28.6 Hata kodları (özet)

| Kod | Koşul |
|-----|--------|
| `Tenants.ContextMissing` | Tenant çözülemedi. |
| `Payments.ReportDateRangeInvalid` | `from`/`to` geçersiz veya `from > to`. |
| `Payments.ReportRangeTooLong` | Aralık 93 günden uzun. |
| `Payments.ReportExportTooManyRows` | Export satır sayısı tavanı. |
| `Payments.ClinicContextMismatch` | İstek `clinicId` ile JWT kliniği çelişiyor. |
| `Clinics.NotFound` | Verilen / etkin klinik tenant’ta yok. |

### 28.7 Out-of-scope (6C.1; XLSX sonrası güncel)

- PDF export, zamanlanmış rapor, e-posta ile gönderim. (**XLSX ödeme export §28.5.1 ile eklenmiştir.**)
- Payment status yaşam döngüsü veya domain’de yeni status alanı.
- Dashboard handler’larıyla birleşik sorgu veya tek permission dışı ek permission.
- Top-list / analitik / chart endpoint’leri.

---

## 29) Reports — Appointments (Faz 6C.2)

Dashboard’dan **ayrı** paket (§27’den bağımsız): tarih aralıklı randevu raporu, **CSV** ve **XLSX** dışa aktarımı. İzin: **`Appointments.Read`** (ayrı export / rapor permission yok). **Ortak çerçeve: §27A.**

### 29.1 Uçlar

| Method | Path | Açıklama |
|--------|------|----------|
| `GET` | `/api/v1/reports/appointments` | Sayfalı JSON raporu: `totalCount`, `items`, `statusCounts`. |
| `GET` | `/api/v1/reports/appointments/export` | Aynı filtrelerle **tam liste** CSV (UTF-8 BOM; ayırıcı `;`); `page` / `pageSize` yok. |
| `GET` | `/api/v1/reports/appointments/export-xlsx` | Aynı filtrelerle **tam liste** XLSX; `page` / `pageSize` yok. |

Tüm rapor uçları `[Authorize]` + çözümlenmiş tenant (`TryGetResolvedTenant`) gerektirir; JWT `tenant_id` zorunlu.

### 29.2 Sorgu parametreleri

**Zorunlu:** `from`, `to` — **UTC anları**; filtre **`Appointment.ScheduledAtUtc`** üzerinde **kapalı aralık** `[from, to]` (her iki uç dahil). **Europe/Istanbul takvim gününe çevrilmez** (ödeme raporu §28.2 ile aynı UTC kapalı aralık çizgisi; dashboard günlük pencerelerinden farklıdır).

**Opsiyonel:** `clinicId`, `status` (`AppointmentStatus`), `clientId`, `petId`, `search`, `page`, `pageSize` (yalnız JSON raporda; **CSV/XLSX’te yok**).

- **Klinik çözümleme:** `effectiveClinicId = clinicId ?? IClinicContext.ClinicId`. İstekte `clinicId` varsa ve JWT’de aktif klinik farklıysa: `Appointments.ClinicContextMismatch`. Etkin klinik varsa ilgili kayıt tenant’ta doğrulanır; yoksa `Clinics.NotFound`.
- **`search`:** Randevu liste ekranı ile uyumlu metin araması (mevcut rapor `AppointmentsReportSearchHelper` / list çizgisi).
- **`statusCounts` (JSON):** Aynı `from`/`to` ve diğer filtrelerle ( **`status` hariç** ) penceredeki `Scheduled` / `Completed` / `Cancelled` adetleri; `totalCount` ise istekte `status` verilmişse o filtreyi de uygular.

### 29.3 Tarih ve güvenlik tavanları

Sayısal tavanlar `ReportsSharedLimits` / `AppointmentsReportConstants` ile hizalıdır (**§27A.3–§27A.4**).

- `from <= to`; aksi: `Appointments.ReportDateRangeInvalid`.
- Kapalı aralık süresi: `(to - from)` en fazla **93 gün** (`AppointmentsReportConstants.MaxRangeDays`); aşım: `Appointments.ReportRangeTooLong`.
- **CSV/XLSX export:** eşleşen satır sayısı **50.000**’i aşarsa `Appointments.ReportExportTooManyRows` (işlem yapılmadan önce `Count` ile kontrol; ödeme raporu ile aynı tavan `MaxExportRows`).

### 29.4 JSON yanıt — `AppointmentReportResultDto`

| Alan | Açıklama |
|------|----------|
| `totalCount` | Filtreyle eşleşen satır sayısı (tüm sonuç kümesi). |
| `items` | Sayfa (`page`, `pageSize`; üst sınır `MaxPageSize = 200`). |
| `statusCounts` | Pencere özeti: `scheduled`, `completed`, `cancelled` ( **`status` filtresi uygulanmaz** — bkz. §29.2). |

Satır: `AppointmentReportItemDto` — `appointmentId`, `scheduledAtUtc`, `clinicId`, `clinicName`, `clientId`, `clientName`, `petId`, `petName`, `status` (enum JSON’da numeric, §3.5), `notes`.

**JSON vs export ayrımı:** JSON uç (`/reports/appointments`) **tam teknik satır** ve **`scheduledAtUtc` UTC** ile sözleşmelidir. **CSV ve XLSX** (`/export`, `/export-xlsx`) **son kullanıcıya verilecek rapor** olarak ele alınır: **teknik ID kolonları yok**, tarih/saat **Europe/Istanbul duvar saati** olarak yazılır, durum metni **Türkçe**; veri filtreleri ve `AppointmentReportItemMapping` ile JSON ile **aynı kayıt kümesi ve aynı isim alanları** kullanılır.

### 29.5 CSV — kullanıcı odaklı kolonlar (JSON’dan farklı çıktı)

- İçerik: `text/csv; charset=utf-8`, **UTF-8 BOM**. **Ayırıcı: noktalı virgül (`;`)** (ödeme raporu §28.5 ile aynı Excel-TR uyumu).
- Başlıklar (Türkçe, sırayla): **Randevu Zamanı**, **Klinik**, **Müşteri**, **Hayvan**, **Durum**, **Not**. Teknik alanlar (`appointmentId`, `clinicId`, `clientId`, `petId`) **export’ta yok**.
- **Randevu Zamanı:** `ScheduledAtUtc` → **Europe/Istanbul**, metin formatı **`dd.MM.yyyy HH:mm`** (`tr-TR`). Ham UTC ISO değil (JSON’daki UTC ile karıştırılmamalı).
- **Durum:** Türkçe (örn. Planlanmış / Tamamlandı / İptal); JSON’daki enum sayısı ile aynı iş anlamı.
- Boş `notes` / boş isimler: güvenli boş alan; özel karakterde RFC tarzı tırnak kaçışı.

### 29.5.1 XLSX

- **Content-Type:** `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`
- **Sayfa adı:** `Randevular`
- **Kolonlar** CSV §29.5 ile aynı anlam (teknik ID yok); ilk sütun gerçek tarih/saat hücresi (`dd.MM.yyyy HH:mm`), Europe/Istanbul — **CSV ile aynı zaman semantiği**.
- **Başlık satırı kalın**, **otomatik filtre**, **ilk satır dondurulmuş**, sütun genişlikleri içeriğe göre (üst sınır ile).
- Kayıt seçimi `AppointmentsReportExportPipeline` + `AppointmentReportItemDto` ile CSV ile özdeş; yalnız sunum biçimi farklıdır.

### 29.6 Hata kodları (özet)

| Kod | Koşul |
|-----|--------|
| `Tenants.ContextMissing` | Tenant çözülemedi. |
| `Appointments.ReportDateRangeInvalid` | `from`/`to` geçersiz veya `from > to`. |
| `Appointments.ReportRangeTooLong` | Aralık 93 günden uzun. |
| `Appointments.ReportExportTooManyRows` | Export satır sayısı tavanı. |
| `Appointments.ClinicContextMismatch` | İstek `clinicId` ile JWT kliniği çelişiyor. |
| `Clinics.NotFound` | Verilen / etkin klinik tenant’ta yok. |

### 29.7 Out-of-scope (6C.2)

- Takvim görünümü, randevu analitiği / trend grafikleri.
- PDF veya dashboard handler’larıyla birleşik sorgu.
- Ayrı rapor permission; `Appointments.Read` dışında ek policy.

---

## 30) Reports — Examinations (Faz 6C.3)

Dashboard’dan **ayrı** paket: tarih aralıklı muayene raporu, **CSV** ve **XLSX** dışa aktarımı. İzin: **`Examinations.Read`** (ayrı export permission yok). **Ortak çerçeve: §27A.**

### 30.1 Uçlar

| Method | Path | Açıklama |
|--------|------|----------|
| `GET` | `/api/v1/reports/examinations` | Sayfalı JSON raporu: `totalCount`, `items`. |
| `GET` | `/api/v1/reports/examinations/export` | Aynı filtrelerle **tam liste** CSV (UTF-8 BOM; ayırıcı `;`); `page` / `pageSize` yok. |
| `GET` | `/api/v1/reports/examinations/export-xlsx` | Aynı filtrelerle **tam liste** XLSX; `page` / `pageSize` yok. |

Tüm rapor uçları `[Authorize]` + çözümlenmiş tenant (`TryGetResolvedTenant`) gerektirir; JWT `tenant_id` zorunlu.

### 30.2 Sorgu parametreleri

**Zorunlu:** `from`, `to` — **UTC anları**; filtre **`Examination.ExaminedAtUtc`** üzerinde **kapalı aralık** `[from, to]` (her iki uç dahil). **Europe/Istanbul takvim gününe çevrilmez** (liste `DateFromUtc`/`DateToUtc` ile aynı UTC kapalı aralık çizgisi).

**Opsiyonel:** `clinicId`, `clientId`, `petId`, `appointmentId`, `search`, `page`, `pageSize` (yalnız JSON raporda; **CSV/XLSX’te `page` / `pageSize` yok**).

- **Klinik çözümleme:** `effectiveClinicId = clinicId ?? IClinicContext.ClinicId`. İstekte `clinicId` varsa ve JWT’de aktif klinik farklıysa: `Examinations.ClinicContextMismatch`. Etkin klinik varsa ilgili kayıt tenant’ta doğrulanır; yoksa `Clinics.NotFound`.
- **Müşteri filtresi:** `clientId` verildiğinde yalnız o müşterinin pet’lerine ait muayeneler (`PetsByTenantForClientIdsSpec` + `petId` ile tutarlılık; randevu raporu §29.2 ile aynı mantık).
- **`search`:** Muayene liste endpoint’i ile uyumlu — `VisitReason`, `Findings`, `Assessment`, `Notes` LIKE + müşteri/hayvan eşleşmesinden gelen pet id’leri.

### 30.3 Tarih ve güvenlik tavanları

Sayısal tavanlar `ReportsSharedLimits` / `ExaminationsReportConstants` ile hizalıdır (**§27A.3–§27A.4**).

- `from <= to`; aksi: `Examinations.ReportDateRangeInvalid`.
- Kapalı aralık süresi: `(to - from)` en fazla **93 gün** (`ExaminationsReportConstants.MaxRangeDays`); aşım: `Examinations.ReportRangeTooLong`.
- **CSV/XLSX export:** eşleşen satır sayısı **50.000**’i aşarsa `Examinations.ReportExportTooManyRows` (`Count` ile ön kontrol; diğer raporlarla aynı tavan).

### 30.4 JSON yanıt — `ExaminationReportResultDto`

| Alan | Açıklama |
|------|----------|
| `totalCount` | Filtreyle eşleşen satır sayısı. |
| `items` | Sayfa (`page`, `pageSize`; üst sınır `MaxPageSize = 200`). |

Satır: `ExaminationReportItemDto` — `examinationId`, `examinedAtUtc`, `clinicId`, `clinicName`, `clientId`, `clientName`, `petId`, `petName`, `appointmentId`, `visitReason`, `findings`, `assessment`, `notes`.

**Opsiyonel agregasyon** (visit reason dağılımı vb.) bu fazda **yok** — düşük maliyet dışı scope.

### 30.5 JSON vs kullanıcı odaklı export

- **JSON:** Tam teknik alanlar, **`examinedAtUtc` UTC**.
- **CSV / XLSX:** Teknik GUID kolonları **yok**; sütunlar (Türkçe): **Muayene Zamanı**, **Klinik**, **Müşteri**, **Hayvan**, **Bağlı Randevu** (`Var` / `Yok`), **Geliş Nedeni**, **Bulgular**, **Değerlendirme**, **Not**. Tarih/saat **Europe/Istanbul** (`dd.MM.yyyy HH:mm`); `assessment` / `notes` boşsa güvenli boş hücre.

### 30.5.1 CSV / XLSX ek notları

- CSV: `text/csv; charset=utf-8`, UTF-8 BOM, ayırıcı `;`. Dosya adı örneği: `muayene-raporu-yyyyMMdd-yyyyMMdd.csv`.
- XLSX: sayfa adı **`Muayeneler`**; başlık kalın, otomatik filtre, ilk satır dondurulmuş; tarih hücresi Excel uyumlu (ClosedXML), UTF-8 metin.

### 30.6 Hata kodları (özet)

| Kod | Koşul |
|-----|--------|
| `Tenants.ContextMissing` | Tenant çözülemedi. |
| `Examinations.ReportDateRangeInvalid` | `from`/`to` geçersiz veya `from > to`. |
| `Examinations.ReportRangeTooLong` | Aralık 93 günden uzun. |
| `Examinations.ReportExportTooManyRows` | Export satır sayısı tavanı. |
| `Examinations.ClinicContextMismatch` | İstek `clinicId` ile JWT kliniği çelişiyor. |
| `Examinations.Validation` | Örn. `clientId` + `petId` müşteri uyumsuz. |
| `Pets.NotFound` | Filtrede verilen pet tenant’ta yok. |
| `Clinics.NotFound` | Verilen / etkin klinik tenant’ta yok. |

### 30.7 Out-of-scope (6C.3)

- Klinik skorlama / istatistik aggregasyonları, trend/analitik endpoint’leri.
- PDF, zamanlanmış rapor, dashboard ile birleşik sorgu.
- `Examinations.Read` dışında ek rapor permission.

---

## 31) Reports — Vaccinations (Faz 6C.4)

Dashboard’dan **ayrı** paket: tarih aralıklı aşı raporu, **CSV** ve **XLSX** dışa aktarımı. İzin: **`Vaccinations.Read`**. **Ortak çerçeve: §27A.**

### 31.1 Rapor tarih ekseni (kritik)

Tek `from`/`to` (UTC, kapalı uçlar) tek **rapor tarihi** ekseninde çalışır; bu eksen **`VaccinationStatus`** ile seçilir:

| `status` | Rapor tarih ekseni (filtre + `effectiveReportDateUtc`) |
|----------|--------------------------------------------------------|
| `Applied` | `AppliedAtUtc` |
| `Scheduled` | `DueAtUtc` (ürün/JSON’da **sonraki/planlanan** anlamında) |
| `Cancelled` | `DueAtUtc` |

- **Applied** için `AppliedAtUtc == null` ise satır aralığa **dâhil edilmez** (eksensiz kayıt).
- **Scheduled / Cancelled** için `DueAtUtc == null` ise satır aralığa **dâhil edilmez**.

Liste sıralaması aynı eksen üzerinden yapılır (Applied → `AppliedAtUtc`; diğerleri → `DueAtUtc`), sonra `Id` azalan.

**İstanbul takvim gününe çevrilmez** — JSON filtresi **UTC**; CSV/XLSX’te gösterim **Europe/Istanbul** (okunur metin / Excel formatı).

Domain alanı adı `DueAtUtc`; JSON satırında **`nextDueAtUtc`** olarak döner. **`effectiveReportDateUtc`** = yukarıdaki kurallara göre tek rapor zamanı (UTC).

### 31.2 Uçlar

| Method | Path | Açıklama |
|--------|------|----------|
| `GET` | `/api/v1/reports/vaccinations` | Sayfalı JSON: `totalCount`, `items`. |
| `GET` | `/api/v1/reports/vaccinations/export` | Tam liste CSV (UTF-8 BOM; `;`). |
| `GET` | `/api/v1/reports/vaccinations/export-xlsx` | Tam liste XLSX. |

`[Authorize]` + çözümlenmiş tenant zorunlu.

### 31.3 Sorgu parametreleri

**Zorunlu:** `from`, `to` — UTC; §31.1 eksenine göre kapalı aralık.

**Tavanlar (özet):** `from <= to`, aralık süresi ve export satır üst sınırı **§27A.3–§27A.4** ile aynıdır (`ReportsSharedLimits` / `VaccinationsReportConstants`).

**Opsiyonel:** `clinicId`, `status` (`VaccinationStatus`), `clientId`, `petId`, `search`, `page`, `pageSize` (sayfa yalnız JSON’da).

- **Klinik:** `effectiveClinicId = clinicId ?? IClinicContext.ClinicId`; mismatch: `Vaccinations.ClinicContextMismatch`; yoksa tenant doğrulama: `Clinics.NotFound`.
- **Müşteri / pet:** randevu/muayene raporları ile aynı müşteri kapsamı (`VaccinationsReportClientPetFilter`).
- **`search`:** `VaccineName`, `Notes` LIKE + pet araması (liste ile uyumlu).

### 31.4 JSON — `VaccinationReportResultDto`

| Alan | Açıklama |
|------|----------|
| `totalCount` | Filtreyle eşleşen kayıt sayısı. |
| `items` | Sayfa; `MaxPageSize = 200`. |

Satır: `vaccinationId`, `clinicId`, `clinicName`, `clientId`, `clientName`, `petId`, `petName`, `vaccineName`, `status` (numeric enum, §3.5), `appliedAtUtc`, `nextDueAtUtc` (`DueAtUtc`), `effectiveReportDateUtc`, `notes`.

**Agregasyon (`statusCounts`):** bu fazda **yok** (opsiyonel, sonraya bırakıldı).

### 31.5 CSV / XLSX (kullanıcı odaklı)

- Teknik ID kolonları **yok**.
- Sütun sırası: **Rapor Tarihi** (`effectiveReportDateUtc` ile aynı anlam; yerel gösterim), **Klinik**, **Müşteri**, **Hayvan**, **Aşı**, **Durum** (Türkçe), **Uygulama Tarihi**, **Sonraki Tarih**, **Not**. Tarihler Europe/Istanbul, `dd.MM.yyyy HH:mm`; boş tarih / not güvenli.
- CSV `;` + UTF-8 BOM; dosya adı `asi-raporu-yyyyMMdd-yyyyMMdd.*`; XLSX sayfa **`Aşılar`**.

### 31.6 Hata kodları (özet)

| Kod | Koşul |
|-----|--------|
| `Tenants.ContextMissing` | Tenant yok. |
| `Vaccinations.ReportDateRangeInvalid` | `from`/`to` geçersiz veya `from > to`. |
| `Vaccinations.ReportRangeTooLong` | Aralık > 93 gün. |
| `Vaccinations.ReportExportTooManyRows` | Export > 50.000 satır. |
| `Vaccinations.ClinicContextMismatch` | `clinicId` vs JWT kliniği. |
| `Vaccinations.Validation` | `clientId`/`petId` uyumsuz. |
| `Pets.NotFound` | Filtre pet’i yok. |
| `Clinics.NotFound` | Klinik yok. |

### 31.7 Out-of-scope (6C.4)

- Hatırlatıcı motoru, gelişmiş analitik/trend, PDF, dashboard ile birleşik sorgu, `Vaccinations.Read` dışında ek policy.

---
