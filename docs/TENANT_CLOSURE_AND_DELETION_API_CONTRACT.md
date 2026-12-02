# Kiracı kapatma ve kalıcı silme API sözleşmesi

Backend tek doğruluk kaynağıdır. Karar: ürün deposu `decisions/ADR-058-kiraci-kapatma-ve-kalici-silme-onlemleri.md`.

Kapsam: platform yöneticisinin kiracıyı (klinik hesabını) kapatması, yeniden açması, kalıcı silme talebi açması, onaylaması ve iptal etmesi. Kalıcı silmenin kendisi API'de yoktur; sunucuda DbMigrator `purge-tenant --request` ile yürür (§6).

Hata zarfı standart `ProblemDetails` + `extensions.code`.

## 1) Yetki ve kapsam

- Bütün uçlar `Platform_Admin` politikasını ister. Klinik rolleri `403` alır.
- Uçlar sistem kapsamında çalışır (`[PlatformTenantScope]`, ADR-040).
- "Platform" kiracısı listede görünmez. Ona yapılan her yazma isteği `409 Tenants.Protected` döner.

## 2) Kurallar (tek yer: `TenantDeletionPolicy`)

| Sabit | Değer | Anlam |
|---|---|---|
| `ClosedDaysBeforeDeletion` | 30 | Kapanıştan bu yana en az bu kadar gün geçmeden silme talebi açılamaz |
| `InactivityDays` | 30 | Son bu kadar günde etkinlik varsa talep açılamaz ve silme yürütülemez |
| `SoleAdminWaitDays` | 7 | Tek platform yöneticisi varsa, talep eden kendi talebini ancak bu kadar gün sonra onaylayabilir |
| `ApprovalValidDays` | 30 | Onay bu kadar gün geçerlidir; sonra talep yürütülemez |

**Ad onayı:** `confirmName`, kiracı adıyla birebir aynı olmalıdır. Baş/son boşluk ve NFC/NFD farkı sayılmaz; büyük-küçük harf ve Türkçe karakter sayılır. Uyuşmazsa `400 Tenants.ConfirmationMismatch` döner.

**Neden:** `reason` 10–500 karakterdir. Boşsa ya da sınır dışındaysa `400` doğrulama hatası döner.

**Son etkinlik** (`lastActivityAtUtc`): kiracı üyesi personelin en yeni etkinlik anıdır; platform yöneticileri sayılmaz. İki kaynaktan hesaplanır:
- Giriş: bu kiracının oturum belirtecinin `CreatedAtUtc` ya da `LastUsedAtUtc` değeri.
- Kayıt: başarılı denetim kaydının `OccurredAtUtc` değeri.

Hiç etkinlik yoksa `null` döner.

## 3) Okuma uçları

### `GET /api/v1/admin/tenants?search=&page=1&pageSize=20`

Sorgu parametreleri, sıralama ve yeni alanlar §9.2'dedir (2026-12-02: `state` filtresi, sahip ve iletişim bilgisi, kayıt tarihine göre yeniden eskiye).

Yanıt `200 PagedResult<AdminTenantListItemDto>`:

```json
{ "items": [ {
    "id": "…", "name": "Örnek Klinik", "status": "Active" | "Closed",
    "createdAtUtc": "…", "closedAtUtc": null,
    "openDeletionStatus": null | "PendingApproval" | "Approved"
} ], "page": 1, "pageSize": 20, "totalItems": 1, "totalPages": 1 }
```

### `GET /api/v1/admin/tenants/{tenantId}`

Yanıt `200 AdminTenantDetailDto`:

