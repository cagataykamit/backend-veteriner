# e-belge (e-SMM / e-Arşiv / e-Fatura) API sözleşmesi (ADR-036 Dilim 3–4)

Backend tek doğruluk kaynağıdır. Kaynak karar: ADR-036 (vetinity-product, kabul edildi) — Dilim 3 (e-belge çekirdeği), Dilim 4 (kes / iptal / PDF), AK-1 (a) klinik kendi entegratör hesabını bağlar, AK-3 (c), AK-4 v1, AK-6. İlk sağlayıcı **Paraşüt** (AK-2, 2026-11-11). Uçlar `api/v1` altında (OAuth dönüşü hariç, §3.3); hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** Sözleşme + uygulama (dal `feat/e-belge-d3-d4-parasut`). Migration `AddEDocuments` (20261110234342) yalnız yerel geliştirme veritabanında uygulandı; paylaşılan/üretim veritabanına uygulanmadı.
> **Kullanıcı kararları (2026-11-11):** ödeme ekranında "e-Belge kes", belgesiz ücret hatırlatması (menü rozeti, gün sonu bildirimi) ve tam otomatik kesme (AK-4 d, v2'den v1'e) bu işe girdi (§4.8–§4.10, §6). e-belge ekranları ve uçları sağlayıcıdan bağımsızdır; sağlayıcıya özgü her şey sağlayıcı uygulamasında kalır.
> **Kapsam dışı:** iade belgesi, gelen e-Fatura, webhook (v2); raporlar ve canlı ortam geçişi (Dilim 5).

---

## 1) Kavramlar ve kurallar (tek yer)

| Kural | Yer |
|---|---|
| Belge türü: klinik mükellef türü × satır türü × alıcı e-Fatura mükellefi mi → `ESmm` / `EArchive` / `EInvoice` | `Domain/EDocuments/EDocumentTypeRule` |
| İptal süresi (gün), bilinmeyen alıcı kimliği, stopajın yalnız kurumsal alıcıya uygulanması, belge başına en çok ücret | `Domain/EDocuments/EDocumentRules` (mevzuat **DOĞRULANMADI**, değer tek yerde) |
| Ücret tutarları **KDV dahildir** (müşterinin ödediği tutar); belgeye KDV hariç birim fiyat gönderilir | `Domain/EDocuments/EDocumentAmounts` |
| Durum makinesi | `Domain/EDocuments/EDocument` |
| Bir ücret yalnız bir geçerli belgeye bağlı | `Charge.EDocumentId` (tek sütun) + `Charge` eşzamanlılık belirteci |

### 1.1 Belge türü kuralı

| Klinik mükellef türü (`ClinicTaxpayerSettings.taxpayerType`) | Hizmet satırı | Ürün satırı |
|---|---|---|
| `SelfEmployed` (serbest meslek) | e-SMM | e-SMM |
| `Company` (şirket) | fatura | fatura |
| `Both` (karma) | e-SMM | fatura |
| null | — kesme `EDocuments.TaxpayerTypeMissing` (400); önizleme reddetmez, `clinicSetupIssues` listeler (§4.1). Kliniğin VKN / TCKN'si de kesme koşuludur (`TaxpayerIdentityMissing`). | |

"Fatura" = alıcı e-Fatura mükellefiyse **e-Fatura**, değilse **e-Arşiv**. Mükellef sorgusu yalnız kurumsal alıcıda (`Client.personType = Corporate` ve `taxNumber` dolu) sağlayıcıdan yapılır; bireysel/bilinmeyen alıcı e-Arşiv'dir. Satış (`Sale`) satırları her zaman ürün satırıdır (satışın ücreti hangi satır türüyle yazılmış olursa olsun).

Bir belge tek türdür. Seçilen ücretler iki türe ayrılıyorsa önizleme gruplar (§4.1), kesme isteği tek grup ister (`EDocuments.MixedDocumentTypes`, 400).

### 1.2 Alıcı

Alıcı müşterinin fatura kimliğinden (`INVOICING_IDENTITY_API_CONTRACT.md` §2) belge anında kopyalanır (belgede saklanır, sonradan müşteri değişse de belge değişmez):

- Kurumsal: `legalName` (yoksa `fullName`), `taxNumber` **zorunlu**, `taxOffice` önerilir. Vergi numarası yoksa `EDocuments.BuyerIdentityMissing` (400, `extensions.missingFields`).
- Bireysel veya kişi türü boş: ad soyad; TCKN yoksa **bilinmeyen alıcı** kimliği `11111111111` kullanılır (DOĞRULANMADI, `EDocumentRules.UnknownBuyerNationalId`). Ad verilmişse **ad ve soyad birlikte** olmalı (en az iki sözcük); değilse `EDocuments.BuyerIdentityMissing`, `missingFields: ["fullName"]` (önizlemede `missingBuyerFields`). Nilvera test ortamı tek sözcüklü kişi adını reddetti (2026-11-12); belge alıcıyı kopyaladığı için kesmeden önce yakalanır.
- Peşin müşteri (ADR-016): bilinmeyen alıcı.
- Adres: `billingProvince`, `billingDistrict`, `billingAddressLine` (boşsa klinik adresi değil, boş gönderilir).

### 1.3 Tutar

Ücret tutarı KDV dahildir. Satır KDV oranı `Charge.vatRate ?? ClinicTaxpayerSettings.defaultVatRate` (kayıt yoksa %20). Stopaj yalnız e-SMM'de ve alıcı kurumsalsa `ClinicTaxpayerSettings.withholdingRate` ile uygulanır (DOĞRULANMADI). KDV hariç satır tutarı `brüt / (1 + kdv − stopaj)`, 2 ondalığa yuvarlanır; birim fiyat bu tutarın miktara bölümüdür (en çok 6 ondalık). Sağlayıcının yuvarlaması nedeniyle belge toplamı ücret toplamından en çok birkaç kuruş farklı olabilir; belge toplamı sağlayıcıdan okunup `providerTotal` alanında döner. Bu fark kimi tutarda matematiksel olarak kaçınılmazdır: 3 × 33,33 = 99,99 TL (%20 KDV dahil) için KDV hariç 83,33 → belge 100,00; 83,32 → 99,98; 99,99 veren iki ondalıklı tutar yoktur (Nilvera test ortamında görüldü, belge 100,00). Bilinçli karar: en yakına yuvarlanır, fark `providerTotal` ile gösterilir; belge düzeltmesi yapılmaz.

---

## 2) Durum makinesi

