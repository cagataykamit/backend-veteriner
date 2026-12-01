# Satış ortağı ve indirim kodu — API sözleşmesi (ADR-037)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `decisions/ADR-037-satis-ortagi-indirim-kodu.md`; bağlam ADR-035 (paketler, yalnız aylık fiyat). Hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** Uygulandı (kod + test), dal `feat/satis-ortagi-indirim-kodu`. **Migration var, uygulanmadı** (`AddSalesPartnerDiscountCodes`). **Yeni izin yok** (platform uçları `platform_admin` claim'iyle korunur), seed gerekmez.

---

## 0. Keşif (kod yazılmadan önce, 2026-10-22)

Mevcut abonelik/ödeme akışı koddan okundu; tasarım bu bulgulara göre en küçük hâliyle seçildi.

| Konu | Koddaki gerçek durum |
|---|---|
| Canlı kart çekimi | `IyzicoBillingCheckoutProvider` iyzico **Checkout Form** ile **tek seferlik** ödeme başlatır (`PaymentGroup.PRODUCT`, tek taksit). Kart saklanmaz, **otomatik yenileme/tekrarlayan çekim yok**. Üretim yapılandırması `DefaultCheckoutProvider = Iyzico`; geliştirme/test `Manual` (gerçek para yok). |
| Tahsilat olayı | Ödeme sonucu **imzası doğrulanan webhook** ile gelir (`ProcessBillingWebhookCommandHandler` → `PaymentSucceeded` → `SubscriptionCheckoutActivationService.TryActivateAsync(source: Webhook)`). iyzico callback yalnız yönlendirme köprüsüdür. Panel `finalize` ucu (`source: Manual`) ödemeyi sağlayıcıdan doğrulamaz; bu yüzden yalnız `Manual` (geliştirme/test) sağlayıcı oturumunu etkinleştirir, iyzico/Stripe oturumunda **409** `Billing.ManualFinalizeNotAllowed` döner (BILL-002). |
| Tahsilat tutarı | `BillingCheckoutSession` tutar **saklamıyordu**; tutar checkout başlarken hesaplanıp sağlayıcıya geçiliyordu. |
| Plan fiyatı | Kodda değil, yapılandırmada: `Billing:PlanPricesMinor` veya `Billing:Iyzico:PlanPricesTry`. Ödeme tutarına **KDV eklenmez**; yapılandırılan fiyat olduğu gibi çekilir. Değer `appsettings.json` `Billing:PlanPricesMinor`; tek okuyan kod `SubscriptionPlanPrices` (WEB-007, `SUBSCRIPTION_PLAN_CATALOG_API_CONTRACT.md`). |
| Dönem | Yalnız **aylık**: `ActivatedAtUtc` + 1 ay (`TenantSubscriptionPeriodCalculator`). Yıllık dönem kavramı yoktu (BILL-001 ile eklendi: `SUBSCRIPTION_YEARLY_BILLING_API_CONTRACT.md`). Süre dolunca abonelik salt okunura düşer; kiracı yeniden checkout ile öder (aylık manuel yenileme). |
| Deneme → ücretli | 14 gün deneme (`StartTrial`), kart yok. Deneme bitince kiracı checkout başlatır; ödeme webhook'u gelince `ActivatePaidPlan`. Deneme sırasında plan değişimi ücretsiz (Model A). |
| İade / iptal | **Yok.** Webhook ayrıştırıcı yalnız `PaymentSucceeded/PaymentFailed` üretir; iade olayı, abonelik iptal komutu ya da iade API çağrısı bulunmuyor. |
| Platform yöneticisi | `PlatformAdmin` OperationClaim'i olan kullanıcının JWT'sinde `platform_admin = True` claim'i var (login/refresh/select-clinic). Bu claim'le korunan **hiçbir uç yoktu**; `PlatformAdmin` claim'i tüm izinlere bağlı olduğundan izin tabanlı kontrol klinik yöneticisini ayırmaz. |
| Kiracılar arası okuma | `AppDbContext`'te kiracı sorgu filtresi yok; kiracı kapsamı el ile (handler) uygulanıyor. |

