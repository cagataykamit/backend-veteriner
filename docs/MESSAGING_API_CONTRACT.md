# Klinik–hasta sahibi mesajlaşması API sözleşmesi (MSG-001…006, ADR-060)

Hasta sahibi portaldan yazar, klinik panelden yanıtlar. İlk sürümde tek kanal portaldır: WhatsApp, SMS, hazır yanıt, yapay zekâ ve
genel görev sistemi yoktur. Ayrı ücreti ve ayrı paket kapısı yoktur; portal açık olan her klinik kullanabilir.

## 1. Model

- **Konuşma** (`Conversation`): kiracı, klinik, müşteri, en çok bir hasta (`petId` boşsa "Genel konu"), durum (`Open`/`Closed`),
  sıra (`Clinic`/`Owner`), bekleme başlangıcı, üstlenen kullanıcı, tarafların son mesaj ve okuma sıra numaraları.
- **Kayıt** (`ConversationEntry`): konuşmanın tek zaman çizgisi. Mesajlar ve olaylar aynı `sequence` ile sıralanır; kayıt
  değiştirilmez ve silinmez.
- **Ek**: `StoredFile` (`ConversationMessage` sahip türü, sahibi mesaj kaydı). Dosya kuralları ortaktır (`IMAGING_API_CONTRACT.md` §5).

### Konuşma kuralları

1. Aynı klinik + müşteri + hasta (ya da genel konu) için en çok **bir açık** konuşma vardır (benzersiz indeks).
2. Yeni mesajın konuşması: açık olan varsa o; yoksa son **7 gün** içinde kapatılmış en yeni konuşma yeniden açılır; o da yoksa yeni
   konuşma. Kural iki taraf için aynıdır ve tek yerdedir.
3. Hasta sahibi yazınca sıra kliniğe geçer; bekleme, yanıtlanmamış **ilk** mesajdan başlar. Klinik yazınca sıra hasta sahibine geçer.
4. **Yanıtlayan üstlenir.** Başkasındaki konuşmaya yanıt yazan onu devralır. Hasta sahibi kapalı konuşmayı yeniden açarsa konuşma
   ortak sıraya döner.
5. Kapatma onaysızdır ve geri alınır (`reopen`); geri alınca sıra ve bekleme kapatmadan önceki hâline döner. Kapatma isteği görülen son
   `sequence`'i taşır: arada hasta sahibi yazdıysa `409 Messaging.NewMessageArrived`, konuşma açık kalır.
6. Kapalı konuşmaya klinik yanıtı `409 Messaging.ConversationClosed`; önce geri alınır. Hasta sahibinin mesajı hiçbir zaman kaybolmaz:
   kapatmayla çakışırsa konuşmayı yeniden açar.
7. Mesai dışı: klinik kapalıyken gelen mesajdan sonra `AfterHoursNotice` kaydı yazılır (aynı açılış saati için bir kez). Saat, çalışma
   saatlerinden hesaplanır; çalışma saati girilmemişse not yazılmaz.
8. Yazışma silinmez. Müşteri anonimleştirilince (ADR-055) mesaj metinleri silinir, ekler kapanır, konuşma kapanır. Müşteri silinince
   (ADR-054) açık konuşmaları kapanır, yazışma durur.

### Ne zaman yazılır, ne zaman okunur

| Durum | Klinik yazar | Hasta sahibi yazar | Eski yazışma okunur |
|---|---|---|---|
| Anahtar açık | evet | evet | evet |
| Anahtar kapalı (varsayılan) | hayır, `409 Messaging.Disabled` | hayır, `409 Messaging.Disabled` | iki tarafta da evet |
| Abonelik salt okunur | hayır, `403` | hayır, `409 Messaging.Disabled` (klinik yanıtlayamaz) | evet |
| Müşterinin bu klinikte açık portal bağı yok | hayır, `409 Messaging.ClientNotOnPortal` | — | klinik evet |

### Enum'lar

