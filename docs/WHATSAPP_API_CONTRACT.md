# WhatsApp otomatik hatırlatma (Meta Cloud API) — API sözleşmesi (ADR-057)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `decisions/ADR-057-whatsapp-cloud-api-klinik-hesabi.md`. İlgili: `AUTOMATED_REMINDERS_API_CONTRACT.md`
(hatırlatma zamanı), `PORTAL_API_CONTRACT.md` §10 ve §13 (bildirim türü × kanal), `E_DOCUMENTS_API_CONTRACT.md` §3 (bağlantı kartı deseni),
`CLIENT_PET_DELETION_API_CONTRACT.md` (KVKK anonimleştirme). Uçlar `api/v1` altında; hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** Uygulandı (kod + test), dal `feature/whatsapp-cloud-api`. Migration **`AddWhatsAppCloudApi`** (iki tablo + `Clients` üzerinde dört
> izin sütunu; yalnız yerel geliştirme DB'si). Yeni izin yok: bağlantı okuma `Clinics.Read`, yazma `Clinics.Update` (e-belge bağlantısıyla aynı);
> müşteri izni `Clients.Read` / `Clients.Update`. Gerçek Meta hesabıyla uçtan uca
> denenmedi: Graph istemcisi sahte HTTP sunucusuna karşı (istek biçimi, hata gövdesi), uçlar ve iş sahte `IWhatsAppCloudApi` ile test edildi.

---

## 1) Kavramlar

- **Kliniğin kendi numarası (ADR-057 K1).** Klinik Meta'da kendi işletme portföyünü, WhatsApp Business hesabını (WABA) ve numarasını açar,
  ödemeyi Meta'ya kendi kartıyla yapar. Vetinity kliniğin verdiği **Phone Number ID**, **WABA ID**, **kalıcı erişim belirteci** (System User
  token) ve **uygulama gizli anahtarı** (App Secret, webhook imzası için) ile gönderir. Hasta sahibi iletiyi kliniğin numarasından, kliniğin
  görünen adıyla alır.
- **Belirteç kaynağı tek arayüz arkasında (K2).** `IWhatsAppCredentialSource`: bugün `ClinicOwnedToken` (klinik girer, Data Protection ile
  şifreli). Vetinity Tech Provider olunca `EmbeddedSignup` kaynağı eklenir; gönderim, sınama ve webhook kodu değişmez.
- **Ne gider (K3).** Yalnız randevu hatırlatması ve aşı hatırlatması (utility şablonu). Kod, davet bağlantısı, ticari ileti, borç ve diğer
  hatırlatıcılar WhatsApp'tan gitmez. Kural tek yer: `OwnerNotificationChannelPolicy` (`OwnerNotificationChannel.WhatsApp`).
- **Şablon (K4).** Asgari veri: hayvan adı, tarih (randevuda saatle), klinik adı, klinik telefonu. Teşhis, aşı ya da ilaç adı, tutar,
  tanıtım yok. Metinler tek yer: `WhatsAppTemplateCatalog` (§3).
- **Zaman ve kanal (K5).** Hatırlatma zamanı kiracının hatırlatma ayarıdır (`/reminders/settings`: randevudan N saat, aşıdan N gün önce; aç/kapa
  da oradadır). E-posta kanalı (`emailChannelEnabled`) ve WhatsApp gönderimi (`sendingEnabled`, klinik başına) ayrı anahtarlardır: ikisi açıksa
  ikisi de gider; klinik yalnız WhatsApp isterse e-posta kanalını kapatır. Aday kuralı e-postayla ortaktır (`ReminderCandidates`): hatırlatma
  istemeyen müşteri, vefat eden hayvan ve serbest bırakılmamış içe aktarma hariç.
- **Müşteri izni (K7, 2026-12-01 kararı).** WhatsApp hatırlatması yalnız **WhatsApp'tan hatırlatma izni** olan müşteriye gider
  (`Client.AcceptsWhatsAppReminders`: izin açık + "Hatırlatma istemiyor" değil + silinmemiş). Kliniğin genel beyanı yeterli değildir. İzin
  kim, ne zaman ve hangi kaynakla değiştiği tutulur (§8). Mevcut müşteriler izinsiz başlar. "Hatırlatma istemiyor" her kanalda önce gelir.
