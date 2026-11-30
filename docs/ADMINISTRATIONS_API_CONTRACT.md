# Uygulama (administration) kaydı API sözleşmesi — Aşama 5 Dilim 2

Backend tek doğruluk kaynağıdır. Kaynak: `docs/ASAMA5_DISCOVERY.md` (D1, D3, D6, D7, D8, D9 kabul edildi; K3, K4, R1, R2, R4), `docs/STOCK_MOVEMENT_SAFETY_API_CONTRACT.md` (requestId, kaynak benzersizliği, ters hareket). Uçlar `api/v1` altında; hata zarfı standart `ProblemDetails` + `extensions.code` (bkz. `VISITS_API_CONTRACT.md`).

> **Durum:** Sözleşme (ADR-013 ile güncellendi: kesinleşmiş muayeneye sonradan ekleme, pasif üründe iptal, iptalde stok sonucu). Kapsam: klinikte hastaya fiilen uygulanan ürünün kaydı, stok düşümü ve iptali. **Kapsam dışı:** reçete satırları (Dilim 3; reçete hiçbir zaman stok değiştirmez), ücret önerisi (Dilim 5), birim dönüşümü (D4), düşük stok bildirimi/e-posta. **Parti (lot) ve son kullanma tarihi bu sözleşmenin kapsamı dışındaydı; ADR-015 ile eklendi: uygulama artık bir partiden düşer (`batchId`, yanıtta `lotNumber`/`expiryDate`), süresi geçmiş partide engellenir. Bkz. `BATCH_STOCK_API_CONTRACT.md` bölüm 6.**
>
> **Aşı kaydına bağlı uygulama (2026-10-14, D6 değişti):** aşı kaydı oluşturulurken opsiyonel ürün verilirse aynı işlemde bir uygulama (stok düşümü) yazılır ve ikisi bağlanır. Bkz. bölüm 9.

---

## 1) Kavramlar

- **Uygulama:** hekimin (veya yetkili kullanıcının) bir hastaya klinikte fiilen uyguladığı **katalog ürünü + miktar**. Hastaya yazılan reçeteden (dış temin) ayrıdır; reçete stok düşmez.
- **Stok düşümü aynı transaction'dadır:** uygulama kaydı yazılırken ürün stoğu `Out` hareketiyle düşer (Dilim 1 uç kuralları aynen geçerli: klinik bazlı stok satırı, pasif ürün reddi, `rowversion` çakışması). Biri başarısız olursa ikisi de yazılmaz.
- **Kaynak izi:** `Out` hareketinin `referenceType = "Administration"`, `referenceId = uygulama kimliği`dir. Aynı uygulama için ikinci `Out` benzersiz kuralla engellenir.
- **İptal (void):** uygulama silinmez; gerekçeli iptal edilir. İptalde stok sonucu seçilir (`stockOutcome`): **`StockReturned`** (varsayılan) stoğu Dilim 1 ters hareketiyle (`Reversal`) geri verir; **`WrittenOff`** (zarar/imha) stoğa dokunmaz (ilaç gerçekten harcanmış/imha edilmiştir; orijinal `Out` hareketi geçerli kalır). Bir uygulama en fazla bir kez iptal edilir.
- **Sonradan ekleme (ADR-013):** kesinleşmiş muayeneye de uygulama eklenebilir; zorunlu gerekçeyle ve `addedAfterFinalization: true` işaretiyle kaydedilir. Ekleyen ve zaman `createdByUserId` / `createdAtUtc` alanlarıdır (ek denetim alanı yoktur). Taslak muayenede ve muayenesiz uygulamada işaret yoktur. Tedavi/reçete/aşı kilidi değişmez.
- **Düzenleme yoktur:** miktar/ürün yanlışsa iptal + yeni kayıt (D3). Notlar da değişmez.
- **Yetersiz stok engeller (D7):** uygulama kaydedilmez; stok negatife inmez.
- **Düşük stok yalnız bilgi (D9):** düşümden sonra eldeki miktar `minimumStockLevel`'in altındaysa yanıt bunu bildirir; kayıt engellenmez.
- **Miktar birimi = ürünün stok birimi (D4):** dönüşüm yoktur. Örnek: ürün birimi "şişe" ise `quantity: 0.5` yarım şişedir; ml girmek yanlış düşüm yapar. İstemci `unit` değerini miktar alanının yanında göstermelidir.

### `AdministrationDto`