**Seçilen tasarım (ADR-037'den sapmalar ve kararlar):**

1. **İndirim checkout'ta uygulanır:** `StartSubscriptionCheckout` brüt tutarı (yenileme fiyatı ya da yükseltme farkı) hesapladıktan sonra kiracının kod kullanımı penceredeyse indirimi düşer; sağlayıcıya **net** tutar gider. Brüt ve indirim checkout oturumuna yazılır (`GrossAmountMinor`, `DiscountAmountMinor`).
2. **Komisyon tahsilat olayında işlenir:** checkout oturumu **webhook ile** tamamlandığında (`BillingActivationSource.Webhook`) kullanımına bir tahsilat satırı yazılır. Panel `finalize` (doğrulanmamış) ve `Manual` sağlayıcı komisyon üretmez.
3. **12 ay penceresi ilk gerçek tahsilatla başlar** (deneme süresi sayılmaz): pencere = ilk tahsilat anı + 12 ay. Aylık: fiyatlandırma anı pencere içindeyse indirim/komisyon uygulanır (aylık yenilemede bu en çok 12 tahsilat demektir; pencere içindeki plan yükseltme fark tahsilatları da indirimlidir). Yıllık: yalnız etkin (iptal edilmemiş) tahsilatı olmayan kullanımın ilk tahsilatı indirimlidir. Yıllık ödeme ürün kararıdır (kullanıcı, 2026-10-22 "B": yıllık fiyat = 10 ay fiyatı, tek tahsilat; kod indirimi yıllık indirimin üzerine kalan tutara uygulanır, komisyon tüm indirimler sonrası net üzerinden ve tek seferlik) ve BILL-001 ile uygulandı: checkout `billingPeriod` alır, oturum dönemi saklanır ve indirim/komisyon oturumun dönemiyle hesaplanır (`SUBSCRIPTION_YEARLY_BILLING_API_CONTRACT.md`).
4. **Uygunluk fiyatlandırma anına göre** (checkout oturumunun oluşma anı) belirlenir; aynı kural indirim ve komisyonda tek yerde (`DiscountRedemption`) yaşar.
5. **Net tutar = çekilen tutar** (yapılandırılan fiyat KDV hariç kabul edilir; ödemeye KDV eklenmiyor). Fiyata KDV eklenirse komisyon tabanı KDV'siz net olarak kalmalıdır (açık nokta).
6. **İade/iptal elle işaretlenir:** sağlayıcıdan iade olayı gelmediği için platform yöneticisi tahsilat satırını "İptal" yapar (gerekçe zorunlu). Komisyonu henüz ödenmemiş satır hak edişten düşer; ödenmiş satır "geri alınacak" toplamına girer.
7. **Kod girişi:** kayıtta (`owner-signup`) ya da kayıttan sonra **ilk ücretli tahsilattan önce** abonelik sayfasında. Kiracı başına tek kod (benzersiz indeks).
8. **Kendi kodunu kullanma engeli:** ortak kaydında isteğe bağlı `linkedTenantId` (ortağın kendi kiracısı) ve e-posta; kodu kullanan kiracı ortağın kiracısıysa ya da kodu giren kullanıcının e-postası ortağın e-postasıysa kod geçersiz sayılır (tek tip hata).
9. **Yetki:** platform uçları yeni izin yerine `platform_admin` claim'ine bakan `PlatformAdmin` politikasıyla korunur; klinik rolleri (yönetici dahil) **403**.

Mevcut akışta görülen riskler (ilk uygulamada düzeltilmemişti; BILL-002/003 ile düzeltildi):
- ~~Panel `finalize` ucu ödemeyi sağlayıcıdan doğrulamadan aboneliği etkinleştirir~~ — düzeltildi (BILL-002): finalize yalnız `Manual` sağlayıcı oturumunda çalışır; `ISubscriptionCheckoutActivationService.TryActivateAsync` `source: Manual` + `session.Provider != Manual` ise 409 `Billing.ManualFinalizeNotAllowed` döner, kayıt değişmez. Iyzico/Stripe yalnız imzası doğrulanan webhook ile etkinleşir.
- ~~Süresi dolmuş denemede üst plana geçişte fark oranlanıp 1 kuruşa iniyordu~~ — düzeltildi (BILL-003): `StartSubscriptionCheckoutCommandHandler` süresi dolmuş deneme/ücretli dönemde (effective ReadOnly) plan yönü ne olursa olsun hedef planın **tam fiyatını** (oran 1.0) çeker; kod indirimi bu tutara ADR-037 sırasıyla uygulanır. Oranlama yalnız etkin ücretli dönem içindeki yükseltmede kalır.

---

## 1. Kavramlar

- **Satış ortağı** (`SalesPartner`): ad, isteğe bağlı e-posta/telefon, isteğe bağlı bağlı kiracı (`linkedTenantId`), aktif/pasif.
- **İndirim kodu** (`DiscountCode`): ortağa bağlı; kod, indirim %, **paket başına komisyon %** (Temel/Profesyonel/Kurumsal, 2026-12-01, §11), geçerlilik başlangıç/bitiş (isteğe bağlı), kullanım limiti (isteğe bağlı), aktif/pasif. İndirim yüzdesi kod başına girilir; komisyon oranları varsayılanla gelir (%20/%15/%10), kod başına değiştirilebilir.
- **Kod kullanımı** (`DiscountRedemption`): kiracıya bağlı (kiracı başına bir), kod/ortak, kullanım anındaki yüzdelerin kopyası, kullanım tarihi, pencere başlangıç/bitişi ve **tahsilat satırları** (`DiscountRedemptionCollection`: checkout oturumu, dönem, paket, uygulanan komisyon %, brüt, indirim, net, komisyon, durum `Accrued`/`Cancelled`/`Paid`, ödendi tarihi ve notu, iptal tarihi ve gerekçesi).
- Tutarlar **kuruş** (`…Minor`, `long`), para birimi `TRY`.

### Kod normalizasyonu

Kırp; boşlukları at; Türkçe harfleri ASCII'ye indir (`ı/i/İ→I`, `ş→S`, `ğ→G`, `ü→U`, `ö→O`, `ç→C`); büyük harfe çevir. Geçerli biçim: `A-Z`, `0-9`, `-`; 3–32 karakter. Karşılaştırma normalize kod üzerinden (benzersiz). Örn. `" ışık 10 "` → `ISIK10`.

### Kodun geçerli sayılması (tek yer: `DiscountCode.IsRedeemable` + ortak aktifliği)

Kod aktif **ve** ortak aktif **ve** `validFromUtc ≤ şimdi` (doluysa) **ve** `şimdi < validUntilUtc` (doluysa) **ve** limit doluysa kullanım sayısı `< maxRedemptions`.

### Hesap (tek yer: `SubscriptionPricing` + `DiscountRedemption`)

- Sıra: plan fiyatı (aylık) → **yıllık indirim** (dönem yıllıksa liste 12 × aylık, çekilen 10 × aylık; "2 ay hediye") → **kod indirimi** (yüzde, kalan tutara) → net. Örn. Temel ₺999: yıllık ₺9.990; %10 kodla ₺8.991 (listeye göre ≈ %25).
- "Brüt" (`grossAmountMinor`) = kod indirimi öncesi tutar (yıllıkta yıllık indirim sonrası); yükseltme farkı gibi plan fiyatından türemeyen tutarda dönem indirimi yoktur.
- `indirim = round(brüt × indirim% / 100)` (uzaklaşarak yuvarlama), çekilen `net = max(1, brüt − indirim)`.
- `komisyon = round(net × oran / 100)`; oran, tahsilatın paketinin (checkout `TargetPlanCode`) kullanımdaki oranıdır; komisyon süresi dışında 0 (§11).
- Pencere süresi koda özeldir (`discountMonths`, varsayılan 12, 1–36; 2026-12-01, §10) ve kullanımda kopyalanır. Pencere ilk tahsilatta, tahsil edilen **ücretli dönemin başlangıcında** açılır: `windowStartsAtUtc` = dönem başı, `windowEndsAtUtc` = dönem başı + `discountMonths` ay.
- Uygunluk tahsil edilen süreye bakar (`ChargeSpan`: başlangıç, bitiş, dönem türü; tek yer `DiscountRedemption.DiscountShare`): pencere açılmamışsa tam indirim; **aylıkta** dönem başı `< windowEndsAtUtc` ise tam indirim, değilse yok; **yıllıkta ve yükseltme farkında** indirim, sürenin pencere içinde kalan payı oranında (`indirim = round(brüt × indirim% / 100 × pay)`). 12 aylık kodda ikinci yıllık dönem pencerenin tamamen dışında kaldığından "yıllıkta tek indirimli ödeme" korunur.
- Aynı checkout oturumu iki kez yazılmaz (idempotent).

---

## 2. Anonim kod doğrulama

### `POST /api/v1/public/discount-codes/validate`

- Anonim; hız sınırı `discount-code-validate` (IP başına dakikada 10; aşımda **429** `RateLimit.Exceeded`).
- Gövde: `{ "code": "ISIK10" }`.
- **Her zaman 200.** Geçersiz/süresi dolmuş/pasif/limiti dolmuş/olmayan kod ve boş gövde **aynı** yanıtı verir (numaralandırmaya karşı). Ortak adı/kimliği **dönmez**.

```json
{ "valid": true, "code": "ISIK10", "discountPercent": 10, "discountMonths": 12 }
```

```json
{ "valid": false, "code": null, "discountPercent": null, "discountMonths": null }
```

## 3. Kayıtta kod

### `POST /api/v1/public/owner-signup` (mevcut uç, yeni isteğe bağlı alan)

- Gövdeye `discountCode` (isteğe bağlı) eklendi. Doluysa sunucu yeniden doğrular; geçersizse (kendi kodu dahil) kayıt yapılmaz: **400 `DiscountCodes.Invalid`** ("Ortak kodu geçersiz.").
- Geçerliyse kiracıyla birlikte kod kullanımı yazılır. Yanıta `discount` eklendi: `{ "code": "ISIK10", "discountPercent": 10, "discountMonths": 12 }` ya da `null`.

## 4. Kiracı: abonelikte kod

### `GET /api/v1/tenants/{tenantId}/subscription-discount` — `Subscriptions.Read`

```json
{
  "applied": true, "code": "ISIK10", "discountPercent": 10, "discountMonths": 12,
  "windowStartsAtUtc": "2026-11-05T10:00:00Z", "windowEndsAtUtc": "2027-11-05T10:00:00Z",
  "canApply": false
}
```

`applied=false` iken `code/discountPercent/window…` `null`. `canApply`: kiracının kodu yok **ve** henüz ücretli tahsilatı yok (`ActivatedAtUtc` boş). Ortak adı/kimliği ve komisyon **dönmez**.

### `POST /api/v1/tenants/{tenantId}/subscription-discount` — `Subscriptions.Manage`

- Gövde `{ "code": "…" }`. JWT kiracısı route ile aynı olmalı (`Tenants.AccessDenied` 403).
- Hatalar: **400 `DiscountCodes.Invalid`** (tek tip; kendi kodu dahil), **409 `DiscountCodes.DuplicateRedemption`** (kiracının zaten kodu var), **409 `DiscountCodes.ApplyNotOpen`** (ilk ücretli tahsilat yapılmış). Salt okunur abonelikte de çalışır (ödeme öncesi kod girilebilsin).
- Başarı: GET ile aynı gövde.

### Checkout yanıtı

`POST /tenants/{tenantId}/subscription-checkout` yanıtında `proratedChargeMinor` artık **indirimli (çekilen)** tutardır; yeni `discountAmountMinor` alanı uygulanan indirimi verir (`null` = indirim yok).

## 5. Platform yöneticisi uçları

Tümü `Authorize(Policy = "Platform_Admin")`: JWT'de `platform_admin = true` gerekir; yoksa **403** (klinik yöneticisi dahil), oturum yoksa **401**. Komutlar abonelik yazma korumasından muaftır (kiracı verisi değil).

| Yöntem | Yol | Açıklama |
|---|---|---|
| GET | `/api/v1/admin/sales-partners` | Ortak listesi + ortak başına özet |
| POST | `/api/v1/admin/sales-partners` | Ortak oluştur → 201 |
| GET | `/api/v1/admin/sales-partners/{id}` | Ortak, özet, kodlar |
| PUT | `/api/v1/admin/sales-partners/{id}` | Ortak güncelle (aktif/pasif dahil) |
| POST | `/api/v1/admin/sales-partners/{id}/codes` | Kod oluştur → 201 |
| PUT | `/api/v1/admin/sales-partners/{id}/codes/{codeId}` | Kod yüzde/geçerlilik/limit düzenle |
| POST | `/api/v1/admin/sales-partners/{id}/codes/{codeId}/deactivate` | Kodu kapat |
| POST | `/api/v1/admin/sales-partners/{id}/codes/{codeId}/activate` | Kodu yeniden aç |
| GET | `/api/v1/admin/sales-partners/{id}/redemptions` | Kullanım satırları + tahsilatlar |
| POST | `/api/v1/admin/sales-partners/{id}/commissions/mark-paid` | Komisyon ödendi işaretle |
| POST | `/api/v1/admin/sales-partners/{id}/collections/{collectionId}/cancel` | Tahsilatı iade/iptal işaretle (komisyonu geri al) |
| GET | `/api/v1/admin/sales-partners/export.csv?partnerId=` | Tahsilat satırları CSV (partnerId yoksa tümü) |

### Ortak gövdesi (POST/PUT)

```json
{ "name": "Ali Veli", "email": "ali@example.com", "phone": "05551112233", "linkedTenantId": null, "isActive": true }
```

`name` 2–200 zorunlu; `email` geçerli e-posta ≤200; `phone` ≤30; `linkedTenantId` verilirse kiracı var olmalı (**404 `Tenants.NotFound`**). POST'ta `isActive` yok sayılır (aktif doğar).

### Ortak yanıtı ve özet

```json
{
  "id": "guid", "name": "Ali Veli", "email": "ali@example.com", "phone": "05551112233",
  "linkedTenantId": null, "isActive": true, "createdAtUtc": "…", "codeCount": 2,
  "summary": {
    "redemptionCount": 5, "trialCustomerCount": 3, "paidCustomerCount": 2,
    "revenueNetMinor": 398000, "commissionEarnedMinor": 79600,
    "commissionPaidMinor": 39800, "commissionPendingMinor": 39800, "commissionClawbackMinor": 0
  }
}
```

- `trialCustomerCount`: etkin tahsilatı olmayan kullanım; `paidCustomerCount`: en az bir etkin (`Accrued`/`Paid`) tahsilatı olan.
- `revenueNetMinor`: etkin tahsilatların net toplamı (program kapsamındaki ciro).
- `commissionEarnedMinor` = bekleyen + ödenen; `commissionClawbackMinor`: komisyonu ödendikten sonra iptal edilen satırların komisyonu (ortaktan geri alınacak).

Detay (`GET …/{id}`): `{ "partner": { …yukarıdaki ortak yanıtı… }, "codes": [ …kod yanıtları… ] }`.

### Kod gövdesi ve yanıtı

POST: `{ "code": "ISIK10", "discountPercent": 10, "basicCommissionPercent": 20, "proCommissionPercent": 15, "premiumCommissionPercent": 10, "validFromUtc": null, "validUntilUtc": null, "maxRedemptions": null, "freeMonths": 0, "priceLockMonths": 0, "discountMonths": 12 }`. PUT: aynı alanlar, `code` hariç (kod metni değişmez).

- `discountPercent` 0 ≤ x < 100, her komisyon oranı 0 ≤ x ≤ 100 (en çok 2 ondalık; verilmezse paketin varsayılanı, §11); `validUntilUtc > validFromUtc`; `maxRedemptions ≥ 1`; `discountMonths` 1–36 (verilmezse 12).
- Kod biçimi geçersizse **400 `DiscountCodes.Validation`**, aynı normalize kod varsa **409 `DiscountCodes.DuplicateCode`**. Var olan kullanımlar kullanım anındaki yüzdeleri korur.

```json
{
  "id": "guid", "salesPartnerId": "guid", "code": "ISIK10", "discountPercent": 10,
  "basicCommissionPercent": 20, "proCommissionPercent": 15, "premiumCommissionPercent": 10,
  "validFromUtc": null, "validUntilUtc": null, "maxRedemptions": null, "redemptionCount": 3,
  "isActive": true, "createdAtUtc": "…", "deactivatedAtUtc": null,
  "freeMonths": 0, "priceLockMonths": 0, "discountMonths": 12
}
```

### Kullanım satırları

```json
[
  {
    "redemptionId": "guid", "tenantId": "guid", "tenantName": "Pati Klinik", "code": "ISIK10",
    "discountPercent": 10, "basicCommissionPercent": 20, "proCommissionPercent": 15, "premiumCommissionPercent": 10,
    "redeemedAtUtc": "…",
    "windowStartsAtUtc": "…", "windowEndsAtUtc": "…", "customerStatus": "Paid",
    "collections": [
      {
        "id": "guid", "checkoutSessionId": "guid", "billingPeriod": "Monthly", "planCode": "Basic", "commissionPercent": 20,
        "collectedAtUtc": "…",
        "grossAmountMinor": 99900, "discountAmountMinor": 9990, "netAmountMinor": 89910, "commissionAmountMinor": 17982,
        "status": "Accrued", "paidAtUtc": null, "paidNote": null, "cancelledAtUtc": null, "cancelReason": null
      }
    ]
  }
]
```

`customerStatus`: `Trial` | `Paid` (özetle aynı tanım). Enum alanları metin döner. `planCode`: `Basic` | `Pro` | `Premium` (tahsilatın paketi); `commissionPercent`: bu tahsilata uygulanan oran (komisyon süresi dışında 0).

### Komisyon ödendi işaretleme

`POST …/{id}/commissions/mark-paid` gövde `{ "collectionIds": ["guid"], "paidAtUtc": "2026-11-30T00:00:00Z", "note": "Havale 30.11" }`.
- Tüm satırlar bu ortağın ve `Accrued` olmalı; aksi hâlde hiçbiri değişmez: **404 `DiscountRedemptions.CollectionNotFound`** ya da **409 `DiscountRedemptions.CommissionNotAccrued`** (zaten ödenmiş/iptal). `note` ≤500. Yanıt: `{ "updatedCount": 1 }`.

### Tahsilat iptali (iade)

`POST …/{id}/collections/{collectionId}/cancel` gövde `{ "reason": "iyzico iadesi" }` (zorunlu, ≤500). Zaten iptal ise **409 `DiscountRedemptions.CollectionAlreadyCancelled`**. Yanıt: güncel tahsilat satırı.

### CSV

UTF-8 BOM, `;` ayırıcı, tarih Europe/Istanbul `dd.MM.yyyy`, tutar `0,00` TL; formül enjeksiyonuna karşı hücre koruması. Sütunlar: `Ortak;Kod;Klinik;Tahsilat tarihi;Dönem;Paket;Brüt (TL);İndirim (TL);Net (TL);Komisyon oranı (%);Komisyon (TL);Durum;Ödendi tarihi;Not` (`Paket`: Temel/Profesyonel/Kurumsal; oran `0,00`). Dosya adı `vetinity-satis-ortagi-komisyon.csv`.

## 6. Denetim kaydı

`IAuditableRequest` ile: `SalesPartner.Create`, `SalesPartner.Update`, `DiscountCode.Create`, `DiscountCode.Update`, `DiscountCode.Deactivate`, `DiscountCode.Activate`, `DiscountCommission.MarkPaid`, `DiscountCollection.Cancel`, `DiscountCode.ApplyToSubscription`. Kayıtta kod kullanımı `owner-signup` akışının parçasıdır (ayrı audit yok).

## 7. Kalıcılık

Tablolar: `SalesPartners`, `DiscountCodes` (benzersiz `NormalizedCode`), `DiscountRedemptions` (benzersiz `TenantId`), `DiscountRedemptionCollections` (benzersiz `CheckoutSessionId`); `BillingCheckoutSessions`'a `GrossAmountMinor`, `DiscountAmountMinor` (boş olabilir). Migration `AddSalesPartnerDiscountCodes` **uygulanmadı**.

## 8. Açık noktalar

- Sağlayıcıdan iade/iptal olayı yok; iade elle işaretlenir.
- Yıllık ödeme (ürün kararı var) faturalandırmada yok: dönem (1 yıl), yıllık fiyat (10 × aylık, `SubscriptionPricing` hazır), checkout'ta dönem seçimi ve `ActivatePaidPlan`'da yıllık pencere ayrı iş; checkout dönemi `Yearly` geçince indirim/komisyon kuralı hazır.
- KDV ödeme tutarına eklenirse komisyon tabanı KDV'siz kalmalı.
- Ortağın kendi satışını görmesi sonraki sürüm (ADR-037 madde 7).

## 9. Kurucu klinik (2026-11-30, dal `feature/kurucu-klinik`)

Kaynak: ürün deposu ADR-035 ve ADR-037 2026-11-30 ekleri (kullanıcı kararı: ilk 10 klinik, 14 günlük denemeye ek 3 ay ücretsiz, 2 yıl fiyat kilidi). Migration `AddFounderClinicOffer` (yalnız sütun ekler; yalnız yerel DB'ye uygulandı). Yeni izin ve yeni uç yok.

**Kod koşulları.** `DiscountCode` iki koşul kazandı (varsayılan 0, eski kodlar etkilenmez): `freeMonths` (0–12, denemeye ek ödemesiz ay) ve `priceLockMonths` (0–60, kullanım anındaki paket fiyatlarının sabit kalacağı ay). Kod kullanımı (`DiscountRedemption`) ikisini yüzdeler gibi kullanım anında kopyalar. "İlk 10 klinik" mevcut `maxRedemptions` (kullanım limiti) ile uygulanır; limit dolunca kod tek tip `DiscountCodes.Invalid` döner. İlk tanım (`priceLockMonths = 24`, indirim %0) 2026-12-01'de §10 ile değişti: kurucu kodda fiyat kilidi yok, 24 ay %20 indirim var. Fiyat kilidi genel özellik olarak kalır.

| Alan | Nerede |
|---|---|
| `freeMonths`, `priceLockMonths` | §5 kod gövdesi (`POST/PUT …/codes`, isteğe bağlı) ve kod yanıtı; §2 doğrulama yanıtı (`null` geçersizde); §3 kayıt yanıtı `discount`; §4 `subscription-discount` |

**Aboneliğe işlenmesi (tek yer: `DiscountCodeRedemptionService.ApplySubscriptionBenefits`).** Kayıtta (§3) ya da ilk ödemeden önce panelde (§4) kod kullanılırken:

1. `freeMonths > 0` ve abonelik hiç etkinleşmemişse (`Trialing`): `TenantSubscription.GrantComplimentaryMonths`. Abonelik **`Active`** olur (deneme kısıtları uygulanmaz, `TRIAL_LIMITS_API_CONTRACT.md`), `activatedAtUtc` = kullanım anı, `complimentaryUntilUtc` = deneme bitişi (geçmişse kullanım anı) + `freeMonths` ay. Bu dönemin bitişi `PaidPeriodEndUtc`'dir; dönem bitince ilk ödeme normal checkout'la yapılır, yeni dönem ödemeyle başlar.
2. `priceLockMonths > 0`: `TenantSubscription.LockPrices`. Kullanım anındaki tüm paketlerin aylık katalog fiyatı (`SubscriptionPlanPrices.MonthlyCatalog`) `lockedMonthlyPrices` olarak, bitiş `priceLockUntilUtc` = kullanım anı + `priceLockMonths` ay yazılır.

**Fiyat (tek yer: `SubscriptionPlanPrices.TryGetMonthlyPriceMinor(options, subscription, plan, now)`).** Kilit geçerliyse aylık fiyat `min(katalog, kilitli)`; kilitte olmayan paket katalog fiyatıyla. Checkout (yenileme, yükseltme farkı, aylıktan yıllığa) ve `subscription-summary` `availablePlans[]` bu kuraldan okur. Yıllık = aylık (kilitli) × `YearlyBilledMonths`. Kod indirimi kilitli fiyatın üzerine uygulanır.

**Kesinti (tek yer: `TenantSubscription.HasLapsed`).** Kilit, abonelik kesilince kalıcı düşer: iptal ya da erişimin bitişinden (deneme sonu / etkin dönem sonu, ücretsiz dönem dahil) **7 gün** (`ContinuityGraceDays`) geçip yenilenmemesi. Otomatik yenileme olmadığı ve aynı paket dönem bitmeden yenilenemediği için bu pay gerekir (çalışma varsayımı). Pay geçtikten sonraki ödemede `ActivatePaidPlan` kilidi siler.

**Ücretsiz dönemde checkout (2026-11-29 kullanıcı kararı: "Ücretsiz dönemde isterse ödeme yapsın insanlar").** Ödeme alınmamışken üst pakete geçiş ödemesizdir (denemedeki yol, `trialPlanChangeApplied = true`); alt pakete geçiş dönem sonuna planlanır. **Mevcut paket için** aylık ya da yıllık ödeme başlatılabilir: tam dönem fiyatı (kilitli) çekilir ve ödenen dönem **ücretsiz dönemin bittiği gün başlar**; kalan ücretsiz günler kaybolmaz (1. ayda yıllık ödeyen klinik ücretsiz sürenin üstüne 12 ay alır). Kural tek yerde: `TenantSubscription.ActivatePaidPlan` ücretsiz dönemdeki her ödemede dönem başlangıcını ücretsiz dönemin sonuna koyar (`HasPaidAfterComplimentary`). Ödemeden sonra ücretsiz günler sürer; yükseltme ödemelidir ve başlamamış dönem için farkın tamamı çekilir; aynı paket `Subscriptions.SamePlanAlreadyActive`. Fiyat kilidi değişmez (kayıt gününden).

**`subscription-summary` (BACKEND-CONTRACT-STANDARD §20) yeni alanlar.** `complimentaryUntilUtc` (ücretsiz dönem sürüyorsa bitişi, yoksa `null`), `priceLockedUntilUtc` (kilit geçerliyse bitişi, yoksa ya da düştüyse `null`), `paidPeriodStartsAtUtc` (ücretsiz dönemde ödeme alındıysa ödenen dönemin başlangıcı = `complimentaryUntilUtc`, yoksa `null`). Ücretsiz dönemde `status = Active`; ödeme yoksa `currentPeriodEndUtc` = `complimentaryUntilUtc`, ödeme varsa `currentPeriodStartUtc`/`currentPeriodEndUtc` ödenen dönemdir.

**Canlıda tanımlama.** §10'daki güncel tanıma bakın.

**Testler.** Domain: `FounderClinicOfferTests` (kod koşulları ve aralık, limit, ücretsiz dönemin `Active` ve süresi, deneme bittikten sonra kullanım, ücretsiz dönemde ödemesiz paket değişimi, ilk ödemede yeni dönem, kilitli fiyat ve 24 ay sonu, pay içinde yenilemede kilidin sürmesi, kesintide düşmesi). Application: `PublicOwnerSignupCommandHandlerTests` (kurucu kodla kayıt), `ApplySubscriptionDiscountCodeCommandHandlerTests` (panelde kod), `StartSubscriptionCheckoutCommandHandlerTests` (ücretsiz dönemde ödemesiz yükseltme, ücretsiz dönemde aylık ve yıllık ödeme, ödeme sonrası yükseltme farkı, kilitli fiyatla yenileme, kesintide katalog fiyatı, katalog düşerse düşük fiyat), `GetTenantSubscriptionSummaryQueryHandlerTests` (özet alanları ve kilitli fiyatlar). Entegrasyon: `SalesPartnerIntegrationTests.Founder_Code_Should_Start_Free_Period_With_24_Month_Discount_And_Stop_At_Limit` (§10 ile güncellendi).

## 10. İndirim süresi koda özel; kurucu klinik 24 ay %20 (2026-12-01, dal `feature/kurucu-indirim-24-ay`)

Kaynak: ürün deposu ADR-037 ve ADR-035 2026-12-01 ekleri (kullanıcı kararı: kurucu klinikte fiyat kilidi yok; ilk ödemeden itibaren 24 ay liste fiyatından %20 indirim; zam olursa onların fiyatı da artar, hep %20 altında öderler). Migration `AddDiscountCodeDurationMonths` (`DiscountCodes.DiscountMonths` ve `DiscountRedemptions.DiscountMonths`, int, varsayılan 12; eski kod ve kullanımlar 12 ayla aynı davranır). Yeni izin ve yeni uç yok.

| Alan | Nerede |
|---|---|
| `discountMonths` | §5 kod gövdesi (`POST/PUT …/codes`, isteğe bağlı, 1–36, varsayılan 12) ve kod yanıtı; §2 doğrulama yanıtı; §3 kayıt yanıtı `discount`; §4 `subscription-discount` (önceden sabit 12 dönüyordu, artık koddan) |
| `availablePlans[].discountedMonthlyPriceMinor`, `discountedYearlyPriceMinor` | `subscription-summary` (BACKEND-CONTRACT-STANDARD §20): kiracının kodu bir sonraki ödemeye indirim uygulayacaksa indirimli tutar, yoksa `null` |

**Pencere ve yıllık ödeme** (§1 "Hesap"): pencere ilk tahsilatın ücretli dönem başlangıcında açılır; ücretsiz dönemde ödeyen klinikte bu ücretsiz dönemin sonudur, böylece 24 ay ilk ücretli günden sayılır. Aylıkta dönem başı pencere içindeyse tam indirim; yıllık ödeme ve yükseltme farkı pencere içinde kalan süre oranında indirimlidir. Kurucu kodla iki yıllık ödemenin ikisi de tam indirimli, üçüncüsü indirimsizdir. Pencere bitişini aşan yıllık ödemede (ör. 12 aylık kodla birkaç aylıktan sonra yıllığa geçiş) indirim kısmidir; önceki kuralda bu ödeme indirimsizdi (bilinçli küçük değişiklik, ADR-037 eki). Komisyon aynı pencereyle ve indirimli net üzerinden hesaplanır (kurucu kodda komisyon 0).

**İndirimli tutarın hesabı (tek yer: `SubscriptionPricing.ForAmount`).** `subscription-summary` bir sonraki ödenecek dönemin başlangıcını alır (ücretsiz dönemde ve ödeme yoksa ücretsiz dönemin sonu; etkin dönem sürüyorsa dönem sonu; yoksa şimdi) ve paketin aylık/yıllık tutarına aynı kuralı uygular. Liste fiyatı zamlanırsa indirimli tutar yeni liste fiyatından hesaplanır.

**Canlıda tanımlama.** Önce migration `AddDiscountCodeDurationMonths` canlı veritabanına uygulanmalı. Yönetici ekranı (Platform → Satış ortakları) → ortak "Vetinity" → Yeni kod: indirim %20, komisyon %0, kullanım limiti 10, Ücretsiz ay 3, Fiyat kilidi 0, İndirim süresi 24. Kod adı henüz seçilmedi (ürün kararı). Komut ya da seed gerekmez.

**Testler.** Domain: `DiscountDurationTests` (varsayılan ve aralık, kopyalama, 24 aylık aylık indirim, iki yıllık indirimli + üçüncüsü indirimsiz, 12 aylık kodda tek yıllık, pencereyi aşan yıllıkta kısmi indirim, ücretsiz dönemde ödemede pencerenin dönem başında açılması, yükseltme farkı payı), `DiscountRedemptionTests`. Application: `StartSubscriptionCheckoutCommandHandlerTests` (ücretsiz dönemde kurucu indirimi aylık/yıllık, zamlı liste fiyatına %20), `GetTenantSubscriptionSummaryQueryHandlerTests` (indirimli tutarlar, kodsuz `null`), `SalesPartnerSummaryDtoTests`. Entegrasyon: `SalesPartnerIntegrationTests.Founder_Code_Should_Start_Free_Period_With_24_Month_Discount_And_Stop_At_Limit`.

## 11. Komisyon paket başına (2026-12-01, dal `feature/komisyon-paket-bazli`)

Kaynak: ürün deposu ADR-037 2026-12-01 (ikinci) eki. Kullanıcı kararı: komisyon pakete göre, Temel %20, Profesyonel %15, Kurumsal %10. Migration `AddPlanCommissionRates`. Yeni izin ve yeni uç yok. Klinik tarafında hiçbir yanıt değişmez (komisyon kliniğe dönmez).

| Alan | Nerede |
|---|---|
| `basicCommissionPercent`, `proCommissionPercent`, `premiumCommissionPercent` | §5 kod gövdesi (`POST/PUT …/codes`, isteğe bağlı; verilmezse 20 / 15 / 10) ve kod yanıtı; §5 kullanım satırı (kullanım anındaki kopya). Tek `commissionPercent` alanı **kaldırıldı**. |
| `collections[].planCode`, `collections[].commissionPercent` | §5 kullanım satırının tahsilatları: tahsilatın paketi ve uygulanan oran |
| CSV `Paket`, `Komisyon oranı (%)` | §5 CSV |

**Kural (tek yer: `DiscountRedemption.RecordCollection` + `PlanCommissionRates`).**

- Oranlar kodda tutulur ve kullanım anında kullanıma kopyalanır (indirim yüzdesi gibi). Kodu sonradan değiştirmek var olan kullanımları etkilemez.
- Her tahsilat **kendi paketinin** oranıyla hesaplanır. Paket, checkout oturumunun `TargetPlanCode`'udur: yenilemede mevcut paket, yükseltme farkında yeni paket. Paket değişirse sonraki tahsilatlar yeni paketin oranını alır.
- Taban değişmedi: kliniğin gerçekten ödediği net tutar (indirim sonrası, KDV hariç). Ücretsiz ayda tahsilat, dolayısıyla komisyon yoktur. İade/iptal edilen tahsilatın komisyonu düşer.
- **Komisyon süresi 12 aydır ve indirim süresinden bağımsızdır** (`DiscountRedemption.CommissionMonths`). Pencere ilk tahsilatın ücretli dönem başlangıcında açılır (§1). Ücretli dönem başlangıcı bu tarihten itibaren 12 ay içinde olan tahsilat komisyon alır. **Yıllık ödemede tutarın tamamına** aynı oran uygulanır (oranlama yok).
- Önceden komisyon, koda özel indirim süresini izliyordu. Şimdi:
  - 12 aydan uzun indirimli kodda (ör. kurucu kodu, 24 ay) komisyon 12 ayda biter.
  - 12 aydan kısa indirimli kodda komisyon indirim bitince de 12 aya kadar sürer; bu tahsilatlar indirimsiz yazılır.
- Tahsilat satırı, komisyon ya da indirim süresinden biri geçerliyse yazılır; ikisi de bittiyse yazılmaz.
- Ödeme ay sonunda, tahsil edilmiş (iptal edilmemiş) tutarlar üzerinden yapılır. Ödeme sistem dışıdır; mevcut "ödendi işaretle" akışı kullanılır. Gerçek ödeme işletme açılınca başlar; sistem şimdiden hesaplar ve tutar.

**Göç.** `DiscountCodes` ve `DiscountRedemptions`'ta `CommissionPercent` → `BasicCommissionPercent` olarak yeniden adlandırılır. `ProCommissionPercent` ve `PremiumCommissionPercent` aynı değerle doldurulur; eski tek oran üç pakete aynen taşınır. `DiscountRedemptionCollections`'a `PlanCode` (int) ve `CommissionPercent` (decimal 5,2) eklenir; var olan satırlar checkout oturumunun `TargetPlanCode`'u ve kullanımın eski oranıyla doldurulur. Geri dönüşte Temel oranı tek orana döner.

**Testler.**
- Domain: `PlanCommissionTests` şunları kapsar: varsayılan oranlar ve paket seçimi, aralık, koddaki değişikliğin var olan kullanıma geçmemesi, her tahsilatın kendi paketinin oranı, 24 aylık kodda 12 ayda biten komisyon, kısa indirimli kodda 12 aya kadar süren komisyon, 12 ay içinde başlayan yıllıkta tam tutar, ikinci yıllıkta komisyon olmaması. `DiscountRedemptionTests` kullanımda oranların kopyalanmasını doğrular.
- Application: `SalesPartnerDiscountBillingTests` (tahsilatın paketi checkout hedef paketi: yenileme, yükseltme farkı), `ExportSalesPartnerCollectionsQueryHandlerTests` (paket ve oran sütunları).
- Entegrasyon: `SalesPartnerIntegrationTests`.