- **Gelen iletiler (K8).** Saklanmaz, gelen kutusu yok; sayılır ve "İPTAL" / "DUR" yanıtı izni kapatır (§9).

## 2) Bağlantı — `/clinics/{clinicId}/whatsapp-connection`

Klinik başına tek bağlantı (Tenant + Clinic benzersiz). Atanmamış klinik `Clinics.AccessDenied` (403), olmayan `Clinics.NotFound` (404).

### 2.1 `GET` — `Clinics.Read`

Kayıt yoksa `NotConnected` ve varsayılan şablon adlarıyla döner.

```json
{
  "clinicId": "…",
  "status": "Connected",
  "method": "ClinicOwnedToken",
  "phoneNumberId": "100200300400",
  "businessAccountId": "500600700800",
  "displayPhoneNumber": "+90 212 000 00 00",
  "verifiedName": "Örnek Klinik",
  "qualityRating": "GREEN",
  "dailyRecipientLimit": 250,
  "accessTokenMasked": "••••1234",
  "hasAppSecret": true,
  "sendingEnabled": true,
  "canSendReminders": true,
  "consentedClientCount": 42,
  "sendingBlockedReason": null,
  "sendingBlockedAtUtc": null,
  "appointmentTemplateName": "vetinity_randevu_hatirlatma",
  "vaccinationTemplateName": "vetinity_asi_hatirlatma",
  "templateLanguage": "tr",
  "webhookUrl": "https://api.vetinity.com/api/whatsapp/webhooks/9f1c…",
  "webhookVerifyToken": "4b7e…",
  "webhookVerifiedAtUtc": "…",
  "lastWebhookAtUtc": "…",
  "inboundMessageCount": 3,
  "lastInboundAtUtc": "…",
  "connectedAtUtc": "…",
  "lastVerifiedAtUtc": "…",
  "lastVerificationOk": true,
  "lastVerificationMessage": "Bağlantı çalışıyor.",
  "clinicPhoneMissing": false
}
```

- `status`: `NotConnected` | `Connected` | `ReauthorizationRequired` (Meta belirteci reddetti; belirteç silindi, gönderim durdu).
- **Belirteç ve gizli anahtar hiçbir yanıtta dönmez**, günlüğe yazılmaz, denetim kaydında maskelenir (`AccessToken`, `AppSecret`). Panelde
  yalnız son dört karakter (`accessTokenMasked`).
- `canSendReminders`: bağlı + `sendingEnabled` + hesap düzeyinde engel yok. Alıcının izni ayrıca müşteri kaydındadır (§8). Panel ayrıca
  `clinicPhoneMissing` true ise gönderimin durduğunu söyler (şablon klinik telefonunu taşır; telefon girilince adaylar gelir).
- `consentedClientCount`: kiracıda WhatsApp hatırlatması alabilecek müşteri sayısı (izin açık, "Hatırlatma istemiyor" değil, silinmemiş).
  Sıfırsa panel toplu işaretleme ekranına yönlendirir.
- `inboundMessageCount` / `lastInboundAtUtc`: imzası geçen gelen ileti sayısı ve sonuncusunun zamanı (§9). Meta aynı bildirimi yeniden
  gönderirse iki kez sayılabilir (ileti kimliği saklanmaz).
- `sendingBlockedReason`: hesap genelinde kalıcı sorun (ödeme yöntemi, hesap kilidi, numara kaydı, politika engeli, yetki) Türkçe metniyle;
  başarılı sınama (`verify`) ya da yeniden bağlanma kaldırır.