| Alan | Tip | Not |
|---|---|---|
| `id` | guid | |
| `clinicId` | guid | |
| `petId` | guid | |
| `examinationId` | guid? | Verilmişse muayene; bkz. bölüm 3 kural 4 |
| `treatmentId` | guid? | Opsiyonel tedavi bağı |
| `productId` | guid | |
| `productName` | string | Ürünün **mevcut** adı |
| `productSku` | string? | |
| `unit` | string | Ürünün stok birimi (`Product.Unit`) |
| `quantity` | decimal | > 0, en çok 3 ondalık, en çok 100000 |
| `administeredAtUtc` | datetime | Uygulama zamanı |
| `notes` | string? | ≤ 2000 |
| `status` | string | `Active` \| `Voided` |
| `voidedAtUtc` | datetime? | Yalnız `Voided` |
| `voidedByUserId` | guid? | Yalnız `Voided` |
| `voidReason` | string? | Yalnız `Voided` |
| `addedAfterFinalization` | bool | `true`: bağlı muayene kayıt anında kesinleşmişti ("Kesinleştirmeden sonra eklendi" rozeti) |
| `lateEntryReason` | string? | Yalnız `addedAfterFinalization = true` iken dolu (5–500 karakter) |
| `voidStockOutcome` | string? | Yalnız `Voided`: `StockReturned` \| `WrittenOff`. `WrittenOff` = zarar işareti (stok geri artmadı) |
| `createdByUserId` | guid | Uygulamayı kaydeden (klinik uygulayıcı); sonradan eklemede ekleyen kullanıcı |
| `createdAtUtc` | datetime | Kayıt zamanı; sonradan eklemede eklenme zamanı (`administeredAtUtc` fiilen uygulama zamanıdır) |
| `requestId` | guid? | Verilmişse kaydedilen değer |
| `vaccinationId` | guid? | Bu uygulama bir aşı kaydı ile birlikte yazıldıysa o aşı kaydı (bölüm 9); aksi hâlde `null` |

### `AdministrationStockDto` (yalnız oluşturma yanıtında)

| Alan | Tip | Not |
|---|---|---|
| `quantityOnHand` | decimal | Düşümden **sonraki** eldeki miktar |
| `minimumStockLevel` | decimal | |
| `isBelowMinimum` | bool | `quantityOnHand < minimumStockLevel` (stok listesiyle aynı tanım) |

---

## 2) Yetkiler (D8)

Yeni izinler eklenir: seeder ile gelir; **mevcut özel roller elle almalı** ve izin seed'i yalnız birleşik `main`'den çalıştırılır.

