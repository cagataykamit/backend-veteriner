# Lab test kataloğu API sözleşmesi — ADR-055 K5 (süreç denetimi 22, 2026-11-29)

Lab istemi serbest metin yerine katalogdan seçilir; sonuç satırları tanımın parametrelerinden, hastanın türüne göre referans aralığıyla dolar.
Satır modeli değişmez (`LAB_RESULT_LINES_API_CONTRACT.md`): şablon yalnız formu doldurur, kaydedilen değerler satırlarda kopya olarak durur.

## 1) Kavramlar

- **Sistem şablonu** (`isSystem: true`, kiracısız): Hemogram (13 parametre) ve Biyokimya paneli (14 parametre), kedi ve köpek aralıklarıyla hazır
  gelir. Değiştirilemez, pasifleştirilemez, ücrete bağlanamaz (`409 LabTestDefinitions.SystemLocked`); klinik **kopyalar** ve kopyayı düzenler.
- **Klinik tanımı** (`isSystem: false`): kiracıya ait test ya da panel. Ad, kategori, 1–60 parametre, isteğe bağlı ücret hizmeti, aktiflik.
- **Parametre**: `code` (test içinde benzersiz, büyük harfe çevrilir; boşsa `P{sıra}`), `name`, `unit?`, genel `referenceLow?`/`referenceHigh?`,
  `speciesRanges: [{ speciesId, low?, high? }]` (tür başına tek aralık, en az bir sınır).
- **Şablon kuralı (tek yer: `LabTestDefinition.TemplateFor`)**: hastanın türüne özel aralık varsa o, yoksa genel aralık.
- **Ücret**: tanım fiyatlı bir hizmete bağlıysa, o tanımla açılan istem aynı işlemde `sourceType: "LabResult"` "ücret bekliyor" kalemi doğurur
  (miktar 1, açıklama test adı). İstem iptal edilince bekleyen kalem düşer; çevrilmiş kalem değişmez. Bedelsiz hizmet kalem doğurmaz.

## 2) Uçlar

| Uç | Yetki | Açıklama |
|---|---|---|
| `GET /api/v1/lab-test-definitions?includeInactive=false` | `LabResults.Read` | Sistem + kiracı tanımları, parametre ve tür aralıklarıyla. |
| `GET /api/v1/lab-test-definitions/{id}/template?petId=` | `LabResults.Read` | `{ definitionId, testName, lines: [{ name, unit, referenceLow, referenceHigh }] }`. |
| `POST /api/v1/lab-test-definitions` | `Clinics.Update` | Gövde: `{ name, category?, serviceProductId?, parameters[] }` → `LabTestDefinitionDto`. |
| `PUT /api/v1/lab-test-definitions/{id}` | `Clinics.Update` | Aynı gövde + `isActive`; tamamı yazılır. Sistem şablonu 409. |
| `POST /api/v1/lab-test-definitions/{id}/copy` | `Clinics.Update` | Düzenlenebilir kiracı kopyası → `LabTestDefinitionDto`. |

`LabTestDefinitionDto`: `{ id, name, category, isSystem, isActive, serviceProductId, parameters: [{ code, name, unit, referenceLow, referenceHigh, speciesRanges }] }`.

## 3) Lab istemi

`POST /api/v1/lab-results` gövdesine isteğe bağlı `labTestDefinitionId` eklendi. Verilirse tanım görünür ve aktif olmalı
(`404 LabTestDefinitions.NotFound`); `testName` boş bırakılabilir, tanımın adı yazılır. Satırlar istemcinin gönderdiğidir (panel şablonu ön
doldurur). `labTestDefinitionId` olmadan davranış değişmez (`testName` zorunlu). `GET /lab-results/{id}` yanıtında `labTestDefinitionId`
(guid?) döner; panel sonuç girerken şablonu bu tanımdan ve hastanın türüne göre getirir.

## 4) Hata kodları

| Kod | HTTP |
|---|---|
| `LabTestDefinitions.Validation` | 400 |
| `LabTestDefinitions.ServiceInvalid` | 400 (hizmet kiracının aktif `Service` ürünü değil) |
| `LabTestDefinitions.NotFound` | 404 |
| `LabTestDefinitions.SystemLocked` | 409 |
| `Auth.PermissionDenied` | 403 |

## 5) Veri modeli

Tablolar `LabTestDefinitions` (sistem satırında `Code` benzersiz), `LabTestParameters`, `LabTestReferenceRanges`; `LabResults.LabTestDefinitionId`.
Migration `20261129201540_AddLabTestCatalog` — yalnız yerel veritabanında. Sistem şablonları `LabTestDefinitionSeeder` ile koda göre eklenir;
var olan satıra dokunulmaz.