| Alan | Tür | Not |
|---|---|---|
| `id`, `name`, `createdAtUtc` | | |
| `status` | `Active` \| `Closed` | |
| `closure` | `{ closedAtUtc, closedByName, reason }` \| `null` | Kapalıyken dolu |
| `lastActivityAtUtc` | DateTime? | §2 |
| `memberCount`, `clinicCount` | int | Bağlam için |
| `deletionEligibility` | `{ canRequest, blockers[], earliestRequestAtUtc? }` | Talep açılabilir mi. `blockers` §5'teki kodlardır. `earliestRequestAtUtc` yalnız `ClosedTooRecently` engelinde dolar (kapanış + 30 gün) |
| `openRequest` | `TenantDeletionRequestDto` \| `null` | Onay bekleyen ya da onaylı (süresi dolmamış) talep |
| `history` | `TenantDeletionRequestDto[]` | Bu kiracının kapanmış talepleri (iptal), yeniden eskiye |

`404 Tenants.NotFound` döner, eğer:
- kiracı yoksa (silinmişse), ya da
- kiracı Platform kiracısıysa.

### `GET /api/v1/admin/tenants/deleted?page=1&pageSize=20`

Tamamlanmış silmeler (silme izi; kiracı satırı artık yok). Sıralama: tamamlanma anı, yeniden eskiye.

Yanıt: `200 PagedResult<TenantDeletionRequestDto>`.

### `TenantDeletionRequestDto`

| Alan | Tür | Not |
|---|---|---|
| `id`, `tenantId`, `tenantName` | | `tenantName` talep anındaki kopyadır |
| `status` | `PendingApproval` \| `Approved` \| `Cancelled` \| `Completed` | |
| `reason` | string | Talep nedeni |
| `requestedAtUtc`, `requestedByName` | | |
| `tenantClosedAtUtc` | DateTime | Talep anındaki kapanış anı |
| `approval` | `{ approvedAtUtc, approvedByName, mode: "SecondAdmin" \| "SoleAdminAfterWait", expiresAtUtc, isExpired }` \| `null` | |
| `approvalRule` | `{ canApprove, blocker?, earliestAtUtc? }` \| `null` | Yalnız `PendingApproval` durumunda ve **çağıran yönetici için** dolar. `blocker` değerleri: `SecondApproverRequired`, `ApprovalTooEarly` |
| `cancellation` | `{ cancelledAtUtc, cancelledByName, reason }` \| `null` | |
| `backup` | `{ takenAtUtc, directory }` \| `null` | Komut yedeği aldıktan sonra dolar |
| `completion` | `{ completedAtUtc, completedByName, deletedRowCount }` \| `null` | |
| `executeCommand` | string? | Yalnız `Approved` durumunda ve onay süresi dolmamışsa dolar: sunucuda çalıştırılacak komut satırı (§6). İçinde parola ya da bağlantı bilgisi yoktur |

## 4) Yazma uçları

Bütün yazma uçları başarıda `200 AdminTenantDetailDto` döner (güncel durum). Hepsi denetim kaydı yazar (§7).

### `POST /api/v1/admin/tenants/{tenantId}/close`

Gövde: `{ "confirmName": "…", "reason": "…" }`.

Kiracıyı kapatır:
- `IsActive = false`.
- Kapanış anı, kimin kapattığı ve neden yazılır.
- Kiracının açık personel oturumları iptal edilir.

Veri, dosya ve aboneliğe dokunulmaz.

Hatalar:
- `404 Tenants.NotFound`
- `409 Tenants.Protected`
- `409 Tenants.AlreadyClosed`
- `400 Tenants.ConfirmationMismatch`

### `POST /api/v1/admin/tenants/{tenantId}/reopen`

Gövde: `{ "reason": "…" }`.

Kiracıyı açar ve kapanış alanlarını temizler. Açık silme talebi varsa aynı işlemde iptal edilir. İptal nedeni: "Hesap yeniden açıldı: {neden}".

Hatalar:
- `404 Tenants.NotFound`
- `409 Tenants.Protected`
- `409 Tenants.NotClosed`

### `POST /api/v1/admin/tenants/{tenantId}/deletion-requests`