| İzin | Açıklama | Roller |
|---|---|---|
| `Administrations.Read` | Listeleme/detay | Admin, Owner, ClinicAdmin, Veteriner, Sekreter |
| `Administrations.Create` | Uygulama kaydı (stok düşer) | Admin, Owner, ClinicAdmin, Veteriner |
| `Administrations.Correct` | Uygulamayı gerekçeyle iptal (stok geri verilir) | **Yalnız yönetici düzeyi:** Admin, Owner, ClinicAdmin (kullanıcı kararı 2026-10-13; Veteriner'den çıkarıldı, ADR-012 yönetici düzeyi) |

Veteriner uygulama kaydı oluşturur ama iptal edemez; iptal için yönetici düzeyine başvurulur. `Charges.Correct` ve `Payments.Correct` zaten aynı üç rolde olduğundan üç düzeltme izni tutarlıdır.

Manuel stok girişi/çıkışı/düzeltmesi (`StockMovements.Create`) değişmez ve uygulamadan bağımsızdır. Uygulama ucu, `StockMovements.Create` izni olmayan Veteriner için de stok düşer (yetki uygulama iznindedir). Sekreter yazamaz. Uygulama iptalinin ürettiği otomatik ters hareket `StockMovements.Correct` istemez (yetki `Administrations.Correct`'te aranır); `StockMovements.Correct` yalnız `POST /stock-movements/{id}/reverse` ucunu açar.

---

## 3) `POST /api/v1/administrations`

`Administrations.Create`. İstek:

```json
{
  "clinicId": "guid?",
  "petId": "guid",
  "examinationId": "guid?",
  "treatmentId": "guid?",
  "productId": "guid",
  "quantity": 1.5,
  "administeredAtUtc": "datetime?",
  "notes": "string?",
  "lateEntryReason": "string?",
  "requestId": "guid?"
}
```

`lateEntryReason`: bağlanan muayene **kesinleşmişse zorunlu** (5–500 karakter, kırpılır); muayene taslaksa veya muayene yoksa **yok sayılır** (kaydedilmez, hata vermez).

Yanıt: yeni kayıt **201** + `{ "created": true, "administration": AdministrationDto, "stock": AdministrationStockDto }`. Aynı `requestId` ile tekrar istek **200** ve `{ "created": false, "administration": <ilk kayıt>, "stock": <güncel stok> }`; stok değişmez.

Kurallar:

1. **Klinik:** `clinicId` yoksa aktif klinik bağlamı kullanılır; ikisi de yoksa `Administrations.Validation` (400). Bağlamla uyuşmazlık `Administrations.ClinicContextMismatch` (400); atanmamış klinik `Clinics.AccessDenied` (403). Pasif kiracı `Tenants.TenantInactive`.
2. **Tekrar (idempotency):** `requestId` kiracıda daha önce kullanılmışsa ilk kayıt döner (200). Önceki kayıt farklı klinik/hasta/ürün/miktar için ise `Administrations.DuplicateRequestId` (409). İptal edilmiş uygulamanın `requestId`'si ile tekrar istek `Administrations.RequestIdVoided` (409; yeni `requestId` kullanılmalı).
3. **Hasta/ürün/klinik:** hasta kiracıya ait olmalı (`Pets.NotFound`); ürün kiracıya ait ve aktif olmalı (`Products.NotFound`, `Products.Inactive`).
4. **Muayene/tedavi bağı:**
   - `treatmentId` verilirse tedavi kiracıya ait, aynı klinik ve aynı hasta olmalı (`Treatments.NotFound`, `Administrations.TreatmentClinicMismatch`, `Administrations.TreatmentPetMismatch`).
   - `examinationId` verilirse muayene aynı klinik ve aynı hasta olmalı (`Examinations.NotFound`, `Administrations.ExaminationClinicMismatch`, `Administrations.ExaminationPetMismatch`).
   - Tedavi bir muayeneye bağlıysa ve istekte `examinationId` yoksa uygulama o muayeneye bağlanır; ikisi de varsa aynı olmalı (`Administrations.TreatmentExaminationMismatch`).
5. **Kesinleşmiş muayeneye sonradan ekleme (ADR-013):** bağlanan (etkin) muayene kesinleşmişse uygulama **reddedilmez**; `lateEntryReason` zorunludur (yoksa/5–500 dışıysa `Administrations.LateEntryReasonRequired`, 400; kayıt ve stok değişmez) ve kayıt `addedAfterFinalization: true` ile yazılır. Stok düşümü normaldir (kural 8, 9). Bu, tedavi/reçete/aşı kilidinin (`Examinations.Finalized`) **yalnız uygulama için** kontrollü istisnasıdır; diğer kayıtlar için kilit aynen sürer.
6. **Zaman:** `administeredAtUtc` verilmezse şimdi. Tedavi tarihi penceresiyle aynı kural: en çok 7 gün geriye, en çok 2 yıl ileriye (tedavi ile ortak kural: `Treatments.DateTooFarInPast`, `Treatments.DateTooFarInFuture`, 400). Stok hareketinin `occurredAtUtc` değeri budur.
7. **Miktar:** `quantity` 0'dan büyük, en çok 3 ondalık, en çok 100000 (`Administrations.Validation`, 400).
8. **Stok (D7):** klinikte yeterli eldeki miktar yoksa (stok satırı olmaması dâhil) `Administrations.InsufficientStock` (400); hiçbir şey yazılmaz.
9. Stok satırı eşzamanlı değişirse `StockMovements.ConcurrencyConflict` (409); **aynı gövde ve aynı `requestId` ile yeniden denemek güvenlidir.**

Etki: `Out` hareketi (`quantity`, `reason: "Uygulama"`, `referenceType: "Administration"`, `referenceId: id`) ve uygulama kaydı tek transaction'da yazılır.

---

## 4) `POST /api/v1/administrations/{id}/void`

`Administrations.Correct`. İstek: `{ "reason": "string", "stockOutcome": "StockReturned | WrittenOff" }` — `reason` zorunlu, 5–500 karakter (`CorrectionReason`); `stockOutcome` opsiyonel, varsayılan `StockReturned` (geçersiz değer `Administrations.Validation`, 400). Yanıt **200** + güncel `AdministrationDto` (`status: "Voided"`, `voidStockOutcome`).

Etki (tek transaction):

- **`StockReturned`:** uygulama iptal edilir; `Out` hareketi Dilim 1 ters hareketiyle geri alınır (`Reversal`, `reversesMovementId` = uygulamanın `Out` hareketi (kaynak izinden bulunur), aynı kaynak izi, stok miktar kadar **artar**).
- **`WrittenOff`:** uygulama iptal edilir ve `voidStockOutcome = WrittenOff` olarak işaretlenir; **stok hareketi yazılmaz, stok artmaz** (orijinal `Out` hareketi zarar kaydı olarak kalır; `voidReason` zararın gerekçesidir).

Eşzamanlılık: uygulama satırı eşzamanlılık belirteci (`RowVersion`) taşır; aynı uygulamaya eşzamanlı iki iptal isteğinde (sonuçları farklı olsa da) yalnız biri başarılı olur. `WrittenOff` yolunda kaybeden `Administrations.AlreadyVoided` (409) alır; ters hareket yazan yolda kaybeden `Administrations.AlreadyVoided` veya `StockMovements.ConcurrencyConflict` (409) alabilir, yeniden deneme güvenlidir.

Kurallar:

- Uygulama kiracıya ait olmalı; yoksa `Administrations.NotFound` (404). Klinik kapsamı: aktif klinik bağlamı varsa uygulamanın kliniğiyle uyuşmalı (yoksa `Administrations.NotFound`), atanmamış klinik `Clinics.AccessDenied` (403).
- Zaten iptal edilmişse `Administrations.AlreadyVoided` (409); eşzamanlı iki iptal isteğinde kaybedene aynı kod döner.
- **Kesinleşmiş muayene iptali engellemez (D3):** kesinleşmiş muayeneye bağlı uygulama iptal edilebilir (yetkili, gerekçeli). "İptal + yeni kayıt" düzeltmesinde yeni kayıt aynı muayeneye gerekçeyle (sonradan ekleme) bağlanabilir.
- **Pasif ürün (ADR-013):** ürün sonradan pasif yapılmış olsa da iptal çalışır; ters hareket pasif ürüne de yazılır (`Products.Inactive` istisnası yalnız ters hareket/iptal içindir; yeni uygulama ve diğer stok girişlerinde pasif ürün reddi kalır). Ürün pasif kalır.
- Stok satırı eşzamanlı değişirse `StockMovements.ConcurrencyConflict` (409); yeniden deneme güvenlidir.
- **Ücret ilişkisi (D5):** iptal ücreti değiştirmez ve ücret iptali stok vermez. Ücret önerisi Dilim 5'tedir; bu dilimde ücret bağı yoktur.

---

## 5) Okuma

| Uç | İzin | Not |
|---|---|---|
| `GET /administrations/{id}` | `Administrations.Read` | `AdministrationDto`; yoksa/kapsam dışıysa `Administrations.NotFound` |
| `GET /administrations` | `Administrations.Read` | Sayfalı. Klinik kapsamı zorunlu: `clinicId` veya aktif klinik bağlamı (`Administrations.ClinicScopeRequired`, 400). Süzgeçler: `petId`, `examinationId`, `treatmentId`, `productId`, `includeVoided` (varsayılan `false`: iptaller gizli). Sıralama: `administeredAtUtc` azalan |

Liste/detay `addedAfterFinalization`, `lateEntryReason` ve `voidStockOutcome` alanlarını taşır; zarar için `includeVoided=true` ile `voidStockOutcome = WrittenOff` olanlar istemcide ayıklanır. Liste/detay stok bilgisi taşımaz (`stock` yalnız oluşturma yanıtındadır).

---

## 6) Hata kodları

| Kod | HTTP |
|---|---|
| `Administrations.DuplicateRequestId`, `Administrations.RequestIdVoided`, `Administrations.AlreadyVoided`, `StockMovements.ConcurrencyConflict` | 409 |
| `Administrations.Validation`, `Administrations.LateEntryReasonRequired`, `Administrations.InsufficientStock`, `Administrations.ClinicContextMismatch`, `Administrations.ClinicScopeRequired`, `Administrations.TreatmentClinicMismatch`, `Administrations.TreatmentPetMismatch`, `Administrations.ExaminationClinicMismatch`, `Administrations.ExaminationPetMismatch`, `Administrations.TreatmentExaminationMismatch`, `Treatments.DateTooFarInPast`, `Treatments.DateTooFarInFuture`, `Products.Inactive` | 400 |
| `Administrations.NotFound`, `Administrations.StockMovementNotFound`, `Pets.NotFound`, `Products.NotFound`, `Treatments.NotFound`, `Examinations.NotFound` | 404 |
| `Clinics.AccessDenied`, `Tenants.TenantInactive` | 403 |

---

## 7) Uygulama notları

- Veri modeli: yeni `Administrations` tablosu. Benzersiz kural: `(TenantId, RequestId)` filtreli benzersiz indeks (`RequestId IS NOT NULL`); düşümün hareket kimliği saklanmaz, `Out` hareketi kaynak izinden bulunur (`Administrations.StockMovementNotFound`, 404: veri bozukluğu). İptal alanları tutarlılık CHECK'i (`VoidedAtUtc`, `VoidedByUserId`, `VoidReason` ya hep dolu ya hep boş). Okuma yardımı: `(TenantId, PetId)`, `(TenantId, ExaminationId)`, `(TenantId, TreatmentId)`, `(TenantId, ClinicId, AdministeredAtUtc)` indeksleri. Silme ucu yoktur. ADR-013 alanları: `AddedAfterFinalization` (bit, varsayılan 0), `LateEntryReason` (nvarchar(500)), `VoidStockOutcome` (int, yalnız iptalde dolu; mevcut iptaller `StockReturned`), `RowVersion`; CHECK: `AddedAfterFinalization = 1` ⇔ `LateEntryReason` dolu, `VoidStockOutcome` dolu ⇔ iptal edilmiş.
- Komutlar `ITransactionalRollbackOnFailureRequest`tir. Yazma sırası: önce uygulama kaydı (`requestId` benzersizliği hiçbir şey yazılmadan eler), sonra aynı transaction'da mevcut `CreateStockMovementCommand` / `ReverseStockMovementCommand` gönderilir; stok tarafı başarısız sonuç dönerse işlem geri alınır ve uygulama kaydı kalmaz. Stok kuralları tek yerde (Dilim 1 handler'ları) yaşar, burada kopyalanmaz.
- Kesinleşmiş muayene istisnasının kuralı `ExaminationLinkedRecordLock` / `Examination` civarında tek yerde yaşar; tedavi/reçete/aşı handler'ları `EnsureAcceptsLinkedRecords` ile kilitli kalır.
- Reçete ve tedavi komutları stok değiştirmez (K3); bu dilimde de değişmez. Uygulama yalnız bu ucun yan etkisidir.
- Tedavi/muayene/aşı yazma uçlarına dokunulmaz; Dilim 3 (`PrescriptionItem`) `Prescription` alanındadır ve bu dilimle kesişmez. Ortak dosyalar (izin kataloğu, `AppDbContext`, model snapshot) iki dilimde de değişir; migration birleştirmeden önce güncel `main` üzerinde yeniden üretilir.

---

## 8) Kapatılan ve açık noktalar

**Kapatıldı (ADR-013, 2026-10-12):**

1. Kesinleşmiş muayeneye unutulan ilaç: gerekçeli sonradan ekleme (bölüm 3 kural 5), rozetli okuma.
2. Pasif ürünün uygulamasını iptal: ters hareket pasif ürüne de yazılır (bölüm 4).
3. İptalde stok sonucu: stoğa iade veya zarar/imha (bölüm 4).

**Açık / ertelenen:**

- **Aşı (D6) değişti:** aşı kaydı ürünle birlikte girilirse stok düşer (bölüm 9). Ürünsüz aşı kaydı (takvim/geçmiş aşı) stok düşmez. `VaccineDefinition` ile `Product` arasında kalıcı bağ yoktur; ürün her kayıtta istekle seçilir.
- Sonradan eklenen kayıt için hekime bildirim/onay akışı (Aşama 8); zarar raporu (Aşama 8 raporları).
- Muayene özeti (`related-summary`, `administrations` bloğu) ve hasta timeline'ı (`type: "Administration"`) uygulama kaydını rozetle taşır: bkz. `BACKEND-CONTRACT-STANDARD.md` §18 ve `PET_TIMELINE_API_CONTRACT.md`. Her ikisinde iptaller varsayılan gizlidir.


---

## 9) Aşı kaydına bağlı uygulama (2026-10-14)

Kaynak: ADR-017 K1, UX denetimi B-01. Rakip pratiği: aşı ürün bazlıdır (ürün, seri no, SKT, miktar, fiyat). `POST /api/v1/vaccinations` opsiyonel `productId` alır; verilirse **aynı transaction'da** bu sözleşmenin `CreateAdministrationCommand` mantığı çalışır (kural kopyalanmaz). Aşı kaydı sözleşmesi: `BACKEND-CONTRACT-STANDARD.md` §11.2.

### 9.1 Bağ ve görünürlük

- Bağ `Administration.vaccinationId` (nullable, **filtreli benzersiz**: bir aşı kaydı en çok bir uygulamaya bağlanır) ile tutulur. `POST /administrations` ucu bu alanı **almaz**; bağ yalnız aşı kaydı oluşturma yoluyla kurulur.
- **Çift sayım yok:** bağlı uygulama ve aşı kaydı tek olaydır.
  - **Aşı Bilgi raporu / defterler:** satır = uygulama (bağlı uygulama tek satırdır; aşı kaydı ayrıca satır üretmez). Bağlı olmayan eski/takvim aşı kayıtları bu raporda hâlâ yoktur.
  - **Hasta timeline'ı:** bağlı uygulama `Administration` satırı olarak **gösterilmez**; olay `Vaccination` satırıdır. Bağlı olmayan uygulamalar eskisi gibi görünür.
  - **Muayene `related-summary` `administrations` bloğu:** bağlı uygulama bu blokta yoktur (aşı kaydı olarak görünür).
  - `GET /administrations` liste/detay bağlı uygulamayı döner (`vaccinationId` dolu); stok/zarar incelemesi için erişim sürer.

### 9.2 İptal tutarlılığı (ADR-013 çizgisinde)

- **Uygulama iptali** (`POST /administrations/{id}/void`, `Administrations.Correct`): uygulama bir aşı kaydına bağlıysa aşı kaydı **aynı transaction'da** `Cancelled` olur (`appliedAtUtc` null'lanır; durum kuralı gereği iptal kayıtta uygulama tarihi olmaz; gerçek tarih uygulama kaydındadır). Stok sonucu (`StockReturned`/`WrittenOff`) uygulama iptalindeki gibidir. Kesinleşmiş muayene iptali engellemez (D3); bağlı aşı kaydı da iptal edilir.
- **Aşı kaydı güncelleme/iptali** (`PUT /vaccinations/{id}`): uygulamaya bağlı aşı kaydında yalnız `notes` ve `dueAtUtc` (sonraki doz) değişebilir. `petId`, `clinicId`, `examinationId`, `vaccineDefinitionId`, `status`, `appliedAtUtc` değişikliği `Vaccinations.LinkedToAdministration` (409) ile reddedilir; iptal için uygulama iptal edilir (gerekçe + stok sonucu gerektiği için). Kesinleşmiş muayene kilidi (`Examinations.Finalized`) aşı kaydı için mevcut kuralla sürer.
- Zaten iptal edilmiş uygulama `Administrations.AlreadyVoided` (409); eşzamanlılık `RowVersion` ile uygulama satırında çözülür (bölüm 4).

