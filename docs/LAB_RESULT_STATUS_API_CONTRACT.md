# Lab istem/durum API sözleşmesi — Aşama 6 Dilim 1

Backend tek doğruluk kaynağıdır. Kaynak: `docs/ASAMA6_DISCOVERY.md` (D1, D2, D3, D5 kabul edildi), `docs/LAB_RESULT_EXAMINATION_LOCK_CONTRACT.md` (Dilim 0). Uçlar `api/v1` altında; hata zarfı standart `ProblemDetails` + `extensions.code` (bkz. `VISITS_API_CONTRACT.md`).

> **Durum:** Sözleşme. **Kapsam dışı:** dosya yükleme (Dilim 2/4), klinik geneli bekleyenler ucu (Dilim 5), `RequestId` idempotency, ücret kaynağı bağı, yeni izin.

---

## 1) Kavramlar

- **Tek kayıt, durum alanı (D1).** Mevcut `LabResult` kaydı istek ve sonucu birlikte taşır; ayrı istem varlığı yoktur.
- **Durumlar (D3):** `Requested` (İstendi) → `Resulted` (Sonuçlandı); ikisinden de `Cancelled` (İptal). `Cancelled` son durumdur.
- **"Değerlendirme bekliyor" durum değildir.** `awaitingInterpretation` türetilmiş bayraktır: `status = Resulted` **ve** kayıtta `interpretationRequired = true` **ve** `interpretation` boş. Durum makinesine girmez; hekim yorum yazınca kalkar. `interpretationRequired` kayıtta saklanan açık alandır (API ile yazılmaz): yeni kayıtlarda her zaman `true`, migration ile gelen eski kayıtlarda `false` (yorum gerekmiyor sayılır; eski kayıtlarda rozet çıkmaz).
- **Sonuç alanları (`resultText`, `resultDateUtc`) `Requested` durumunda boştur**, `Resulted` durumunda ikisi de dolu olmalıdır (ikisi birlikte verilir/verilmez).
- **İstek zamanı sunucuda atanır** (istemci veremez). İstem sonuçsuz oluşturulursa `requestedAtUtc = şimdi` ve sonuç sonradan girilince değişmez. **Doğrudan sonuçlu `POST` (istem + sonuç birlikte) kaydında `requestedAtUtc = girilen sonuç tarihi`** olur (en çok 7 gün geçmiş kuralı korunur); böylece liste ve timeline klinik gerçek tarihe göre sıralanır. `requestedByUserId` oturumdaki kullanıcıdır.
- **Sonuç istemden önce olamaz (2026-11-30, süreç denetimi 25):** Ayrı istemi olan kayıtta `resultDateUtc`, `requestedAtUtc`un dakikasından önce olamaz → 400 `LabResults.ResultBeforeRequest` "Sonuç tarihi istem tarihinden önce olamaz." (aynı dakika kabul; formda saniye yok). Sonuçla birlikte açılmış kayıtta (`requestedAtUtc == resultDateUtc`) ayrı istem yoktur: sonuç tarihi değişince `requestedAtUtc` da onunla değişir. Kural tek yerde: `LabResult.UpdateDetails`.
- **Geliş bağı (`visitId`).** Opsiyonel. `visitId` verilmezse ve muayenenin gelişi varsa muayeneden miras alınır.

## 2) Geriye uyumlu dönüşüm (migration)

Mevcut tüm kayıtlar `Resulted` olur, `interpretationRequired = false` (eski kayıtlarda `awaitingInterpretation` asla true dönmez). `requestedAtUtc` = eski `resultDateUtc` (eski timeline konumu değişmez), `requestedByUserId` = null, `visitId` = null, iptal alanları null. `rowVersion` otomatik dolar. Eski `POST` gövdesi (sonuç metni + tarih dolu) aynen `Resulted` kayıt üretir.


---

## 3) Uçlar ve yetkiler

Yeni izin **yoktur** (seed gerekmez).

| Uç | Policy | Not |
|---|---|---|
| `POST /lab-results` | `LabResults.Create` | İstem (sonuçsuz) veya doğrudan sonuçlu kayıt. 201 + id. |
| `PUT /lab-results/{id}` | `LabResults.Update` | Tam gövde + **`rowVersion` zorunlu**. İstem düzenler; `Requested`'a sonuç yazılırsa `Resulted` olur. |
| `POST /lab-results/{id}/cancel` | `LabResults.Update` | Gerekçeli iptal (`rowVersion` zorunlu). Yeni izin açılmadı (Veteriner/yönetim zaten `Update` sahibi; Sekreter yalnız okur). |
| `GET /lab-results/{id}` | `LabResults.Read` | Yeni alanlarla. |
| `GET /lab-results` | `LabResults.Read` | Yeni alanlar + `status` süzgeci. |

### `POST /lab-results`

```json
{
  "clinicId": "guid", "petId": "guid", "examinationId": "guid?", "visitId": "guid?",
  "testName": "string",
  "resultDateUtc": "datetime?", "resultText": "string?",
  "interpretation": "string?", "notes": "string?"
}
```