Gövde: `{ "confirmName": "…", "reason": "…" }`.

`PendingApproval` durumunda bir talep açar. Süresi dolmuş onaylı bir talep varsa, önce o talep "Onay süresi doldu" nedeniyle iptal edilir.

Hatalar:
- `404 Tenants.NotFound`
- `409 Tenants.Protected`
- `400 Tenants.ConfirmationMismatch`
- `409 Tenants.DeletionBlocked`: `extensions.blockers` (dizi, §5) ve `extensions.earliestRequestAtUtc` döner.

### `POST /api/v1/admin/tenants/{tenantId}/deletion-requests/{requestId}/approve`

Gövde: `{ "confirmName": "…" }`.

Onay iki yoldan biriyle verilir:
- **İkinci yönetici** (`SecondAdmin`): onaylayan, talep edenden farklı bir platform yöneticisidir.
- **Tek yönetici, bekleme sonrası** (`SoleAdminAfterWait`): etkin platform yöneticisi sayısı 1'dir ve talepten bu yana `SoleAdminWaitDays` gün geçmiştir.

Onay anında koşullar yeniden denetlenir (kiracı hâlâ kapalı, 30 gün, etkinlik yok).

Hatalar:
- `404 Tenants.DeletionRequestNotFound`
- `409 Tenants.DeletionRequestNotPending`
- `409 Tenants.DeletionSecondApproverRequired`: ikinci yönetici varken talep eden kendi talebini onaylayamaz.
- `409 Tenants.DeletionApprovalTooEarly`: `extensions.earliestAtUtc` döner.
- `409 Tenants.DeletionBlocked`: `extensions.blockers` döner.
- `400 Tenants.ConfirmationMismatch`

### `POST /api/v1/admin/tenants/{tenantId}/deletion-requests/{requestId}/cancel`

Gövde: `{ "reason": "…" }`.

`PendingApproval` ya da `Approved` durumundaki talebi iptal eder. Bu işlemi her platform yöneticisi yapabilir.

Hatalar:
- `404 Tenants.DeletionRequestNotFound`
- `409 Tenants.DeletionRequestClosed`: talep zaten iptal edilmiş ya da tamamlanmış.

## 5) Silme engelleri (`blockers`)

| Kod | Anlam |
|---|---|
| `Protected` | Platform kiracısı |
| `NotClosed` | Kiracı açık |
| `ClosedTooRecently` | Kapanıştan bu yana 30 gün geçmedi |
| `RecentActivity` | Son 30 günde etkinlik var |
| `RequestAlreadyOpen` | Onay bekleyen ya da geçerli onaylı talep var |

## 6) Yürütme (DbMigrator, API dışı)

```
purge-tenant --request <talep kimliği> --confirm "<kiracı adı>" --by <platform yöneticisi e-postası> [--skip-files]
purge-tenant --tenant <kiracı kimliği> --dry-run
export-tenant --tenant <kiracı kimliği> --out <klasör>
```

**`purge-tenant --request`** şu sırayla çalışır:

1. **Koşulları yeniden denetler** (aynı politika). Herhangi biri sağlanmazsa çıkış kodu 1 olur ve hiçbir şey yazılmaz:
   - Talep `Approved` durumunda ve onayı süresi içinde.
   - Kiracı kapalı ve kapanış anı `tenantClosedAtUtc` ile aynı.
   - Kapanıştan 30 gün geçmiş.
   - Son 30 günde etkinlik yok.
   - `--confirm` kiracı adıyla aynı.
   - `--by` etkin bir platform yöneticisi.