### 9.3 Oluşturma kuralları (aşı ucu)

`Vaccinations.Create` + `productId` verilirse ayrıca `Administrations.Create` izni gerekir (yoksa `Vaccinations.AdministrationForbidden`, 403). `productId` yoksa davranış değişmez.

- `status` `Applied` olmalı (`Vaccinations.ProductRequiresAppliedStatus`, 400); `appliedAtUtc` uygulama zamanı olur ve uygulama penceresine (bölüm 3 kural 6: 7 gün geri) de uymalıdır.
- `quantity` verilmezse `1` (ürünün stok birimi cinsinden; bölüm 1). `batchId` verilmezse FEFO; süresi geçmiş parti, yetersiz bakiye, pasif ürün, `requestId` ve eşzamanlılık kuralları bölüm 3 ile aynıdır (`Administrations.*` ve `Products.*` kodlarıyla döner).
- Muayene bağlıysa ve kesinleşmişse aşı kilidi önce çalışır (`Examinations.Finalized`); aşı için "sonradan ekleme" yoktur, `lateEntryReason` alınmaz.
- Aynı `requestId` ile tekrar: önceki kayıt aynı aşı/uygulama ise **200** ve ilk kayıt (stok değişmez); farklı içerik `Administrations.DuplicateRequestId` veya `Vaccinations.DuplicateRequestId` (409); iptal edilmişse `Administrations.RequestIdVoided` (409).
- Hata olursa (ör. yetersiz stok) aşı kaydı da yazılmaz. Aynı `requestId` ile **eşzamanlı** iki istekte kaybeden `Vaccinations.ConcurrencyConflict` (409) alır ve aşı kaydı geri alınır; aynı gövde ve `requestId` ile yeniden deneme 200 ve ilk kaydı döndürür.