- `dailyRecipientLimit`: Meta'nın numara için bildirdiği 24 saatlik farklı alıcı sınırı (`messaging_limit_tier`); okunamazsa `null` (250 varsayılır).
- `webhookUrl`: sunucu ayarı `WhatsApp:WebhookBaseUrl` + bağlantıya özel anahtar; ayar boşsa ya da bağlantı hiç kurulmadıysa `null`
  (anahtar ve belirteç ilk bağlantıda üretilir, koparıp yeniden bağlamak değiştirmez). `webhookVerifyToken` Meta uygulamasındaki
  "Verify token" alanına girilir; gizli değildir (kimlik imzayla doğrulanır).

### 2.2 `POST /credentials` — `Clinics.Update`

Gövde `{ "phoneNumberId": "…", "businessAccountId": "…", "accessToken": "…", "appSecret": "…" }`. Kimlikler yalnız rakam; belirteç kırpılır,
en çok 1.000 karakter. Sunucu belirteçle `GET /{waba-id}/phone_numbers` okur; numara o hesapta olmalıdır. Başarıda belirteç ve gizli anahtar
şifrelenip saklanır, numara bilgisi yazılır. Yanıt §2.1. Denetim: `Clinic.WhatsAppConnection.Connect`.

- İlk bağlantıda `appSecret` zorunlu; sonraki çağrıda boş geçilirse eskisi kalır (belirteci yenilerken).
- **Numara değişirse** gönderim kapanır ve webhook doğrulaması sıfırlanır; aynı numarada belirteç yenilemek gönderimi açık bırakır.
- Hatalar: biçim / eksik alan / Meta belirteci reddetti / numara hesapta yok → `WhatsApp.Validation` (400, Türkçe metin; mevcut bağlantı
  değişmez). Meta geçici hata → `WhatsApp.ProviderUnavailable` (503). Eşzamanlı yazım → `WhatsApp.ConcurrencyConflict` (409).

### 2.3 `POST /verify` — `Clinics.Update`

Numarayı yeniden okur (`lastVerification*`, görünen ad, kalite, sınır). Başarılıysa hesap düzeyindeki engel kalkar; belirteç reddedilirse
`ReauthorizationRequired`. Bağlantı yoksa `WhatsApp.NotConnected` (409).

### 2.4 `DELETE` — `Clinics.Update`

Belirteç ve gizli anahtar silinir, gönderim kapanır, `NotConnected`. İleti geçmişi kalır. 204 (bağlantı yoksa da). Denetim:
`Clinic.WhatsAppConnection.Disconnect`.

### 2.5 `PUT /settings` — `Clinics.Update`

Gövde `{ "sendingEnabled": true, "appointmentTemplateName": "…", "vaccinationTemplateName": "…", "templateLanguage": "tr" }`; boş geçilen
ad ve dil değişmez. Klinik düzeyinde beyan yoktur: Meta opt-in kuralı müşteri başına izinle karşılanır (§8).

Şablon adı Meta kuralı (küçük harf, rakam, `_`, en çok 100) → aksi `WhatsApp.Validation` (400). Bağlı değilken gönderimi açmak
`WhatsApp.NotConnected` (409). Yanıt §2.1. Denetim: `Clinic.WhatsAppSettings.Update`.

## 3) Şablonlar — `GET /templates` (`Clinics.Read`), `POST /templates/submit` (`Clinics.Update`)

Yanıt (iki satır, randevu ve aşı):

```json
[ { "kind": "AppointmentReminder", "name": "vetinity_randevu_hatirlatma", "language": "tr", "status": "APPROVED",
    "rejectedReason": null, "category": "UTILITY",
    "bodyText": "Merhaba, {{1}} için {{2}} tarihindeki randevunuzu hatırlatırız.\n\n{{3}}\nDeğişiklik için kliniği arayın: {{4}}\n\nAlmak istemiyorsanız İPTAL yazın.",
    "exampleParameters": ["Pamuk", "02.12.2026 10:30", "Örnek Veteriner Kliniği", "0212 000 00 00"] } ]
```

- `status`: Meta durumu (`APPROVED`, `PENDING`, `REJECTED`, `PAUSED`, `DISABLED`) ya da Meta'da yoksa `NOT_FOUND`. Ad + dil eşleşir.
- `submit`: Meta'da olmayan şablonları `POST /{waba-id}/message_templates` ile **UTILITY** kategorisinde, örnek değerlerle onaya gönderir;
  var olana dokunmaz. Denetim: `Clinic.WhatsAppTemplates.Submit`.