`status`: `Open`, `Closed` · `turn`: `Clinic`, `Owner` · `kind`: `OwnerMessage`, `ClinicMessage`, `AfterHoursNotice`, `Assigned`,
`Closed`, `Reopened`, `PetLinked`, `AppointmentCreated`, `FollowUpCreated`.

Portal yalnız `OwnerMessage`, `ClinicMessage`, `AfterHoursNotice` ve `AppointmentCreated` kayıtlarını görür; üstlenme, devir ve
"Tekrar ara" klinik içidir.

### Sınırlar

- Metin kırpılır, en çok 4000 karakter; dosya varsa metin boş olabilir.
- Mesaj başına en çok 5 dosya; dosya başına ortak sınır (varsayılan 15 MB), JPEG/PNG/WebP/PDF. İstek gövdesi tavanı 51 MB.
- Hasta sahibi: müşteri başına 10 dakikada en çok 20 mesaj → `429 Messaging.TooManyMessages`. Ayrıca genel `portal` IP sınırı.
- `requestId` (GUID) zorunlu. Aynı kimlikle tekrar gelen istek ilk mesajı döner, ikinci kayıt oluşmaz. Kimlik başka bir müşteri ya da
  yazarın mesajına aitse `409 Messaging.RequestIdConflict`.

## 2. İzinler ve kapsam

| İzin | Kapsam | Varsayılan roller |
|---|---|---|
| `Messages.Read` | Liste, yazışma, ek okuma | Admin, Owner, ClinicAdmin, Veteriner, Sekreter |
| `Messages.Reply` | Yazma, üstlenme/devir, kapatma, hasta bağlama, randevu/tekrar ara bağı | aynı roller |

Klinik ayarı mevcut klinik ayar yetkisiyle (`Clinics.Update`). Uçlar **aktif klinikte** çalışır (seçili değilse `400
Messaging.ClinicScopeRequired`); klinik ataması her istekte denetlenir. Kapsam dışı konuşma `404 Messaging.NotFound`.

Portal uçları bağ sahipliğini `OwnerPortalAccess` ile çözer; konuşma bağın kiracısı, kliniği ve müşterisiyle aranır, aksi `404`.

**Gizlilik:** mesaj metni denetim kaydına, günlüğe, bildirime ve e-postaya yazılmaz; denetimde konuşma kimliği ve işlem kalır.

## 3. Panel uçları (`/api/v1`)

### `GET /messaging/summary` — `Messages.Read`

Menü sayısı, Bugün çipi ve sayfa başlığı buradan beslenir. Aktif klinik yoksa ya da anahtar kapalıysa `isEnabled=false` döner ve
sayılar 0'dır.

```json
{ "isEnabled": true, "awaitingClinicCount": 3, "awaitingOwnerCount": 2, "mineCount": 1, "veterinarianCount": 1, "withoutPetCount": 1,
  "closedTodayCount": 4, "oldestAwaitingSinceUtc": "2026-12-25T06:10:00Z" }
```

`mineCount`, `veterinarianCount` ve `withoutPetCount` açık konuşmaları sayar. `veterinarianCount`: kliniğin bir hekimine devredilmiş.

### `GET /messaging/conversations` — `Messages.Read`

`status` (`Open` varsayılan), `filter` (`All`, `Mine`, `Veterinarian`, `WithoutPet`), `search` (müşteri, hasta, mesaj metni; en az 2
karakter), `page`, `pageSize` (1–100, varsayılan 50). Yanıt `PagedResult<ConversationListItemDto>`. Açıklarda önce sıra klinikte olanlar
(en uzun bekleyen önce), sonra hasta sahibinde olanlar (son mesaj önce); kapalılarda kapanış yeniden eskiye.