2. **Yedek alır** ve klasörü `TenantPurge:BackupDirectory/<kiracı>/<yyyyMMdd-HHmmss-fff>/` olur (yedek yarıda kalırsa klasör silinir):
   - `veri.zip`: tam veri paketi.
   - `komut.bak` ve `sorgu.bak`: `COPY_ONLY, CHECKSUM` yedeği, ardından `RESTORE VERIFYONLY`.
   - `dosyalar.zip`: kiracının dosya dizini.
   - `yedek.json`: yollar, boyutlar, SHA-256.

   SQL yedeği `TenantPurge:SqlBackupDirectory` yoluna yazılır; bu ayar boşsa SQL Server'ın varsayılan yedek klasörü (`InstanceDefaultBackupPath`) kullanılır. Bir adım başarısız olursa çıkış kodu 1 olur ve silme yapılmaz.
3. **Kaydeder:** yedek bilgisini talebe yazar.
4. **Siler:** `TenantPurger` çalışır. Talep `TenantDeletionRequests` tablosunda kalır; bu tablo silme planında korunur.
5. **Tamamlar:** talebi `Completed` yapar (yürüten, an, toplam satır) ve `Tenants.Deletion.Execute` denetim kaydını yazar.

Yarıda kalan silme aynı komutla yeniden çalıştırılır. Bu durumda kiracı satırı artık yoktur; yedek yeniden alınmaz, kalan satır ve dosyalar silinir.

**`--tenant --dry-run`** yalnız sayar. `--tenant` dry-run olmadan reddedilir.

**`export-tenant`** yalnız `veri.zip` üretir. Kapalı kiracının veri talebi için kullanılır.

## 7) Denetim kaydı

| Eylem | Hedef |
|---|---|
| `Tenants.Close` | `TenantId=…` |
| `Tenants.Reopen` | `TenantId=…` |
| `Tenants.Deletion.Request` | `TenantId=…` |
| `Tenants.Deletion.Approve` | `TenantId=…;RequestId=…` |
| `Tenants.Deletion.Cancel` | `TenantId=…;RequestId=…` |
| `Tenants.Deletion.Execute` | `TenantId=…;RequestId=…;Rows=…` (DbMigrator, aktör `--by`) |

Nedenler istek yükünde durur. Platform yöneticisinin denetim kayıtları kiracı silmesinde silinmez.

## 8) Veri

**`Tenants` tablosuna eklenen kolonlar:**
- `ClosedAtUtc` (datetime2, null olabilir)
- `ClosedByUserId` (Guid, null olabilir)
- `ClosedReason` (nvarchar(500), null olabilir)

**Yeni tablo `TenantDeletionRequests`.** Kiracıya ait değildir: global filtre uygulanmaz ve kiracıya yabancı anahtar yoktur.

| Kolon | Not |
|---|---|
| `Id` | |
| `TargetTenantId` | Index |
| `TenantName` | En çok 200 karakter |
| `TenantClosedAtUtc` | |
| `Status` | int |
| `Reason` | En çok 500 karakter |
| `RequestedByUserId`, `RequestedByName`, `RequestedAtUtc` | |
| `ApprovedByUserId?`, `ApprovedByName?`, `ApprovedAtUtc?`, `ApprovalMode?` | |
| `CancelledByUserId?`, `CancelledByName?`, `CancelledAtUtc?`, `CancelReason?` | |
| `BackupTakenAtUtc?`, `BackupDirectory?` | |
| `CompletedByUserId?`, `CompletedByName?`, `CompletedAtUtc?`, `DeletedRowCount?` | |

Migration adı: `AddTenantClosureAndDeletionRequests`.

## 9) Hesap listesi ve kayıt bilgileri (2026-12-02, dal `feature/yonetici-deneme-kayitlari`)

Kaynak: kullanıcı isteği (kurucu, platform yöneticisi): "Kim deneme açmış, kayıtlı kullanıcı bilgilerini görmek istiyorum." ve "Burada filtre koyalım; açık ve kapalı hesaplar ayrılsın." Koordinatör eki: "ücretli plana geçti" yalnız gerçek tahsilattır; tanıtım/test hesapları ölçümlere girmez. Platform yöneticisi kiracılar arası okur; klinik rolleri `403` alır (§1).