- Aşı gövdesi: `Merhaba, {{1}} için aşı tarihi yaklaşıyor: {{2}}.\n\n{{3}}\nRandevu için kliniği arayın: {{4}}\n\nAlmak istemiyorsanız İPTAL yazın.`
- Son satır ("Almak istemiyorsanız İPTAL yazın.") iki şablonda ortaktır (`WhatsAppTemplateCatalog.OptOutLine`); yanıt §9'daki kuralla izni kapatır.
  Şablon metni değiştiği için önceki metinle Meta'ya gönderilmiş şablon varsa yeni adla ya da Meta'da düzenlenerek yeniden onaya gider.
- Parametreler: `{{1}}` hayvan adı, `{{2}}` tarih (randevuda `GG.AA.YYYY SS:dd`, aşıda `GG.AA.YYYY`, İstanbul saati), `{{3}}` klinik adı,
  `{{4}}` klinik telefonu. Yeni satır ve fazla boşluk tek boşluğa iner, boş değer `-` olur (Meta kuralı).
- Meta kuralı (testle korunur): gövde değişkenle başlamaz ve bitmez, iki değişken yan yana olmaz. Elle oluşturmak için `bodyText` ve
  `exampleParameters` panelde kopyalanır (kurulum rehberi).
- Bağlı değilken `WhatsApp.NotConnected` (409); Meta reddi `WhatsApp.ProviderRejected` (422, Türkçe neden).

## 4) Deneme iletisi ve geçmiş

### 4.1 `POST /test-message` — `Clinics.Update`

Gövde `{ "recipientPhone": "0532 111 22 33", "template": "HelloWorld" | "AppointmentReminder" | "VaccinationReminder" }` (varsayılan
`HelloWorld`: Meta'nın her yeni hesapta hazır `hello_world` / `en_US` şablonu, onay beklemez). Vetinity şablonları örnek değerle ("Deneme",
yarın / bir hafta sonra, kliniğin adı ve telefonu) gider. Alıcı Türkiye cep numarası ya da `+`/`00` ile uluslararası numara (Meta test
numarasının izinli listesi için).

- Başarı: §4.2 ileti satırı, `status: "Accepted"`. İleti geçmişe yazılır, teslim durumu webhook'la güncellenir.
- Meta reddi ya da geçici hata: deneme yeniden denenmez; satır `Failed` yazılır, yanıt `WhatsApp.ProviderRejected` (422) ve Türkçe neden.
- Geçersiz numara `WhatsApp.Validation` (400); bağlı değil `WhatsApp.NotConnected` (409). Denetim: `Clinic.WhatsAppTestMessage.Send`.

### 4.2 `GET /messages?status=&page=1&pageSize=20` — `Clinics.Read`

En yeni önce; `pageSize` en çok 100; `status` filtresi (`Pending`, `Sending`, `Accepted`, `Sent`, `Delivered`, `Read`, `Failed`, `Skipped`).

```json
{ "items": [ { "id": "…", "kind": "AppointmentReminder", "status": "Delivered", "recipientPhone": "905321112233", "clientId": "…",
    "sourceEntityId": "…", "petName": "Pamuk", "scheduleText": "02.12.2026 10:30", "templateName": "vetinity_randevu_hatirlatma",
    "attempts": 1, "nextAttemptAtUtc": null, "errorCode": null, "errorMessage": null, "createdAtUtc": "…", "acceptedAtUtc": "…",
    "deliveredAtUtc": "…", "readAtUtc": null, "failedAtUtc": null } ],
  "totalCount": 1, "page": 1, "pageSize": 20 }
```

`errorMessage` her zaman Türkçedir (§6). Anonimleştirilmiş müşterinin satırında numara ve parametreler boştur.

## 5) Webhook — `/api/whatsapp/webhooks/{key}` (sürümsüz, kimliksiz)