```json
{ "id": "…", "status": "Open", "turn": "Clinic", "clientId": "…", "clientName": "…", "petId": "…", "petName": "Badem",
  "speciesName": "Köpek", "assignedUserId": null, "assignedName": null, "assignedIsVeterinarian": false,
  "awaitingSinceUtc": "…", "lastMessageAtUtc": "…", "lastMessageText": "…", "lastMessageFromOwner": true,
  "lastMessageAttachmentCount": 1, "messageCount": 5, "closedAtUtc": null }
```

### `POST /messaging/conversations` — `Messages.Reply` (çok parçalı form)

Klinikten yeni mesaj: `clientId`, `petId?`, `text`, `requestId`, `files[]`. Yanıt `201 ConversationDetailDto`. Konuşma kural 2 ile bulunur.

### `GET /messaging/conversations/{id}` — `Messages.Read`

Başlık ve son 50 kayıt (`entries` eskiden yeniye, `hasEarlier`). Eskiler: `GET …/{id}/entries?before={sequence}&take=50`.

```json
{ "conversation": { "…": "ConversationListItemDto" }, "clientPhone": "…", "petBreed": "…", "petBirthDate": "2022-03-01",
  "ownerLastReadSequence": 4, "lastSequence": 7, "canWrite": true, "writeBlockedReason": null,
  "ownerLastSeenAtUtc": "…", "entries": [ ], "hasEarlier": false }
```

`writeBlockedReason`: `Disabled`, `ClientNotOnPortal`, `Closed`.

Kayıt (`ConversationEntryDto`):

```json
{ "id": "…", "sequence": 3, "kind": "ClinicMessage", "createdAtUtc": "…", "text": "…", "authorName": "Elif Kaya",
  "authorTitle": "Sekreter", "targetName": null, "relatedId": null, "eventAtUtc": null,
  "files": [ { "id": "…", "fileName": "…", "contentType": "image/jpeg", "sizeBytes": 1887436 } ] }
```

`authorName`/`authorTitle` yazıldığı andaki ad ve görevdir. `eventAtUtc`: mesai notunda açılış, randevuda randevu saati, tekrar arada gün.
`Assigned` kaydında `targetName` boşsa yazan kendisi üstlenmiştir.

### Diğer işlemler — `Messages.Reply`

| Uç | Gövde | Not |
|---|---|---|
| `POST …/{id}/messages` | form: `text`, `requestId`, `files[]` | Yanıt; `ConversationDetailDto` |
| `POST …/{id}/assign` | `{ "userId": "…" }` | "Hekime sor" ve "Devret". Alıcı `GET /messaging/assignees` listesinde olmalı: `400 Messaging.Validation` |
| `POST …/{id}/close` | `{ "lastSequence": 7 }` | Zaten kapalıysa etkisiz |
| `POST …/{id}/reopen` | — | "Geri al". Aynı hasta için başka açık konuşma varsa `409 Messaging.AnotherConversationOpen` |
| `POST …/{id}/pet` | `{ "petId": "…" }` | Yalnız hastasız konuşmaya; hastanın açık konuşması varsa `409 Messaging.AnotherConversationOpen` |
| `POST …/{id}/appointments` | `{ "appointmentId": "…" }` | Oluşturulmuş randevuyu konuşmaya kart olarak yazar; randevu müşterinin hastasına ve bu kliniğe ait olmalı. Tekrarı etkisiz |
| `POST …/{id}/follow-up` | `{ "followUpOn": "2026-12-28" }` | Görüşme defterine "Tekrar ara" notu ekler; ayrıca `ClientContactNotes.Create` ister |
| `POST …/{id}/files/{fileId}/save-to-card` | — | Eki hasta (yoksa müşteri) kartının belgelerine kopyalar; ayrıca kartın düzenleme izni (`Pets.Update` / `Clients.Update`) |

`GET …/{id}/files/{fileId}/content?download=` ve `POST …/{id}/files/{fileId}/access-url` (`Messages.Read`): diğer dosya uçlarıyla aynı.

`GET /messaging/assignees` (`Messages.Read`): `[{ "userId": "…", "name": "…", "title": "Hekim", "isVeterinarian": true }]`.