### 9.4 Frontend için değişenler

Hepsi geriye uyumludur: `productId` göndermeyen istemci değişmeden çalışır.

| Yer | Değişiklik |
|---|---|
| `POST /vaccinations` | İstek: opsiyonel `productId`, `quantity`, `batchId`, `requestId`. Yanıt: `productId` yoksa **eskisi gibi çıplak guid, 201**. `productId` varsa `{ created, id, administration: AdministrationDto, stock: AdministrationStockDto }`, 201 (yeni) / 200 (`requestId` tekrarı) |
| `GET /vaccinations/{id}` | İç içe `administration` nesnesi: `administrationId`, `productId`, `productName`, `quantity`, `unit`, `batchId`, `lotNumber`, `expiryDate`, `productManufacturer` (bağlı değilse `administration: null`). *Düzeltme (2026-10-30): bu satır önceden alanları düz (üst düzeyde) yazıyordu; uygulama baştan beri iç içe döndürüyor, sözleşme koda göre düzeltildi.* |
| `GET /vaccinations` | Her satırda `administrationId` (bağlı değilse `null`) |
| `GET /administrations` / detay | `vaccinationId` |
| `PUT /vaccinations/{id}` | Bağlı kayıtta kilitli alanlar için `Vaccinations.LinkedToAdministration` (409); ekranda bu alanları pasif göster, iptal için "uygulamayı iptal et" akışı |
| Timeline / related-summary | Bağlı uygulama ayrı satır değil; aşı satırı |
| Hatalar (yeni) | `Vaccinations.ProductRequiresAppliedStatus` (400), `Vaccinations.LinkedToAdministration` (409), `Vaccinations.DuplicateRequestId` (409), `Vaccinations.ConcurrencyConflict` (409), `Vaccinations.AdministrationForbidden` (403) |

