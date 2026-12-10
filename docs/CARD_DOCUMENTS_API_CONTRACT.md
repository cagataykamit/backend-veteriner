# Kart belgeleri API sözleşmesi (P4-2)

Hasta ve müşteri kartına dosya/belge ekleme: tahlil PDF'i, fotoğraf, imzalı onam formu taraması, eski programdan gelen kayıt.
Her pakette açık. Dosya kuralları görüntüleme/lab dosyalarıyla aynıdır ([IMAGING_API_CONTRACT.md](IMAGING_API_CONTRACT.md) §2, §5):
tür içerikten tespit edilir, virüs taramasından geçmeyen içerik yazılmaz, deneme kiracısında depolama kotası uygulanır.

## 1. Model

- **Belge** (`CardDocument`): kart (`Pet` | `Client`) + kart kimliği, tür, açıklama, ekleyen, zaman, klinik. Silme yumuşaktır.
- **Dosya**: her belgenin tek dosyası vardır (`StoredFile`, sahip türü `CardDocument`). Ad, boyut ve içerik türü dosyadadır.
- **Klinik**: belge, eklendiği aktif klinikte durur. Okuma kapsamı diğer klinik kayıtlarıyla aynıdır: kiracı + aktif klinik bağlamı
  + klinik ataması. Kapsam dışı belge yokmuş gibi `404` döner.
- Silinmiş (ADR-054) kartın belgeleri okunur; eklenemez, silinemez (`409 Pets.Deleted` / `Clients.Deleted`).
- Müşteri anonimleştirilince (ADR-055) müşteri kartı belgeleri ve dosyaları kapanır. Hasta belgeleri klinik kayıttır, kalır.

### Türler (`category`)

| Değer | Görünen ad |
|---|---|
| `LabResult` | Tahlil sonucu |
| `Photo` | Fotoğraf |
| `Consent` | Onam formu |
| `PreviousRecord` | Eski kayıt |
| `Report` | Rapor / sevk |
| `Other` | Diğer |

### Sınırlar

- Dosya türü: JPEG, PNG, WebP, PDF (içerikten). Başka tür `415 Files.UnsupportedType`.
- Dosya başına `FileStorage:MaxFileBytes` (varsayılan 15 MB): `413 Files.TooLarge`.
- Kart başına en çok 500 silinmemiş belge: `409 CardDocuments.LimitReached`.
- Açıklama en çok 500 karakter: `400 CardDocuments.Validation`.

## 2. İzinler

| Uç | Hasta kartı | Müşteri kartı |
|---|---|---|
| Liste, içerik, erişim URL'si | `Pets.Read` | `Clients.Read` |
| Yükleme, silme | `Pets.Update` | `Clients.Update` |

Yeni izin yoktur; mevcut roller değişmeden kullanır.

## 3. Uçlar

`{kart}` = `pets/{petId}` ya da `clients/{clientId}`. Hepsi `/api/v1` altında, Bearer ister.

### `GET /{kart}/documents`

Kartın belgeleri, yeniden eskiye. Yüklemesi bitmemiş belge listelenmez.

```json
[
  {
    "id": "…",
    "subject": "Pet",
    "subjectId": "…",
    "category": "LabResult",
    "description": "Dış laboratuvar, kontrol öncesi",
    "clinicId": "…",
    "createdByUserId": "…",
    "createdByName": "Dr. Elif Kaya",
    "createdAtUtc": "2026-12-10T09:00:00Z",
    "file": {
      "id": "…",
      "fileName": "hemogram.pdf",
      "contentType": "application/pdf",
      "kind": "Pdf",
      "sizeBytes": 312000,
      "sha256": "…",
      "uploadedAtUtc": "2026-12-10T09:00:00Z",
      "uploadedByUserId": "…"
    }
  }
]
```

`404 Pets.NotFound` / `Clients.NotFound`: kart kiracıda yok.

### `POST /{kart}/documents` (`multipart/form-data`)

| Alan | Zorunlu | Açıklama |
|---|---|---|
| `file` | evet | Tek dosya |
| `category` | hayır | Tür adı; yoksa `Other` |
| `description` | hayır | En çok 500 karakter |

`201` + belge (liste satırıyla aynı biçim). Belge ve dosya tek istekte yazılır; dosya reddedilirse belge de oluşmaz.

Hatalar: `400 Files.Validation` (boş dosya), `400 CardDocuments.ClinicScopeRequired` (aktif klinik yok), `403 Clinics.AccessDenied`,
`404` kart yok, `409 Pets.Deleted` / `Clients.Deleted`, `409 CardDocuments.LimitReached`, `413 Files.TooLarge`,
`415 Files.UnsupportedType`, `422 Files.MalwareDetected`, `422 Trial.*` (deneme kotası), `503 Files.ScanUnavailable` /
`Files.StorageUnavailable`.

### `GET /{kart}/documents/{documentId}/content[?download=true]`

Dosya akışı. `download=true` → `Content-Disposition: attachment`; yoksa `inline`. İndirme adının uzantısı içerikten gelen türe
göredir. Belge karta ait değilse, silinmişse ya da kapsam dışıysa `404 CardDocuments.NotFound`.

### `POST /{kart}/documents/{documentId}/access-url`

Önizleme (`<img>`, PDF çerçevesi, yeni sekme) için kısa ömürlü imzalı URL: `{ "url": "/api/v1/files/signed/…", "expiresAtUtc": "…" }`.
URL API köküne görelidir, Bearer istemez (IMAGING_API_CONTRACT.md §5).

### `DELETE /{kart}/documents/{documentId}`

`204`. Belge listeden kalkar, dosyasının erişimi kapanır (fiziksel içerik silinmez). Denetim kaydı yazılır
(`CardDocument.Delete`). `404 CardDocuments.NotFound`, `409 Pets.Deleted` / `Clients.Deleted`.

## 4. Denetim ve veri

- Denetim: `CardDocument.Create` (hedef `PetId=…` / `ClientId=…`), `CardDocument.FileUpload`, `CardDocument.Delete`.
- Kiracı veri dışa aktarımı: `kart_belgeleri.csv` (dosya kaydı `dosyalar.csv`'de, `SahipKayitTuru=CardDocument`).
- Kiracı kalıcı silmesi ve örnek klinik temizliği belgeleri ve dosyalarını kapsar.

## 5. Kapsam dışı (sonraki iş)

- Sahip portalında belge paylaşımı.
- Belgenin türünü/açıklamasını sonradan düzenleme.
- Word, TIFF, HEIC gibi türler (yalnız JPEG, PNG, WebP, PDF).
