# Cihaz entegrasyonu ve klinik köprüsü sözleşmesi — ADR-059

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `decisions/ADR-059-cihaz-entegrasyonu-klinik-koprusu.md`, backlog `INT-009`–`INT-014` (`INT-001`, `INT-002`, `IMG-006` ADR-059'a bağlandı). İlgili: `EXTERNAL_API_CONTRACT.md` (anahtar biçimi deseni), `PLAN_FEATURES_API_CONTRACT.md` (403 gövdesi), ADR-007 (görüntüleme), ADR-040 (kiracı izolasyonu).

> **Durum:** Uygulandı (kod + hedefli test), dal `feature/cihaz-entegrasyonu`. Migration `AddDeviceIntegration` **hiçbir paylaşılan veritabanına uygulanmadı**. Yeni izinler `DeviceBridges.Manage` (Admin, Owner, ClinicAdmin) ve `DeviceResults.Manage` (bunlar + Veteriner). Yeni paket özelliği `DeviceIntegration` (pilot boyunca **tüm paketlerde açık**; fiyat kararı bekliyor, ADR-059 K10).

---

## 1) Kavram

- Klinikte bir Windows bilgisayarında **Vetinity Köprü** hizmeti çalışır. Cihazlar (röntgen CR, hemogram, biyokimya) yerel ağda köprüye gönderir; köprü sunucuya **yalnız giden HTTPS** ile yükler. Sunucu kliniğin ağına hiç bağlanmaz.
- Köprü panelden eklenir; eklemede bir kez gösterilen **köprü anahtarı** köprü kurulumunda girilir. Köprü bir kliniğe (şubeye) bağlıdır; kiracı ve klinik anahtardan çözülür.
- Gelen her mesaj/dosya önce **ham** saklanır (`DeviceResult`). Ayrıştırılabiliyorsa cihaz numarasıyla hastaya **otomatik** bağlanır; bağlanamayan **Eşleşmeyen sonuçlar** kutusuna düşer ve elle bağlanır ya da yok sayılır.

## 2) Köprü kimlik doğrulaması

| Konu | Kural |
|---|---|
| Başlık | `X-Bridge-Key: <anahtar>`; tek değer. |
| Biçim | `vtb_` + 8 karakter + `_` + 43 karakter (toplam 56). Dış API anahtarıyla (`vtk_`) aynı üretici (`PrefixedSecretKey`), ayrı işaret; biri diğerinin ucunda geçmez. |
| Saklama | Sunucuda yalnız SHA-256 özeti ve ilk 12 karakter (ön ek). Açık metin yalnız ekleme ve döndürme yanıtında bir kez (`Cache-Control: no-store`). Köprü bilgisayarında DPAPI (LocalMachine) ile şifreli saklanır. |
| Panel JWT'si | Köprü uçlarında `Authorization` başlığı varsa **401 `DeviceBridges.BearerNotAccepted`**. Köprü anahtarı panel uçlarında geçmez (401). |
| Hatalar | Başlık yok **401 `DeviceBridges.KeyMissing`**; yanlış/bozuk **401 `DeviceBridges.KeyInvalid`**; iptal edilmiş **401 `DeviceBridges.Revoked`**. Köprü 401 alınca kuyruğu tutar, yeni anahtar girilene kadar bekler. |
| Kural yeri | Biçim `PrefixedSecretKey`; doğrulama ve kiracı bağlama `DeviceBridgeAccess` (`AsSystem`, mimari testte izinli); şema `DeviceBridgeKeyAuthenticationHandler`. |

## 3) Panel: köprü yönetimi — `api/v1/device-bridges` (`DeviceBridges.Manage`)

| Uç | Açıklama |
|---|---|
| `GET ?clinicId=` | `{ items: DeviceBridgeDto[], maxActivePerClinic: 5, unmatchedResultCount, featureEnabled }`. Klinik kapsamı panelin seçili kliniğine göre. |
| `POST` `{ clinicId?, name }` | Köprü + anahtar: `{ bridge: DeviceBridgeDto, plainTextKey }`. Klinik başına en çok 5 etkin köprü (**409 `DeviceBridges.LimitReached`**). Paket özelliği yoksa **403 `Subscriptions.FeatureNotInPlan`**. Tüm klinikler görünümünde `clinicId` zorunlu (**400 `DeviceBridges.ClinicScopeRequired`**). |
| `POST {id}/rotate-key` | Yeni anahtar; eskisi **hemen** geçersiz. İptal edilmiş köprüde 409. |
| `POST {id}/revoke` | 204. Geri alınmaz; köprünün sonuçları kalır. Abonelik/paket kapısına girmez. |

`DeviceBridgeDto`: `id, clinicId, name, keyPrefix, keyIssuedAtUtc, createdAtUtc, isRevoked, revokedAtUtc, isOnline, lastSeenAtUtc, bridgeVersion, machineName, queueLength, lastError, lastErrorAtUtc, listeners`. `isOnline` = son görülme 3 dakika içinde. `listeners` köprünün bildirdiği JSON dizi, sunucu yorumlamaz (§4.1).

## 4) Köprü uçları — `api/v1/bridge` (`X-Bridge-Key`)

### 4.1 `POST heartbeat`

Dakikada bir. Gövde: `{ bridgeVersion?, machineName?, queueLength?, lastError?, lastErrorAtUtc?, listeners? }`; `listeners` örneği `[{ "kind": "dicom-scp", "port": 104, "aeTitle": "VETINITY" }, { "kind": "hl7-mllp", "port": 2575 }]`.

Köprü 0.1.0'ın gönderdiği dinleyici alanları:
- `kind`: `dicom-scp`, `hl7-mllp`, `tcp-raw` ya da `http-post`.
- `port`
- `deviceName`
- `status`: `listening`, `connected`, `disconnected` ya da `error: …`.
- `aeTitle?`: yalnız DICOM.
- `mode?`: yalnız HL7; `listen` ya da `connect <cihaz adresi>`.

Panel bu alanları eksik olabilir diye okur. Sunucu bu alanları doğrulamaz.

Metinler sınıra kırpılır, bildirim reddedilmez. Yanıt `{ serverTimeUtc, uploadsAllowed, uploadsBlockedReason? }`: paket ya da abonelik yüklemeye kapalıysa köprü yüklemeyi bekletir, kuyruğu silmez. Paket/abonelik kapısına girmez.

### 4.2 `POST lab-messages` (JSON, en çok 2 MB istek)

```json
{
  "deviceName": "Hasvet VH3",
  "protocol": "hl7-mllp",
  "receivedAtUtc": "2026-12-04T09:30:00Z",
  "rawBase64": "<ham mesaj, en çok 1 MB>",
  "rawContentType": "application/hl7-v2",
  "parsed": {
    "testName": "Hemogram",
    "resultAtUtc": "2026-12-04T09:29:00Z",
    "candidateCodes": ["100008", "S-1"],
    "patientId": "100008",
    "patientName": "…",
    "lines": [{ "name": "WBC", "code": "WBC", "value": "12.5", "unit": "10^9/L", "referenceRange": "6.0-17.0", "flag": "N" }],
    "text": null
  }
}
```

- `protocol`: `hl7-mllp`, `tcp-raw`, `http-post` (köprü dinleyicisinin türü). `parsed` yoksa (MNCHIP gibi ayrıştırıcısı olmayan cihaz) sonuç ham saklanır, **bağlanamaz** (`DeviceResults.NotParsed`), yok sayılabilir.
- **Tekrar anahtarı:** ham baytların SHA-256'sı (sunucu hesaplar). Aynı ham içerik ikinci kez gelirse yeni kayıt açılmaz; yanıt ilk kaydı `duplicate: true` ile döner. Köprü yeniden denemeyi güvenle yapar.
- `candidateCodes`: köprünün HL7'den topladığı adaylar (PID-3, PID-2, PID-4, OBR-3, OBR-2, SPM-2). Sunucu yalnız geçerli Luhn numarasını (§6) dener; ilk eşleşen kazanır. Bulanık eşleşme yoktur.
- Değer → lab sonucu (`DeviceLabContent`): sayısal ve satır kuralına uyan değer **satır** olur (en çok 60); sayısal olmayan, kuralı aşan ve fazlası **sonuç metnine** yazılır. Lab istemi numarasıyla gelirse o "İstendi" kaydı doldurulur; hasta numarasıyla gelirse yeni lab sonucu açılır ("Cihazdan aktarıldı: {cihaz}").

### 4.3 `POST dicom-instances` (multipart, en çok 50 MB dosya)

Alanlar: `file` (DICOM Part 10), `deviceName?`, `receivedAtUtc?`. Tekrar anahtarı **SOP Instance UID**. Adaylar: AccessionNumber, PatientID, OtherPatientIDs. Sunucu orijinali saklar ve en uzun kenarı ≤ 1600 px gri **PNG önizleme** üretir (sıkıştırılmamış sözdizimleri; sıkıştırılmışta önizleme yok, orijinal yine saklanır). Modalite: CR/DX/DR/RF/MG… → Röntgen, US → Ultrason, CT, MR, ES → Endoskopi, XC/VL → Klinik fotoğraf, diğer → Diğer. Bozuk dosya ve deflate aktarım sözdizimi (`1.2.840.10008.1.2.1.99`; bellek koruması) **400 `DeviceResults.InvalidDicom`**; sınır aşımı **413 `DeviceResults.TooLarge`**.

Yükleme yanıtı (iki uç): `{ id, status, duplicate, matched }`; `status` 1 Eşleşmedi, 2 Eşleşti, 3 Yok sayıldı.

Yükleme hataları: paket kapalı **403 `Subscriptions.FeatureNotInPlan`**, abonelik salt okunur/iptal 403; köprü bunları kalıcı hata saymaz, bekletir.

## 5) Panel: cihaz sonuçları — `api/v1/device-results`

| Uç | İzin | Açıklama |
|---|---|---|
| `GET ?clinicId&status&petId&page&pageSize` | `petId` yoksa `DeviceResults.Manage`; varsa ayrıca `LabResults.Read` ya da `Imaging.Read` yeter | Sayfalı `DeviceResultListItemDto`. Kutu = `status=1`. |
| `GET {id}` | aynı | `{ summary, lines, text, rowVersion }` (ayrıştırılmış değerler). |
| `GET {id}/preview` | aynı | PNG; yoksa 404 `DeviceResults.NoPreview`. |
| `GET {id}/raw` | aynı | Ham mesaj ya da orijinal DICOM (indirme). |
| `POST {id}/link` `{ petId, rowVersion? }` | `DeviceResults.Manage` | Elle bağlama: lab → yeni lab sonucu; görüntü → çalışmanın (Study UID) görüntüleme kaydı, yoksa yenisi; önizleme kayda PNG dosyası olarak eklenir. Bağlı/yok sayılmış **409 `DeviceResults.NotUnmatched`**; ham **409 `DeviceResults.NotParsed`**; değersiz **409 `DeviceResults.Empty`**. |
| `POST {id}/dismiss` `{ note?, rowVersion? }` | `DeviceResults.Manage` | Yok say (not ≤ 500). |

Kayıtlarda işlemi yapan: otomatik eşleşmede köprüyü ekleyen kullanıcı, elle bağlamada bağlayan kullanıcı (`matchedAutomatically`).

## 6) Cihaz numarası

- 6 hane: 5 haneli sıra (10000–99999, kiracı başına artan) + Luhn denetim hanesi. İlk numara `100008`. Tek hane hatası ve cihazın kendi sıra numarası (1, 2, 3…) eşleşmeye girmez.
- **Hasta numarası** kalıcıdır: `GET /api/v1/pets/{petId}/device-code` (`LabResults.Read`; yoksa `null`), `POST` aynı yol (`LabResults.Create`; varsa aynısını döner).
- **Lab istemi numarası**: `POST /api/v1/lab-results/{id}/device-code` (`LabResults.Create`); yalnız "İstendi" durumunda (**409 `DeviceMatchCodes.NotRequested`**), atanmış olunmayan kliniğin isteminde **404 `LabResults.NotFound`**. Bu numarayla gelen sonuç o istemi doldurur.
- Cihazda girilecek yer: Hasvet VH3 hasta kimliği (HL7 PID-3), Regius konsolu hasta ID'si ya da Accession No.

## 7) Saklama ve sınırlar

| Konu | Kural |
|---|---|
| Depo | Dosya deposunun kiracı/klinik/yıl/ay anahtar deseni. Ham ve önizleme sonuçla kalır; bağlamada önizleme görüntüleme kaydına kopyalanır. |
| Sınırlar | Lab ham ≤ 1 MB; DICOM ≤ 50 MB (sunucu ve nginx tavanıyla aynı); görüntüleme kaydı başına 20 dosya (dolunca aynı çalışma için yeni kayıt). |
| Kota | Görüntü kotası **sonra** (ADR-059 K13). |
| Tablolar | `DeviceBridges`, `DeviceResults` (benzersiz `TenantId+DedupKey`, `rowversion`), `DeviceMatchCodes` (benzersiz `TenantId+Code`, `TenantId+Sequence`, hasta başına bir hasta numarası, istem başına bir numara). |

## 8) Hata kodları → HTTP

409: `DeviceBridges.LimitReached`, `DeviceBridges.Revoked` (panel), `DeviceResults.NotUnmatched`, `DeviceResults.NotParsed`, `DeviceResults.Empty`, `DeviceMatchCodes.NotRequested`, `DeviceMatchCodes.Exhausted`, `DeviceResults.ConcurrencyConflict` (bağla/yok say: gönderilen `rowVersion` eskiyse ya da aynı anda iki kişi davrandıysa). 413: `DeviceResults.TooLarge`. 404: `DeviceBridges.NotFound`, `DeviceResults.NotFound`, `DeviceResults.NoPreview`, `DeviceResults.ContentMissing`. 400: `*.Validation`, `DeviceResults.InvalidDicom`.

## 9) Sonraya kalanlar (ADR-059 K13)

MWL (iş listesi), görüntü kotası, DICOM görüntüleyici, MNCHIP ayrıştırıcısı, çift yönlü lab (istem gönderme), ASTM/seri port, histogramlar, köprünün kendini güncellemesi, kod imzalama, eşleşmeyen sonuç bildirimi.