### 9.5 Uygulama notları

- Migration `AddVaccinationAdministrationLink`: `Administrations.VaccinationId` (uniqueidentifier null), FK -> `Vaccinations(Id)` (`Restrict`), filtreli benzersiz indeks `UX_Administrations_TenantId_VaccinationId` (`VaccinationId IS NOT NULL`). Veri taşıma yoktur; mevcut satırlar `null`.
- Komut `CreateVaccinationCommand` `ITransactionalRollbackOnFailureRequest`tir: önce aşı kaydı, sonra `CreateAdministrationCommand` (stok kuralları Dilim 1 handler'larında kalır) gönderilir; herhangi bir başarısızlıkta ikisi de geri alınır. İptal bağlantısı `VoidAdministrationCommandHandler` içindedir (kural tek yerde).

## 10) Ücret kalemi (ADR-018, 2026-10-14)

- Fiyatı > 0 olan üründe uygulama (aşı ucundan yazılan dahil) aynı transaction'da bir "ücret bekliyor" kalemi doğurur; ayrıntı `CHARGE_SUGGESTION_API_CONTRACT.md`. Uygulama yanıtı değişmez.
- İptal: bekleyen kalem aynı transaction'da düşer; ücreti kesilmiş kalem değişmez. Eşzamanlı ücrete çevirme kazanırsa iptal `Administrations.ConcurrencyConflict` (409) döner; tekrar denenir.
- Hizmet (`kind = Service`) ürünü uygulanamaz: `Products.NotStockTracked` (400).

## 11) Uygulama yolu, bölgesi ve üretici (RECORD-005, 2026-10-30)

- **Alanlar (isteğe bağlı):** `route` — uygulama yolu, enum adı: `Oral`, `Subcutaneous`, `Intramuscular`, `Intravenous`, `Intranasal`, `Intradermal`, `Topical`, `Ophthalmic`, `Otic`, `Rectal`, `Other` (tamsayı da kabul edilir; tanımsız değer `400`). `site` — uygulama bölgesi, serbest metin, kırpılır, en çok 100 (ör. "Sağ arka bacak").
- **Tek yer kuralı:** aşı olayının yolu/bölgesi **aşı kaydında** tutulur. `POST /vaccinations` ve `PUT /vaccinations/{id}` gövdesine `route`, `site` eklendi; detay yanıtında `route`, `site` döner. Aşıya bağlı uygulama (`vaccinationId` dolu) bu alanları taşımaz (`null`); bağımsız uygulama `POST /administrations` gövdesinde alır.
- **PUT /vaccinations:** iki alan da **tam değiştirme**dir (diğer alanlar gibi): gönderilmezse temizlenir. İstemci düzenleme formunda mevcut değeri geri göndermelidir.
- **Üretici:** ürün kartına `manufacturer` (en çok 200) eklendi (`POST/PUT /products`, ürün DTO'su; PUT'ta `null` = dokunma, `""` = temizle — şekil alanlarıyla aynı). Tedarikçiden (parti girişindeki "firma") ayrıdır. `AdministrationDto.productManufacturer` ve aşı detayındaki bağlı uygulama özetinde `productManufacturer` döner (ürünün **güncel** üreticisi; anlık görüntü değildir).
- Lot/son kullanma parti üzerinden zaten döner (`lotNumber`, `expiryDate`).
- **Migration:** `AddAdministrationRouteSiteAndManufacturer` — `Administrations` ve `Vaccinations` tablolarına `Route` (int, null) ve `Site` (nvarchar(100), null), `Products` tablosuna `Manufacturer` (nvarchar(200), null). Mevcut satırlar boş kalır, backfill yok.

## 12) Satırda ücret görünürlüğü (RECORD-001, 2026-10-30)

`GET /administrations` ve `GET /administrations/{id}` satırına `billing` nesnesi eklendi. **Yalnız `Charges.Read` iznine sahip kullanıcıda dolu**; izin yoksa `billing: null` (finans bilgisi sızmaz). Yeni uç, izin veya migration yoktur.

```json
"billing": { "status": "Charged", "suggestedUnitPrice": 250, "suggestedAmount": 500, "chargeId": "guid", "chargeAmount": 500, "waiveReason": null }
```

| `status` | Anlam | Dolu alanlar |
|---|---|---|
| `None` | "Ücret bekliyor" kalemi doğmadı (ürün fiyatı 0 veya özellikten önceki kayıt) | — |
| `Pending` | Ücret bekliyor | `suggestedUnitPrice`, `suggestedAmount` (= fiyat × miktar, 2 ondalık) |
| `Charged` | Ücrete çevrildi | + `chargeId`, `chargeAmount` (kesilen ücret; öneriden farklı olabilir) |
| `ChargeVoided` | Ücrete çevrildi, ücret kaydı sonradan iptal edildi | + `chargeId`, `chargeAmount` |
| `Waived` | Ücretsiz sayıldı | + `waiveReason` |
| `Cancelled` | Uygulama iptal edildi, bekleyen kalem düştü | öneri alanları |
| `IncludedInPackage` | Fiyatlı tedavi paketine dahil (EXAM-007, bkz. §13); kendi kalemi yok, ücreti paket kalemindedir | — |

Kural tek yerde: `AdministrationBilling` (Application). Kaynak: `ChargeSuggestion` (`sourceType = Administration`) ve bağlı `Charge` (`CHARGE_SUGGESTION_API_CONTRACT.md`). Fatura (e-belge) bağı bu sürümde yoktur; "fatura satırı" karşılığı ücret kaydıdır.

## 13) Pakete dahil uygulama (EXAM-007, 2026-10-30)

`AdministrationDto.packageChargeSuggestionId` (guid?): uygulama fiyatlı tedavi paketiyle yazıldıysa paketin "ücret bekliyor" kalemi. Doluysa uygulama **pakete dahildir**: stok normal düşer, kendi kalemini doğurmaz (ücret paket kalemindedir). Alan yalnız şablon uygulamasıyla dolar; `POST /administrations` gövdesinde yoktur. Ayrıntı `EXAMINATION_TEMPLATE_API_CONTRACT.md` bölüm 11.

## 14) Stoktan fazla uygulama (ADR-056 K6, süreç denetimi 26, 2026-11-29)

Bölüm 5'teki "yetersiz stok" kuralını (D7) değiştirir. Hekim fiilen uyguladığı ürünü kaydedebilmelidir; stok sayısı yanlışsa iş durmaz.

- Gövdeye `acceptStockShortage` (bool, varsayılan `false`) eklendi.
- Parti seçilmemiş, seri/lot ve SKT zorunlu **olmayan** üründe kullanılabilir bakiye yetmezse (stok satırı olmaması ve yalnız süresi geçmiş
  partilerde bakiye olması dahil) onaysız istek `409 Administrations.StockShortageConfirmationRequired` döner; `detail` kullanılabilir miktarı
  söyler ("Yetersiz bakiye: kullanılabilir 4. Ürünü uyguladıysanız…"). Hiçbir şey yazılmaz.
- Aynı gövde `acceptStockShortage: true` ile gönderilince kayıt yapılır: miktarın tamamı **partisiz bakiyeden** düşer, ürün toplamı eksiye
  inebilir, `Out` hareketinde `shortageQuantity` (eldeki miktarı aşan kısım) tutulur, stok satırı "sayım gerekli" olur
  (`stock.countRequired: true`). İşaret yalnız stok sayımıyla kalkar (`STOCK_COUNT_API_CONTRACT.md`).
- Seri/lot zorunlu üründe (aşı, kontrollü) ya da seçilen partide engel sürer: `400 Administrations.InsufficientStock`; lot takipli üründe
  mesaj mal kabul girilmesini söyler.
- Bakiye yeterli ama tek parti karşılamıyorsa eksik stok değildir: `400 Administrations.InsufficientStock` ("miktarı partilere bölüp ayrı
  kayıt girin"); onay sunulmaz.
- Süresi geçmiş parti yokken yetersiz bakiye mesajı "süresi geçmiş 0 (hariç)" demez.
- Uygulama iptali (`void`) eksik stoklu hareketi de geri alır; stok toplamı artar, "sayım gerekli" işareti sayıma kadar kalır.

- Onay yalnız bu uçta sunulur. Aşı kaydı (`POST /vaccinations` ürünle) ve muayene şablonu uygulaması onay soramaz; yetersiz stokta
  eskisi gibi `400 Administrations.InsufficientStock` döner (şablonda ürün kimliğiyle). Ürün "Uygulama kaydet" ile eksik stok onayıyla eklenir.

Hata tablosuna ek: `Administrations.StockShortageConfirmationRequired` → 409.