Migration: `AddTenantIsInternal` (`Tenants.IsInternal bit NOT NULL DEFAULT 0`). Mevcut tanıtım/test kiracıları için tek seferlik komut: `DbMigrator set-internal-tenant --tenant <guid> [--off]`.

### 9.1 Ücretli plana geçiş ve abonelik durumu

**Doğrulanmış tahsilat (tek tanım: `BillingCheckoutSession.IsVerifiedCollection`):** tamamlanmış (`Completed`) ve gerçek ödeme sağlayıcısının (`Iyzico`, `Stripe`) oturumu. Bu sağlayıcıların oturumu yalnız sağlayıcının doğruladığı ödemeyle tamamlanır (webhook ya da sağlayıcı sorgusu). `Manual` (geliştirme/test) oturumu elle tamamlanabildiği için tahsilat sayılmaz. Elle girilecek havale tahsilatı geldiğinde bu tanıma eklenir. Deneme ölçümlerindeki dönüşüm (`conversion`), hesap listesindeki `Paid` ve kayıt bilgilerindeki `activation.converted` bu tanımı kullanır. Abonelik durumunun `Active` olması (ör. tanıtım hesabına verilen Kurumsal paket, kurucu kliniğin ücretsiz dönemi) dönüşüm değildir.

`accountState` (tek yer: `TenantAccountStates.Classify`):

| `accountState` | Koşul |
|---|---|
| `Trial` | Etkin abonelik durumu `Trialing` |
| `Paid` | Etkin abonelik durumu `Active` ve doğrulanmış tahsilat var |
| `Complimentary` | Etkin abonelik durumu `Active`, tahsilat yok (ekranda "Ücretsiz") |
| `Expired` | Etkin abonelik durumu `ReadOnly` ya da `Cancelled`; aboneliği olmayan kiracı da |

Etkin durum, abonelik uçlarındaki kuralla aynıdır (`TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus`): bitmiş deneme ve ödenmemiş dönem `ReadOnly` sayılır. Hesabın açık/kapalı olması ayrı eksendir (§9.2 `status`); `Closed` artık `accountState` değeri değildir.

**İç hesap (`isInternal`):** tanıtım ya da test hesabı. Deneme ölçümlerinin kohortuna girmez (deneme sayısı, örnek klinik, aktivasyon ve dönüşüm oranları). Hesabın işleyişini değiştirmez. `seed-demo-clinic` işareti kendisi koyar.

### 9.2 `GET /api/v1/admin/tenants?status=Open&state=&excludeInternal=false&search=&page=1&pageSize=20`

- `status` (ana filtre): `Open` (varsayılan) \| `Closed` \| `All`. Kapalı hesap: `status = Closed` olan kiracı (kapatılmış ya da kapanış anı olmadan pasif eski kayıt). Geçersiz değer `400 TenantAccounts.InvalidStatus`.
- `state` (ikinci filtre, isteğe bağlı): `Trial` \| `Paid` \| `Complimentary` \| `Expired`; boşsa hepsi. Geçersiz değer `400 TenantAccounts.InvalidState`.
- `excludeInternal`: `true` ise iç hesaplar listeden ve sayılardan çıkar.
- `search`: kurum adı, sahibin adı ve e-postasında içerir araması (Türkçe büyük-küçük harf duyarsız).
- Sıralama: kayıt tarihine göre, yeniden eskiye.
- Her istek denetim kaydına yazılır (`AdminTenants.List`).

**Değişiklik:** yanıt artık `PagedResult` değil, `AdminTenantListDto`: `{ items, page, pageSize, totalItems, totalPages, counts: { open, closed } }`. `counts`, `status` dışındaki filtrelerle (`state`, `excludeInternal`, `search`) açık ve kapalı hesap sayısıdır; ekrandaki "Açık 2 · Kapalı 1" buradan gelir.

