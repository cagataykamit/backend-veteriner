# KVKK anonimleştirme — API sözleşmesi (ADR-055)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `decisions/ADR-055-kvkk-musteri-anonimlestirme.md` (hangi alan silinir, anonimleşir, saklanır). İlgili: `CLIENT_PET_DELETION_API_CONTRACT.md` (yumuşak silme, silme ön kontrolü), `PORTAL_API_CONTRACT.md` (§11 KVKK talepleri, bağ kapatma gerekçesi). Uçlar `api/v1` altında; hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** Uygulandı (kod + test), dal `feature/denetim-b`. Migration `AddClientPetAnonymization` (komut DB; müşteride `AnonymizedAtUtc`, `AnonymizedByUserId`, hastada `AnonymizedAtUtc`). **Yeni izin:** `Clients.Anonymize` (açılıştaki tohumlama Admin, Owner, ClinicAdmin rollerine bağlar).

## 1) Kavram

- Anonimleştirme **geri alınamaz** ve her zaman müşteri + bütün hayvanları kapsar (silinmiş hayvanlar dahil).
- Müşteri ve hayvanlar aynı işlemde yumuşak silinir (silinmemişse); "Silinenler" listesinde `isAnonymized: true` ile görünür, **geri yüklenemez**.
- Klinik ve mali kayıtlar (muayene, aşı, ücret, ödeme, e-belge, defterler…) değişmez; adlar canlı bağlı olduğu için "Anonim müşteri" / "Anonim hasta" görünür.
- Kopyalar: portal bağı `ClientAnonymized` gerekçesiyle kapanır; portal davetleri, online randevu talepleri (bekleyen reddedilir), bekleme listesi ve hatırlatma gönderim günlüğü anonimleşir. Portal hesabı (`OwnerAccount`) dokunulmaz.

## 2) `GET /api/v1/clients/{id}/anonymization-preview`

İzin: `Clients.Anonymize`. Yazma yapmaz (onayın birinci adımı).

```json
{
  "clientId": "guid",
  "fullName": "Ayşe Yılmaz",
  "isAnonymized": false,
  "anonymizedAtUtc": null,
  "canAnonymize": true,
  "blockReasons": [],
  "activeHospitalizationCount": 0,
  "openVisitCount": 0,
  "futureAppointmentCount": 0,
  "petCount": 2,
  "clinicalRecordCount": 14,
  "financialRecordCount": 6,
  "eDocumentCount": 1,
  "activePortalLinkCount": 1,
  "openDataRequests": [ { "id": "guid", "type": "Erasure", "createdAtUtc": "…", "dueAtUtc": "…" } ],
  "rowVersion": "base64"
}
```

- `blockReasons`: ADR-054 K5 ile aynı değerler (`OpenAccount`, `ActiveHospitalization`, `OpenVisit`, `FutureAppointments`). `canAnonymize` = engel yok, peşin müşteri değil, zaten anonim değil.
- `clinicalRecordCount`: muayene + aşı + tedavi + reçete + lab + görüntüleme + yatış. `financialRecordCount`: ücret + ödeme (iptal edilenler hariç).

## 3) `POST /api/v1/clients/{id}/anonymize`

İzin: `Clients.Anonymize`; `dataRequestId` verilirse ayrıca `OwnerPortal.Manage`. Audit: `Client.Anonymize` (hedef `ClientId=…[;DataRequestId=…]`; `confirmationName` ve `responseNote` maskelenir).

```json
{
  "confirmationName": "Ayşe Yılmaz",
  "rowVersion": "önizlemedeki değer",
  "dataRequestId": "guid?",
  "responseNote": "string? (dataRequestId varsa zorunlu, en çok 2000)"
}
```

- `confirmationName` karttaki adla aynı olmalı: Türkçe büyük/küçük harf ve boşluk duyarsız karşılaştırma (`TurkishTextKey`).
- `dataRequestId`: bu müşterinin, kullanıcının erişebildiği klinikteki **açık** talebi. Talep aynı işlemde `Completed` olur, yanıt e-postası portal hesabının adresine gider (PORTAL-007 ile aynı yol, `OwnerDataRequestAnswerNotifier`).
- Zaten anonimse işlem yapılmaz, **204**.

Yanıt **204**.

| Kod | HTTP | Durum |
|---|---|---|
| `Validation.FluentValidation` | 400 | Onay adı ya da `rowVersion` boş; talepli istekte yanıt notu yok |
| `Clients.AnonymizeConfirmationMismatch` | 400 | Yazılan ad karttakiyle aynı değil |
| `Clients.Validation` | 400 | `rowVersion` çözülemedi |
| `Clients.WalkInReadOnly` | 400 | Peşin müşteri anonimleştirilemez |
| `Auth.Forbidden` | 403 | `dataRequestId` var ama `OwnerPortal.Manage` yok |
| `Clients.NotFound` / `PortalInbox.DataRequestNotFound` | 404 | Müşteri ya da talep yok / başka müşterinin / erişilemeyen klinikte |
| `Clients.AnonymizeBlocked` | 409 | Açık iş var; ekler `reasons` ve sayılar (silme ile aynı biçim) |
| `PortalInbox.InvalidStatusTransition` | 409 | Talep zaten kapalı |
| `Clients.ConcurrencyConflict` | 409 | Kart önizlemeden sonra değişti |

## 4) Değişen yanıtlar

- `GET /clients/{id}`: `anonymizedAtUtc` (doluysa kart "Anonimleştirildi" bandı; düzenleme yine `Clients.Deleted`).
- `GET /clients/deleted`: öğede `isAnonymized`.
- `POST /clients/{id}/restore` ve `POST /pets/{id}/restore`: anonim kayıtta **409** `Clients.Anonymized` / `Pets.Anonymized`.
- Portal bağı kapatma gerekçesi yeni değer: `ClientAnonymized` (sayısal 3).