### `GET /clients/{clientId}/conversations` — `Clients.Read` + `Messages.Read`

Görüşme defterindeki "Portal" satırları; sayfalı (varsayılan 20), son mesaj yeniden eskiye. Liste öğesine ek olarak `replierNames` ve
son iki mesaj (`recentMessages`).

### `GET` / `PUT /clinics/{clinicId}/messaging-settings`

```json
{ "clinicId": "…", "isEnabled": false, "afterHoursNoticeEnabled": true, "isPortalOpen": true, "updatedAtUtc": null }
```

`PUT` gövdesi `{ "isEnabled": true, "afterHoursNoticeEnabled": true }`. Kayıt yoksa mesajlaşma kapalı, mesai notu açıktır. `isPortalOpen`:
kliniğin portalı açık ve paketinde var; `false` iken anahtar hasta sahibi tarafında etkisizdir.

## 4. Portal uçları (`/api/portal/v1/links/{linkId}`)

| Uç | Açıklama |
|---|---|
| `GET /messaging` | `{ canWrite, clinicName, clinicPhone, isClinicOpen, opensAtUtc, hasConversations, unreadConversationCount }`. `isClinicOpen` çalışma saati girilmemişse `null`; portal girişi `canWrite` ya da `hasConversations` ise görünür |
| `GET /conversations?page=&pageSize=` | Son mesaj yeniden eskiye; `{ id, petId, petName, status, lastMessageAtUtc, lastMessageText, lastMessageFromOwner, lastMessageAuthorName, lastMessageAttachmentCount, hasUnread }` |
| `GET /conversations/{id}?before=&take=` | `{ conversation, entries, hasEarlier, lastSequence }` |
| `POST /conversations/{id}/read` | `{ "sequence": 7 }`; geri gitmez |
| `POST /messages` | form: `conversationId?` ya da `petId?`, `text`, `requestId`, `files[]`. Yanıt konuşma ayrıntısı; `conversation.id` kural 2 nedeniyle istektekinden farklı olabilir |
| `GET /conversations/{id}/files/{fileId}/content?download=` | Ek akışı (Bearer) |

Portal klinik içi kayıtları, üstleneni ve "okundu" bilgisini almaz.

## 5. Bildirimler (koddan belirlenen gerçek durum)

- **Hasta sahibine:** e-posta (`OwnerNotificationType.ClinicMessage`, işlemsel). Okunmamış klinik mesajı yokken gelen ilk mesajda bir kez
  gider; okunana kadar yenisi gitmez. İletide mesaj metni yoktur. Push yalnız sağlayıcı anahtarı tanımlıysa gider; tanımlı değilse
  hiçbir şey gönderilmez. WhatsApp ve SMS gitmez. Portalda okunmamış sayısı görünür.
- **Kliniğe:** panel zili. Sıra kliniğe geçtiğinde üstlenen varsa ona, yoksa `Messages.Reply` izni olan ve kliniğe erişenlere
  (`OwnerMessageReceived`); devirde alıcıya (`ConversationAssigned`). Konuşma yanıtlanınca ya da kapanınca okunmamış bildirimleri okundu olur.
- Gerçek zamanlı bağlantı yoktur; panel ve portal belirli aralıkla yeniler.

## 6. Hata kodları

| Kod | HTTP |
|---|---|
| `Messaging.Validation`, `Messaging.ClinicScopeRequired` | 400 |
| `Messaging.NotFound` | 404 |
| `Messaging.Disabled`, `ClientNotOnPortal`, `ConversationClosed`, `NewMessageArrived`, `AnotherConversationOpen`, `PetAlreadyLinked`, `RequestIdConflict`, `ConcurrencyConflict` | 409 |
| `Messaging.TooManyMessages` | 429 |

Dosya hataları ortak `Files.*` kodlarıdır; bir dosya reddedilirse mesaj da gönderilmez.