```
Draft → Sending → Issued
            ↘ Failed → (retry) → Sending
            ↘ Failed → (discard) → Discarded
Issued → CancelRequested → Cancelled
                         ↘ CancelRejected → (cancel tekrar) → CancelRequested
Issued (ticari e-Fatura, alıcı yanıtı bekleniyor) → RejectedByBuyer   (yalnız alıcı reddederse)
```

| Durum | Anlamı | Ücretler bağlı mı |
|---|---|---|
| `Draft` | Kayıt yazıldı, gönderim başlamadı (yalnız istek içinde görülür) | Evet |
| `Sending` | Sağlayıcıya gönderildi, sonuç bekleniyor (asenkron iş veya geçici hata sonrası yeniden deneme) | Evet |
| `Issued` | Kesildi; belge no / ETTN var | Evet |
| `Failed` | Kalıcı hata (veri, yetki, kontör…); kullanıcı düzeltip yeniden dener veya vazgeçer | Evet |
| `Discarded` | Hatalı belgeden vazgeçildi; sağlayıcıda taslak fatura varsa iptal edilir | **Hayır** (ücretler serbest) |
| `CancelRequested` | İptal sağlayıcıya iletiliyor | Evet |
| `Cancelled` | İptal edildi | **Hayır** |
| `CancelRejected` | Sağlayıcı iptali reddetti; belge kesilmiş kalır | Evet |
| `RejectedByBuyer` | Ticari e-Fatura alıcı tarafından reddedildi; belge geçersiz, düzeltilip yeni belge kesilir | **Hayır** (ücretler serbest) |

**Ticari e-Fatura alıcı yanıtı:** e-Fatura ticari senaryoyla (`TICARIFATURA`, Nilvera) kesilince belge `Issued` olur ve `buyerAnswerDueUtc` (kesim + `EDocumentRules.BuyerAnswerWindowDays` = 8 gün; kaynaklar 7 / 8 diyor, DOĞRULANMADI) dolar; arka plan işi alıcı yanıtını saatte bir sorar. Kabul (ya da süre + 1 gün dolunca yanıt yok) → `buyerAnswerDueUtc` boşalır, belge kesilmiş kalır. Red → `RejectedByBuyer`, `buyerRejectedAtUtc`, `buyerRejectionReason` (alıcının notu), ücretler serbest kalır ve yeniden belgelenebilir, `EDocuments.Issue` iznine bildirim (§4.11). Temel senaryo, e-Arşiv ve e-SMM'de yanıt beklenmez.

- Kesilmiş belge değiştirilmez; düzeltme = iptal + yeni belge (iptal süresi içinde).
- Belgeye bağlı ücret **düzeltilemez ve iptal edilemez** (`Charges.EDocumentAttached`, 409): önce belge iptal edilir (ADR-036 "belge iptali önerilir").
- Geçici hata (ağ, 429, 5xx) belgeyi `Sending`'de tutar; arka plan işi artan aralıkla en çok `EDocuments:Processor:MaxAttempts` kez dener, sonra `Failed`.

---

## 3) Sağlayıcı bağlantısı (klinik başına)

Klinik başına tek bağlantı (Tenant + Clinic benzersiz). Kimlik bilgileri (OAuth erişim/yenileme belirteçleri ya da API anahtarı) **ASP.NET Data Protection ile şifreli** saklanır, hiçbir yanıtta dönmez, günlüğe yazılmaz. İzin: okuma `Clinics.Read`, yazma `Clinics.Update` (Admin, Owner, ClinicAdmin). Atanmamış klinik `Clinics.AccessDenied` (403).

### 3.1 `GET /clinics/{clinicId}/e-document-connection`

```json
{
  "clinicId": "…",
  "provider": "parasut",
  "providerName": "Paraşüt",
  "environment": "Test",
  "status": "Connected",
  "accountId": "123456",
  "accountName": "Örnek Klinik",
  "connectedAtUtc": "2026-11-11T10:00:00Z",
  "lastVerifiedAtUtc": "2026-11-11T10:00:05Z",
  "lastVerificationOk": true,
  "lastVerificationMessage": "Bağlantı çalışıyor.",
  "accountChoices": null,
  "availableProviders": [ { "provider": "parasut", "providerName": "Paraşüt", "configured": true, "connectionMethod": "OAuth" } ]
}
```

- `status`: `NotConnected` (kayıt yok veya koparıldı) | `Connected` | `AccountSelectionRequired` (hesapta birden çok firma var, §3.4) | `ReauthorizationRequired` (yenileme belirteci geçersiz; yeniden bağlanmalı).
- `environment`: `Test` | `Live` — sunucu ayarından (`EDocuments:Parasut:Environment`); belgeye de yazılır. Test ortamında kesilen belge gerçek değildir.
- `accountChoices`: yalnız `AccountSelectionRequired` iken `[{ "accountId", "accountName", "taxNumber" }]`.
- `connectionMethod`: `OAuth` (sağlayıcının ekranında onay, §3.2; Paraşüt) | `Credentials` (klinik sağlayıcı portalında ürettiği API anahtarını girer, §3.8; Nilvera). Panel sağlayıcı listesini ve kartı buna göre çizer; belge akışlarında sağlayıcı adı geçmez.
- `configured: false` = sunucuda sağlayıcı ayarı eksik (Paraşüt: uygulama kimliği; Nilvera: taban adres); bağlanma `EDocuments.ProviderNotConfigured` (503) döner.
- `environment` sağlayıcının sunucu ayarından gelir (`EDocuments:{Sağlayıcı}:Environment`).

### 3.2 `POST /clinics/{clinicId}/e-document-connection/authorize`

Gövde `{ "provider": "parasut" }`. Yanıt `{ "authorizationUrl": "https://id-staging.parasut.com/…" }`. Panel tarayıcıyı bu adrese yönlendirir. Adres OAuth 2.0 yetki kodu + PKCE (S256) içerir; `state` sunucunun Data Protection ile şifrelediği, 15 dakika geçerli değerdir (kiracı, klinik, kullanıcı, PKCE doğrulayıcı). Sunucu tarafında bekleyen kayıt tutulmaz.

### 3.3 `GET /api/e-documents/parasut/callback` (sürümsüz, anonim)

Paraşüt'e kayıtlı kalıcı yönlendirme adresi; **`api/v1` altında değildir**: `https://localhost:7173/api/e-documents/parasut/callback` (yerel), `https://api.vetinity.com/api/e-documents/parasut/callback` (canlı). Sorgu `code`, `state` (veya `error`). İşlem: `state` çözülür ve süresi denetlenir → kod belirteçle değiştirilir → `GET /me?include=companies` → tek firma varsa (veya klinik VKN'si tek firmayla eşleşiyorsa) bağlanır, değilse `AccountSelectionRequired` → bağlantı sınanır. Sonunda tarayıcı panele döner:

