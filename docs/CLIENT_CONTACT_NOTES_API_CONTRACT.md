# Müşteri görüşme notları API sözleşmesi (P4-14)

Müşteri kartına tarihli görüşme kaydı: sekreterin "aradım, açmadı", "yarın gelecek", "borcu hatırlattım" gibi notları.
Her pakette açık.

Müşterinin mevcut **notu** (`Client.notes`, tek metin, en çok 4000 karakter; meslek, tercih, kalıcı uyarı) değişmez ve ayrı
kalır. Görüşme notu ise her biri ayrı satır olan, tarihli ve yazanı belli kayıtlardır.

## 1. Model

- **Görüşme notu** (`ClientContactNote`): müşteri, klinik, görüşme zamanı, kanal, metin, isteğe bağlı ilgili hasta, isteğe bağlı
  "tekrar ara" günü, yazan kullanıcı, son düzenleyen. Silme yumuşaktır.
- **Klinik**: not, yazıldığı aktif klinikte durur. Okuma kapsamı diğer klinik kayıtlarıyla aynıdır: kiracı + aktif klinik bağlamı
  + klinik ataması. Kapsam dışı not yokmuş gibi `404` döner.
- Silinmiş (ADR-054) müşterinin notları okunur; eklenemez, düzenlenemez, silinemez (`409 Clients.Deleted`).
- Peşin müşteriye (sistem kaydı) not yazılmaz: `400 Clients.WalkInReadOnly`.
- Müşteri anonimleştirilince (ADR-055) görüşme notları silinir (metin kişisel veri içerir).
- İçe aktarma geri alınırken görüşme notu olan müşteri silinmez (neden kodu `HasContactNotes`).

### Kanallar (`channel`)

| Değer | Görünen ad |
|---|---|
| `Phone` | Telefon |
| `WhatsApp` | WhatsApp |
| `InPerson` | Yüz yüze |
| `Other` | Diğer |

### Kurallar

- `text` zorunlu, kırpılır, en çok 2000 karakter.
- `contactedAtUtc` verilmezse şimdiki zaman. Gelecek zaman (5 dakikadan ileri) reddedilir.
- `followUpOn` (İstanbul günü, `yyyy-MM-dd`) isteğe bağlı; görüşme gününden önce olamaz. Düzenlemede gün değişirse (ya da
  temizlenirse) "Arandı" işareti düşer: yeni gün yeni hatırlatmadır.
- `petId` isteğe bağlı; müşterinin kiracıdaki hastası olmalı (silinmiş hasta da seçilebilir).
- Hatalar `400 ClientContactNotes.Validation` (ileti alan adını söyler).

## 2. İzinler

| İşlem | İzin |
|---|---|
| Liste | `Clients.Read` |
| Ekleme; kendi notunu düzenleme ve silme | `ClientContactNotes.Create` |
| Başkasının notunu düzenleme ve silme | `ClientContactNotes.Create` + `ClientContactNotes.Manage` |
| "Arandı" (kimin yazdığına bakılmaz) | `ClientContactNotes.Create` |

Varsayılan roller: `Create` Admin, Owner, ClinicAdmin, Veteriner, Sekreter; `Manage` Admin, Owner, ClinicAdmin. Seed ile gelir;
mevcut özel roller elle almalı. Yetkisi olmayan kullanıcı başkasının notunu değiştirmeye kalkarsa `403 ClientContactNotes.EditForbidden`.

## 3. Uçlar

Hepsi `/api/v1/clients/{clientId}/contact-notes` altında, Bearer ister.

### `GET /clients/{clientId}/contact-notes`

Müşterinin notları, görüşme zamanına göre yeniden eskiye (eşitlikte yazılış sırası).

```json
[
  {
    "id": "…",
    "clientId": "…",
    "clinicId": "…",
    "contactedAtUtc": "2026-12-10T08:40:00Z",
    "channel": "Phone",
    "text": "Aradım, açmadı. Öğleden sonra tekrar denenecek.",
    "petId": "…",
    "petName": "Pamuk",
    "followUpOn": "2026-12-11",
    "followUpDoneAtUtc": null,
    "followUpDoneByName": null,
    "createdByUserId": "…",
    "createdByName": "Ayşe Yılmaz",
    "createdAtUtc": "2026-12-10T08:41:12Z",
    "updatedAtUtc": null,
    "updatedByName": null,
    "canEdit": true
  }
]
```

