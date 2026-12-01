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

Sorgu parametresi `search`, ada göre içerir aramasıdır. Sıralama: ad.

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