`{App:FrontendBaseUrl}/panel/settings/e-documents?eDocumentConnection={connected|select-account|error}&clinicId={klinik}&reason={kod}`

(Panelde tek "e-Belge" ayar sayfası; `clinicId` state çözülemezse yoktur.)

`reason` yalnız hata kodudur (ör. `denied`, `expired`, `exchange-failed`); belirteç veya kişisel veri taşımaz. Denetim kaydı: `Clinic.EDocumentConnection.Connect`.

### 3.4 `PUT /clinics/{clinicId}/e-document-connection/account`

Gövde `{ "accountId": "123456" }`; yalnız `AccountSelectionRequired` iken. Seçilen firma bağlanır ve sınanır. Yanıt §3.1.

### 3.5 `POST /clinics/{clinicId}/e-document-connection/verify`

Bağlantıyı sınar (belirteç yenilenir, firma erişilebilir mi, e-belge kullanımı açık mı). Yanıt §3.1 (`lastVerification*` güncel). Bağlantı yoksa `EDocuments.NotConnected` (409).

### 3.6 `DELETE /clinics/{clinicId}/e-document-connection`

Bağlantıyı koparır: şifreli kimlik bilgisi silinir, durum `NotConnected`. Kesilmiş belgeler kalır (PDF/iptal için yeniden bağlanmak gerekir). 204. Denetim: `Clinic.EDocumentConnection.Disconnect`.

### 3.8 `POST /clinics/{clinicId}/e-document-connection/credentials`

