# Toplu fiyat güncelleme API sözleşmesi — P4-9 (2026-12-09)

Klinik, ürün ve hizmetlerin **satış fiyatını** (`Product.UnitPrice`) filtreyle seçip tek seferde değiştirir. Akış iki adımlıdır: önce
önizleme (hiçbir şey yazılmaz), sonra kullanıcının işaretli bıraktığı satırlar için uygulama (tek işlem). Hizmetler de `Product`
(`kind: "Service"`) olduğu için aynı uçlarla güncellenir.

Değişmeyenler: alış fiyatı (`purchasePrice`), KDV oranı ve diğer kart alanları; **daha önce oluşmuş ücret, satış ve reçete satırları**
(fiyat satıra oluştuğu anda kopyalanır, ürün kartına bağlı değildir).

## 1) Yetki ve kapsam

- İki uç da `Products.Update` ister (mevcut izin; yeni izin yok). Her pakette açık (ürün kartı gibi).
- Ürün kataloğu kiracı genelidir (şube bağımsız); yalnız istek yapan kiracının ürünleri okunur ve yazılır. Başka kiracının ürün kimliği
  "bulunamadı" sayılır (§4, `409`).

## 2) Kural (tek yer: `Domain/Products/BulkPriceRule`)

| Alan | Değerler |
|---|---|
| `operation` | `"PercentIncrease"`, `"PercentDecrease"`, `"AmountIncrease"`, `"AmountDecrease"` |
| `value` | `> 0`, en çok 2 ondalık. Yüzde artışta en çok 1000, yüzde azalışta en çok 100, tutarda en çok 1.000.000. Tutar ürünün para biriminde yorumlanır (ADR-012: yalnız TRY). |
| `rounding` | `"None"` (kuruşa), `"One"`, `"Five"`, `"Ten"` (TL) |

- Yeni fiyat: yüzde için `eski × (100 ± değer) / 100`, tutar için `eski ± değer`.
- Yuvarlama **en yakın** adıma; tam ortadaki değer yukarı (`112,50 → 113`; 5'e `112,50 → 115`; 10'a `115 → 120`, `114,99 → 110`).
  `None` iken 2 ondalığa yuvarlanır.
- Sonuç sıfırın altına düşerse satır **uygulanamaz** (`newUnitPrice: null`). Sıfır geçerli bir fiyattır.
- Kural ihlali: `400 Products.BulkPriceValidation`.

## 3) Önizleme — `POST /api/v1/products/bulk-price/preview`

Gövde:

```json
{
  "operation": "PercentIncrease",
  "value": 10,
  "rounding": "Five",
  "productCategoryIds": ["guid", "guid"],
  "kind": "Service",
  "isActive": true,
  "search": "aşı"
}
```

- Filtrelerin hepsi isteğe bağlıdır; hiçbiri yoksa kiracının **tüm** ürünleri gelir.
- `productCategoryIds`: çoklu, en çok 100. Boş/`null` = kategori filtresi yok (kategorisiz ürünler yalnız bu durumda gelir).
- `kind`: tek ürün sınıfı (`"Other"`, `"Medicine"`, `"Vaccine"`, `"Service"`). `isActive`: `true`/`false`/`null` (hepsi).
- `search`: ürün listesindeki gibi ad, SKU ve barkodda "içerir" (en çok 200 karakter).
- Filtre 5000'den fazla ürün getirirse `400 Products.BulkPriceTooManyProducts` ("filtreyi daraltın").

Yanıt `200 BulkPricePreviewDto` (ada göre sıralı, sayfalama yok):

```json
{
  "totalCount": 2,
  "applicableCount": 1,
  "items": [
    {
      "productId": "guid",
      "name": "Kuduz aşısı",
      "productCategoryName": "Aşılar",
      "kind": "Vaccine",
      "isActive": true,
      "unit": "Doz",
      "currency": "TRY",
      "currentUnitPrice": 450.00,
      "newUnitPrice": 495.00
    }
  ]
}
```

`newUnitPrice: null` satır seçilemez. `newUnitPrice == currentUnitPrice` olabilir (yuvarlama); uygulamada sayılmaz.

## 4) Uygulama — `POST /api/v1/products/bulk-price/apply`

Gövde: önizlemedeki kural ve kullanıcının işaretli bıraktığı satırlar, her biri önizlemede görülen **eski** fiyatla:

```json
{
  "operation": "PercentIncrease",
  "value": 10,
  "rounding": "Five",
  "items": [ { "productId": "guid", "expectedUnitPrice": 450.00 } ]
}
```

- `items` boş olamaz, en çok 5000, aynı ürün iki kez gelemez (`400`).
- Yeni fiyat sunucuda **güncel** fiyattan aynı kuralla yeniden hesaplanır; istemci yeni fiyat göndermez.
- Herhangi bir ürünün güncel fiyatı `expectedUnitPrice`'tan farklıysa ya da ürün bulunamazsa:
  `409 Products.BulkPriceConcurrencyConflict` — **hiçbir ürün değişmez**; istemci önizlemeyi yeniler.
- Seçili bir satırın sonucu negatife düşerse `400 Products.BulkPriceValidation` (ürün adıyla) — hiçbir ürün değişmez.
- Hepsi tek `SaveChanges` (tek işlem) ile yazılır; ürünün `updatedAtUtc` alanı güncellenir.
- Yanıt `200 { "updatedCount": n }` — fiyatı gerçekten değişen ürün sayısı.

## 5) Denetim

Ürün fiyat değişikliği için ayrı bir fiyat geçmişi yoktur (tekil `PUT /products/{id}` de tutmaz). Toplu uygulama mevcut denetim
desenine (`IAuditableRequest`) uyar: `AuditLogs` satırı `action: "Product.BulkPriceUpdate"`, `targetId: "ProductCount=n"`;
`requestPayload` kuralı, ürün kimliklerini ve eski fiyatları taşır (yeni fiyat kuraldan türetilir). Başarısız denemeler de yazılır.

## 6) Hata kodları

| Kod | HTTP | Ne zaman |
|---|---|---|
| `Products.BulkPriceValidation` | 400 | Geçersiz işlem/değer/yuvarlama ya da seçili satır negatife düşüyor |
| `Products.BulkPriceTooManyProducts` | 400 | Önizleme filtresi 5000'den fazla ürün getiriyor |
| `Products.BulkPriceConcurrencyConflict` | 409 | Önizlemeden sonra fiyatı değişmiş ya da bulunamayan ürün |
| — (`ValidationProblemDetails`, alan hataları) | 400 | Boş/yinelenen `items`, sınır aşımı, geçersiz filtre |