`AdminTenantListItemDto`:

| Alan | Tür | Not |
|---|---|---|
| `id`, `name`, `status`, `createdAtUtc`, `closedAtUtc`, `openDeletionStatus` | | Önceki alanlar |
| `deletionRequestableAtUtc` | DateTime? | Kapalı hesapta kalıcı silme talebinin açılabileceği en erken an: kapanış + 30 gün (`TenantDeletionPolicy.EarliestRequestAt`). Açık hesapta `null`. Ekran kalan günü buradan hesaplar; etkinlik gibi diğer engeller ayrıntıdadır (`deletionEligibility`) |
| `accountState` | `Trial` \| `Paid` \| `Complimentary` \| `Expired` | §9.1 |
| `isInternal` | bool | İç hesap (tanıtım/test) |
| `planCode` | `Basic` \| `Pro` \| `Premium` \| `null` | Abonelik yoksa `null` |
| `trialEndsAtUtc` | DateTime? | Deneme bitişi (abonelikte varsa) |
| `owner` | `{ name, email }` \| `null` | Kaydı açan kişi: kiracıya ilk katılan üye (platform yöneticileri hariç). `name` boş olabilir |
| `phone` | string? | Faturalama profilindeki şirket telefonu, yoksa ilk kliniğin telefonu. Kayıt formunda telefon alınmaz |
| `city` | string? | İlk kliniğin ili (kayıtta alınır) |
| `discountCode` | string? | Kayıtta ya da ilk ödemeden önce kullanılan kod (ör. `ILK10`) |
| `exampleClinicLoaded` | bool | Örnek klinik yüklendi mi (aktivasyon kaydı; sonradan temizlenmiş olabilir) |
| `lastActivityAtUtc` | DateTime? | Son giriş ya da işlem; §2'deki "son etkinlik" tanımı (`ITenantClosureFacts`). Etkinlik yoksa `null` |

### 9.3 `GET /api/v1/admin/tenants/{tenantId}` — `registration` ve `isInternal`

Ayrıntı yanıtına (`AdminTenantDetailDto`) `registration` ve `isInternal` eklenir; yazma uçlarının döndürdüğü ayrıntıda da bulunur. `GET` isteği denetim kaydına yazılır (`AdminTenants.Read`).

```json
"isInternal": false,
"registration": {
  "accountState": "Trial", "planCode": "Pro",
  "trialStartsAtUtc": "…", "trialEndsAtUtc": "…", "firstPaidCollectionAtUtc": null,
  "owner": { "name": "Ayşe Yılmaz", "email": "ayse@example.com" },
  "phone": null, "city": "İzmir",
  "taxIdentityMasked": "12*******90", "hasTaxIdentity": true,
  "discountCode": "ILK10",
  "exampleClinic": { "loadedAtUtc": "…", "present": true },
  "activation": { "firstActionAtUtc": "…", "firstActionKind": "ClientCreated", "activated": true, "quick": true, "converted": false }
}
```

- `firstPaidCollectionAtUtc`: ilk doğrulanmış tahsilatın anı (§9.1); yoksa `null`.
- `taxIdentityMasked`: faturalama profilindeki vergi numarası, yoksa kayıttaki VKN/TCKN; `TurkishTaxIdentity.Mask` ile maskeli. Tam değer §9.4'teki uçtan okunur.
- `exampleClinic.present`: örnek veri şu an var mı (`IExampleClinicCleaner.GetStatusAsync`, temizleme ucuyla aynı kural). `loadedAtUtc` aktivasyon kaydındaki yükleme anı.
- `activation`: deneme ölçümleriyle aynı tanım (`TrialActivationMetricsCalculator`). `activated` = ilk iş kaydı var; `quick` = deneme başlangıcından 10 dk içinde; `converted` = doğrulanmış tahsilat var. Deneme başlangıcı yoksa `quick` `false`.
- Kayıt IP'si ve ülkesi tutulmaz; alan yoktur.
- `memberCount`, `clinicCount` mevcut alanlardır (kullanıcı ve klinik sayısı).

