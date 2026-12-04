# Hasta sahibi portalı — API sözleşmesi (ADR-031 v0)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `decisions/ADR-031-hasta-sahibi-portali-ve-mobil-uygulama.md` (K3, K4, K6; AK-2 giriş ikisi birden, AK-3 tek hesap çok klinik, AK-6 v0 SMS yok, AK-8, AK-9), ADR-029 (sürümlü kabul), ADR-025 (KVKK Ret → hatırlatma kapalı), ADR-021/024 (aydınlatma metni). Hata zarfı standart `ProblemDetails` + `extensions.code` (`BACKEND-CONTRACT-STANDARD.md` §9).

> **Durum:** Dilim **A** (hesap, davet, giriş, güvenlik temeli) uygulandı, dal `feat/portal-a-hesap-giris`. Dilim **B** (salt okunur uçlar, §6) uygulandı, dal `feat/portal-b-okuma-uclari`; B migration gerektirmez. Hesap silme (§5.10, ADR-041) uygulandı, dal `feat/portal-hesap-silme`, migration `AddOwnerAccountDeletion` (yalnız yerel geliştirme DB'sine uygulandı). Portal frontend'i bu şekle uyar, değişiklik önce burada yapılır. Migration `AddOwnerPortalAccounts` üretildi, **hiçbir paylaşılan/geliştirme veritabanına uygulanmadı**. Yeni izin `OwnerPortal.Manage` kataloğa ve rol bağlarına eklendi; seed çalıştırılmadı.

İşaretler: **[A]** dilim A, uygulandı · **[B]** dilim B, uygulandı · **[v1]** v0 dışında, taslak yer tutucu (uç yok).

## 1) Yüzeyler ve kimlik

| Yüzey | Yol öneki | Kimlik | Kim |
|---|---|---|---|
| Klinik paneli (personel) | `/api/v1/...` | Mevcut personel JWT (varsayılan şema, `Jwt:Audience`) + `OwnerPortal.Invite` ya da `OwnerPortal.Manage` (§4) | Klinik çalışanı |
| Hasta sahibi portalı | `/api/portal/v1/...` | **Ayrı şema** `PortalBearer`, **ayrı hedef kitle** `OwnerPortal:Audience` (varsayılan `Backend.Veteriner.Portal`) | Hasta sahibi (`OwnerAccount`) |

- Portal access token'ı: `aud` = portal hedef kitlesi, `sub` = `OwnerAccountId`, `principal_type` = `owner`, `email`. İzin (`permission`), `tenant_id`, `clinic_id` claim'i **taşımaz**.
- **Personel token'ı portal uçlarında 401**, **portal token'ı personel uçlarında 401** (hedef kitle uyuşmaz; portal politikası ayrıca `principal_type=owner` ister). Entegrasyon testiyle sabittir.
- `OwnerPortal:Audience`, `Jwt:Audience` ile aynı olamaz (açılışta hata). İmza anahtarı ve `iss` personelle ortaktır (`Jwt:Key`, `Jwt:Issuer`).
- Süreler (`OwnerPortal` bölümü): access **15 dk** (`AccessTokenMinutes`), refresh **30 gün** (`RefreshTokenDays`), davet **7 gün** (`InviteExpiryDays`).
- Portal oturumu kiracıya bağlı değildir (bir hesap birden çok klinik/müşteri kaydına bağlıdır, AK-3). Kiracı/klinik/müşteri her istekte **bağ** (`linkId`) üzerinden sunucuda çözülür; token'da bağ listesi yoktur, böylece klinik erişimi kapatınca etki anında olur.
- Portal DTO'ları personel DTO'larını yeniden kullanmaz; her alan bu belgede seçilir.
- Enum alanları JSON'da **metin** (ADR-029 / KVKK uçlarıyla aynı).

## 2) Alan modeli

| Tablo | Anlam | Not |
|---|---|---|
| `OwnerAccounts` | Kişi başına tek hesap | `Email` benzersiz (trim + küçük harf; silinen hesapta boş, indeks yalnız dolu adresleri kapsar), `PasswordHash` opsiyonel (BCrypt, personelle aynı hasher), `DisplayName`, `Status` (`Active`/`Disabled`/`Deleted`), `CreatedAtUtc`, `LastLoginAtUtc`, `FailedSignInCount`, `LockedUntilUtc`, `DeletedAtUtc` |
| `OwnerAccountClientLinks` | Hesap ↔ `Client` bağı | `OwnerAccountId`, `TenantId`, `ClinicId` (daveti gönderen klinik; aydınlatma metni bu kliniğin), `ClientId`, `Status` (`Active`/`Closed`), `CreatedAtUtc`, `CreatedByUserId`, `ClosedAtUtc`, `ClosedByUserId` (hesap silmeyle kapanan bağda boş), `CloseReason` (`ClinicClosed`/`OwnerAccountDeleted`; aktif bağda boş), `DisclosureAcknowledgedAtUtc`. Bir müşteri kaydında **en fazla bir aktif bağ** (filtreli benzersiz indeks). Kapatılan bağ silinmez |
| `OwnerPortalInvites` | Davet | `TenantId`, `ClinicId`, `ClientId`, `Email` (gönderim anındaki müşteri e-postası), `TokenHash` (SHA-256; ham token yalnız e-postadadır, saklanmaz/loglanmaz), `Status` (`Pending`/`Accepted`/`Revoked`), `ExpiresAtUtc`, `CreatedAtUtc`, `CreatedByUserId`, `AcceptedAtUtc`, `AcceptedOwnerAccountId`, `RevokedAtUtc`, `RevokedByUserId` |
| `OwnerPortalCodes` | Tek kullanımlık e-posta kodu | `OwnerAccountId`, `Purpose` (`SignIn`/`PasswordReset`/`AccountDeletion`), `CodeHash` (kod satır kimliğiyle tuzlanmış SHA-256), `ExpiresAtUtc`, `FailedAttempts`, `ConsumedAtUtc`, `InvalidatedAtUtc` |
| `OwnerPortalRefreshTokens` | Portal oturumu | Personel `RefreshTokens` tablosundan **ayrı**; `TokenHash`, `ExpiresAtUtc`, `LastUsedAtUtc`, `RevokedAtUtc`, `RevokeReason`, `ReplacedByTokenHash`. IP/cihaz tutulmaz (veri azaltma) |
| `LegalAcceptances` (genişletildi) | ADR-029 kabul kaydı | Yeni `OwnerAccountId` sütunu; `UserId` ve `TenantId` artık boş olabilir. Satırda **ya** `UserId` **ya** `OwnerAccountId` dolu (CHECK). Personel kayıtları değişmez |

## 3) Güvenlik kuralları (tek yer: `Domain/OwnerPortal`)

| Kural | Değer | Yer |
|---|---|---|
| Davet uygunluğu | Peşin müşteri değil, e-postası dolu, **KVKK Ret değil** (ADR-025/031 K4). `RemindersOptedOut` daveti engellemez (ADR-031 K4 eki, 2026-11-01: davet işlemsel e-postadır) | `OwnerPortalInvitePolicy.CanInvite` |
| Yeni davet (2026-12-03 kullanıcı kuralı) | Uygunluk + **aktif bağı olan müşteriye hiçbir yoldan davet gitmez** (`OwnerPortal.AlreadyLinked`). **Personelin gönderdiği davet** (karttaki "Yeni davet gönder", yeni müşteri kaydındaki kutu) başka engel tanımaz: bekleyen davet varsa iptal edilir, yenisi gider (müşteri e-postayı silmiş olabilir). **Toplu davet** müşteriyi rahatsız etmesin diye yalnız hiç davet almamış ve hiç portala bağlanmamış müşteriye gider; bekleyen, süresi dolmuş, iptal edilmiş, kabul edilmiş davet ya da açık/kapalı bağ geçmişi olan müşteri atlanır (`OwnerPortal.PreviouslyInvited`, yalnız özet sayımında). Panel durumu (§4.1), tek davet (§4.2) ve toplu davet (§4.5) bu kuralı kullanır; gönderim tek yer `OwnerPortalInviteIssuer` | `OwnerPortalInvitePolicy.CanSendInvite`, `CanSendBulkInvite` |
| Davet | Tek kullanımlık, 7 gün; aynı müşteriye yeni davet önceki bekleyeni iptal eder; kabulde müşteri e-postası davet e-postasıyla hâlâ aynı ve müşteri hâlâ uygun olmalı (e-posta değişince eski davet geçersiz, K3) | `OwnerPortalInvite` |
| Kod | 6 hane, 10 dk, en fazla 5 yanlış deneme (sonra geçersiz), tek kullanımlık; yeni kod aynı amaçtaki eskisini geçersiz kılar; 60 sn içinde ikinci kod üretilmez | `OwnerPortalCode` |
| Kilit | Hesapta art arda **5** başarısız giriş (yanlış parola veya kod) → **15 dk** kilit; kilitliyken doğru bilgi de reddedilir; başarılı giriş sayacı sıfırlar | `OwnerAccount` |
| Parola | Personelle aynı güçlü parola kuralı (en az 8, büyük/küçük harf, rakam, özel karakter; en fazla 128) | `StrongPasswordRules` |
| Numaralandırma | Kod/şifre sıfırlama isteği hesap var/yok her durumda **204**; giriş hatası, kilit ve yanlış kod **aynı** yanıt: 401 `Portal.Auth.Unauthorized.InvalidCredentials` | Handler'lar |
| Hız sınırı (IP) | `portal-auth` 10/dk (anonim kimlik uçları), `portal-refresh` ~30/dk, `portal` 120/dk (oturumlu uçlar). Üçü de IP anahtarlıdır (hız sınırı kimlik doğrulamadan önce çalışır). **Hesap bazlı** koruma kilit + kod deneme hakkı + kod bekleme süresidir (veritabanında, `Domain/OwnerPortal`) | `RateLimitingExtensions` |
| Refresh | Her yenilemede döndürülür; iptal edilmiş token tekrar kullanılırsa hesabın **tüm** portal oturumları kapanır | `RefreshPortalSessionCommandHandler` |
| Sahiplik | Her bağ kapsamlı uç `OwnerPortalAccess.ResolveLinkAsync`: bağ bu hesaba ait, `Active`, kiracı aktif; değilse **404** `Portal.Links.NotFound` (başka hesabın/kiracının bağı ile ayırt edilemez) | `OwnerPortalAccess` |
| Denetim | AuditBehavior: davet oluşturma/iptal, bağ kapatma, davet kabulü, kod isteği, kodla/parolayla giriş, şifre sıfırlama, çıkış, hesap silme kodu ve hesap silme (`OwnerPortal.Account.*`), kabul, aydınlatma onayı, hatırlatma tercihi (§5.11) ve dilim B okuma uçları (`Portal.Read.*`, §6; içerik yazılmaz). Parola, token, `oneTimeCode` maskelenir. Portal isteklerinde `ActorUserId` boştur (personel kimliğiyle karışmaz); hedef `OwnerAccountId=...` | `AuditBehavior` |

## 4) Klinik paneli uçları [A]

Hepsi personel JWT, kiracı JWT `tenant_id`'den. İki izin (2026-12-03 kullanıcı kararı: davet resepsiyon ve hekimin de işi, yönetim yöneticide):

| İzin | Roller (`RolePermissionBindings`) | Uçlar |
|---|---|---|
| `OwnerPortal.Invite` | `Admin`, `Owner`, `ClinicAdmin`, `Veteriner`, `Sekreter` | §4.1 durum okuma, §4.2 tek davet, §4.5 `availability` |
| `OwnerPortal.Manage` | `Admin`, `Owner`, `ClinicAdmin` | §4.3 davet iptali, §4.4 erişimi kapatma, §4.5 `bulk-preview` ve `bulk`, gelen kutusu (§11.2) |

Davet uçları bileşik politika `OwnerPortal_InviteAccess` ile korunur: `OwnerPortal.Invite` **ya da** `OwnerPortal.Manage` yeter (yalnız `Manage` atanmış özel roller davet etmeye devam eder). Yeni izin rol bağlarına `DbMigrator -- seed` ile iner; roller kiracılar arası ortak olduğundan seed mevcut tüm kiracılara uygulanır, migration gerekmez. Kullanıcı yeni izni oturum yenilenince (yeni erişim belirteci) alır. Klinik ataması olan (tenant-wide olmayan) kullanıcı yalnız atandığı kliniğin daveti/bağı üzerinde işlem yapar (`Clinics.AccessDenied` 403).

### 4.1 `GET /api/v1/clients/{clientId}/portal-access`

Müşteri kartındaki "Portal" bölümü: bağ durumu ve davet listesi (son 20 davet, en yeni önce; müşteri başına küçük liste, sayfalama yok).

```json
{
  "clientId": "…",
  "canInvite": false,
  "inviteBlockedCode": "OwnerPortal.ClientOptedOut",
  "links": [
    { "linkId": "…", "clinicId": "…", "clinicName": "Merkez", "status": "Active", "accountEmail": "a@b.com",
      "linkedAtUtc": "2026-10-16T10:00:00Z", "closedAtUtc": null, "closeReason": null }
  ],
  "invites": [
    { "inviteId": "…", "clinicId": "…", "email": "a@b.com", "status": "Pending",
      "createdAtUtc": "…", "expiresAtUtc": "…", "acceptedAtUtc": null, "revokedAtUtc": null }
  ]
}
```

- `canInvite`: müşteri davet kuralına uyuyor **ve** aktif bağı yok (§3 "Yeni davet": bekleyen davet kartın "Yeni davet gönder" düğmesini kapatmaz). Değilse `inviteBlockedCode` (`OwnerPortal.ClientEmailMissing`, `OwnerPortal.ClientOptedOut`, `OwnerPortal.ClientNotInvitable`, `OwnerPortal.AlreadyLinked`). Paket portalı içermiyorsa (2026-11-16'dan beri tüm paketler içerir; bugün yalnız abonelik kaydı olmayan kiracı) önce `Subscriptions.FeatureNotInPlan`: yeni davet (§4.2) 403, bekleyen davetin önizleme ve kabulü (§5.2, §5.3) 404; mevcut bağda okuma kapanır, sahip hakları açık kalır (§12.1, `PLAN_FEATURES_API_CONTRACT.md`).
- Davet `status`: `Pending`, `Accepted`, `Revoked`, `Expired` (bekleyen ama süresi geçmiş; hesaplanır).
- Bağ `closeReason`: kapalı bağda `ClinicClosed` (personel kapattı), `OwnerAccountDeleted` (hasta sahibi hesabını sildi, §5.10), `ClientDeleted` (klinik müşteriyi sildi, ADR-054) ya da `ClientAnonymized` (klinik müşteriyi KVKK talebiyle anonimleştirdi, ADR-055; `CLIENT_ANONYMIZATION_API_CONTRACT.md`); aktif bağda `null`. Silinen hesabın bağında `accountEmail` `null` döner; tarih `closedAtUtc`dir.

### 4.2 `POST /api/v1/clients/{clientId}/portal-invites`

Gövde (opsiyonel): `{ "clinicId": "…" }`. Klinik **context-first**: JWT `clinic_id` / `X-Clinic-Id`; gövdedeki farklıysa 400 `OwnerPortal.ClinicContextMismatch`; hiçbiri yoksa 400 `OwnerPortal.ClinicRequired`.

- Davet e-postası **müşteri kaydındaki e-postaya** gider (outbox, mevcut MailKit hattı); bağlantı `{OwnerPortal:PortalBaseUrl}/invite?token=…` (boşsa `{App:FrontendBaseUrl}/portal`). Gövdede klinik adı (marka, AK-10).
- Ham token **yanıtta dönmez**; personel görmez.
- Personelin isteğidir (§3 "Yeni davet"): aynı müşterinin bekleyen daveti (süresi dolmuş ya da dolmamış) varsa iptal edilir, yeni davet onun yerine geçer. Yalnız aktif bağ engeller.
- Yeni müşteri kaydıyla davet (2026-12-03): panel önce müşteriyi oluşturur (`POST /api/v1/clients`), sonra bu ucu çağırır. İki ayrı izin ve iki ayrı denetim kaydıdır (`Client.Create`, `OwnerPortal.Invite.Create`); davet başarısız olursa müşteri kaydı kalır, panel nedeni gösterir.

Yanıt **200**: 4.1'deki `invites[]` öğesi şekli.

| Kod | HTTP | Durum |
|---|---|---|
| `Clients.NotFound` | 404 | Müşteri bu kiracıda yok |
| `OwnerPortal.ClientEmailMissing` | 409 | Müşteri kaydında e-posta yok |
| `OwnerPortal.ClientOptedOut` | 409 | KVKK Ret (ADR-025) — davet gitmez. Hatırlatma istememek engel değildir (K4 eki 2026-11-01) |
| `OwnerPortal.ClientNotInvitable` | 409 | Peşin müşteri (sistem kaydı) |
| `OwnerPortal.AlreadyLinked` | 409 | Müşterinin aktif portal bağı var |
| `OwnerPortal.ClinicPortalDisabled` | 409 | Klinikte portal kapalı (§12) |
| `Subscriptions.FeatureNotInPlan` | 403 | Paket portalı içermiyor (§12.1) |
| `OwnerPortal.ClinicRequired` / `OwnerPortal.ClinicContextMismatch` | 400 | Klinik bağlamı yok / uyuşmuyor |
| `OwnerPortal.ClinicInvalid` | 400 | Klinik bulunamadı veya pasif |
| `Clinics.AccessDenied` | 403 | Kliniğe atanmamış kullanıcı |
| `Tenants.ContextMissing` / `Tenants.TenantInactive` | 400 / 403 | Kiracı yok / pasif |

Abonelik salt okunurken yazma kapısı (`Subscriptions.*`) uygulanır.

### 4.3 `POST /api/v1/clients/{clientId}/portal-invites/{inviteId}/revoke`

Bekleyen daveti iptal eder. **204**. `OwnerPortal.InviteNotFound` (404), `OwnerPortal.InviteNotPending` (409: kabul edilmiş/iptal). Abonelik salt okunurken de çalışır.

### 4.4 `POST /api/v1/clients/{clientId}/portal-links/{linkId}/close`

Erişimi kapatır (tek tıkla, K3). Bağ `Closed` olur, silinmez; hasta sahibi o bağa ait uçlarda 404 alır, hesabı ve başka kliniklerdeki bağları açık kalır. **204**. `OwnerPortal.LinkNotFound` (404), `OwnerPortal.LinkAlreadyClosed` (409). Abonelik salt okunurken de çalışır (KVKK güvenli taraf).

### 4.5 Klinik düzeyinde davet: uygunluk ve toplu davet (2026-12-03 kullanıcı kararı)

Kök `api/v1/clinics/{clinicId}/portal-invites`; personel JWT; `availability` davet erişimi (`OwnerPortal.Invite` ya da `OwnerPortal.Manage`), `bulk-preview` ve `bulk` yalnız `OwnerPortal.Manage`. Rota kliniği aktif klinik bağlamıyla uyuşmazsa 400 `OwnerPortal.ClinicContextMismatch`. Klinik kapısı §4.2 ile aynıdır (tek yer `OwnerPortalInviteIssuer.ResolveClinicAsync`): paket (`Subscriptions.FeatureNotInPlan` 403), klinik aktif (`OwnerPortal.ClinicInvalid` 400), atama (`Clinics.AccessDenied` 403), klinik portalı açık (`OwnerPortal.ClinicPortalDisabled` 409).

**`GET …/availability`** — yeni müşteri formundaki "Portal daveti gönder" kutusu. Yanıt `{ "clinicId": "…", "canInvite": true, "blockedCode": null }`. Paket ve klinik ayarı engelse **200** ile `canInvite=false`, `blockedCode` = `Subscriptions.FeatureNotInPlan` | `OwnerPortal.ClinicPortalDisabled`; bağlam/erişim hataları hata olarak döner. Müşteriye özgü kural (e-posta, KVKK Ret, bağ) burada yoktur; kayıttan sonra §4.2 uygular.

**`GET …/bulk-preview`** — toplu davetten önce özet:

```json
{ "clinicId": "…", "eligibleCount": 42,
  "skipped": { "emailMissing": 30, "kvkkDeclined": 2, "previouslyInvited": 17 },
  "maxPerRequest": 200 }
```

**`POST …/bulk`** (gövde yok) — hiç davet almamış uygun müşterilere davet gönderir. Yanıt **200** `{ "clinicId": "…", "sentCount": 42, "remainingCount": 0, "skipped": { … } }`.

- Aday: kiracının peşin olmayan, silinmemiş, anonimleştirilmemiş müşterileri (müşteri kiracı geneli; davet ve bağ bu kliniğe yazılır, §4.2 ile aynı). Her müşteri §3 "Yeni davet" toplu kuralına (`CanSendBulkInvite`) girer; atlanan ilk uymadığı kurala sayılır (`emailMissing` → `kvkkDeclined` → `previouslyInvited`). `previouslyInvited`: kiracıda bu müşteriye herhangi bir klinikten, herhangi bir durumda davet yazılmış ya da portal bağı kurulmuş (bağlı müşteriler de burada sayılır).
- **Tekrar çalıştırılabilir:** davet edilen müşteri bir sonraki çağrıda `previouslyInvited` olarak atlanır; aynı kişiye ikinci toplu davet gitmez. Mevcut davetlere (bekleyen, süresi dolmuş) dokunulmaz; yenisini personel karttan gönderir.
- **Hız:** bir istekte en çok `maxPerRequest` (200) davet, en eski kayıt önce; fazlası `remainingCount` olarak döner, istek yeniden çağrılınca gider. Uç `portal-bulk-invite` hız sınırında (kullanıcı başına 10 dakikada 5 istek; 429 `RateLimit.Exceeded`). E-postalar outbox'a yazılır ve `OutboxProcessor` partileriyle gider (`Outbox:BatchSize` × `LoopIntervalSeconds`, varsayılan 50 / 5 sn).
- Davetler ve e-postalar tek kayıtta yazılır. Ham token yanıtta dönmez.
- Denetim: `OwnerPortal.Invite.Bulk`, hedef `ClinicId=…` (tek tek davetler ayrıca `OwnerPortalInvites` satırında `CreatedByUserId` ile durur). Abonelik salt okunurken yazma kapısı uygulanır.

## 5) Portal uçları — Dilim A [A]

Anonim uçlar `[AllowAnonymous]` + `portal-auth` hız sınırı. Oturumlu uçlar portal şeması + `portal` hız sınırı.

### 5.1 Token yanıtı (`PortalAuthTokensDto`)

```json
{ "accessToken": "…", "accessTokenExpiresAtUtc": "…", "refreshToken": "…", "refreshTokenExpiresAtUtc": "…" }
```

### 5.2 `GET /api/portal/v1/invites/{token}` (anonim)

Davet önizlemesi.

```json
{ "clinicName": "Merkez", "emailMasked": "a***@example.com", "expiresAtUtc": "…", "hasAccount": false,
  "requiredLegalDocuments": [ { "documentType": "PortalTerms", "version": "0.1" }, { "documentType": "PortalPrivacy", "version": "0.1" } ] }
```

- `hasAccount`: bu e-postayla portal hesabı var (davet kabulü mevcut hesaba bağlanır). Bilgi yalnız e-postaya giden token sahibine görünür.
- `requiredLegalDocuments`: hesap yoksa iki portal belgesi; varsa yalnız bekleyenler.
- Geçersiz/süresi dolmuş/iptal/kullanılmış davet, değişmiş müşteri e-postası veya sonradan uygunluğunu yitirmiş müşteri: **404** `Portal.Invites.NotFound` (sebep ayırt edilmez).

### 5.3 `POST /api/portal/v1/invites/{token}/accept` (anonim)

```json
{ "displayName": "Ayşe", "password": "…", "acceptedLegalDocuments": [ { "documentType": "PortalTerms", "version": "0.1" }, { "documentType": "PortalPrivacy", "version": "0.1" } ] }
```

- Hesap yoksa oluşturulur (`displayName` boşsa müşteri adı; `password` **opsiyonel**: verilirse güçlü parola kuralı, verilmezse kodla giriş). Hesap varsa davet ona bağlanır; `password` yalnız hesabın parolası yoksa belirlenir.
- E-posta kontrolü davet bağlantısının kendisidir (bağlantı müşteri e-postasına gider; v0'da SMS yok, AK-6). Ayrıca kod istenmez.
- Bekleyen portal belgelerinin güncel sürümü zorunlu (ADR-029 mekanizması; satır `OwnerAccountId` ile).
- Tek işlemde: hesap, bağ (`Active`, davetin klinik/kiracı/müşterisi), davet `Accepted`, kabul satırları, oturum. Başarısızsa hiçbiri kalmaz.

Yanıt **200**: `{ "linkId": "…", …PortalAuthTokensDto }`.

| Kod | HTTP | Durum |
|---|---|---|
| `Portal.Invites.NotFound` | 404 | 5.2 ile aynı |
| `LegalAcceptances.Required` / `LegalAcceptances.VersionOutdated` | 400 / 409 | ADR-029 ile aynı |
| `Portal.Invites.PasswordAlreadySet` | 409 | Mevcut hesabın parolası var; gövdede parola gönderilmemeli |
| `OwnerPortal.AlreadyLinked` | 409 | Müşteri bu arada başka hesaba bağlandı |
| (validation) | 400 | Zayıf parola, `displayName` > 100 |

### 5.4 Kodla giriş

`POST /api/portal/v1/auth/code` — `{ "email": "…" }` → **204** her durumda. Hesap varsa ve aktifse, bekleme süresi dışındaysa 6 haneli kod e-postayla gider.

`POST /api/portal/v1/auth/code/verify` — `{ "email": "…", "oneTimeCode": "123456" }` → **200** `PortalAuthTokensDto`; aksi **401** `Portal.Auth.Unauthorized.InvalidCredentials` (hesap yok, kod yanlış/süresi dolmuş/kullanılmış, deneme hakkı bitti, hesap kilitli).

### 5.5 Parolayla giriş

`POST /api/portal/v1/auth/login` — `{ "email": "…", "password": "…" }` → **200** `PortalAuthTokensDto`; aksi **401** `Portal.Auth.Unauthorized.InvalidCredentials` (parolası olmayan hesap dahil).

### 5.6 Parola sıfırlama (kod ile)

`POST /api/portal/v1/auth/password-reset` — `{ "email": "…" }` → **204** her durumda (kod amacı `PasswordReset`).

`POST /api/portal/v1/auth/password-reset/confirm` — `{ "email": "…", "oneTimeCode": "123456", "newPassword": "…" }` → **204**. Başarıda parola yazılır, kilit sıfırlanır, hesabın **tüm portal oturumları kapanır**. Kod/kilit hatası **401** `Portal.Auth.Unauthorized.InvalidCredentials`; zayıf parola 400 (validation). Parolası olmayan hesap bu akışla parola belirleyebilir.

### 5.7 Oturum

| Uç | Gövde | Yanıt |
|---|---|---|
| `POST /api/portal/v1/auth/refresh` (anonim, `portal-refresh`) | `{ "refreshToken": "…" }` | 200 `PortalAuthTokensDto`; 401 `Portal.Auth.Unauthorized.InvalidRefreshToken` (yok/süresi dolmuş/hesap pasif), 401 `Portal.Auth.Unauthorized.RefreshTokenReused` (tüm oturumlar kapatıldı) |
| `POST /api/portal/v1/auth/logout` | `{ "refreshToken": "…" }` | 204 (başka hesabın token'ı veya boş gövde no-op) |
| `POST /api/portal/v1/auth/logout-all` | — | 204, hesabın tüm portal oturumları ("tüm cihazlardan çıkış") |

Access token kısa ömürlüdür; çıkışta sunucu access token'ı kara listeye almaz (en fazla 15 dk geçerli kalır, personel deseniyle aynı).

### 5.8 `GET /api/portal/v1/me`

```json
{ "id": "…", "email": "a@b.com", "displayName": "Ayşe", "hasPassword": false,
  "links": [ { "linkId": "…", "clinicId": "…", "clinicName": "Merkez", "clientFullName": "Ayşe Yılmaz" } ] }
```

`links`: yalnız aktif bağlar, aktif kiracılarda. v0 istemcisi tek klinik gösterebilir (AK-3 notu); model çoklu.

### 5.9 Hukuki kabul ve aydınlatma (ADR-029 genişletmesi, ADR-031 K4)

Belge türleri (`documentType`, tek yer `LegalDocumentCatalog`):

| `documentType` | Belge | Kim | Sürüm |
|---|---|---|---|
| `PortalTerms` | Kullanım Şartları — hasta sahibi varyantı | Her portal hesabı | `0.1` (taslak) |
| `PortalPrivacy` | Gizlilik Politikası — hasta sahibi varyantı | Her portal hesabı | `0.1` (taslak) |

Personel belgeleri (`Terms`, `Privacy`, `DataProcessing`) ve personel uçları değişmedi; `GET /api/v1/public/legal-documents` yine yalnız personel belgelerini döner. Portal belgesi kabul satırında `OwnerAccountId` dolu, `UserId` ve `TenantId` boştur (hesap kiracılar üstüdür).

`GET /api/portal/v1/legal-documents` (anonim) → `[{ "documentType": "PortalTerms", "version": "0.1" }, { "documentType": "PortalPrivacy", "version": "0.1" }]`.

`GET /api/portal/v1/me/legal-acceptances`:

```json
{ "requiresAcceptance": true,
  "pendingDocuments": [ { "documentType": "PortalTerms", "version": "0.1" } ],
  "pendingClinicDisclosures": [ { "linkId": "…", "clinicId": "…", "clinicName": "Merkez" } ] }
```

- `requiresAcceptance`: bekleyen belge var. `pendingClinicDisclosures`: aydınlatma metni henüz onaylanmamış aktif bağlar. İstemci ikisi boşalana dek portalı engeller (sunucu diğer uçları engellemez; ADR-029 madde 5 ile aynı).

`POST /api/portal/v1/me/legal-acceptances` — `{ "documents": [ … ] }`. Personel ucuyla aynı kurallar: bekleyen her belge için yeni satır; gerekmeyen/güncel olanlar yok sayılır; eksik → 400 `LegalAcceptances.Required`; eski sürüm → 409 `LegalAcceptances.VersionOutdated`. Yanıt 200, GET ile aynı şekil.

`GET /api/portal/v1/links/{linkId}/clinic-disclosure` — kliniğin aydınlatma metni (mevcut `kvkk-disclosure-template` kaydı; yoksa adres/telefon/e-postası klinik kaydından doldurulmuş varsayılan, bkz. `KVKK_CONSENT_API_CONTRACT.md` §2b):

```json
{ "linkId": "…", "clinicId": "…", "clinicName": "Merkez", "text": "…", "isDefault": true, "acknowledgedAtUtc": null }
```

`{{clinicName}}`, `{{clientName}}`, `{{date}}` yer tutucuları **sunucuda** doldurulur (tarih İstanbul günü, `dd.MM.yyyy`).

`POST /api/portal/v1/links/{linkId}/clinic-disclosure/acknowledge` → **204**; ilk onay zamanı bağa yazılır, tekrar çağrı değiştirmez (bilgilendirme kaydı; açık rıza değildir).

Hatalar: bağ bu hesabın değil/kapalı → 404 `Portal.Links.NotFound`.

### 5.10 Hesap silme (ADR-041 seçenek C)

Yalnız hesap sahibi, oturumlu portaldan. Personel hasta sahibinin hesabını silemez; personelin aracı bağ kapatmadır (§4.4).

`POST /api/portal/v1/me/deletion-code` → **204**. Hesabın e-postasına 6 haneli onay kodu gider (amaç `AccountDeletion`; süre, deneme ve bekleme kuralları §3 "Kod" ile aynı). Bekleme süresindeyse yeni kod gitmez, yanıt yine 204. Parolalı hesapta da kod istenir.

`DELETE /api/portal/v1/me` — `{ "oneTimeCode": "123456" }` → **204**. Tek kayıtta:

- Hesap anonimleşir: e-posta, parola özeti ve son giriş boşalır, görünen ad "Silinmiş hesap", durum `Deleted`, `DeletedAtUtc` yazılır. `Id` ve `CreatedAtUtc` kalır.
- Hesabın tüm oturumları (`OwnerPortalRefreshTokens`) ve kodları (`OwnerPortalCodes`) fiziksel olarak silinir.
- Tüm kiracılardaki aktif bağlar `Closed` olur, `CloseReason = OwnerAccountDeleted`, `ClosedByUserId` boş. Bağ satırı ve aydınlatma onay zamanı kalır.
- Eski adrese tek bir onay e-postası outbox'a yazılır (klinik ve hayvan bilgisi yok).
- Kalanlar: klinik kayıtları, `LegalAcceptances` (hesap kimliğiyle), davetler (`OwnerPortalInvites`), denetim kayıtları.

Sonrası: silinen hesap pasiftir. Giriş, kod isteği, yenileme ve parola sıfırlama hesap yokmuş gibi yanıtlanır (§5.4–5.7). Kalan erişim jetonuyla `me` 401 `Portal.Auth.Unauthorized.AccountUnavailable`, bağ kapsamlı uçlar 401 döner. Aynı e-postaya yeni davet yeni hesap açar; eski bağlar geri açılmaz.

| Kod | HTTP | Durum |
|---|---|---|
| `Portal.Account.DeletionCodeInvalid` | 400 | Kod yanlış, süresi dolmuş, kullanılmış ya da deneme hakkı bitmiş (yanlış deneme kodda sayılır) |
| `Validation.FluentValidation` | 400 | `oneTimeCode` boş ya da 20 karakterden uzun |
| `Portal.Auth.Unauthorized.AccountUnavailable` | 401 | Oturumdaki hesap pasif ya da silinmiş |

### 5.11 Hatırlatma tercihi (APPT-014)

Hasta sahibi, bağın müşteri kaydı için otomatik aşı/randevu hatırlatmalarını kendisi kapatıp açar. Ayrı alan yoktur: tercih müşteri kaydındaki **`RemindersOptedOut`** bayrağıdır (personelin müşteri formunda değiştirdiği ve KVKK Ret'in açtığı bayrak; ADR-025). Aday dışlama yine tek yerdedir (`Client.AcceptsReminders`, hatırlatma işleyicisi). Bağ başınadır: hesabın her klinikteki müşteri kaydı ayrı tercih taşır. **Migration yoktur.**

`GET /api/portal/v1/links/{linkId}/reminder-preferences` → 200:

```json
{ "remindersOptedOut": false, "canEnableReminders": true }
```

`PUT /api/portal/v1/links/{linkId}/reminder-preferences` — `{ "remindersOptedOut": true }` → 200, GET ile aynı şekil (yazımdan sonraki değer).

- `remindersOptedOut: true` = hatırlatma gönderilmez. Kapatma her zaman serbesttir.
- `canEnableReminders: false` = müşterinin klinikte KVKK açık rıza kaydı **Ret**; sahip hatırlatmayı portaldan açamaz (Ret hatırlatmayı kapatır; portal tercihi imzalı rıza kaydının yerine geçmez, bayrağı klinik açar). Kural tek yerde: `Client.SetRemindersOptedOutByOwner` / `Client.OwnerCanEnableReminders`.
- Değer değişmezse kayıt güncellenmez (200 döner). Kiracı aboneliği salt okunur olsa da yazım kabul edilir (hatırlatmayı durdurmak sahibin hakkı).
- Denetim: `Portal.Read.ReminderPreferences` (GET), `Portal.ReminderPreferences.Update` (PUT); hedef `OwnerAccountId=…;LinkId=…`, `ActorUserId` boş.
- Davet kuralıyla ilişkisi (§3): `RemindersOptedOut` daveti **engellemez** (ADR-031 K4 eki, 2026-11-01; önceki sürümde engelliyordu). Hatırlatmayı kapatan sahip portalı kullanmaya devam eder; bağ kapatılırsa klinik bayrağa dokunmadan yeniden davet edebilir. KVKK Ret yine engeller.

| Kod | HTTP | Durum |
|---|---|---|
| `Clients.RemindersKvkkDeclined` | 409 | KVKK Ret kaydı varken `remindersOptedOut: false` |
| `Clients.ConcurrencyConflict` | 409 | Kayıt aynı anda klinikte değişti; yeniden okuyup tekrar deneyin |
| `Validation.FluentValidation` | 400 | `remindersOptedOut` yok |
| `Portal.Links.NotFound` | 404 | Bağ bu hesabın değil, kapalı ya da kiracı pasif |

## 6) Portal uçları — Dilim B [B] (salt okunur)

Ortak kurallar:

- Tüm uçlar oturumlu (`PortalBearer`, `PortalOwner` politikası), `portal` hız sınırı (IP, 120/dk), yalnız `GET`. Personel token'ı **401**.
- Her uç **`OwnerPortalAccess.ResolveLinkAsync(ownerAccountId, linkId)` ile başlar**; sorgular bağın `TenantId` + `ClientId` filtresiyle çalışır. Klinik bilgisi ve bakiye ayrıca bağın `ClinicId`'siyle sınırlıdır; hayvan, randevu ve aşı müşterinin kiracıdaki tüm kayıtlarıdır (müşteri kiracı düzeyindedir; randevuda `clinicName` döner).
- Genel arama/liste ucu yoktur; yalnız bağ ve hayvan kimliğiyle erişim.
- Başka hesabın, kapalı ya da pasif kiracıdaki bağ: **404** `Portal.Links.NotFound`. Bağın müşterisine ait olmayan (başka müşterinin/kiracının ya da hiç olmayan) hayvan: **404** `Portal.Pets.NotFound`. İkisi de sebebini ayırt etmez.
- **Okuma denetim kaydı:** her istek (başarılı veya değil) `AuditLogs`'a yazılır: eylem `Portal.Read.*` (tablo aşağıda), hedef `OwnerAccountId=…;LinkId=…[;PetId=…]`, `ActorUserId` boş. `RequestPayload` yalnız istek parametreleridir (kimlikler, `scope`, `page`, `pageSize`); **yanıt içeriği yazılmaz** (K4).
- **Ayrı DTO:** personel DTO'ları kullanılmaz. Şu alanlar **hiçbir yanıtta yoktur**: `tenantId`, `rowVersion`/`mutationSequence`, kullanıcı kimlikleri (`createdByUserId` vb.), not alanları (`notes`, hayvan uyarı notu, iptal/gelmedi gerekçesi, ödeme notu), muayene/reçete/tedavi verisi, ücret kalemi ve açıklaması. Lab ve görüntüleme yalnız hekim paylaşınca, yalnız §15 alanlarıyla döner (AK-8 eki, 2026-12-03); muayene notu hiçbir uçta yoktur.
- Enum alanları metin. Tarih-saat alanları (`…Utc`) UTC'dir; veritabanından okunduğu için personel API'leriyle aynı biçimde **`Z` soneki olmadan** döner (ör. `2026-10-19T05:48:39.0565737`), istemci UTC kabul eder. Takvim tarihi `yyyy-MM-dd`, saat `HH:mm:ss`. Tutarlar sayı, iki ondalık.
- Örnek yanıtlar entegrasyon testindeki gerçek yanıtlardan alınmıştır (kimlikler kısaltıldı).
- **Vefat:** vefat eden hayvan listede `status: "Deceased"` ile görünür; aşı geçmişi döner, **yaklaşan/gecikmiş aşı listesi boştur** (ADR-028 kuralı: vefat eden hastanın aşısı ne gecikmiş ne yaklaşan sayılır; `Pet.ReceivesCare`, ADR-020 S5 / ADR-025).
- İptal edilmiş randevu listeden düşmez, `status: "Cancelled"` ile gelir. **İptal edilmiş aşı portalda hiç dönmez** (kullanıcı kararı 2026-11-16, ADR-043 açık sorusu; kural tek yerde `PortalVaccinationsForPetSpec`); panel davranışı değişmedi.

| Uç | Denetim eylemi | Sayfalama |
|---|---|---|
| `GET /api/portal/v1/links/{linkId}/clinic` | `Portal.Read.Clinic` | — |
| `GET /api/portal/v1/links/{linkId}/pets` | `Portal.Read.Pets` | yok (müşteri başına küçük liste) |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}` | `Portal.Read.Pet` | — |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/vaccinations` | `Portal.Read.Vaccinations` | yok |
| `GET /api/portal/v1/links/{linkId}/appointments?scope=upcoming\|past&page=1&pageSize=20&includeOlder=false` | `Portal.Read.Appointments` | `page` ≥ 1, `pageSize` 1–50 (varsayılan 20) |
| `GET /api/portal/v1/links/{linkId}/balance` | `Portal.Read.Balance` | — |
| `GET /api/portal/v1/links/{linkId}/payments?page=1&pageSize=20` | `Portal.Read.Payments` | `page` ≥ 1, `pageSize` 1–50 (varsayılan 20) |

### 6.1 `GET /links/{linkId}/clinic`

Bağın kliniği (daveti gönderen klinik; AK-10 marka). Alanlar `Clinic` kaydındaki mevcut alanlardır; boş olan `null` döner. `workingHours` kliniğin tanımlı haftalık satırlarıdır (Pazartesi → Pazar); tanım yoksa boş dizi. Açık günde `opensAt`/`closesAt` dolu, mola opsiyonel; kapalı günde saatler `null`.

```json
{
  "clinicId": "982daa08-…", "name": "Merkez", "city": "Ankara",
  "phone": null, "email": null, "address": null,
  "workingHours": [
    { "dayOfWeek": "Monday", "isClosed": false, "opensAt": "09:00:00", "closesAt": "18:00:00", "breakStartsAt": "12:30:00", "breakEndsAt": "13:30:00" },
    { "dayOfWeek": "Sunday", "isClosed": true, "opensAt": null, "closesAt": null, "breakStartsAt": null, "breakEndsAt": null }
  ]
}
```

### 6.2 `GET /links/{linkId}/pets` ve `/pets/{petId}`

Liste: bağın müşterisinin hayvanları, önce `Active`, sonra ada göre.

```json
[
  { "petId": "6930f4f1-…", "name": "Pamuk", "speciesName": "Kedi", "breedName": "Tekir", "gender": "Female",
    "birthDate": "2022-03-01", "microchipNumber": "900000000000001", "weightKg": 4.20, "status": "Active" },
  { "petId": "222845f5-…", "name": "Boncuk", "speciesName": "Kedi", "breedName": null, "gender": null,
    "birthDate": null, "microchipNumber": null, "weightKg": null, "status": "Deceased" }
]
```

Detay örneği:

```json
{ "petId": "6930f4f1-…", "name": "Pamuk", "speciesName": "Kedi", "breedName": "Tekir", "gender": "Female",
  "birthDate": "2022-03-01", "microchipNumber": "900000000000001", "weightKg": 4.20, "status": "Active",
  "isNeutered": true, "colorName": "Siyah" }
```

- `breedName`: katalog ırkı varsa onun adı, yoksa serbest metin ırk; ikisi de yoksa `null`. `gender`: `Male`/`Female`/`null`. `status`: `Active`/`Deceased`. `weightKg`: listede hasta profilindeki kilo; ayrıntıda (`GET …/pets/{petId}`) son kilo ölçülmüş muayenenin kilosu, yoksa profil kilosu (kg; 2026-11-22) veya `null`.

Detay: liste öğesi + `isNeutered` (bool?; `null` = bilinmiyor), `colorName` (katalog rengi veya `null`). Karne/küpe ve özel protokol numarası, uyarı bayrakları/notu, klinik notu, vefat tarihi **dönmez**.

### 6.3 `GET /links/{linkId}/pets/{petId}/vaccinations`

```json
{
  "history": [
    { "vaccinationId": "5f292872-…", "vaccineName": "Karma", "status": "Applied", "appliedAtUtc": "2026-09-16T05:48:39.0565737", "dueAtUtc": null }
  ],
  "upcoming": [
    { "vaccinationId": "d65bcb83-…", "vaccineName": "Karma", "dueAtUtc": "2026-10-13T05:48:39.0565737", "isOverdue": true },
    { "vaccinationId": "ee6c744b-…", "vaccineName": "Kuduz", "dueAtUtc": "2026-11-05T05:48:39.0565737", "isOverdue": false }
  ]
}
```

- `history`: `Applied` kayıtlar (iptal edilen aşı dönmez); en yeni önce (uygulama tarihi, yoksa vade, yoksa oluşturma zamanı).
- `upcoming`: `Scheduled` kayıtlar ve uygulanmış aşının karşılanmamış sonraki tarihi (aynı aşı sonra uygulanmamış ya da planlanmamış; `VaccinationDueRule`, 2026-11-22, planlı kayıt 2026-11-23), vadeye göre artan (vadesiz planlı kayıt sonda, `dueAtUtc: null`, `isOverdue: false`). 1 aydan eski gecikmiş de döner (ADR-028 eki, 2026-11-30: 1 ay sınırı yalnız uyarılarda).
- `isOverdue`: **ADR-028 gün bazlı tanım, tek kural `VaccinationDueRule`**: vade İstanbul gününün başından (UTC) önceyse gecikmiş; bugün vadesi olan aşı saati geçse de gecikmiş değildir.
- Vefat eden hayvanda `upcoming` boş (ortak kurallar).

### 6.4 `GET /links/{linkId}/appointments`

`scope` (büyük/küçük harf duyarsız, varsayılan `upcoming`):

- `upcoming`: `scheduledAtUtc` ≥ istek anı, artan.
- `past`: istek anından önce, azalan. Varsayılan son 12 ay (`scheduledAtUtc` ≥ istek anı − 12 ay); `includeOlder=true` ile tarih sınırı kalkar, tamamı sayfalı gelir (2026-11-30, veri gizlenmez kuralı; portal "Daha eskileri göster"). `upcoming`da `includeOlder` etkisizdir.

Tüm durumlar döner (`Scheduled`, `Completed`, `Cancelled`, `NoShow`).

```json
{
  "items": [
    { "appointmentId": "ffcfd93c-…", "petId": "6930f4f1-…", "petName": "Pamuk", "clinicId": "982daa08-…", "clinicName": "Merkez",
      "scheduledAtUtc": "2026-10-19T05:48:39.0565737", "durationMinutes": 30, "appointmentType": "Vaccination", "status": "Scheduled" },
    { "appointmentId": "646c1b64-…", "petId": "6930f4f1-…", "petName": "Pamuk", "clinicId": "788caac5-…", "clinicName": "Şube",
      "scheduledAtUtc": "2026-10-21T05:48:39.0565737", "durationMinutes": 30, "appointmentType": "Other", "status": "Cancelled" }
  ],
  "page": 1, "pageSize": 20, "totalItems": 2, "totalPages": 1
}
```

`appointmentType`: `Examination`, `Vaccination`, `Checkup`, `Surgery`, `Grooming`, `Consultation`, `Other`. Randevu notu dönmez.

Takvime ekle (TIER-020): satırda `googleCalendarUrl` (planlı ve saati gelmemiş randevuda dolu, diğerlerinde `null`) ve
`GET /links/{linkId}/appointments/{appointmentId}/calendar.ics` (.ics; değilse 404 `Portal.Appointments.NotFound`).
Ayrıntı `APPOINTMENT_OWNER_LINK_API_CONTRACT.md` §8.

### 6.5 `GET /links/{linkId}/balance` ve `/payments`

Yalnız tutar/durum (AK-9); online ödeme yok. **Bağın kliniğiyle sınırlıdır**; iptal edilmiş ücret ve ödeme sayılmaz. Hesap klinik panelindeki müşteri bakiyesiyle **aynı kuraldır** (`ClientBalanceTotals`, `GET /api/v1/clients/{id}/balance` ile ortak):

```json
{ "clinicId": "982daa08-…", "currency": "TRY", "totalCharged": 1500.00, "totalPaid": 1000.00, "outstanding": 500.00,
  "unallocatedPaymentsAmount": 200.00, "lastPaymentAtUtc": "2026-10-14T05:48:39.0565737" }
```

- `totalCharged`: ücretlerin toplamı; `totalPaid`: ücretlere tahsis edilmiş ödeme; `outstanding` = `totalCharged` − `totalPaid`.
- `unallocatedPaymentsAmount`: hiçbir ücrete bağlanmamış (eski kayıt) TRY ödemelerin toplamı; personel bakiyesindeki "bağlanmamış ödeme" ile aynı. `outstanding`'den düşülmez.
- `lastPaymentAtUtc`: bu klinikteki son ödeme; yoksa `null`.
- `openCharges` (2026-11-30, süreç denetimi 57): borcun dökümü — ödenmemiş ya da kısmi ödenmiş ücretler, en eski önce: `{ chargedAtUtc, petName?, amount, paidAmount, remainingAmount }`. `remainingAmount` toplamı `outstanding`a eşittir. Kalem açıklaması (iç metin, aşağıdaki kural), ücret kimliği, not, personel ve ödeme tahsisi dönmez; online ödeme yine yok (AK-9). Ürün notu: ADR-031 tablosunda "fatura/ekstre" kapsam dışıdır; bu döküm ekstre değil, borcun hangi ücretlerden geldiğini gösteren satırlardır.

Ödeme geçmişi `GET /links/{linkId}/payments` — en yeni önce, satırda yalnız tarih/tutar/yöntem:

```json
{ "items": [
    { "paidAtUtc": "2026-10-14T05:48:39.0565737", "amount": 1000.00, "currency": "TRY", "method": "Card" },
    { "paidAtUtc": "2026-09-06T05:48:39.0565737", "amount": 200.00, "currency": "TRY", "method": "Cash" } ],
  "page": 1, "pageSize": 20, "totalItems": 2, "totalPages": 1 }
```

`method`: `Cash`, `Card`, `Transfer`. Ödeme kimliği, not, tahsis ve kalem bilgisi dönmez.

### 6.6 v1 (uç yok)

| Uç | Not |
|---|---|
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/prescriptions` **[v1]** | AK-8 (b) kapsamında; ADR-031 aşamalı teslimde v1. Taslak şekil `[{ prescriptionId, issuedAtUtc, items: [{ name, dosageText }] }]`, klinik bazlı açma anahtarı + hukuki görüş (AK-5) |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/treatments` **[v1]** | aynı; taslak `[{ treatmentId, title, startedOn, followUpOn }]`; muayene notu/lab/görüntü **yok** (AK-8) |

### 6.7 Hatalar

| Kod | HTTP | Durum |
|---|---|---|
| `Portal.Links.NotFound` | 404 | Bağ bu hesabın değil, kapalı ya da kiracı pasif |
| `Portal.Pets.NotFound` | 404 | Hayvan bağın müşterisine ait değil |
| `Portal.Auth.Unauthorized.AccountUnavailable` | 401 | Oturumdaki hesap pasif |
| `Validation.FluentValidation` | 400 | `scope` `upcoming`/`past` dışı, `page` < 1, `pageSize` 1–50 dışı; alan hataları `errors.scope` / `errors.page` / `errors.pageSize` |
| — | 401 | Token yok, personel token'ı veya süresi dolmuş portal token'ı |
| — | 429 | `portal` hız sınırı |

## 7) Uç tablosu (özet)

| Yöntem | Yol | Dilim | Kimlik |
|---|---|---|---|
| GET | `/api/v1/clients/{clientId}/portal-access` | A | Personel + `OwnerPortal.Invite` ya da `OwnerPortal.Manage` |
| POST | `/api/v1/clients/{clientId}/portal-invites` | A | Personel + `OwnerPortal.Invite` ya da `OwnerPortal.Manage` |
| POST | `/api/v1/clients/{clientId}/portal-invites/{inviteId}/revoke` | A | Personel + `OwnerPortal.Manage` |
| POST | `/api/v1/clients/{clientId}/portal-links/{linkId}/close` | A | Personel + `OwnerPortal.Manage` |
| GET | `/api/v1/clinics/{clinicId}/portal-invites/availability` | §4.5 | Personel + `OwnerPortal.Invite` ya da `OwnerPortal.Manage` |
| GET | `/api/v1/clinics/{clinicId}/portal-invites/bulk-preview` | §4.5 | Personel + `OwnerPortal.Manage` |
| POST | `/api/v1/clinics/{clinicId}/portal-invites/bulk` | §4.5 | Personel + `OwnerPortal.Manage`, `portal-bulk-invite` hız sınırı |
| GET | `/api/portal/v1/legal-documents` | A | Anonim |
| GET | `/api/portal/v1/invites/{token}` | A | Anonim |
| POST | `/api/portal/v1/invites/{token}/accept` | A | Anonim |
| POST | `/api/portal/v1/auth/code` | A | Anonim |
| POST | `/api/portal/v1/auth/code/verify` | A | Anonim |
| POST | `/api/portal/v1/auth/login` | A | Anonim |
| POST | `/api/portal/v1/auth/password-reset` | A | Anonim |
| POST | `/api/portal/v1/auth/password-reset/confirm` | A | Anonim |
| POST | `/api/portal/v1/auth/refresh` | A | Anonim (refresh token) |
| POST | `/api/portal/v1/auth/logout` | A | Portal |
| POST | `/api/portal/v1/auth/logout-all` | A | Portal |
| GET | `/api/portal/v1/me` | A | Portal |
| POST | `/api/portal/v1/me/deletion-code` | A | Portal |
| DELETE | `/api/portal/v1/me` | A | Portal |
| GET/POST | `/api/portal/v1/me/legal-acceptances` | A | Portal |
| GET | `/api/portal/v1/links/{linkId}/clinic-disclosure` | A | Portal |
| POST | `/api/portal/v1/links/{linkId}/clinic-disclosure/acknowledge` | A | Portal |
| GET/PUT | `/api/portal/v1/links/{linkId}/reminder-preferences` | A (APPT-014) | Portal |
| GET | `/api/portal/v1/links/{linkId}/clinic`, `/pets`, `/pets/{petId}`, `/appointments`, `/pets/{petId}/vaccinations`, `/balance`, `/payments` | B | Portal |
| GET | `/api/portal/v1/links/{linkId}/pets/{petId}/prescriptions`, `/treatments` | v1 | Portal |
| GET | `/api/portal/v1/links/{linkId}/pets/{petId}/results`, `…/results/lab/{resultId}`, `…/results/imaging/{resultId}`, `…/results/{kind}/{resultId}/files/{fileId}/content` | §15 (PORTAL-012) | Portal |

## 8) Yapılandırma (`OwnerPortal` bölümü)

| Anahtar | Varsayılan | Not |
|---|---|---|
| `Audience` | `Backend.Veteriner.Portal` | `Jwt:Audience`'tan farklı olmalı |
| `AccessTokenMinutes` | 15 | |
| `RefreshTokenDays` | 30 | |
| `InviteExpiryDays` | 7 | ADR-031 K3 |
| `PortalBaseUrl` | boş → `{App:FrontendBaseUrl}/portal` | Davet bağlantısı kökü |

## 9) Kapsam dışı (v0)

SMS ve telefon doğrulaması (AK-6), push **gönderimi** FCM anahtarı gelene dek (kod hazır, sağlayıcı arayüzü arkasında; §14), WhatsApp Business API (otomatik gönderim; yalnız personel bağlantısı, §13.2), personel tarafı kiracı geneli davet listesi ekranı, oturum listesi ekranı, access token kara listesi. Veri talebi (§11) ve klinik bazında kapatma (§12) P1 Dalga 4b ile eklendi.

---

# P1 Dalga 4b ekleri (PORTAL-007 / PORTAL-009 / PORTAL-010) — dal `feat/dalga-4b`

Migration: **`AddPortalPreferencesDataRequestsAndSettings`** (`OwnerAccounts.PushEnabled`, `OwnerAccountClientLinks.MarketingConsentAtUtc`, `OwnerDataRequests`, `ClinicPortalSettings`). Yalnız yerel DB. Hukuki noktalar çalışma varsayımıyla (ADR-041 ÇV-1…7, HUKUKI-ONAY-LISTESI A4, C5/C6); taslak uyarıları kalır.

## 10) Bildirim tercihleri (PORTAL-007; ADR-031 K4 madde 3)

İşlemsel ileti (kod, davet, randevu talebi yanıtı, veri talebi yanıtı, hesap silme onayı) tercihle **kapatılamaz**; hatırlatma (aşı/randevu) ve ticari ileti ayrı tercihtir. Kural tek yerde: `OwnerNotificationChannelPolicy` (§13).

### 10.1 Hesap düzeyi — `GET/PUT /api/portal/v1/me/notification-preferences`

```json
{ "push": { "enabled": false, "available": false } }
```

- `push.enabled`: hesabın push tercihi (`OwnerAccounts.PushEnabled`, varsayılan `false`). `available`: sunucuda push sağlayıcısı yapılandırılmış mı (`IPushNotificationSender.IsConfigured`); yalnız `Push:Fcm` anahtarı varken `true` (MOBILE-003, §14.6). Tercih şimdiden saklanır, anahtar gelince yeniden sorulmaz. `deviceCount` ve cihaz kaydı §14.
- `PUT` gövdesi `{ "pushEnabled": true }` → 200, GET şekli. Denetim `Portal.NotificationPreferences.Update`, hedef `OwnerAccountId=…`.

### 10.2 Bağ düzeyi — `GET/PUT /api/portal/v1/links/{linkId}/notification-preferences`

```json
{ "remindersOptedOut": false, "canEnableReminders": true,
  "marketingConsented": false, "marketingConsentedAtUtc": null, "marketingSendingEnabled": false,
  "whatsAppRemindersAllowed": false, "whatsAppSendingEnabled": false }
```

- Hatırlatma alanları §5.11 ile **aynı alan ve kural** (`Client.RemindersOptedOut`, `Client.SetRemindersOptedOutByOwner`). `reminder-preferences` uçları aynen kalır.
- `marketing…`: ticari elektronik ileti onayı (ETK m.6, İYS). Bağ başına (`OwnerAccountClientLinks.MarketingConsentAtUtc`; klinik veri sorumlusudur). Geri çekme sütunu boşaltır ve ret zamanını `MarketingOptOutAtUtc`'ye yazar (ADR-046 K4); kanıt denetim kaydındadır. `marketingSendingEnabled`: bağın kliniğinde ticari ileti kapısı açık mı (`ClinicMarketingSettings`, varsayılan kapalı; ADR-046, `AUTOMATED_REMINDERS_API_CONTRACT.md` §2). Bugün ticari ileti gönderen tek özellik "uzun süredir gelmedi" (`NoReturn`) kuralıdır; her iletide kimliksiz ret bağlantısı (`/ticari-ileti-ret`) bulunur.
- `whatsApp…`: WhatsApp'tan hatırlatma izni (`Client.WhatsAppRemindersAllowed`, ADR-057 K7; `WHATSAPP_API_CONTRACT.md` §8.4). Portaldan
  değişince kaynak `Portal`. `whatsAppSendingEnabled`: bağın kliniği WhatsApp'tan otomatik hatırlatma gönderiyor mu; kapalıysa istemci seçeneği göstermez.
- `PUT` gövdesi kısmi: `{ "remindersOptedOut": true|false|null, "marketingConsented": true|false|null, "whatsAppRemindersAllowed": true|false|null }` — `null`/yok = dokunma; hepsi yoksa 400. Hatırlatma açma KVKK Ret'te 409 `Clients.RemindersKvkkDeclined`. Yanıt 200, GET şekli. Denetim `Portal.NotificationPreferences.Update`, hedef `OwnerAccountId=…;LinkId=…`.

| Kod | HTTP |
|---|---|
| `Clients.RemindersKvkkDeclined`, `Clients.ConcurrencyConflict` | 409 |
| `Validation.FluentValidation` | 400 |
| `Portal.Links.NotFound` | 404 |

## 11) Veri talebi — KVKK başvurusu (PORTAL-007; ADR-031 K4 "silme/erişim talebi")

Hasta sahibi, bağın kliniğindeki **klinik kayıtları** için KVKK m.11 başvurusunu portaldan yapar; klinik (veri sorumlusu) ürün deposu `operations/kvkk-talep-sureci.md` sürecine göre yanıtlar. Portal hesabının silinmesi bu akış değildir (§5.10, ADR-041 ÇV-3). Sistem talebi kaydeder, süreyi ve yanıtı izler; silme/anonimleştirme işlemini **kendisi yapmaz** (süreç belgesi: elle, yedekli, saklama yükümlülüğüne göre). Yanıt süresi **30 gün** (KVKK m.13; çalışma varsayımı, tek sabit `OwnerDataRequest.ResponseDueDays`).

Tablo `OwnerDataRequests` (kiracı): `Id`, `TenantId`, `ClinicId`, `ClientId`, `OwnerAccountId`, `LinkId`, `Type` (`Access`, `Rectification`, `Erasure`, `Objection`, `Other`), `Message nvarchar(2000)`, `Status` (`Open`, `InProgress`, `Completed`, `Rejected`, `Cancelled`), `CreatedAtUtc`, `DueAtUtc`, `HandledByUserId`, `HandledAtUtc`, `ResponseNote nvarchar(2000)`, `CancelledAtUtc`, `MutationSequence` (concurrency). İndeks `(TenantId, ClinicId, Status)`, `(TenantId, LinkId)`.

Durum geçişleri: `Open → InProgress | Completed | Rejected | Cancelled (sahip)`; `InProgress → Completed | Rejected`. `Completed`/`Rejected`'de `responseNote` zorunlu (sahibe gider). Kapanmış talep değişmez.

### 11.1 Portal uçları (`PortalOwner`, `portal` hız sınırı)

| Uç | Açıklama |
|---|---|
| `GET /api/portal/v1/links/{linkId}/data-requests` | Bağın talepleri, en yeni önce (son 50): `[PortalDataRequestDto]` |
| `POST /api/portal/v1/links/{linkId}/data-requests` | `{ "type": "Access", "message": "…" }` → 201 `PortalDataRequestDto`. `message` 1–2000. Aynı bağda en fazla **3 açık** (`Open`/`InProgress`) talep → 409 `Portal.DataRequests.TooManyOpen` |
| `POST /api/portal/v1/links/{linkId}/data-requests/{id}/cancel` | Yalnız `Open`; 204. Aksi 409 `Portal.DataRequests.NotOpen`; başka bağın talebi 404 `Portal.DataRequests.NotFound` |

```json
// PortalDataRequestDto
{ "id": "…", "type": "Access", "status": "Open", "message": "…", "createdAtUtc": "…", "dueAtUtc": "…",
  "respondedAtUtc": null, "responseNote": null, "canCancel": true }
```

- Oluşturmada kliniğe erişen `OwnerPortal.Manage` izinli kullanıcılara bildirim merkezi kaydı gider: `UserNotificationType.PortalDataRequestCreated = 3`, `targetType = "PortalDataRequest"`.
- `Completed`/`Rejected` olunca sahibe **işlemsel e-posta** (`OwnerNotificationType.DataRequestAnswered`, §13): klinik adı, talep türü, yanıt notu; hayvan/sağlık verisi yok. Hesabın e-postası yoksa (silinmiş) gönderilmez.
- Denetim: `Portal.Read.DataRequests`, `Portal.DataRequests.Create`, `Portal.DataRequests.Cancel`; hedef `OwnerAccountId=…;LinkId=…`. Talep metni ve yanıt notu denetim yükünde maskelenir (`AuditBehavior` hassas alanlar: `RequestText`, `ResponseNote`).

### 11.2 Klinik gelen kutusu (PORTAL-009) — `/api/v1/portal-inbox` (`OwnerPortal.Manage`)

| Uç | Açıklama |
|---|---|
| `GET /api/v1/portal-inbox/data-requests?clinicId&status&page&pageSize` | `PagedResult<StaffDataRequestDto>`; açık olanlar önce (vade yakın önce), sonra en yeni. `pageSize` 1–100. Klinik kapsamı: aktif bağlam ya da `clinicId`; yoksa erişilen klinikler |
| `GET /api/v1/portal-inbox/summary?clinicId` | `{ "openDataRequestCount": 2, "overdueDataRequestCount": 0 }` (menü rozeti; açık = `Open`+`InProgress`) |
| `POST /api/v1/portal-inbox/data-requests/{id}/status` | `{ "status": "InProgress" \| "Completed" \| "Rejected", "responseNote": "…" }` → 200 `StaffDataRequestDto` |

```json
// StaffDataRequestDto
{ "id": "…", "clinicId": "…", "clinicName": "Merkez", "clientId": "…", "clientName": "Ayşe Yılmaz", "type": "Erasure", "status": "Open",
  "message": "…", "createdAtUtc": "…", "dueAtUtc": "…", "isOverdue": false,
  "handledByUserId": null, "handledAtUtc": null, "responseNote": null }
```

`clientId` panelde müşteri kartına bağlantıdır (süreç denetimi bulgu 54). Silme (`Erasure`) talebi müşteri kartındaki anonimleştirme aracıyla tamamlanabilir: `POST /clients/{id}/anonymize` gövdesindeki `dataRequestId` + `responseNote` talebi aynı işlemde kapatır ve bu bölümdeki yanıt e-postasını gönderir (`CLIENT_ANONYMIZATION_API_CONTRACT.md`).

| Kod | HTTP |
|---|---|
| `PortalInbox.DataRequestNotFound` | 404 |
| `PortalInbox.InvalidStatusTransition`, `PortalInbox.ConcurrencyConflict` | 409 |
| `PortalInbox.ResponseNoteRequired` | 400 |
| `Clinics.AccessDenied` | 403 |

Denetim: `PortalInbox.DataRequest.UpdateStatus`, hedef `DataRequestId=…;Status=…`. Online randevu talepleri kendi kuyruğundadır (`/appointment-requests`, ADR-042); gelen kutusu yalnız portal kaynaklı KVKK taleplerini taşır, randevu talebi kuyruğunu kopyalamaz. Panel menüsünde "Portal gelen kutusu" girişi, bildirim merkezi türü `PortalDataRequestCreated` buraya açılır.

## 12) Klinik düzeyinde portalı aç/kapat (PORTAL-009; ADR-031 K8)

`GET/PUT /api/v1/clinics/{clinicId}/portal-settings` — `Clinics.Read` / `Clinics.Update` (online randevu ayarıyla aynı yetki deseni).

```json
{ "clinicId": "…", "isEnabled": true, "updatedAtUtc": null, "activeLinkCount": 12, "pendingInviteCount": 1 }
```

- Kayıt yoksa **açık** sayılır (bugünkü davranış korunur). Tablo `ClinicPortalSettings`: `Id`, `TenantId`, `ClinicId` (benzersiz), `IsEnabled`, `CreatedAtUtc`, `UpdatedAtUtc`, `UpdatedByUserId`.
- `PUT { "isEnabled": false }` etkileri (hesaplar ve bağlar silinmez, erişim durur; tekrar açınca her şey geri gelir):
  - Yeni davet 409 `OwnerPortal.ClinicPortalDisabled`; `GET portal-access` aktif klinik bağlamı varsa ve o klinikte portal kapalıysa `canInvite=false`, `inviteBlockedCode="OwnerPortal.ClinicPortalDisabled"` (bağlamsız istekte klinik bilinmediği için yalnız davet ucu reddeder). Davet iptali ve bağ kapatma çalışır.
  - Bekleyen davetin önizlemesi/kabulü 404 `Portal.Invites.NotFound` (sebep ayırt edilmez).
  - `GET /me` → o bağ `links[]`'te kalır, `"isClinicPortalEnabled": false` taşır. Bağ kapsamlı tüm uçlar 404 `Portal.Links.NotFound` (tek yer `OwnerPortalAccess.ResolveLinkAsync`; sahiplik kuralıyla aynı yanıt). İstemci kapalı bağ için kliniğe başvurma mesajı gösterir.
  - Hatırlatma e-postaları etkilenmez (portal değil, kliniğin kendi iletişimidir).
- Denetim: `OwnerPortal.ClinicSettings.Update`, hedef `ClinicId=…;IsEnabled=…`.

### 12.1 Portalsız pakette mevcut bağ (ADR-035 2026-11-08 kullanıcı kararı, TIER-001 §4)

Kiracının paketinde `OwnerPortal` yoksa mevcut bağ silinmez, kısmen kapanır. Yükseltince her şey geri gelir. 2026-11-16 kullanıcı kararıyla portal Temel dahil tüm paketlerde açıktır (ADR-035); bugün portalsız paket yoktur, kural portal ileride yeniden kilitlenirse geçerli olsun diye durur.

| Uç grubu | Durum |
|---|---|
| Okuma ve hizmet: `clinic`, `pets`, `pets/{id}`, `pets/{id}/vaccinations`, `appointments`, `balance`, `payments`, bağ üzerinden `booking` ve `appointment-requests` | 404 `Portal.Links.NotFound` (sahiplik kuralıyla aynı; paket adı ve sebep portala çıkmaz). Tek yer `OwnerPortalAccess.ResolveLinkAsync` |
| Sahip hakları: `data-requests` (liste, oluşturma, geri çekme), `notification-preferences`, `reminder-preferences`, `clinic-disclosure` | Açık. Tek yer `OwnerPortalAccess.ResolveLinkForOwnerRightsAsync` (klinik portalı kapatmışsa §12 kuralı aynen geçerli) |
| Hesap düzeyi: `me`, `me/notification-preferences`, `me/deletion-code`, `DELETE me`, oturum uçları | Açık (bağdan bağımsız) |

- `GET /me` bağ öğesine `"isPortalServiceAvailable": false` eklenir (alan yoksa `true` sayılır). İstemci okuma sayfalarının yerine sade bir not gösterir ("kliniğiniz bu hizmeti şu an sunmuyor; bilgi için kliniğinize başvurun"); veri talebi, tercihler ve hesap silme açık kalır. Ticari bilgi (paket adı) gösterilmez.
- Kliniğe özel kimliksiz online randevu bağlantısı (`booking/{bookingCode}`) her pakette açıktır (ADR-042); bu kuraldan etkilenmez.

## 13) Bildirim türü × kanal kuralı (PORTAL-010; ADR-031 K7)

Tek yer: `Domain/Notifications/OwnerNotificationChannelPolicy`. Her tür bir **kategoriye** girer; kategori kanal kuralını belirler. Metin minimum veri taşır (hayvan adı ve tarih; teşhis/tedavi yok).

| Kategori | Türler (`OwnerNotificationType`) | E-posta | Push | WhatsApp bağlantısı |
|---|---|---|---|---|
| `Transactional` | `PortalInvite`, `SignInCode`, `PasswordResetCode`, `AccountDeletionCode`, `AccountDeleted`, `AppointmentRequestReceived`, `AppointmentRequestApproved`, `AppointmentRequestRescheduled`, `AppointmentRequestRejected`, `DataRequestAnswered` | `Always` (tercihle kapanmaz) | Kodlar ve davet: `Disabled` (gizli bilgi push'a yazılmaz); diğerleri `Preference` | Davet: `StaffManual`; diğerleri `Disabled` |
| `Reminder` | `AppointmentReminder`, `VaccinationReminder` | `Preference` (`Client.AcceptsReminders`) | `Preference` | `StaffManual` |
| `Marketing` | `Marketing`, `NoReturnReminder` | `Preference` (bağdaki onay) + kliniğin ticari ileti kapısı (çağıranda denetlenir, varsayılan kapalı; ADR-046) | `Disabled` | `Disabled` |

Kanallar (`OwnerNotificationChannel`): `Email` (mevcut outbox/MailKit hattı), `Push` (`IPushNotificationSender` → outbox → `IPushNotificationProvider`; FCM anahtarı yokken `NotConfiguredPushNotificationProvider`, `IsConfigured=false`, gönderim yok; §14), `WhatsAppLink` (yalnız personelin açtığı `wa.me` bağlantısı; sistem göndermez, teslim durumu yoktur — AK-6). `Preference` modlu push, sağlayıcı yokken `NotConfigured` raporlanır.

- `IOwnerNotificationDispatcher.DispatchAsync(OwnerNotificationMessage)` (tür, hesap, e-posta, push tercihi, kategori tercihi, metinler): politikayı sorar, e-postayı outbox'a yazar (çağıranın işlemiyle aynı commit), push'u da outbox'a yazar (§14.5). Bu dalgada yeni gönderim (`DataRequestAnswered`) dispatcher'dan geçer. Mevcut gönderimler (davet, kod, hesap silme, randevu talebi e-postaları, hatırlatma işleyicisi) politika satırlarıyla **uyumludur**; dispatcher'a taşınmaları sonraki dalgaya bırakıldı (teknik borç).
- `GET /api/v1/portal-notification-rules` (`Clinics.Read`) → matris, panelde salt okunur: `[ { "type": "AppointmentReminder", "category": "Reminder", "channels": [ { "channel": "Email", "mode": "Preference" }, { "channel": "Push", "mode": "NotConfigured" }, { "channel": "WhatsAppLink", "mode": "StaffManual" } ] } ]`. `mode`: `Always` · `Preference` · `StaffManual` · `NotConfigured` · `Disabled`.

### 13.2 WhatsApp bağlantısı — `GET /api/v1/clients/{clientId}/whatsapp-link?kind=&targetId=`

`Clients.Read`. Personelin müşterinin WhatsApp sohbetini hazır metinle açması için `wa.me` bağlantısı üretir; **gönderim personelin kendi WhatsApp'ından** yapılır, sistem göndermez, teslim durumu tutmaz (ADR-031 K7, AK-6).

| `kind` | `targetId` | Metin (klinik adı + asgari veri) |
|---|---|---|
| `PortalInvite` | — | "{klinik} sizi hasta sahibi portalına davet etti. Davet bağlantısı e-posta adresinize gönderildi." (ham davet bağlantısı yazılmaz; personel görmez) |
| `AppointmentReminder` | randevu kimliği (müşterinin hayvanına ait, planlı) | "{hayvan} için {gün.ay.yıl saat} randevunuzu hatırlatırız. {klinik}" |
| `VaccinationReminder` | planlı aşı kimliği (müşterinin hayvanı) | "{hayvan} için {aşı adı} aşısının zamanı yaklaşıyor ({gün.ay.yıl}). {klinik}" |
| `BalanceSummary` (M4) | — | Bugünkü hesap bakiyesi: "{gün.ay.yıl} itibarıyla hesap bakiyeniz: {tutar} TL borç ya da alacak. …" (ayrıca `Charges.Read` + `Payments.Read`; kurallar `CLIENT_STATEMENT_API_CONTRACT.md` §6) |

```json
{ "phoneE164": "+905321234567", "url": "https://wa.me/905321234567?text=…", "text": "…" }
```

- Telefon kuralı tek yerde (`WhatsAppPhone.ToDigits`): Türkiye cep telefonu `05xx…`/`5xx…`/`+905xx…`/`905xx…` → `905xx…`; başka biçim ya da boş 409 `Clients.WhatsAppPhoneInvalid`.
- Hatırlatma türleri `Client.AcceptsReminders` değilse 409 `Clients.RemindersOptedOut`. Davet türü `OwnerPortalInvitePolicy.CanInvite` kuralına tabidir (ilgili 409 kodu). Hedef kayıt yoksa ya da müşterinin değilse 404 `Clients.WhatsAppTargetNotFound`. Klinik adı aktif klinik bağlamından, yoksa randevu/aşı kliniğinden; davet türünde bağlam zorunlu (400 `OwnerPortal.ClinicRequired`).
- Denetim: `Clients.WhatsAppLink` (yük: `kind`, `targetId`; metin ve telefon yazılmaz).

### 13.3 Uç tablosu eki

| Yöntem | Yol | Kimlik |
|---|---|---|
| GET/PUT | `/api/portal/v1/me/notification-preferences` | Portal |
| GET/PUT | `/api/portal/v1/links/{linkId}/notification-preferences` | Portal |
| GET/POST | `/api/portal/v1/links/{linkId}/data-requests`; POST `…/{id}/cancel` | Portal |
| GET | `/api/v1/portal-inbox/data-requests`, `/api/v1/portal-inbox/summary`; POST `…/data-requests/{id}/status` | Personel + `OwnerPortal.Manage` |
| GET/PUT | `/api/v1/clinics/{clinicId}/portal-settings` | Personel + `Clinics.Read`/`Clinics.Update` |
| GET | `/api/v1/portal-notification-rules` | Personel + `Clinics.Read` |
| GET | `/api/v1/clients/{clientId}/whatsapp-link` | Personel + `Clients.Read` |
| POST | `/api/portal/v1/marketing-opt-out/preview`, `/api/portal/v1/marketing-opt-out/confirm` (ticari ileti reddi, ADR-046; `AUTOMATED_REMINDERS_API_CONTRACT.md` §2) | Kimliksiz, gövdede token, `portal-auth` hız sınırı |

### 13.4 Düzeltme: portal randevu talebi `status`

`ONLINE_APPOINTMENT_API_CONTRACT.md` §6 portal talep listesinde ve oluşturma yanıtında `status` sayı dönüyordu; portal sözleşmesi (§1) enumları **metin** ister. `status` artık `Pending` / `Approved` / `Rejected` / `Cancelled` / `Expired` metnidir (kimliksiz bağlantı ucunun 201 yanıtı da). Personel kuyruğu (§4) değişmez.

---

# MOBILE-003 eki — push altyapısı (dal `feat/push-altyapisi`)

Migration: **`AddOwnerPushDevices`** (`OwnerPushDevices` tablosu). Yalnız yerel DB. Push **sağlayıcı arayüzü arkasındadır**: FCM anahtarı yoksa gönderim yapılmaz, yalnız log yazılır (`NotConfiguredPushNotificationProvider`, `available=false`); anahtar eklenince açılışta FCM HTTP v1 sağlayıcısı seçilir, çağıranlar değişmez (ADR-031 K8). Gerçek Firebase'e karşı denenmedi (anahtar yok); sağlayıcı sahte HTTP ile test edildi.

## 14) Push cihazları ve gönderim (ADR-031 K4/K7)

### 14.1 Model ve kurallar

Tablo `OwnerPushDevices`: `Id`, `OwnerAccountId` (FK, hesap silinince cascade), `Platform` (`Android`/`Ios`/`Web`), `Token nvarchar(512)` (**sistem genelinde benzersiz**), `CreatedAtUtc`, `LastSeenAtUtc`. Cihaz adı, model, IP tutulmaz (veri azaltma).

- **Hesap düzeyindedir, kiracıya bağlı değildir** (portal hesabı birden çok kliniğe bağlıdır, AK-3). Hangi kliniğin hangi bildirimi gönderebileceği bildirimi üreten taraftadır (bağ çözümü + `OwnerNotificationChannelPolicy` + tür kategorisinin tercihi: hatırlatmada `Client.RemindersOptedOut`, §5.11). Push tercihi hesap düzeyidir (`OwnerAccounts.PushEnabled`, §10.1).
- Kayıt yalnız push tercihi **açıkken** yapılır; tercih kapanınca hesabın tüm jetonları silinir (yeniden açınca istemci kaydeder). Tüm cihazlardan çıkış (`auth/logout-all`) ve hesap silme (§5.10) de jetonları siler. Tek oturum çıkışında istemci önce `revoke` çağırır.
- Aynı jeton başka hesapla kaydedilirse jeton o hesaba geçer (aynı cihazda oturum değişimi). Hesap başına en fazla **10** cihaz (`OwnerPushDevice.MaxDevicesPerAccount`); aşılınca en uzun süredir görülmeyen düşer.
- Ham jeton denetim yüküne yazılmaz (`Token`, `PreviousToken` maskelenir) ve loglanmaz.

### 14.2 `PUT /api/portal/v1/me/push-devices` — kayıt / yenileme (idempotent)

```json
{ "platform": "Android", "token": "<fcm-registration-token>", "previousToken": null }
```

- 204. `platform` zorunlu (`Android` · `Ios` · `Web`), `token` 1–512 karakter (trim). Aynı jeton yeniden gelirse yeni satır açılmaz; `platform`, hesap ve `LastSeenAtUtc` güncellenir; aynı jetonla eşzamanlı iki istek de 204 döner (benzersiz indeks, tek satır). İstemci uygulama her açılışta çağırabilir.
- `previousToken`: sağlayıcı jetonu yenilediyse eski jeton; bu hesaba aitse silinir.
- Hatalar: 409 `Portal.Push.Disabled` (push tercihi kapalı; önce §10.1 `PUT { "pushEnabled": true }`), 400 `Validation.FluentValidation`, 401.
- Denetim `Portal.PushDevices.Register`, hedef `OwnerAccountId=…`.

### 14.3 `POST /api/portal/v1/me/push-devices/revoke` — kaldırma

`{ "token": "…" }` → 204. Bilinmeyen ya da başka hesabın jetonu da 204 (ayırt edilmez, silinmez). Denetim `Portal.PushDevices.Revoke`.

### 14.4 §10.1 eki

`GET/PUT /me/notification-preferences` yanıtındaki `push` nesnesine `deviceCount` (kayıtlı cihaz sayısı) eklendi:

```json
{ "push": { "enabled": true, "available": false, "deviceCount": 1 } }
```

`available=false` iken tercih ve cihaz kaydı saklanır, gönderim yapılmaz; istemci "henüz etkin değil" açıklaması gösterir.

### 14.5 Gönderim hattı

1. `IOwnerNotificationDispatcher` push'u kurala göre seçer (§13; kod/davet push'a yazılmaz, ticari kapalı) ve `IPushNotificationSender` (`OutboxPushNotificationSender`) ile **outbox'a** yazar: tip `OwnerPush`, yük `{ ownerAccountId, type, title, body }` — cihaz jetonu taşımaz; çağıranın işlemiyle aynı commit. Sağlayıcı yapılandırılmadıysa hiçbir şey yazılmaz.
2. `OutboxProcessor` → `OwnerPushDelivery`: hesap aktif ve `PushEnabled` mi **teslim anında yeniden** okunur; hesabın her cihazına `IPushNotificationProvider.SendAsync`. Sonuç:
   - `InvalidToken` (FCM `UNREGISTERED`, `SENDER_ID_MISMATCH`, `INVALID_ARGUMENT`, gövdesiz/`NOT_FOUND` 404) → cihaz satırı silinir.
   - Hiçbir cihaza ulaşılamadı ve en az bir geçici hata (429, 5xx, ağ, 401/403 yapılandırma) → istisna, outbox yeniden dener (backoff, dead-letter). Kısmi başarıda yeniden denenmez (ulaşan cihaza ikinci kez gitmesin).
3. FCM ileti gövdesi: `notification { title, body }` + `data { type }` (`OwnerNotificationType` metni; istemci yönlendirmesi için). iOS APNs anahtarı Firebase konsoluna yüklenir; Vetinity doğrudan APNs'e bağlanmaz. Web push da FCM jetonuyla gelir.
4. Bu dalgada push'a giden tür yalnız dispatcher'dan geçenlerdir (`DataRequestAnswered`). Randevu/aşı hatırlatması ve randevu talebi e-postaları dispatcher'a henüz taşınmadı (PORTAL-010 teknik borcu); taşınınca push kendiliğinden açılır.

### 14.6 Yapılandırma (`Push:Fcm`; değerler user-secrets/ortam değişkeni, **depoya yazılmaz**)

| Anahtar | Not |
|---|---|
| `Push:Fcm:ServiceAccountJson` | Firebase hizmet hesabı JSON'unun içeriği (ortam değişkeni `Push__Fcm__ServiceAccountJson`) |
| `Push:Fcm:ServiceAccountFile` | Ya da JSON dosyasının yolu (sunucuda yalnız uygulama kullanıcısı okuyabilmeli) |
| `Push:Fcm:ProjectId` | İsteğe bağlı; yoksa JSON'daki `project_id` |

- İkisi de yoksa push kapalıdır (no-op, `available=false`). Biri verilmiş ama okunamıyor/eksik alanlı/özel anahtar geçersizse **API açılmaz** (hata iletisi değer içermez; `FcmServiceAccount.Load`).
- Hizmet hesabına yalnız "Firebase Cloud Messaging API" yetkisi verilir. OAuth erişim jetonu bellekte tutulur (1 sa, 5 dk önce yenilenir); HTTP zaman aşımı 10 sn.
- Yerelde: `dotnet user-secrets set "Push:Fcm:ServiceAccountFile" "<yol>" --project src/Backend.Veteriner.Api`.

### 14.7 Uç tablosu eki

| Yöntem | Yol | Kimlik |
|---|---|---|
| PUT | `/api/portal/v1/me/push-devices` | Portal |
| POST | `/api/portal/v1/me/push-devices/revoke` | Portal |

### 6.4 Bakım ve taburcu talimatları (2026-11-30, süreç denetimi bulgu 41)

`GET /api/portal/v1/links/{linkId}/pets/{petId}/care-instructions` → `PortalCareInstructionDto[]` (`id`, `text`, `createdAtUtc`, `updatedAtUtc`, `hospitalizationAdmittedAtUtc`, `hospitalizationDischargedAtUtc`). Bağın müşterisinin hayvanı değilse `404 Portal.Pets.NotFound`. En yeni önce, en çok 20; iptal edilmiş yatışın talimatı dönmez. Oluşturan kullanıcı ve kayıt sürümü dönmez.

---

# PORTAL-012 eki — lab sonucu ve görüntüleme kaydı (ADR-031 AK-8 eki, 2026-12-03) — dal `feature/portal-sonuclar`

Migration: **`AddOwnerResultShares`** (`OwnerResultShares` tablosu). Yalnız ayrı yerel deneme veritabanında denendi; paylaşılan/canlı veritabanına uygulanmadı. Yeni izin yok (panel uçları mevcut `LabResults.*` / `Imaging.*` izinlerini kullanır), seed gerekmez.

## 15) Sonuç paylaşımı

Kullanıcı kararı (2026-12-03, AK-8 eki): lab sonucu ve görüntüleme kaydı **hekim paylaşınca** portalda görünür; muayene notu gizli kalır. Sonuç kendiliğinden yayınlanmaz.

### 15.1 Model ve kurallar (tek yer: `Domain/OwnerPortal/OwnerResultShare`)

Tablo `OwnerResultShares` (kiracı): `Id`, `TenantId`, `ClinicId` (sonucun kliniği), `PetId`, `Kind` (`LabResult` = 1, `ImagingRecord` = 2), `ResultId`, `IsShared`, `OwnerNote nvarchar(1000)?`, `SharedAtUtc?`, `SharedByUserId?`, `UnsharedAtUtc?`, `UnsharedByUserId?`, `CreatedAtUtc`, `UpdatedAtUtc?`, `RowVersion`. Sonuç başına tek satır: benzersiz indeks `(TenantId, Kind, ResultId)`; portal okuması için indeks `(TenantId, PetId, IsShared)`.

| Kural | Değer |
|---|---|
| Varsayılan | Paylaşılmamış (satır yok = paylaşılmamış) |
| Paylaşılabilir sonuç | Lab: `status = Resulted` (istenmiş/iptal edilmiş paylaşılamaz). Görüntüleme: `status = Active`. Kural tek yerde: `LabResult.IsShareableWithOwner`, `ImagingRecord.IsShareableWithOwner` (sorgu ifadeleri aynı adla) |
| Paylaşımdan sonra iptal | Kayıt iptal edilirse paylaşım satırı değişmez ama portal **göstermez** (portal sorgusu paylaşılabilirlik kuralını her okumada uygular); dosyaları zaten `Deleted` olur |
| Hekim notu (`ownerNote`) | İsteğe bağlı, en çok 1000 karakter, boş metin `null`. Portalda görünen **tek** hekim metnidir. Paylaşımı kaldırınca not kalır (yeniden paylaşırken düzenlenir) |
| Geri alma | "Paylaşımı kaldır" sonucu portaldan hemen düşürür; satır silinmez, `UnsharedAtUtc/UnsharedByUserId` yazılır. Yeniden paylaşım aynı satırı açar |
| Portala çıkmayan alanlar | Lab: `interpretation` (hekim yorumu), `notes`, istem bilgisi, iptal gerekçesi, kullanıcı kimlikleri, trend. Görüntüleme: `description`, `clinicalNote`, muayene bağı, kullanıcı kimlikleri. Muayene notu hiçbir uçta yoktur |

### 15.2 Klinik paneli uçları

Personel JWT; klinik kapsamı lab/görüntüleme detayıyla aynıdır (kiracı + aktif klinik bağlamı + klinik ataması; kapsam dışı kayıt sahibinin `NotFound` kodu, varlık sızdırılmaz).

| Yöntem | Yol | İzin |
|---|---|---|
| GET | `/api/v1/lab-results/{id}/owner-share` | `LabResults.Read` |
| PUT | `/api/v1/lab-results/{id}/owner-share` | `LabResults.Update` |
| DELETE | `/api/v1/lab-results/{id}/owner-share` | `LabResults.Update` |
| GET | `/api/v1/imaging-records/{id}/owner-share` | `Imaging.Read` |
| PUT | `/api/v1/imaging-records/{id}/owner-share` | `Imaging.Update` |
| DELETE | `/api/v1/imaging-records/{id}/owner-share` | `Imaging.Update` |

Yanıt (üç yöntemde de **200**, aynı şekil):

```json
{ "isShared": true, "ownerNote": "Değerler normal, kontrol gerekmiyor.", "sharedAtUtc": "2026-12-03T09:12:00",
  "canShare": true, "shareBlockedCode": null, "ownerPortalLinked": true }
```

- `canShare`: sonuç paylaşılabilir (§15.1) **ve** kiracının paketinde portal var. Değilse `shareBlockedCode`: `OwnerResultShares.NotFinal` (lab sonuçlanmamış / kayıt iptal) ya da `Subscriptions.FeatureNotInPlan`. Paylaşılmış ama sonradan iptal edilmiş kayıtta `isShared: true`, `canShare: false` döner (portal göstermez; panel "paylaşımı kaldır" sunar).
- `ownerPortalLinked`: hayvanın sahibinin (müşteri) aktif portal bağı var. `false` iken paylaşım yine kaydedilir; e-posta gitmez, sahip bağlandığında görür. Panel bunu ipucu olarak gösterir.
- `PUT` gövdesi `{ "ownerNote": "…" | null }`. Paylaşır ya da paylaşılmışsa notu günceller. Hatalar: 409 `OwnerResultShares.NotFinal`, 409 `OwnerResultShares.ConcurrencyConflict` (aynı sonuç için eşzamanlı ilk paylaşım; yeniden deneyin), 403 `Subscriptions.FeatureNotInPlan`, 400 `Validation.FluentValidation` (`ownerNote` > 1000). Abonelik salt okunurken yazma kapısı uygulanır.
- `DELETE`: paylaşımı kaldırır; zaten paylaşılmamışsa değişiklik yapmaz (200). Abonelik salt okunurken de çalışır (sahibin göreceği veriyi kısmak güvenli taraftır; bağ kapatma ile aynı).
- Denetim: `OwnerResultShare.Share`, `OwnerResultShare.Unshare`; hedef `Kind=…;ResultId=…`. `ownerNote` denetim yükünde maskelenir (serbest metin, `***`).

### 15.3 Bildirim

Paylaşılmamış → paylaşılmış geçişinde (ilk paylaşım ya da kaldırıldıktan sonra yeniden paylaşım; not güncellemesinde değil) `OwnerNotificationType.ResultShared = 17` (kategori `Transactional`: e-posta her zaman; push tercihle; WhatsApp yok, §13) dağıtıcıdan geçer ve paylaşım kaydıyla **aynı commit'te** outbox'a yazılır. Gönderim koşulları (biri yoksa sessizce gitmez, paylaşım yine kaydedilir): müşterinin aktif portal bağı, hesap aktif ve e-postası dolu, bağın kliniğinde portal açık (§12).

- Konu: `{klinik}: {hayvan} için yeni sonuç paylaşıldı`. Gövde: klinik adı, hayvan adı ve portal bağlantısı `{PortalRoot}/pets/{petId}` (§4.2 kök kuralı). **Sonuç içeriği, test adı, değer, dosya ve hekim notu e-postada yoktur.** Push: başlık `{hayvan} için yeni sonuç`, gövde `Görmek için portalı açın.`

### 15.4 Portal uçları

Ortak kurallar §6 ile aynıdır: `PortalOwner` politikası, `portal` hız sınırı, `ResolveLinkAsync` (bağ + kiracı + klinik portalı + paket kapısı) ve `PortalPetOfClientSpec` (hayvan bağın müşterisinin; değilse 404 `Portal.Pets.NotFound`). Hayvanın kiracıdaki **tüm kliniklerindeki** paylaşılmış sonuçları döner (aşı ve randevu ile aynı; müşteri kiracı düzeyindedir). Paylaşılmamış, paylaşımı kaldırılmış, başka hayvanın ya da paylaşılabilirlik kuralını yitirmiş (iptal) sonuç: **404** `Portal.Results.NotFound` (sebep ayırt edilmez).

| Uç | Denetim eylemi |
|---|---|
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/results` | `Portal.Read.Results` |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/results/lab/{resultId}` | `Portal.Read.LabResult` |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/results/imaging/{resultId}` | `Portal.Read.ImagingResult` |
| `GET /api/portal/v1/links/{linkId}/pets/{petId}/results/{kind}/{resultId}/files/{fileId}/content[?download=true]` | `Portal.Read.ResultFile` |

Denetim hedefi `OwnerAccountId=…;LinkId=…;PetId=…[;ResultId=…]`, dosyada `OwnerAccountId=…;LinkId=…;ResultId=…;FileId=…` (hedef sütunu 200 karakter; hayvan sonuçtan türetilir), `ActorUserId` boş; yanıt içeriği yazılmaz. Dosya akışı da denetime yazılır (personel akışından farklı olarak; K4 "her okuma").

**Liste** — en yeni önce (lab `resultDateUtc`, görüntüleme `performedAtUtc`), sayfalama yok (hayvan başına küçük liste; en çok 100):

```json
[
  { "resultId": "…", "kind": "Lab", "dateUtc": "2026-12-02T08:30:00", "title": "Hemogram", "modality": null,
    "outOfRangeCount": 2, "fileCount": 1, "hasOwnerNote": true, "sharedAtUtc": "2026-12-03T09:12:00" },
  { "resultId": "…", "kind": "Imaging", "dateUtc": "2026-11-28T10:00:00", "title": "Röntgen", "modality": "XRay",
    "outOfRangeCount": 0, "fileCount": 2, "hasOwnerNote": false, "sharedAtUtc": "2026-11-28T12:00:00" }
]
```

- `kind`: `Lab` | `Imaging`. `title`: lab test adı; görüntülemede türün Türkçe adı (`ImagingModalityLabels`). `modality` yalnız görüntülemede (`XRay`, `Ultrasound`, `CT`, `MRI`, `Endoscopy`, `ClinicalPhoto`, `Other`). `outOfRangeCount`: lab değer satırlarında düşük/yüksek işaretli satır sayısı (görüntülemede 0). `fileCount`: hazır (`Ready`) dosya sayısı.

**Lab detayı**:

```json
{ "resultId": "…", "testName": "Hemogram", "resultDateUtc": "2026-12-02T08:30:00", "clinicName": "Merkez",
  "resultText": null, "ownerNote": "Değerler normal, kontrol gerekmiyor.", "sharedAtUtc": "…",
  "lines": [ { "parameterName": "WBC", "value": 18.2, "unit": "10^9/L", "referenceLow": 6.0, "referenceHigh": 17.0, "flag": "High" } ],
  "files": [ { "fileId": "…", "fileName": "hemogram.pdf", "contentType": "application/pdf", "kind": "Pdf", "sizeBytes": 182211 } ] }
```

- `lines` sıra numarasına göre; `flag` `Low` | `Normal` | `High` | `null` (sınır yoksa). İşaret sunucuda tek kuralla hesaplanır (`LabResultLine.Evaluate`), istemci yeniden hesaplamaz; tanı değildir.
- `resultText`: laboratuvarın serbest metin sonucu (ör. "Negatif"); yoksa `null`.

**Görüntüleme detayı**:

```json
{ "resultId": "…", "modality": "XRay", "title": "Röntgen", "performedAtUtc": "2026-11-28T10:00:00", "clinicName": "Merkez",
  "ownerNote": "Kırık yok.", "sharedAtUtc": "…",
  "files": [ { "fileId": "…", "fileName": "toraks-lateral.jpg", "contentType": "image/jpeg", "kind": "Image", "sizeBytes": 1832211 } ] }
```

**Dosya akışı**: `{kind}` = `lab` | `imaging`. Dosya, rotadaki paylaşılmış sonuca ait ve `Ready` olmalıdır; değilse 404 `Files.NotFound` (sonuç kuralı önce: 404 `Portal.Results.NotFound`). Başlıklar personel akışıyla aynıdır (IMAGING_API_CONTRACT §2): sabit `Content-Type`, `nosniff`, `Cache-Control: private, no-store`, `inline` ya da `?download=true` ile `attachment`, ad `filename*`. İstemci dosyayı Bearer ile blob olarak alır (görsel ve PDF önizleme); imzalı URL yoktur.

| Kod | HTTP | Durum |
|---|---|---|
| `Portal.Links.NotFound` | 404 | §6.7 |
| `Portal.Pets.NotFound` | 404 | Hayvan bağın müşterisinin değil |
| `Portal.Results.NotFound` | 404 | Sonuç yok, paylaşılmamış, başka hayvanın ya da iptal |
| `Files.NotFound` | 404 | Dosya bu sonucun değil ya da hazır değil |
| `Files.StorageUnavailable` | 503 | Dosya deposu yok |

### 15.5 Uç tablosu eki

| Yöntem | Yol | Kimlik |
|---|---|---|
| GET/PUT/DELETE | `/api/v1/lab-results/{id}/owner-share`, `/api/v1/imaging-records/{id}/owner-share` | Personel + `LabResults.*` / `Imaging.*` |
| GET | `/api/portal/v1/links/{linkId}/pets/{petId}/results`, `…/results/lab/{resultId}`, `…/results/imaging/{resultId}`, `…/results/{kind}/{resultId}/files/{fileId}/content` | Portal |

---

# Tanıtım eki — portal vitrini (DbMigrator, 2026-12-03) — dal `feature/demo-portal-vitrin`

API, şema ve migration değişikliği yok. Satış görüşmelerinde dolu bir portal göstermek için tanıtım kliniği komutuna seçenek:

```
dotnet Backend.Veteriner.DbMigrator.dll seed-demo-clinic --tenant <guid> --portal-email <adres>
```

## 16) Kurallar (tek yer: `DemoClinicSeeder.PortalShowcase.cs`)

| Kural | Değer |
|---|---|
| Kiracı | Yalnız iç hesap (`Tenants.IsInternal`) işaretli kiracı. Değilse komut hiçbir şey yazmadan durur (yeni tanıtım kiracısında önce `set-internal-tenant`) |
| Vitrin müşterisi | Örnek klinikteki kurgusal Ayşe Yılmaz: Karamel (köpek) ve Pamuk (kedi). Ekli `hemogram.pdf` bu hasta ve sahip adını taşır |
| Hesap | `--portal-email` hesabı yoksa açılır (`OwnerAccount.Create`; e-posta normalleştirilir, ikinci hesap açılmaz). **Parola konmaz**: giriş e-posta koduyla (§5.4) ya da "Parolamı unuttum" ile (§5.6). Pasif/silinmiş hesaba bağlanmaz |
| Bağ | Vitrin müşterisine tek aktif `OwnerAccountClientLinks` satırı (davetsiz; `CreatedByUserId` kiracının ilk kullanıcısı). Örnek veri temizliği bağı da siler; komut her çalıştırmada yeniden kurar. `--portal-email` verilmezse önceki çalıştırmanın vitrin hesabı yeniden bağlanır; o da yoksa portal bağlanmaz |
| Hukuki kabul | Portal sözleşmeleri (§5.9) tohumla **yazılmaz**: hesap gerçek bir kişinin e-postasıdır ve kalıcıdır, kabul kaydı (ADR-029) kişinin kendi eylemi olmalı. İlk girişte portal kabul ekranını gösterir, bir kez kabul edilir. Kliniğin aydınlatma onayı bağdadır; aynı hesabın önceki bağındaki onay zamanı yeni bağa taşınır (yoksa ilk girişte sorulur) |
| Dolu ekranlar | Hayvanlar ve ayrıntı; aşı geçmişi, yaklaşan aşılar ve bir gecikmiş (Pamuk, iç parazit); geçmiş (tamamlanmış, bir iptal) ve yaklaşan randevular; bakiye (kısmi ödenmiş tetkik ücreti → açık bakiye) ve ödeme geçmişi; portal talepleri (Karamel kontrolü onaylı, Pamuk aşısı bekliyor); **paylaşılmış** sonuçlar (§15): değer satırlı hemogram (yüksek/düşük işaretli, PDF ekli, hekim notlu) ve röntgen (hekim notlu). Ultrason paylaşılmaz (panelde iki durum görünür). Tarihler çalıştırma gününe göre üretilir |
| Randevu nedenleri | Klinikte hiç neden yoksa "Genel muayene", "Aşı", "Kontrol muayenesi" (online alınabilir) kurulur; varsa korunur |
| Bildirim | Tohum paylaşım/talep bildirimi üretmez (e-posta gitmez) |
| Kullanıcı kaydı | Yalnız örnek (işaretli) veri ve ona bağlı kayıtlar silinip yeniden üretilir (`IExampleClinicCleaner`); kullanıcının kendi müşterileri, hayvanları ve onların portal bağları değişmez |

Eski `VETINITY_DEMO_PORTAL_PASSWORD` ortam değişkeni ve sabit `demo.sahip@example.com` hesabı kaldırıldı.
