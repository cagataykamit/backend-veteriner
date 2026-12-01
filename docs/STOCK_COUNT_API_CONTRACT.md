# Stok sayım oturumu API sözleşmesi — ADR-056 K7 (süreç denetimi 45, 2026-11-29)

Fiziksel sayım farkı elle giriş/çıkışla değil, sayım oturumuyla düzeltilir. Oturum başlarken beklenen bakiyeler saklanır; personel sayılanı
girer; tamamlamada her satırın farkı tek işlemde düzeltme hareketi olarak yazılır. Kayıt ve hareketler denetim izidir; sayım silinmez.

## 1) Kavramlar

- **Durum:** `Draft` → `Completed` ya da `Cancelled` (geri dönmez). Klinikte aynı anda **tek** taslak sayım olur (`409 StockCounts.DraftExists`).
- **Satır türleri:**
  - **Parti satırı** (`batchId` dolu): bakiyesi olan parti; `lotNumber`, `expiryDate` gösterim içindir.
  - **Partisiz satır** (`isUnbatched: true`): ürün toplamı − parti kalanları. Lot zorunlu olmayan üründe her zaman (etiketsiz bulunanlar için),
    lot zorunlu üründe yalnız bakiye varsa. Beklenen miktar eksi olabilir (onaylı eksik stok, ADR-056 K6).
  - **Bulunan parti** (`isFoundBatch: true`): sistemde olmayan, sayımda bulunan lot; tamamlamada yeni parti olarak girilir (`In`).
- **Fark:** `difference = countedQuantity − expectedQuantity`. Sayılmamış satır (`countedQuantity: null`) değişmez.
- **Tamamlama kuralı (tek yer: `CompleteStockCountCommandHandler`):** fark **o anki** bakiyeye eklenir; sayım sırasında yapılan uygulama ve
  girişler kaybolmaz. Sıra: parti satırları, bulunan partiler, en son partisiz satır. Hareketler `Adjustment` (bulunan partide `In`),
  `reason: "Sayım farkı"`, `referenceType: "StockCountLine"`, `referenceId: satır id`; satır `appliedMovementId` ile harekete bağlanır.
  Fark uygulanınca bakiye eksiye inecekse `409 StockCounts.LineStale` ("bu ürünü yeniden sayın"); hiçbir şey yazılmaz.
- Tüm satırları sayılan ürünün "sayım gerekli" işareti kalkar (`ProductStock.countRequired`).

## 2) Uçlar

Okuma `StockMovements.Read`; yazma `StockMovements.Create`. Yazma yanıtları güncel `StockCountDto`'dur. `rowVersion` verilirse eşzamanlılık
denetlenir (`409 StockCounts.ConcurrencyConflict`).

| Uç | Gövde / sorgu |
|---|---|
| `GET /api/v1/stock-counts?clinicId&status&page&pageSize` | `PagedResult<StockCountSummaryDto>`, en yeni üstte. |
| `GET /api/v1/stock-counts/{id}` | `StockCountDto`. |
| `POST /api/v1/stock-counts` | `{ clinicId?, productIds?: guid[], productCategoryId?, onlyCountRequired: bool, note? }`; kapsam boşsa kliniğin tüm aktif stoklu ürünleri. Açıkça seçilen, stok satırı olmayan ürün beklenen 0 ile gelir. |
| `PUT /api/v1/stock-counts/{id}/lines` | `{ rowVersion, lines: [{ lineId, countedQuantity: decimal? }] }` — kısmi kayıt; `null` satırı sayılmamışa döndürür. |
| `POST /api/v1/stock-counts/{id}/found-batches` | `{ productId, lotNumber, expiryDate?, countedQuantity, rowVersion }` — ürün sayım kapsamında olmalı; lot zorunlu; aşı/kontrollü üründe SKT zorunlu. |
| `DELETE /api/v1/stock-counts/{id}/found-batches/{lineId}?rowVersion=` | Yalnız bulunan parti satırı. |
| `POST /api/v1/stock-counts/{id}/complete` | `{ rowVersion, requestId }` — en az bir satır sayılmış olmalı. Alt hareketlerin `requestId`'si buradan türetilir. |
| `POST /api/v1/stock-counts/{id}/cancel` | `{ reason (3-500), rowVersion? }` — stok değişmez. |

`StockCountSummaryDto`: `{ id, clinicId, status: "Draft"|"Completed"|"Cancelled", note, lineCount, countedLineCount, differenceLineCount,
createdAtUtc, createdByName, completedAtUtc, completedByName, cancelledAtUtc, cancelReason }`.

`StockCountDto`: `{ summary, rowVersion, lines: [StockCountLineDto] }`; satır: `{ id, productId, productName, productSku, unit,
requiresLotAndExpiry, batchId, lotNumber, expiryDate, isUnbatched, isFoundBatch, expectedQuantity, countedQuantity, difference,
appliedMovementId, countRequired }`. Satırlar ürün adına, sonra SKT'ye göre sıralıdır (partisiz satır ürünün sonunda).

## 3) Hata kodları

| Kod | HTTP |
|---|---|
| `StockCounts.Validation`, `StockBatches.LotAndExpiryRequired` | 400 |
| `StockCounts.NotFound` | 404 |
| `StockCounts.DraftExists`, `StockCounts.NotDraft`, `StockCounts.LineStale`, `StockCounts.ConcurrencyConflict` | 409 |

## 4) Veri modeli

`StockCounts` (filtreli benzersiz indeks `UX_StockCounts_OpenDraftPerClinic`: `(TenantId, ClinicId)` where `Status = 0`, `RowVersion`) ve
`StockCountLines`; `ProductStocks.CountRequiredSinceUtc`, `StockMovements.ShortageQuantity`. Migration `20261129223304_AddStockShortageAndCount`
— yalnız yerel veritabanında.