### 9.4 `GET /api/v1/admin/tenants/{tenantId}/tax-identity`

Tam VKN/TCKN: `200 { "taxIdentityNumber": "1234567890" }`; kayıt yoksa `taxIdentityNumber: null`. Her okuma denetim kaydına yazılır (`AdminTenants.TaxIdentity.Read`); numara istek kaydında yer almaz. `404 Tenants.NotFound` (§3 ile aynı koşullar).

### 9.5 `GET /api/v1/admin/tenants/export.csv?status=&state=&excludeInternal=&search=`

Listedeki filtreyle aynı satırlar, sayfasız. UTF-8 BOM, `;` ayırıcı, tarih Europe/Istanbul `dd.MM.yyyy`, formül enjeksiyonuna karşı hücre koruması (satış ortağı CSV'siyle aynı desen). Dosya adı `vetinity-klinik-hesaplari.csv`. Her indirme denetim kaydına yazılır (`AdminTenants.Export`).

Sütunlar: `Kurum;Kayıt tarihi;Hesap;Kapanış tarihi;Paket;Durum;Deneme bitişi;Sahip;E-posta;Telefon;İl;İndirim kodu;Örnek klinik;Son etkinlik;İç hesap`. `Hesap` Açık/Kapalı; `Durum` Denemede/Ücretli/Ücretsiz/Süresi doldu. Vergi numarası dışa aktarmaya girmez.

### 9.6 `PUT /api/v1/admin/tenants/{tenantId}/internal`

Gövde `{ "isInternal": true }`. İç hesap işaretini koyar ya da kaldırır; kapalı hesapta da çalışır. `200` güncel ayrıntı (`AdminTenantDetailDto`). `404 Tenants.NotFound`; platform kiracısı `409 Tenants.Protected`. Her istek denetim kaydına yazılır (`AdminTenants.Internal.Set`).

### 9.7 Kişisel veri ve denetim

Gösterilen kişisel veri müşteri ilişkisi için gerekenlerle sınırlıdır: sahibin adı, e-postası ve işletme iletişim bilgisi. Vergi numarası maskeli gelir ve yalnız istenince, denetim kaydıyla açılır.

| Eylem | Hedef |
|---|---|
| `AdminTenants.List` | `Status=…;State=…;Internal=Include|Exclude;Search=yes|no` |
| `AdminTenants.Read` | `TenantId=…` |
| `AdminTenants.TaxIdentity.Read` | `TenantId=…` |
| `AdminTenants.Export` | `Status=…;State=…;Internal=Include|Exclude;Search=yes|no` |
| `AdminTenants.Internal.Set` | `TenantId=…;IsInternal=True|False` |

Arama metni hedefe yazılmaz (kişi adı ya da e-posta olabilir).

### 9.8 Testler

- Domain: `TenantPaidCollectionAndInternalTests` (tahsilat tanımı: sağlayıcı oturumu evet, `Manual` ve bitmemiş oturum hayır; iç hesap işareti; kapanış + 30 gün).
- Application: `AdminTenantAccountsTests` (tahsilatsız `Active` = `Complimentary`; açık/kapalı filtresi ve sayıları; iç hesap ve arama filtresi; kapalı hesapta silme tarihi; CSV sütunları; geçersiz filtre), `TrialActivationMetricsTests` (dönüşüm = ilk tahsilat).
- Entegrasyon: `TenantAccountsEndpointTests` (deneme ölçümleri yalnız doğrulanmış tahsilatı sayar ve iç hesabı dışarıda bırakır; liste açık/kapalı sayıları ve `Paid`/`Complimentary`; iç hesap değişikliği ve denetim kaydı; klinik kullanıcısı `403`).