`api/v1` altında değildir. `{key}` bağlantıya özel rastgele anahtardır (`webhookUrl`). Hız sınırı `whatsapp-webhook` (adres başına 600/dk).

- `GET ?hub.mode=subscribe&hub.verify_token=…&hub.challenge=…`: belirteç bağlantınınkiyle eşleşirse 200 ve `hub.challenge` düz metin;
  bağlantı yoksa 404, belirteç yanlışsa 403. Başarı `webhookVerifiedAtUtc` yazar.
- `POST`: gövdenin `X-Hub-Signature-256` imzası (`sha256=` + HMAC-SHA256(App Secret, ham gövde)) doğrulanır; geçmezse 401 ve hiçbir şey
  yazılmaz. Geçerse 200; `entry[].changes[].value.statuses[]` içindeki `sent`, `delivered`, `read`, `failed` iletiye Meta kimliğiyle (wamid)
  yazılır. Başka numaranın (`metadata.phone_number_id`) bildirimi atlanır. Durum yalnız ileri gider (gönderildi → teslim → okundu); `failed`
  teslim edilmiş iletiyi geri almaz. Hesap düzeyindeki teslim hatası (§6 `AccountBlocked`) otomatik gönderimi durdurur.
- Gelen iletiler (`value.messages[]`) §9'daki gibi işlenir; şablon bildirimleri işlenmez. Her imzalı bildirim `lastWebhookAtUtc` yazar.

## 6) Gönderim işi ve hata sınıfları

`WhatsAppReminderHostedService` her `WhatsApp:Processor:IntervalSeconds` (60) saniyede: gönderimi açık bağlantılar için aday → ileti kaydı
(`WhatsAppMessages`, Tenant + DedupeKey benzersiz: `wa:appointment:{id}:at:{saat}` / `wa:vaccination:{id}:due:{vade}`) → vakti gelenleri gönder.