API anahtarıyla bağlanan sağlayıcı (`connectionMethod: "Credentials"`). Gövde `{ "provider": "nilvera", "apiKey": "…" }`. Anahtar baştan/sondan kırpılır, en çok 500 karakter. Sunucu anahtarla sağlayıcıya bağlanır ve anahtarın ait olduğu hesabı bulur (Nilvera: `GET /general/Company`; `accountId` = firmanın VKN/TCKN'si, `accountName` = unvanı), anahtarı şifreleyip saklar, bağlantıyı sınar. Yanıt §3.1; anahtar hiçbir yanıtta dönmez, günlüğe yazılmaz, denetim kaydında maskelenir (`ApiKey` alanı). Denetim: `Clinic.EDocumentConnection.Connect`.

- Mevcut bağlantı (başka sağlayıcıyla olsa da) bu anahtarla değiştirilir. Anahtarı değiştirmek için aynı uç yeniden çağrılır.
- Hatalar: anahtar boş / çok uzun, sağlayıcı anahtarla bağlanmıyor (OAuth sağlayıcısı) veya bilinmiyor → `EDocuments.Validation` (400). Sağlayıcı anahtarı reddetti (401) → `EDocuments.Validation` (400, "API anahtarı geçersiz…"); **mevcut bağlantı değişmez**. Sağlayıcı geçici hata → `EDocuments.ProviderUnavailable` (503). Eşzamanlı yazım → `EDocuments.ConcurrencyConflict` (409).
- Bağlıyken anahtar sağlayıcıda geri alınırsa sonraki çağrı 401 alır ve bağlantı `ReauthorizationRequired` olur (§3.1); klinik yeni anahtar girer.

---

### 3.7 Klinik e-Belge ayarı — `GET` / `PUT /clinics/{clinicId}/e-document-settings`

Okuma `Clinics.Read`, yazma `Clinics.Update`. Bağlantıdan ayrıdır (koparılınca ayar kalır). Kayıt yoksa varsayılan döner.

```json
{
  "clinicId": "…",
  "autoIssueMode": "Off",
  "endOfDayTime": "23:00",
  "issueOnPaymentByDefault": false,
  "autoIssueEnabledAtUtc": null,
  "taxpayerType": "Both",
  "serviceDocument": "ESmm",
  "productDocument": "Invoice"
}
```

- `autoIssueMode`: `Off` | `OnPayment` (tamamen ödenen ücret arka plan işinin bir sonraki turunda, en çok `EDocuments:Processor:AutomationIntervalSeconds` gecikmeyle kesilir) | `EndOfDay` (günde bir kez `endOfDayTime`'da, İstanbul saati).
- `autoIssueEnabledAtUtc`: otomatik kesmenin açıldığı an; **yalnız bundan sonra ödemesi tamamlanan ücretler** otomatik kesilir, ücretin ne zaman yazıldığı fark etmez (açılmadan yazılıp sonra ödenen ücret de kesilir; açılışta zaten ödenmiş eski ücretler geriye dönük kesilmez — kullanıcı kararı 2026-11-12). Kapatınca boşalır; yeniden açmak yeni an yazar (kapalıyken ödenenler kesilmez). Durdurma / sürdürme anı değiştirmez.
- `issueOnPaymentByDefault`: ödeme ekranındaki "e-Belge kes" seçeneğinin varsayılanı.
- `serviceDocument` / `productDocument`: mükellef türünden çıkan belge (`ESmm` | `Invoice` = alıcıya göre e-Arşiv / e-Fatura); mükellef türü yoksa null. Kural backend'de (§1.1), panel yalnız gösterir.
- `autoIssuePausedAtUtc` / `autoIssuePauseReason`: otomatik kesme hesap genelinde kalıcı bir sağlayıcı sorunuyla durduysa an ve neden (§6); değilse null. Panel nedeni ve "Sürdür" düğmesini gösterir.
- PUT gövdesi: `{ autoIssueMode, endOfDayTime: "SS:dd", issueOnPaymentByDefault }`. Geçersiz saat `EDocuments.Validation` (400). Denetim: `Clinic.EDocumentSettings.Update`. **Kaydetmek durdurulmuş otomatik kesmeyi sürdürür** (sorun giderilmediyse ilk turda yeniden durur ve yeniden bildirir).

## 4) Belgeler

İzinler: `EDocuments.Read` (Admin, Owner, ClinicAdmin, Sekreter, Veteriner), `EDocuments.Issue` (Admin, Owner, ClinicAdmin, Sekreter), `EDocuments.Cancel` (Admin, Owner, ClinicAdmin). Yeni izinler seed ile gelir; özel roller elle almalı. Klinik kapsamı: istek kliniği aktif klinik bağlamıyla çelişemez; atanmamış klinik 403. Deneme (trial) kiracısında belge kesilemez (`Trial.EDocumentsNotAllowed`, 422; ADR-036 ilke 7).

### 4.1 `POST /e-documents/preview`

Kaynak tam olarak biri: `chargeIds` (1–50), `saleId` veya `visitId` (ziyaretin belgesiz, iptal edilmemiş ücretleri).

```json
{ "clinicId": "…", "chargeIds": ["…"], "saleId": null, "visitId": null }
```

Yanıt:

```json
{
  "clientId": "…",
  "clientName": "Ayşe Yılmaz",
  "buyer": { "kind": "Individual", "name": "Ayşe Yılmaz", "identityMasked": "100******46", "isUnknownBuyer": false, "taxOffice": null },
  "missingBuyerFields": [],
  "connection": { "status": "Connected", "environment": "Test", "providerName": "Paraşüt" },
  "groups": [
    { "documentType": "ESmm", "chargeIds": ["…"], "totalAmount": 1500.00, "lineCount": 2 },
    { "documentType": "EArchive", "chargeIds": ["…"], "totalAmount": 300.00, "lineCount": 1 }
  ],
  "skipped": [ { "chargeId": "…", "reason": "AlreadyDocumented" } ],
  "taxpayerType": "Both",
  "taxpayerIdentityMasked": "123*****90",
  "clinicSetupIssues": []
}
```

- `skipped.reason`: `AlreadyDocumented` | `Voided`. Hepsi atlanırsa `groups` boş.
- `clinicSetupIssues`: belge kesmeden önce klinikte tamamlanması gereken ayarlar, gösterim sırasıyla: `{ "code": "TaxpayerTypeMissing" }` (klinik mükellef türü seçilmemiş), `{ "code": "TaxpayerIdentityMissing" }` (kliniğin VKN / TCKN'si yok veya geçersiz: 10 hane VKN ya da 11 hane TCKN, `TurkishTaxIdentity.IsValidTaxpayerIdentity`; kullanıcı kararı 2026-11-19, belgeyi düzenleyenin vergi kimliği zorunlu alan; entegratör hesabındaki numarayla eşleştirme yapılmaz) ve `{ "code": "NotConnected" }` (entegratör bağlı değil veya yeniden yetki gerekiyor; ayrıntı `connection.status`). Önizleme eksik klinik ayarında **reddetmez**; liste boş değilse kesme reddedilir (§4.2, ilk eksiğin kodu). Kurallar tek yerde: mükellef ayarları `EDocumentDraftBuilder.ClinicSetupIssues`, bağlantı `EDocumentProviderGateway.Open`; önizleme yalnız toplar (`EDocumentClinicSetup`).
- `taxpayerIdentityMasked`: kliniğin VKN / TCKN'si maskeli (`TurkishTaxIdentity.Mask`), yoksa `null`.
- `taxpayerType`: klinik mükellef türü (`SelfEmployed` | `Company` | `Both`), seçilmemişse `null`. `null` iken belge türü hesaplanamaz, `groups` boş döner (alıcı ve `skipped` yine dolu).
- e-Fatura mükellef sorgusu önizlemede de yapılır (bağlantı varsa); bağlantı yoksa kurumsal alıcının fatura grubu `EArchive` görünür ve `connection.status` `NotConnected` olur.
- Tüm ücretler aynı müşteriye ve aynı kliniğe ait olmalı (`EDocuments.MixedClients`, 400).

### 4.2 `POST /e-documents`

```json
{ "requestId": "…", "clinicId": "…", "chargeIds": ["…"], "saleId": null, "visitId": null, "note": null }
```

- `requestId` zorunlu; aynı kiracıda aynı `requestId` ilk belgeyi döndürür (200, yeniden gönderim yapmaz). Farklı içerikle aynı `requestId` → `EDocuments.RequestIdConflict` (409).
- Seçim tek gruba düşmeli (§1.1). Ücret başka geçerli belgeye bağlıysa `EDocuments.ChargeAlreadyDocumented` (409); iptal edilmiş ücret `EDocuments.ChargeVoided` (409); eski programdan devreden bakiye ücreti (`isImported`, ADR-048 T3) `EDocuments.ImportedCharge` (409). Eşzamanlı iki istek aynı ücreti alamaz (ücret eşzamanlılık belirteci; kaybeden `EDocuments.ConcurrencyConflict`, 409).
- Bağlantı yoksa / yeniden yetki gerekiyorsa `EDocuments.NotConnected` (409); bağlantı varken mükellef türü seçilmemişse `EDocuments.TaxpayerTypeMissing` (400), kliniğin VKN / TCKN'si yoksa `EDocuments.TaxpayerIdentityMissing` (400). Ödeme ekranı ve otomatik kesme aynı kodla ücreti atlar. Önizlemenin `clinicSetupIssues` listesiyle aynı denetimler (§4.1).
- `note` (≤ 500) belgeye not olarak gider.
- Akış: belge kaydı (kimliği ve sağlayıcıya giden dış referans UUID'si bizde üretilir) **gönderimden önce** yazılır → sağlayıcıya gönderilir → yanıt `EDocumentDto`. e-SMM genelde hemen `Issued`; e-Arşiv / e-Fatura `Sending` döner, arka plan işi sonucu alır. Kalıcı hata `Failed` + `lastError`.
- Yanıt 200 `EDocumentDto` (§4.4). Denetim: `EDocument.Issue`.

### 4.3 Liste — `GET /e-documents`

Sorgu: `clinicId`, `clientId`, `status`, `documentType`, `fromUtc`, `toUtc`, `page` (1), `pageSize` (20, en çok 100). Yanıt standart sayfalı zarf `{ items: EDocumentListItemDto[], page, pageSize, totalItems, totalPages }`; sıralama oluşturma zamanı azalan. Liste öğesi: `id, clinicId, clientId, clientName, documentType, status, documentNumber, totalAmount, createdAtUtc, issuedAtUtc, isTest, lastErrorMessage, canCancel, buyerAnswerDueUtc, buyerRejectionReason` (`canCancel` detaydaki kuralla aynı; panel iptal düğmesini buna göre gösterir).

### 4.4 Detay — `GET /e-documents/{id}`

```json
{
  "id": "…", "clinicId": "…", "clientId": "…", "clientName": "…",
  "documentType": "EArchive", "status": "Issued",
  "provider": "parasut", "providerName": "Paraşüt", "isTest": true,
  "documentNumber": "GIB2026000000001", "documentUuid": "…",
  "buyer": { "kind": "Individual", "name": "…", "identityMasked": "100******46", "isUnknownBuyer": false, "taxOffice": null, "province": null, "district": null, "addressLine": null },
  "lines": [ { "chargeId": "…", "description": "Muayene", "quantity": 1, "grossAmount": 1200.00, "vatRate": 20, "lineKind": "Service" } ],
  "totalAmount": 1200.00, "providerTotal": 1200.00, "withholdingRate": null,
  "saleId": null, "note": null,
  "createdAtUtc": "…", "createdByUserId": "…", "issuedAtUtc": "…",
  "cancellableUntilUtc": "…", "canCancel": true, "canRetry": false, "canDiscard": false, "canDownloadPdf": true,
  "cancelReason": null, "cancelRequestedAtUtc": null, "cancelledAtUtc": null,
  "lastError": null, "attemptCount": 1
}
```

Detay ve liste öğesi ayrıca `origin`: `Manual` | `Payment` | `Automatic` taşır.

`lastError`: `{ "kind": "InvalidData|Authorization|AccountSuspended|QuotaExceeded|ProviderRejected|Transient|Unknown", "message": "Türkçe, kullanıcıya gösterilecek metin" }`. Sağlayıcı yanıt kodu denetim kaydına ve `lastError.providerCode`'a yazılır; belirteç/kişisel veri yazılmaz.

### 4.5 Eylemler

| Uç | İzin | Kural |
|---|---|---|
| `POST /e-documents/{id}/refresh` | Read | `Sending` / `CancelRequested` belgenin durumunu hemen sağlayıcıya sorar; diğer durumlarda mevcut durumu döner |
| `POST /e-documents/{id}/retry` | Issue | Yalnız `Failed`; aynı dış referansla yeniden gönderir (çift belge oluşmaz) |
| `POST /e-documents/{id}/discard` | Issue | Yalnız `Failed`; `Discarded`, ücretler serbest. Gövde `{ "reason" }` (zorunlu, ≤ 500) |
| `POST /e-documents/{id}/cancel` | Cancel | Yalnız `Issued` / `CancelRejected` ve iptal süresi içinde (`EDocuments.CancelWindowExpired`, 409). Gövde `{ "reason" }` zorunlu. Başarıda `Cancelled`, sağlayıcı reddederse `CancelRejected` |
| `GET /e-documents/{id}/pdf` | Read | Yalnız `Issued` / `CancelRequested` / `CancelRejected` / `Cancelled`; PDF sağlayıcıdan alınır, saklanmaz (`application/pdf`). Hazır değilse `EDocuments.PdfNotReady` (409) |

Geçersiz durum geçişi `EDocuments.InvalidState` (409). Hepsi 200 `EDocumentDto` döner (PDF hariç). Denetim: `EDocument.Retry`, `EDocument.Discard`, `EDocument.Cancel`.

**Belge kendi sağlayıcısında kalır:** belge kesildiği sağlayıcı (`provider`) ve ortamla (`isTest`) işlenir. Klinik o arada başka entegratöre veya test ↔ canlı ortama geçtiyse yenile / yeniden dene / arka plan işi belgeyi yeni sağlayıcıya **göndermez ve sormaz** (çapraz gönderim çift belge üretir): `Sending` belge `Failed` olur, `lastError.providerCode: "provider-mismatch"`, mesaj eski entegratörün adını verir ("…ekranından takip edin; kesilmediyse vazgeçip yeniden kesin"); `CancelRequested` `CancelRejected` olur. PDF isteği `EDocuments.ProviderMismatch` (409).

### 4.6 Belgesiz ücretler — `GET /e-documents/undocumented-charges`

AK-4 "belgesi kesilmemiş ücretler" listesi. Sorgu: `clinicId`, `clientId`, `visitId`, `fromUtc`, `toUtc`, `page`, `pageSize`. İptal edilmemiş ve belgeye bağlı olmayan ücretler (`Discarded` / `Cancelled` belgeden serbest kalanlar dahil) **ve kesilemeyen (`Failed`) belgeye bağlı ücretler**. Eski programdan devreden bakiye ücreti (`isImported`, ADR-048 T3) bu listeye, hatırlatma sayacına, ödemeden kesmeye ve otomatik kesmeye girmez; kural `EDocumentRules.IsDocumentableCharge`. Öğe: `chargeId, clientId, clientName, petId, petName, visitId, saleId, description, amount, outstandingAmount, createdAtUtc, failedDocumentId, reason`. `reason` (kullanıcı metni): "Belge kesilemedi: …" (sağlayıcı hatası; `failedDocumentId` ile yeniden dene / vazgeç), "Müşterinin vergi numarası eksik.", "Ödeme bekliyor." (hiç ödenmemiş), "Kısmi ödendi, kalan ₺X. Belge tam ödemede kesilir." (2026-11-30, süreç denetimi 43; belge yine yalnız tam ödemede kesilir); hazırsa null. İzin `EDocuments.Read`.

### 4.7 Ücret alanı

`ChargeDto` (liste, detay) `eDocumentId` (guid?, okunur) taşır: ücretin bağlı olduğu geçerli belge.

---

### 4.8 Ödemeden kes — `POST /e-documents/from-payment`

Gövde `{ "paymentId": "…" }`. `EDocuments.Issue`. Ödeme ekranındaki "e-Belge kes": ödemenin (geri alınmamış) tahsislerinin karşıladığı ücretlerden **tamamen ödenmiş ve belgesiz** olanlar belge türüne göre gruplanır, her grup ayrı belge olarak kesilir (`origin: Payment`). Kısmi ödenen ücret ödeme tamamlanınca kesilir. Tekrar koruması ödeme kimliğinden türetilen requestId ile (aynı ödeme iki kez gönderilse de çift belge yok). Ödeme kaydı belge hatasından etkilenmez; belge `Failed` olur ve yeniden denenebilir.

```json
{ "documents": [ EDocumentDto ], "skipped": [ { "chargeId": "…", "code": "EDocuments.BuyerIdentityMissing", "message": "…" } ] }
```

`documents` ödemenin ücretlerine bağlı mevcut belgeleri de içerir. Bağlantı yoksa `EDocuments.NotConnected` (409); ödeme yoksa `Payments.NotFound` (404).

### 4.9 Hatırlatma — `GET /e-documents/reminders?clinicId=`

`EDocuments.Read`. Menü rozeti: `{ "connected": true, "undocumentedPaidCount": 3, "failedCount": 1 }`. `undocumentedPaidCount`: bağlantı kurulduktan sonra yazılmış, tamamen ödenmiş ve belgesiz ücretler (bağlantıdan önceki geçmiş ücretler hatırlatmaya girmez); `failedCount`: kesilemeyen belgeler. Bağlantı yoksa `connected: false` ve sıfırlar.

### 4.10 Gün sonu bildirimi

Bağlı her klinikte `endOfDayTime`'da (ayar yoksa 23:00, otomatik kapalı olsa da) günde bir kez, kliniğe erişen ve `EDocuments.Issue` izni olan kullanıcılara bildirim (`type: EDocumentsDailySummary`, `targetType: "EDocuments"`, `targetId` = klinik): "N belge otomatik kesildi · M belge kesilemedi · K ödenmiş ücretin belgesi yok". Hepsi sıfırsa bildirim yok.

### 4.11 Diğer e-belge bildirimleri

| `type` | Kime | Hedef | Ne zaman |
|---|---|---|---|
| `EDocumentsAutoIssuePaused` (9) | Kliniğe erişen, `Clinics.Update` izni olanlar (sürdürebilenler) | `targetType: "EDocumentSettings"`, `targetId` = klinik | Otomatik kesme kalıcı sorunla durdu (§6); durma başına bir kez |
| `EDocumentPaymentVoided` (10) | Kliniğe erişen, `EDocuments.Cancel` izni olanlar | `targetType: "EDocument"`, `targetId` = belge | Belgeli ücretin ödemesi iptal edildi; belge **kendiliğinden iptal edilmez** ("Tahsilat gerçekten geri verildiyse belgeyi iptal edin") |
| `EDocumentRejectedByBuyer` (11) | Kliniğe erişen, `EDocuments.Issue` izni olanlar | `targetType: "EDocument"`, `targetId` = belge | Ticari e-Fatura alıcı tarafından reddedildi (gerekçeyle); ücretler yeniden belgelenebilir |

Ödeme iptali (`POST /payments/{id}/void`) bildirimi ödeme iptaliyle aynı kayıtta yazar; `Failed` / `Discarded` / `Cancelled` belge için bildirim yok.

## 5) Sağlayıcı soyutlaması (uygulama notu)

- `IEDocumentProvider` (Application): mükellef sorgusu, belge gönder, durum sorgula, iptal, PDF, bağlantı sına; `IEDocumentOAuthProvider` OAuth bağlanma adımları; `IEDocumentCredentialProvider` API anahtarıyla bağlanma (anahtar → hesap). Uygulamalar `Infrastructure/EDocuments/Parasut` ve `Infrastructure/EDocuments/Nilvera`. Domain'de sağlayıcı adı geçmez; bağlantı `providerCode` metniyle sağlayıcıyı seçer. Yeni entegratör yeni bir `IEDocumentProvider` kaydı (ve bağlanma yöntemine göre OAuth ya da anahtar arayüzü) demektir.
- Hata sınıfları adaptörde çevrilir: geçersiz veri, yetki (bağlantı `ReauthorizationRequired`), hesap askıda (Paraşüt 402) / kontör yetersiz (Nilvera 422 kod 2000), sağlayıcı reddi, geçici (otomatik yeniden deneme).
- Paraşüt akışı: alıcı cari (`contacts`, vergi no ile aranır, yoksa oluşturulur) → satır ürünü (`products`; Paraşüt satırda ürün/hizmet ister; satır açıklamasından türetilen sabit kodla `VTN-…` aranır, yoksa oluşturulur) → satış faturası (`sales_invoices`, `external_reference_key` = belgenin dış referansı; tekrarında mevcut fatura kullanılır) → e-SMM (`e_smms`, eşzamanlı) / e-Arşiv (`e_archives`) / e-Fatura (`e_invoices`, `scenario: basic`, `to` = gelen kutusu adresi) → iş takibi (`trackable_jobs`) → `active_e_document`. İptal `DELETE sales_invoices/{id}/cancel`. PDF `…/{id}/pdf` (adres süreli, saklanmaz).
- Nilvera akışı (V1, `developer.nilvera.com`; şemalar `apitest.nilvera.com/{servis}/swagger/v1/swagger.json`, 2026-11-12 okundu). Kimlik `Authorization: Bearer {API anahtarı}`; servisler `earchive`, `einvoice`, `evoucher` (e-SMM; `esmm` değil), `general`.
  - Seri: `GET /{servis}/Series`; varsayılan ve etkin seri, yoksa ilk etkin seri (e-Arşiv'de seri zorunlu). Etkin seri yoksa `InvalidData` ("Nilvera portalında seri tanımlayın").
  - Gönderim: `POST /{servis}/Send/Model`; gövde e-Arşiv `{ArchiveInvoice:{InvoiceInfo, CustomerInfo, InvoiceLines, Notes}}`, e-Fatura `{EInvoice:{…}, CustomerAlias}` (`InvoiceProfile: TICARIFATURA` — ticari senaryo, 2026-11-13; alıcı yanıtı `GET /einvoice/Sale/{ETTN}/Status` → `Answer.AnswerCode`: `approved` / `documentAnsweredAutomatically` kabul, `rejected` red (`AnswerNote`), `waitingForApproval` / `unknown` / boş bekliyor; yanıtta `InvoiceProfile` temelse yanıt beklenmez), e-SMM `{Voucher:{VoucherInfo, CustomerInfo, VoucherLines, Notes}}`. **ETTN (`UUID`) = belgenin dış referansı**; satıcı (`CompanyInfo`) gönderilmez, Nilvera aktif firmayı doldurur. Satırlar KDV hariç birim fiyat, birim kodu UN/ECE (`C62` adet…); belge toplamları (`LineExtensionAmount`, `KdvTotal`, `GeneralKDV{oran}Total`, `PayableAmount`) gönderilir. e-SMM satırında miktar yok: `GrossWage` = satır tutarı, gelir vergisi stopajı `GVWithholdingPercent` / `GVWithholdingTotal`.
  - Tekrar koruması: aynı ETTN ikinci kez `409` döner → durum sorgulanır; belge varsa oradan devam edilir, yoksa (başka bir 409, ör. VKN uyuşmazlığı) hata gösterilir. **Test ortamında doğrulandı (2026-11-12):** kesilmiş belgenin yanıtı kaybolmuş gibi bırakılıp aynı ETTN yeniden gönderildi → `409 {Errors:[{Code:1001,"ETTN Numarası Sistemde Kayıtlıdır."}]}` → belge aynı numarayla eşlendi; Nilvera'da o ETTN'den tek belge var.
  - Durum: `GET /earchive/Invoices/{ETTN}/Status`, `/evoucher/Vouchers/{ETTN}/Status` (`StatusCode: unknown|waiting|succeed|error`), `/einvoice/Sale/{ETTN}/Status` (`InvoiceStatus.Code`, `Answer.AnswerCode: rejected` → hata). e-Arşiv / e-SMM'de bu durum belgenin değil **GİB raporunun** durumudur: kesilen belge rapor oluşana dek `unknown` / "Rapor Oluşturulmadı" kalır (test ortamında görüldü, 2026-11-12). Bu yüzden e-Arşiv / e-SMM'de durum `error` değilse `…/Details` okunur; numara (`InvoiceNumber` / `VoucherNumber`) varsa belge `Issued` (tutar `InvoiceAmount` / `VoucherAmount`). e-Fatura'da `succeed` beklenir. Bildirim yok; durum arka plan işiyle sorgulanır (§2).
  - İptal: `PUT /earchive/Invoices/{ETTN}/Cancel`, `PUT /evoucher/Vouchers/{ETTN}/Cancel`; 422 2026/2034 (zaten iptal) başarı, 2028/2029/2036/2037 (kuyrukta / sonra dene) yeniden denenir. **e-Fatura iptali Nilvera API'sinde yok:** sağlayıcı yeteneği `CanCancel(EInvoice) = false` → belge `canCancel: false`, iptal ucu `EDocuments.CancelUnsupported` (409) ile baştan reddeder, belge kesilmiş kalır (kullanıcı alıcıyla iade faturası veya GİB portalı üzerinden işlem yapar).
  - Hesap hataları (developer.nilvera.com/hata-kodlari): 422 / 2000, 2002, 2075, 2076, 2077, 2078 (kontör veya paket yetersiz / süresi dolmuş) → `AccountSuspended`; 401 ve 403 (anahtar geçersiz / yetkisiz) → `Authorization` (bağlantı "yeniden bağlan" olur). İkisi de otomatik kesmeyi durdurur (§6). Diğer 400/409/422 belgeye özgüdür (`InvalidData`), durdurmaz. Kontör bakiyesi `GET /general/Credits` ile okunabilir (şimdilik kullanılmıyor). Test hesabının kontörü bitirilemediği için gerçek kontör yanıtı denenmedi; kodlar belgeden alındı ve adaptör testleriyle güvenceye alındı.
  - **e-Fatura test ortamında doğrulandı (2026-11-12):** alıcı mükellef sorgusuyla bulundu (test kullanıcısı VKN 1111113181, `urn:mail:defaultpk@…`), elle kesim → durum `waiting` "GİB'e Başarıyla İletildi" → `succeed` "Alıcıya Başarıyla İletildi" (GİB 1300) → belge `Issued` (arka plan işi), numara ve toplam okundu, PDF indirildi (TEMELFATURA, düzenlenme saati doğru); otomatik kesim ("Ödeme alınınca") e-Fatura'yı kendiliğinden kesti. Nilvera test VKN'lerinin çoğu (1234567802 dahil) kontrol hanesinden geçmediği için uygulamada alıcı yapılamaz; kontrol hanesi doğru test mükellefi kullanılmalı.
  - PDF: `GET …/{ETTN}/pdf`; test ortamında JSON içinde tırnaklı base64 metin döner (`application/json`); ham `application/pdf` da kabul edilir. Vazgeçme: Nilvera'ya taslak yazılmadığı için silinecek kayıt yoktur; belge Nilvera'da oluşmuşsa (durum `error` değil) vazgeçme reddedilir, iptal edilir.
  - `IssueDate` belgenin oluşturulduğu an, İstanbul saatiyle saniyesine kadar gönderilir (`yyyy-MM-ddTHH:mm:ss`; sağlayıcı isteği `IssuedAtLocal`); PDF'te "Düzenlenme Saati" bu saattir (test ortamında görüldü). Yeniden denemede değişmez.
  - Kişi alıcı adı ad + soyad olmalı, `District` zorunlu (boşsa il adı gönderilir).
  - Mükellef sorgusu: `GET /general/GlobalCompany/GetGlobalCustomerInfo/{vkn}?globalUserType=Invoice`; `Aliases[]` içinde `DeletionTime` boş ilk etiket gelen kutusu adresidir; 404 mükellef değil.
- Ayarlar (`EDocuments:Parasut`): `ClientId`, `ClientSecret` (user-secrets / ortam değişkeni; repoda yok), `Environment` (`Test`/`Live`), `IdentityBaseUrl`, `ApiBaseUrl`, `RedirectUri`. `EDocuments:Nilvera`: `Environment`, `ApiBaseUrl` (canlı `https://api.nilvera.com`, test `https://apitest.nilvera.com`), `TimeoutSeconds`; sunucuda gizli değer yok (anahtar kliniğe ait, bağlantıda şifreli). `EDocuments:Processor`: `Enabled`, `IntervalSeconds`, `BatchSize`, `MaxAttempts`. Data Protection anahtar halkası: `DataProtection:KeysPath` (canlıda kalıcı ve yedekli dizin; boşsa varsayılan konum ve açılışta uyarı).

## 6) Otomatik kesme (arka plan işi)

- `EDocumentAutomationProcessor` (`EDocuments:Processor:AutomationIntervalSeconds`, varsayılan 60 sn) bağlı klinikleri tarar; her klinik kendi kiracı kapsamında işlenir.
- Uygun ücret: iptal edilmemiş, belgesiz, **ödemesi `autoIssueEnabledAtUtc`'den sonra tamamlanmış** (`Charge.FullyPaidAtUtc ≥ autoIssueEnabledAtUtc`; "Gün sonunda" modunda da aynı ölçüt, o güne kadar bekleyenler de kesilir); bağlantı sağlam; alıcı belge türü için yeterli (kurumsalda vergi no). Uygun olmayan veya hata alan ücret kesilmez, §4.6 listesinde nedeniyle görünür ve §4.9–§4.10 hatırlatmasına girer.
- Gruplama müşteri başına, belge türüne göre; tekrar koruması anahtarla türetilen requestId + "bir ücret tek geçerli belge" bağı (otomatik ve elle kesme yarışsa da çift belge yok).
- Otomatik belgenin `createdByUserId`'si ayarı en son kaydeden kullanıcıdır, `origin: Automatic`. Her otomatik belge denetim kaydına `EDocument.AutoIssue` olarak yazılır (aktör yok, yük `origin: "Automatic"`).
- Gün sonu işaretlemesi işten önce kaydedilir (`ClinicEDocumentSettings.RowVersion`); iki örnek aynı günü ikinci kez çalıştırmaz.
- Deneme kiracısında canlı ortamda otomatik kesme yapılmaz.
- **Kalıcı hesap hatasında durma** (`EDocumentAutoIssueGuard`): yetki / anahtar reddi (bağlantı "yeniden bağlan" durumuna düşer), hesap askıda / kontör bitti (`AccountSuspended`), kota (`QuotaExceeded`) veya kullanılamayan bağlantı çıkınca tur durur, `ClinicEDocumentSettings.AutoIssuePausedAtUtc` / `AutoIssuePauseReason` yazılır, `EDocumentsAutoIssuePaused` bildirimi bir kez gider (§4.11). Durmuşken yeni belge kesilmez; bu sürede ödenen ücretler belgesiz bekler ve sürdürünce (ayarı kaydetmek) kesilir (`autoIssueEnabledAtUtc` değişmez). Sonucu sonradan gelen (asenkron) belgede aynı hata çıkarsa durum işi de durdurur. Belgeye özgü hatalar (alıcı bilgisi, verinin reddi) durdurmaz; geçici hatalar (zaman aşımı, 5xx, 429) artan aralıkla yeniden denenir (10 sn → 30 dk, en çok `MaxAttempts`).
- **Ayar kapatılınca** yeni belge kesilmez; gönderilmiş (`Sending`) belgelerin sonucu yine alınır (sağlayıcıda oluşmuş olabilirler; yarıda bırakmak çift belge riskidir).
- **İptal / vazgeçmeden sonra** otomatik kesme aynı ücreti yeniden kesmez (aynı anahtarlı requestId eski belgeyi bulur); yeniden kesim elle yapılır ve **yeni dış referans (UUID)** alır (test ortamında doğrulandı).
- `Charge.FullyPaidAtUtc`: tahsilatın (ödeme tahsisi veya kredi mahsubu) ücreti kapattığı an; ödeme geri alınınca veya tutarı artıran düzeltmede boşalır, yeniden ödenince yeni an yazılır. Tutarı tahsis edilmiş tutara indiren düzeltmeyle kapanan ücrette an yazılmaz (otomatik kesilmez, elle kesilir). Migration `AddChargeFullyPaidAt` sütunu ekler, mevcut kapalı ücretleri son geçerli tahsilin anıyla doldurur ve `(TenantId, ClinicId, FullyPaidAtUtc)` koşullu indeksini (belgesiz, dolu) kurar; yalnız yerel geliştirme veritabanında uygulandı.
- Migration: `AddEDocumentAutoIssuePause` (`ClinicEDocumentSettings.AutoIssuePausedAtUtc`, `AutoIssuePauseReason`; iki boş bırakılabilir sütun); yalnız yerel geliştirme veritabanında uygulandı.

## 7) Çift kesim koruması (iki sağlayıcıda ortak)

| Risk | Koruma |
|---|---|
| Aynı ücrete iki etkin belge | Ücretin tek `EDocumentId` sütunu (bir ücret aynı anda tek belgeye bağlanabilir; veritabanı düzeyinde yapısal) + `Charge.MutationSequence` eşzamanlılık belirteci; belge iptal / vazgeçmede bağ çözülür. Ayrıca koşullu benzersiz indeks gerekmez: ilişki satırda tek sütun. |
| İki sekme / iki kullanıcı / elle + otomatik aynı anda | Bağlama aynı kayıtta; kaybeden `EDocuments.ConcurrencyConflict` (409). Aynı `requestId` benzersiz indeks (`TenantId, RequestId`); otomatik ve ödemeden kesmede requestId tetikleyiciden türetilir. |
| Arka plan işi iki örnekte çalışır | Aynı türetilmiş requestId → ikinci örnek mevcut belgeyi bulur; belge `RowVersion` ile korunur; gün sonu işareti işten önce kaydedilir. |
| Gönderimde zaman aşımı / süreç düşmesi | Belge ve dış referans (UUID) **gönderimden önce** kaydedilir; sonuç gelmezse arka plan işi **aynı UUID** ile yeniden gönderir; sağlayıcı "zaten var" derse (Nilvera 409/1001, Paraşüt `external_reference_key`) belge eşlenir, hata sayılmaz. |
| Sağlayıcı / ortam değişimi | Belge kendi sağlayıcısında kalır (§4.5). |
| İptalden sonra yeniden kesim | Yeni belge, yeni UUID. |
- Migration: `AddEDocumentAutomation` (`ClinicEDocumentSettings`, `EDocuments.Origin`); yalnız yerel geliştirme veritabanında uygulandı.

## 8) Canlıya çıkış (Nilvera ve otomatik kesme)

Veritabanı (canlıda `__EFMigrationsHistory` kontrol edilip eksikler sırayla uygulanır; uygulama kullanıcı onayıyla):

| Migration | Ne yapar |
|---|---|
| `20261110234342_AddEDocuments` | e-belge tabloları (main'de; canlıda uygulanmadıysa) |
| `20261111002331_AddEDocumentAutomation` | klinik e-Belge ayarı, belge kaynağı (main'de; canlıda uygulanmadıysa) |
| `20261112112342_AddEDocumentAutoIssuePause` | ayarda durdurma anı ve nedeni (bu dal) |
| `20261112120019_AddChargeFullyPaidAt` | `Charges.FullyPaidAtUtc` + mevcut kapalı ücretleri doldurma + koşullu indeks (bu dal; `Charges` tablosunu bir kez günceller) |
| `20261113150526_AddEDocumentBuyerAnswer` | `EDocuments.BuyerAnswerDueUtc`, `BuyerRejectedAtUtc`, `BuyerRejectionReason` (ticari e-Fatura alıcı yanıtı; bu dal) |

**Entegratör:** canlıya yalnız Nilvera ile çıkılır (kullanıcı kararı 2026-11-13). Paraşüt kodu durur, `EDocuments:Parasut:Enabled = false` (appsettings.json) ile kapalıdır: `availableProviders` listesinde görünmez, bağlanılamaz. Açmak için `Enabled: true` ve canlı Paraşüt uygulama kimliği gerekir. Yapılandırılmamış / kapalı entegratör listede hiç gösterilmez (§3.1).

Sunucu yapılandırması: Nilvera için sunucuya gizli bilgi girilmez (anahtar klinik başına, panelden girilir ve veritabanında şifreli saklanır). `appsettings.json` varsayılanları canlıdır: `EDocuments:Nilvera:Environment = Live`, `ApiBaseUrl = https://api.nilvera.com`; `EDocuments:Processor:Enabled = true`. **Zorunlu:** `DataProtection:KeysPath` kalıcı ve yedekli bir dizin olmalı (anahtar halkası kaybolursa kayıtlı Nilvera anahtarları çözülemez, klinikler yeniden bağlanır). Klinik tarafı: Nilvera canlı hesabı (portal.nilvera.com), e-Arşiv / e-SMM / e-Fatura modülleri ve serileri tanımlı, kontör yüklü; API Tanımları'ndan anahtar üretilip panelde Ayarlar › e-Belge'ye girilir.