| `resultText` / `resultDateUtc` | Sonuç |
|---|---|
| ikisi de yok/boş | `Requested` kaydı. `interpretation` verilemez (sonuç yokken yorum anlamsız) → `LabResults.Validation`. |
| ikisi de dolu | `Resulted` kaydı. Tarih penceresi: en çok 7 gün geçmiş, 2 yıl gelecek (`LabResults.DateTooFarInPast/InFuture`, değişmedi). |
| yalnız biri | 400 `LabResults.Validation`. |

Kesinleşmiş muayeneye ekleme serbesttir (Dilim 0, değişmedi). Yanıt: 201 + `id` (değişmedi). İstemci `rowVersion` için kaydı GET ile okur.

### `PUT /lab-results/{id}`

Gövde POST ile aynı alanlar + `rowVersion` (GET'ten alınan Base64, zorunlu) + `id` (opsiyonel, rota ile uyuşmalı). Yanıt: **200** + `{ "id": "guid", "rowVersion": "base64" }` (muayene PUT deseni; eski 204 yerine — eski istemciler gövdeyi yok sayabilir).

| Mevcut durum | Gövde | Sonuç |
|---|---|---|
| `Requested` | sonuç yok | Alanlar güncellenir, `Requested` kalır. |
| `Requested` | sonuç metni + tarih | **`Resulted`** olur (sonuç girişi). |
| `Resulted` | sonuç metni + tarih | Güncellenir. |
| `Resulted` | sonuç boş | 400 `LabResults.Validation` (sonuç geri silinemez; yanlış kayıt iptal edilir). |
| `Cancelled` | herhangi | 409 `LabResults.AlreadyCancelled`. |

Kesinleşmiş muayene kilidi (Dilim 0) aynen geçerlidir: yalnız sonuç alanları (`resultDateUtc`, `resultText`, `interpretation`, `notes`) serbest; `testName`, `petId`, `clinicId`, `examinationId` değişimi `409 Examinations.Finalized`. **Sonuç girişi (`Requested`→`Resulted`) kesinleşmiş muayenede serbesttir** (D2).
`visitId` PUT'ta verilmezse: muayene değişmediyse mevcut bağ korunur, muayene değiştiyse yeni muayenenin gelişi miras alınır; verilirse doğrulanır ve değiştirilebilir. Muayenenin gelişi ile `visitId` çelişirse `LabResults.ExaminationVisitMismatch` (400).

### `POST /lab-results/{id}/cancel`

```json
{ "reason": "5-500 karakter", "rowVersion": "base64" }
```

Yanıt 200 + `{ id, rowVersion }`. Kurallar:
- Gerekçe `CorrectionReason` kuralı (5–500, kırpılmış) → `LabResults.Validation`.
- Zaten iptalse 409 `LabResults.AlreadyCancelled`.
- Kesinleşmiş muayenede de **`Requested` ve `Resulted` kayıt** gerekçeli iptal edilebilir (ADR-013 ilkeleri: silme yok, orijinal korunur, iptal eden/zaman/gerekçe denetim izi olarak okunur). İptal dışındaki lab alanları kilitli kalır (Dilim 0 kısmi kilit).
- İptal kaydı silmez; `cancelledAtUtc/cancelledByUserId/cancelReason` dolar.

### Eşzamanlılık

`rowVersion` SQL Server `rowversion` (8 bayt) Base64 metnidir. PUT/cancel'da gönderilen sürüm veritabanındakiyle uyuşmazsa **409 `LabResults.ConcurrencyConflict`**; istemci formu yenileyip tekrar dener (iki sekmede son yazan kazanmaz). `rowVersion` eksik/geçersiz → 400 `LabResults.Validation` (kayıt bulunması ve klinik yetkisi denetimlerinden **sonra** doğrulanır; yetkisiz istek 403/404 alır).

---

## 4) Okuma

### `GET /lab-results/{id}` — `LabResultDetailDto`

Eklenen/değişen alanlar: `status` (`"Requested"|"Resulted"|"Cancelled"`), `requestedAtUtc`, `requestedByUserId?`, `visitId?`, `awaitingInterpretation`, `cancelledAtUtc?`, `cancelledByUserId?`, `cancelReason?`, `rowVersion`; **`resultDateUtc` ve `resultText` artık nullable**.

### `GET /lab-results` — `LabResultListItemDto`

Eklenen: `status`, `requestedAtUtc`, `awaitingInterpretation`; `resultDateUtc` nullable. Yeni süzgeç `status`. **Varsayılan olarak `Cancelled` gizlidir** (Aşama 4 D4); `status=Cancelled` ile görülür. `dateFromUtc/dateToUtc` ve sıralama (yeniden eskiye) artık **`requestedAtUtc`** üzerindendir (eski kayıtlarda sonuç tarihiyle aynı). `search` `resultText`'i de tarar (null güvenli).

### Özetler ve timeline

- **Muayene ilişkili özet** (`ExaminationRelatedLabResultItemDto`) ve **hayvan geçmiş özeti** (`PetHistoryLabResultItemDto`): `status`, `requestedAtUtc`, `awaitingInterpretation` eklenir, `resultDateUtc` nullable; iptaller listelenmez.
- **Timeline (D5):** lab tek satırdır, **`requestedAtUtc`** zamanında durur; sonuçlanınca aynı satırın `status`'ü `Resulted` olur. `status` = durum adı, iptal `isVoided = true` (varsayılan gizli, `includeVoided` ile gelir), `relatedVisitId = visitId`. Başlık `testName`.

---

## 5) Hata kodları

| Durum | Kod | HTTP |
|---|---|---|
| Sonuç yazılmamış/yalnız yarım, boş/geçersiz `rowVersion`, yetersiz gerekçe, `Requested`'a yorum | `LabResults.Validation` | 400 |
| Kayıt iptal edilmiş | `LabResults.AlreadyCancelled` | 409 |
| Eşzamanlı güncelleme | `LabResults.ConcurrencyConflict` | 409 |
| Geliş yok / kiracıya ait değil / iptal | `Visits.NotFound` | 404 |
| Geliş hayvan/klinik ile uyuşmuyor | `LabResults.VisitPetMismatch`, `LabResults.VisitClinicMismatch` | 400 |
| Geliş ile muayene gelişi çelişiyor | `LabResults.ExaminationVisitMismatch` | 400 |
| Kesinleşmiş muayene kilidi | `Examinations.Finalized` | 409 |
| Diğer (tenant/klinik/hayvan/muayene) | mevcut kodlar, değişmedi | — |

## 6) Veri modeli ve migration

`LabResults` tablosu: `Status` (int, zorunlu; backfill `Resulted`), `InterpretationRequired` (bool, zorunlu; backfill `false`, yeni kayıtlar `true`), `RequestedAtUtc` (zorunlu; backfill = `ResultDateUtc`), `RequestedByUserId?`, `VisitId?`, `CancelledAtUtc?`, `CancelledByUserId?`, `CancelReason?` (500), `RowVersion` (rowversion). `ResultDateUtc` ve `ResultText` **nullable** olur. Yeni indeks `(TenantId, Status)`; `(TenantId, ResultDateUtc)` indeksi yerine `(TenantId, RequestedAtUtc)`. `VisitId` FK tanımlanmaz (mevcut desen: yalnız Guid).

## 7) Kullanım etkisi (frontend, bu görevde değiştirilmedi)

- PUT artık `rowVersion` ister ve 200 + `{id,rowVersion}` döner; mevcut düzenleme formu güncellenmeli (aksi halde 400).
- `resultDateUtc/resultText` nullable: liste/detay şablonları null güvenli olmalı.
- Rozetler: `status` ve `awaitingInterpretation` (yalnız yeni kayıtlarda, yorum boşken true; eski kayıtlarda hiç true dönmez).
- **Dilim 1b değişiklikleri (2026-10-12 kararları):** (1) eski kayıtlarda `awaitingInterpretation` false; (2) doğrudan sonuçlu POST kaydında `requestedAtUtc` = sonuç tarihi (liste/timeline sırası değişir); (3) kesinleşmiş muayenede `Resulted` lab kaydı artık gerekçeli iptal edilebilir (`POST /lab-results/{id}/cancel` bu durumda `Examinations.Finalized` dönmez; arayüzde iptal düğmesi kesinleşmiş muayenede de açık olmalı).

## Güncellemede hasta ve klinik değişmez (ADR-043 AK-10) `[DEĞİŞTİ]`

Kaydın hastası ve kliniği oluşturulduktan sonra değişmez (ADR-043 K6 / AK-10, 2026-11-14; kural `RecordSubjectRule`). `PUT` gövdesindeki `petId` ya da `clinicId` kayıttakinden farklıysa 400 `LabResults.SubjectChangeNotAllowed`. Yanlış hasta için kayıt gerekçeyle iptal edilir ve doğru hastaya yeni kayıt açılır. Muayene bağı aynı hasta içinde değişebilir (kilit kuralına tabi).

## "Kesinleştirmeden sonra eklendi" rozeti (ADR-043 AK-4, 2026-11-14) `[YENİ]`

Kesinleşmiş muayeneye yeni lab kaydı eklemek serbesttir (değişmedi; tanısal kayıt, gerekçe istenmez). Kayıt oluşturma anında bağlı muayene kesinleşmişse `addedAfterFinalization = true` saklanır (görüntüleme deseni). `GET /lab-results/{id}`, muayene özeti (`related-summary`) ve hayvan zaman çizelgesi bu alanı taşır. Migration `AddLabResultLateEntryMark` (yalnız yerel); mevcut kayıtlar `false`.

## Hasta sahibiyle paylaşım (ADR-031 AK-8 eki, 2026-12-03) `[YENİ]`

`GET/PUT/DELETE /lab-results/{id}/owner-share` (`LabResults.Read` / `LabResults.Update`): hekim sonucu hasta sahibi portalında paylaşır ya da paylaşımı kaldırır; yalnız `Resulted` kayıt paylaşılabilir (`Requested` ve `Cancelled` 409 `OwnerResultShares.NotFinal`). Lab detay ve liste gövdeleri değişmez. Ayrıntı: `PORTAL_API_CONTRACT.md` §15.