- `petId`, `petName`, `followUpOn`, `updatedAtUtc`, `updatedByName` boş olabilir.
- `followUpDoneAtUtc`, `followUpDoneByName`: "tekrar ara" "Arandı" ile kapatıldıysa zaman ve kapatan; açıksa `null`.
- `canEdit`: isteği yapan kullanıcı bu notu düzenleyip silebilir mi (yazan + `Create`, ya da `Create` + `Manage`; müşteri silinmişse
  `false`). Arayüz düğmeleri buna göre gösterir; kural sunucudadır.

`404 Clients.NotFound`: müşteri kiracıda yok.

### `POST /clients/{clientId}/contact-notes`

```json
{
  "channel": "Phone",
  "text": "Borcu hatırlattım, cuma ödeyecek.",
  "contactedAtUtc": "2026-12-10T08:40:00Z",
  "petId": null,
  "followUpOn": "2026-12-12"
}
```

`channel` ve `text` zorunlu; diğerleri isteğe bağlı. `201` + not (liste satırıyla aynı biçim).

Hatalar: `400 ClientContactNotes.Validation`, `400 ClientContactNotes.ClinicScopeRequired` (aktif klinik yok),
`403 Clinics.AccessDenied`, `404 Clients.NotFound`, `409 Clients.Deleted`, `400 Clients.WalkInReadOnly`.

### `PUT /clients/{clientId}/contact-notes/{noteId}`

Gövde `POST` ile aynı; tüm alanlar yazılır (`contactedAtUtc` boşsa notun mevcut zamanı korunur, `petId`/`followUpOn` boşsa
temizlenir). `200` + not.

Hatalar: `POST` hatalarına ek olarak `403 ClientContactNotes.EditForbidden`, `404 ClientContactNotes.NotFound`.

### `DELETE /clients/{clientId}/contact-notes/{noteId}`

`204`. Not listeden kalkar. `403 ClientContactNotes.EditForbidden`, `404 ClientContactNotes.NotFound`, `409 Clients.Deleted`.

### `POST /clients/{clientId}/contact-notes/{noteId}/follow-up-done` ("Arandı")

Notun "tekrar ara" hatırlatmasını kapatır; not Bugün açık işlerinden düşer (`OPEN_ITEMS_API_CONTRACT.md` madde 11). Günü gelmeden de
kapatılabilir. Notu yazan değil, `Create` izni olan herkes kapatır (geri aramayı çoğu zaman resepsiyon yapar).

Gövde isteğe bağlıdır:

```json
{
  "channel": "Phone",
  "resultText": "Açtı, cumartesi aşıya gelecek.",
  "nextFollowUpOn": null
}
```

- `resultText` doluysa aynı klinikte, aynı hastayla, şimdiki zamanla **yeni görüşme notu** eklenir (`channel` boşsa `Phone`). Kapatma ve
  ekleme tek kayıtta yazılır.
- `nextFollowUpOn`: yeni notun "tekrar ara" günü ("yine açmadı, yarın tekrar"); yalnız `resultText` ile verilir.

`200`:

```json
{ "note": { "...": "kapatılan not" }, "resultNote": { "...": "eklenen not ya da null" } }
```

Hatalar: `400 ClientContactNotes.NoFollowUp` (notta gün yok), `400 ClientContactNotes.Validation` (sonuç notu kuralları; sonuç notu
olmadan `nextFollowUpOn`), `404 ClientContactNotes.NotFound`, `409 ClientContactNotes.FollowUpAlreadyDone` (zaten kapatılmış),
`409 Clients.Deleted`, `400 Clients.WalkInReadOnly`.

## 4. Denetim ve veri

- Denetim: `ClientContactNote.Create` (hedef `ClientId=…`), `ClientContactNote.Update` ve `ClientContactNote.Delete`
  (hedef `ClientId=…;ClientContactNoteId=…`); "Arandı" `ClientContactNote.FollowUpDone` (aynı hedef).
- Kiracı veri dışa aktarımı: `gorusme_notlari.csv` (`Arandi` sütunu kapatma zamanıdır).
- Örnek klinik temizliği notları kapsar.

## 5. Kapsam dışı (sonraki iş)

- Hasta kartında hastaya bağlı görüşme notlarının gösterilmesi.
- Notun WhatsApp/SMS gönderimiyle otomatik oluşması.