- **Tekrar engeli:** aynı randevu saati / aşı vadesi için bir ileti. Yeniden zamanlanan randevuya yeni saat için yeni ileti.
- **İzin:** yalnız WhatsApp izni olan müşterinin randevu / aşısı aday olur (aday sorgusunun içinde; izinsiz müşteri için ileti satırı yazılmaz).
  İleti yazıldıktan sonra izin kapanırsa (personel, portal, "İPTAL" yanıtı) gönderim anında satır `Skipped` ("Müşterinin WhatsApp'tan
  hatırlatma izni yok; gönderilmedi.").
- **Geçersiz numara:** müşterinin geçerli Türkiye cep telefonu yoksa satır `Skipped` ("Müşterinin geçerli bir cep telefonu yok…"), yeniden denenmez.
- **Süre:** ileti hatırlatılan anda (randevu saati / aşı vadesi) geçersizdir; o andan sonra `Skipped`.
- **Günlük sınır:** son 24 saatte Meta'nın kabul ettiği farklı alıcı sayısı sınıra ulaştıysa yeni alıcının iletisi en eski kabulün 24 saat
  sonrasına ertelenir ("Meta'nın 24 saatlik sınırı doldu (250 farklı kişi)…"); deneme sayılmaz. Son 24 saatte ulaşılan kişiye gider.
- **Takılan gönderim:** istek atılmadan "gönderiliyor" kaydedilir; `StuckSendingMinutes` (15) içinde sonuç yazılmazsa ileti `Failed`
  ("…iki kez gitmesin diye yeniden gönderilmedi"). Cloud API'de tekrar anahtarı olmadığı için yeniden gönderilmez.
- **Yeniden deneme:** en çok 5 deneme; 1 dk, 5 dk, 30 dk, 2 sa (Meta `Retry-After` ya da hata türüne göre daha uzun).

| Sınıf | Meta kodları | Davranış |
|---|---|---|
| `Transient` | 1, 2, 131000, 131016, 133004, HTTP 5xx, ağ | Yeniden denenir |
| `RateLimited` | 4, 80007, 130429 (1 dk), 131056 (5 dk), 131048 kalite (1 sa), HTTP 429 | Bekleyip yeniden denenir |
| `Authorization` | 10, 190, 200–299, HTTP 401/403 | Bağlantı `ReauthorizationRequired`, gönderim durur, ileti 1 sa sonra yeniden sırada |
| `AccountBlocked` | 131042 ödeme, 131031 kilit, 368 politika, 130497 ülke, 131045 / 133010 numara kaydı, 131037 görünen ad | Gönderim durur (`sendingBlockedReason`), ileti 1 sa sonra yeniden sırada |
| `RecipientUnreachable` | 131026, 131049, 130472, 131021, 131030 (test izinli listesi), 131050 | Yalnız bu ileti `Failed` |
| `Template` | 132000, 132001, 132005, 132007, 132012, 132015, 132016 | Yalnız bu ileti `Failed` |
| `InvalidRequest` | 100, 131008, 131009, 131051, diğer 4xx | Yalnız bu ileti `Failed` (bilinmeyen kodda Meta'nın metni eklenir) |

Türkçe metinlerin tek yeri `WhatsAppErrorCatalog`. **Doğrulanmadı:** Meta'nın günlük kademe aşımında döndürdüğü kod; sınır bu yüzden
sunucu tarafında sayılır.

## 7) Veri ve KVKK

- **Anonimleştirme (ADR-055):** müşteriye bağlı ya da numarasına giden iletilerde numara ve parametreler silinir; durum ve tarihler kalır.
- **Anonimleştirme** müşterinin WhatsApp iznini de kapatır; anonim ya da silinmiş müşteriye izin açılamaz.
- **Tam veri dışa aktarma:** `whatsapp_iletileri.csv` (numara ve içerik olmadan: tür, kaynak, durum, zamanlar, hata kodu); `musteriler.csv`
  izin sütunları `WhatsAppIzni`, `WhatsAppIzinDegisiklik`, `WhatsAppIzinKaynagi`. Müşteri veri kopyası (`GET /clients/{id}/data-export`)
  `client.whatsAppConsent` taşır. Bağlantı ve gizli bilgiler dışa aktarılmaz.
- **Ayarlar (`WhatsApp`):** `GraphBaseUrl` (`https://graph.facebook.com`), `GraphApiVersion` (`v23.0`; Meta eski sürümleri kaldırdıkça
  yükseltilir), `TimeoutSeconds`, `WebhookBaseUrl` (canlı `https://api.vetinity.com`), `Processor:Enabled|IntervalSeconds|BatchSize|StuckSendingMinutes`.
  Sunucuda gizli değer yok; Data Protection anahtar halkası (`DataProtection:KeysPath`) kaybolursa klinikler belirteci yeniden girer.

## 8) Müşteri WhatsApp izni (K7)

Müşteri kaydında: `whatsAppRemindersAllowed`, `whatsAppConsentChangedAtUtc`, `whatsAppConsentChangedByUserId` (personel; portal ve yanıtta
`null`), `whatsAppConsentSource`: `Staff` (müşteri formu / kartı) | `BulkDeclaration` (toplu işaretleme) | `Portal` | `Reply` ("İPTAL").
Değer değişmiyorsa hiçbir şey yazılmaz. Peşin, silinmiş ya da anonim müşteriye izin açılamaz.

### 8.1 Müşteri formu ve kartı
- `POST /clients` ve `POST /clients/quick-register`: `whatsAppRemindersAllowed` (isteğe bağlı; verilmezse kapalı). Açılırsa kaynak `Staff`.
- `PUT /clients/{id}`: `whatsAppRemindersAllowed` — `null` dokunma, `true` / `false` değiştir (kaynak `Staff`). Denetim mevcut
  `Client.Create` / `Client.Update` kaydındadır (gövdede alan görünür).
- `GET /clients/{id}`: `whatsAppConsent: { allowed, changedAtUtc, changedByUserId, changedByName, source }`.

### 8.2 `GET /clients/whatsapp-consent?page=&pageSize=&search=&allowed=&preferredWhatsAppOnly=` — `Clients.Read`
Toplu işaretleme ekranının listesi (peşin ve silinmiş müşteri yok). Tercih ettiği kanal WhatsApp olanlar **her zaman önce** gelir, sonra ada
göre; `preferredWhatsAppOnly=true` yalnız onları getirir (otomatik izin verilmez). `allowed` true/false filtreler. `search` müşteri listesiyle
aynı kural. `pageSize` en çok 200.

```json
{ "items": [ { "id": "…", "fullName": "Ayşe Yılmaz", "phone": "0532 111 22 33", "hasMobilePhone": true, "preferredContactChannel": "WhatsApp",
    "remindersOptedOut": false, "whatsAppRemindersAllowed": false, "whatsAppConsentChangedAtUtc": null, "whatsAppConsentSource": null } ],
  "page": 1, "pageSize": 50, "totalItems": 1, "totalPages": 1 }
```

### 8.3 `POST /clients/whatsapp-consent/bulk` — `Clients.Update`
Gövde `{ "clientIds": ["…"], "declarationAccepted": true }` (1–200 kimlik). Panel beyanı gösterir: **"Bu müşterilerden WhatsApp ile hatırlatma
izni aldığımızı beyan ederiz."** (`ClientWhatsAppConsentDeclaration.Text`). `declarationAccepted` false → 400
`Clients.WhatsAppConsent.DeclarationRequired`; boş liste ya da 200'den fazla → 400 `Validation`.

- Yalnız izni kapalı ve "Hatırlatma istemiyor" olmayan müşteride açılır (kaynak `BulkDeclaration`, değiştiren kullanıcı). Zaten izinli,
  "Hatırlatma istemiyor", peşin, silinmiş ya da bulunamayan atlanır.
- Yanıt `{ "requested": 4, "changed": 2, "skipped": 2 }`.
- Denetim: `Client.WhatsAppConsent.BulkGrant`, kim (`ActorUserId`), ne zaman, `TargetId = "Count={changed}"`, yük
  `{ declaration, requested, changed, clientIds }` (yalnız gerçekten değişenler).
- Toplu kapatma yoktur; izin müşteri kartından, portaldan ya da "İPTAL" yanıtıyla kapanır.

### 8.4 Portal — `/api/portal/v1/links/{linkId}/notification-preferences`
`GET` / `PUT` yanıtına `whatsAppRemindersAllowed` ve `whatsAppSendingEnabled` (bağın kliniği WhatsApp'tan otomatik hatırlatma gönderiyor mu;
kapalıysa istemci seçeneği göstermez) eklendi. `PUT` gövdesi `whatsAppRemindersAllowed` (isteğe bağlı); değişirse kaynak `Portal`. Denetim
mevcut `Portal.NotificationPreferences.Update` kaydıdır.

## 9) Gelen iletiler (K8)

Gelen ileti içeriği **saklanmaz**, gelen kutusu yoktur. İmzası geçen her `value.messages[]` ögesi bağlantının `inboundMessageCount`
sayacını artırır ve kayıtlı `IWhatsAppInboundMessageHandler` adımlarından geçer; gelen kutusu ya da ileti saklama gelecekte yeni bir adım
olarak eklenir (webhook, imza ve ayrıştırma değişmez).

- **"İPTAL" / "DUR" (`WhatsAppStopWords`):** iletinin **tamamı** bu kelimelerden biriyse (büyük/küçük harf, Türkçe İ/ı, noktalama, boşluk ve
  emoji fark etmez; metin, şablon düğmesi ya da etkileşimli yanıt) gönderen numarayla (`905XXXXXXXXX`) kayıtlı, silinmemiş tüm müşterilerin
  WhatsApp izni kapanır (kaynak `Reply`). "Randevuyu iptal edin" gibi cümle izni kapatmaz (randevu iptal isteği izin geri alma sayılmaz).
- Her kapanan müşteri için denetim `Client.WhatsAppConsent.RevokedByReply` (`TargetId = "ClientId={id}"`, kullanıcı yok); numara ve ileti
  metni denetime yazılmaz.
- Yalnız WhatsApp izni kapanır; "Hatırlatma istemiyor" ve e-posta değişmez. Bekleyen iletiler gönderim anında atlanır (§6).
