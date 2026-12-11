# Satıştan yeni ürün (ürün + açılış stoğu) API sözleşmesi

Backend tek doğruluk kaynağıdır. Uçlar `api/v1` altında; hata zarfı standart `ProblemDetails` + `extensions.code`. İlgili: `DIRECT_SALE_API_CONTRACT.md` (hızlı satış), `GOODS_RECEIPT_API_CONTRACT.md` (mal kabul), `STOCK_MOVEMENT_SAFETY_API_CONTRACT.md` (`requestId`).

> **Durum:** Sözleşme. Kapsam: hızlı satışta aranan ürün bulunamadığında kasadan ayrılmadan **ürün kartı + eldeki adet** (açılış stoğu) **tek işlemde**. **Kapsam dışı:** kategori, KDV, alış fiyatı, lot/SKT (sonra ürün kartından / mal kabulden); aşı, hizmet ve kontrollü ürün.

## 1) Kararlar

- **Yeni tablo / migration / izin yoktur.** Uç, mevcut `CreateProductCommand` ve `CreateStockMovementCommand` (`Initial`) komutlarını sırayla çağırır; ürün alan sınırları, barkod tekilliği, klinik kapsamı, miktar sınırları ve stok yazımı **tek yerde** (o komutlarda) yaşar.
- **Atomik:** stok girişi başarısız olursa ürün de yazılmaz (tek transaction, hata sonucunda geri alınır).
- **Hareket tipi `Initial`** (açılış stoğu), `reason`: `Açılış stoğu (satıştan yeni ürün)`. Parti bilgisi yoktur; miktar partisiz bakiyeye girer.
- **Tür:** yalnız doğrudan satılabilen stoklu türler: `Other` (varsayılan) ve `Medicine`; kontrollü sınıf her zaman `None`. `Vaccine` ve `Service` 400.
- **Denetim kaydı:** `Product.CreateWithStock` (hedef `ClinicId=…`).

## 2) Yetki

`Products.Create` (uç politikası) **ve** `StockMovements.Create` (komutta). İkincisi yoksa 403 `Products.StockEntryForbidden`. Arayüz iki izin de yoksa "Yeni ürün ekle" düğmesini göstermez.

## 3) `POST /api/v1/products/with-stock`

```json
{
  "clinicId": "guid",
  "requestId": "guid",
  "name": "string",
  "barcode": "string?",
  "unit": "string",
  "unitPrice": 150,
  "currency": "TRY",
  "quantity": 7,
  "kind": "Other | Medicine (opsiyonel, varsayılan Other)"
}
```

| Alan | Kural |
|---|---|
| `clinicId` | zorunlu; aktif klinik bağlamıyla uyuşmazlık / atanmamış klinik stok hareketiyle aynı hatalar |
| `requestId` | zorunlu (boş guid 400 `Products.RequestIdRequired`); açılış hareketinin `requestId`'sidir |
| `name`, `barcode`, `unit`, `unitPrice`, `currency` | `POST /products` ile aynı kurallar; barkod başka üründe varsa 409 `Products.DuplicateBarcode` |
| `quantity` | `> 0`, en fazla `StockMovement.MaxQuantity` (400, alan `quantity`) |

Yanıt (201 yeni, 200 tekrar):

```json
{
  "created": true,
  "product": { "...": "ProductDto (GET /products/{id})" },
  "movement": { "...": "StockMovementDto (movementType: Initial)" }
}
```

**Tekrar istek:** aynı `requestId` ile ikinci istek ikinci ürün açmaz; ilk ürün ve hareket `created: false` ile döner (gövdedeki ad/fiyat farkı yok sayılır). `requestId` başka bir stok hareketinde kullanılmışsa 409 `StockMovements.DuplicateRequestId`.
