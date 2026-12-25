# Tedarikçi cari — API sözleşmesi (M5)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `roadmap/MUHASEBE-ESIK-ANALIZI-2026-12.md` (M5 tedarikçi cari). İlgili:
`EXPENSES_API_CONTRACT.md` (tedarikçiye ödeme gider kaydıdır), `GOODS_RECEIPT_API_CONTRACT.md` (mal kabulden borç),
`CASH_REGISTERS_API_CONTRACT.md` §4 (kart/havale çıkışı, M3), `CLIENT_STATEMENT_API_CONTRACT.md` (müşteri ekstresi, karşılığı),
`ACCOUNTANT_PACKAGE_API_CONTRACT.md` (Tedarikçiler sayfası), `DATA_EXPORT_API_CONTRACT.md`.

> **Durum:** Uygulandı (kod + test), dal `feature/tedarikci-cari`. Migration `20261208185130_AddSuppliers` (yalnız ekleyici; paylaşılan/
> üretim DB'ye uygulanmadı). **Yeni izin yok:** gider izinleri (`Expenses.Read`, `Expenses.Create`, `Expenses.Void`). **Paket kilidi yok**
> (gider kaydı gibi her pakette); kart/havale ödemesinin hesaptan çıkışı M3 kuralıyla Profesyonel ve üstünde.

---

## 1) Kavramlar

| Kavram | Kural |
|---|---|
| Tedarikçi | Kiracı genelinde (klinikler ortak kullanır). Alanlar: ad (zorunlu, en çok 200; kiracıda büyük-küçük harf ve Türkçe karakter duyarsız benzersiz), VKN/TCKN (isteğe bağlı; 10 hane geçerli VKN ya da 11 hane geçerli TCKN, sağlama kontrolü), telefon (30), e-posta (200, küçük harfe çevrilir), adres (500), not (1000), aktif/pasif. Önceden tedarikçi kavramı yoktu (mal kabuldeki `supplierName` serbest metindi ve öyle kalır). |
| Pasif tedarikçi | Yeni alış (borç) ve yeni ödeme yazılmaz: 409 `Suppliers.Inactive`. Eski hareketler, kart ve ekstre açık kalır. Liste varsayılan yalnız aktifleri döner. |
| Alış (borç) | `SupplierBill`: tek klinik, gün (`billDate`, ileri tarih yok), vade (`dueDate`, isteğe bağlı, alış gününden önce olamaz), tutar (> 0, en çok 10.000.000, 2 ondalık, TRY), belge no (50), açıklama (500), kaynak (`Manual` elle, `GoodsReceipt` mal kabulden). Kayıt ezilmez: gerekçeli iptal (5–500 karakter). |
| Ödeme | Tedarikçi seçilmiş **gider** (`POST /expenses`, `supplierId`). Kasa, banka ya da POS çıkışı gider kuralıyla yazılır (nakit Ana kasa; kart/havale M3). Ayrı ödeme kaydı yoktur, gider raporu ve gelir-gider raporu ödemeyi zaten içerir. Kısmi ödeme serbest. |
| Bakiye | Alışlar − ödemeler (iptal edilenler sayılmaz). Artı = tedarikçiye borcumuz. **Borçtan fazla ödeme yazılmaz** (409 `Suppliers.PaymentExceedsOutstanding`); avans/alacak bu dilimde yok (müşteri tarafındaki ADR-012 fazla ödeme kuralıyla tutarlı). Bakiye ödemeyi yapan kliniğin alış ve ödemelerinden kontrol edilir. |
| Kapatma sırası | Ödeme bir alışa bağlanmaz: ödemelerin toplamı en eski alıştan başlayarak kapatır (alış günü, kayıt zamanı, kimlik). Alışın kalan tutarı (`openAmount`), vadesi geçen tutar ve en yakın vade bu dağıtımdan çıkar. |
| Vadesi geçen | Kalan tutarı olan ve vadesi **bugünden önce** olan alışlar (İstanbul günü). Vadesi bugün olan geçmiş sayılmaz; vadesiz alış hiç geçmiş sayılmaz. |
| Alış iptali | Kalan bakiye iptalden sonra eksiye düşecekse (alış ödemelerle kapanmışsa) 409 `SupplierBills.VoidBlockedByPayments`: önce ilgili ödeme (gider) iptal edilir. Mal kabulden gelen alış da aynı uçla iptal edilir; stok girişine dokunmaz. |
| Kapsam | Okuma: `clinicId` ya da aktif klinik bağlamı, yoksa kullanıcının erişebildiği klinikler (gün sonu raporlarıyla aynı çözümleyici). Alış yazma tek klinik (`clinicId` ya da bağlam; belirlenemezse 400 `SupplierBills.ClinicScopeRequired`). |

**Tek hesap yeri:** `SupplierLedger`. Liste, kart, ekstre, tedarikçi borçları raporu, muhasebeci dökümü ve fazla ödeme kontrolü bu sınıftan geçer.

## 2) Uçlar

| Uç | İzin | Açıklama |
|---|---|---|
| `GET /api/v1/suppliers?search&status=Active\|Inactive\|All&withBalanceOnly=false&clinicId?&page=1&pageSize=50` | `Expenses.Read` | Ada göre (Türkçe sıralama). `search` ad, VKN/TCKN ve telefon rakamlarında. `SupplierListDto`. |
| `GET /api/v1/suppliers/{id}` | `Expenses.Read` | `SupplierDto` (bugünkü bakiye ve vade durumuyla). Başka kiracı 404 `Suppliers.NotFound`. |
| `POST /api/v1/suppliers` | `Expenses.Create` | Gövde §3. 200 `SupplierDto`. Aynı ad 409 `Suppliers.DuplicateName`. |
| `PUT /api/v1/suppliers/{id}` | `Expenses.Create` | Aynı gövde + `isActive`. Tüm alanlar yeniden yazılır. 200 `SupplierDto`. |
| `POST /api/v1/suppliers/{id}/bills` | `Expenses.Create` | Elle alış (§3). 200 `SupplierBillDto`. Pasif tedarikçi 409. |
| `POST /api/v1/suppliers/bills/{billId}/void` | `Expenses.Void` | `{ "reason": "…" }`. 204. Zaten iptal 409 `SupplierBills.AlreadyVoided`; ödemeli alış 409 `SupplierBills.VoidBlockedByPayments`; eşzamanlı değişiklik 409 `SupplierBills.ConcurrencyConflict`. |
| `GET /api/v1/suppliers/{id}/statement?from?&to?` | `Expenses.Read` | Tedarikçi ekstresi (§5), `Cache-Control: no-store`. |
| `GET /api/v1/suppliers/{id}/statement/pdf?from?&to?` | `Expenses.Read` | PDF (A4 dikey), `tedarikci-ekstresi-{from}-{to}.pdf`. |
| `GET /api/v1/suppliers/{id}/statement/export-xlsx?from?&to?` | `Expenses.Read` | Excel, `tedarikci-ekstresi-{from}-{to}.xlsx`. |
| `GET /api/v1/reports/supplier-payables?clinicId?&search?&onlyOverdue=false&page=1&pageSize=50` | `Expenses.Read` | Tedarikçi borçları raporu (§6). |
| `GET /api/v1/reports/supplier-payables/export` · `/export-xlsx` · `/export-pdf` | `Expenses.Read` | Aynı filtrelerle CSV, Excel, PDF (`tedarikci-borclari-…`). Satır tavanı deneme kuralıyla (`SupplierPayables.ReportExportTooManyRows`). |

Tedarikçiye ödeme: `POST /api/v1/expenses` gövdesine `supplierId` (bkz. `EXPENSES_API_CONTRACT.md` §3). Ödemeler listesi:
`GET /api/v1/expenses?…&supplierId=…`.

## 3) Gövdeler

```json
// POST /suppliers, PUT /suppliers/{id}
{
  "name": "Anadolu Veteriner Ecza",
  "taxIdentity": "1234567891 | null",
  "phone": "0212 555 00 00 | null",
  "email": "satis@ornek.com | null",
  "address": "… | null",
  "notes": "… | null",
  "isActive": true            // yalnız PUT'ta anlamlı; varsayılan true
}

// POST /suppliers/{id}/bills
{
  "clinicId": "guid | null",
  "billDate": "2026-12-08",
  "dueDate": "2027-01-07 | null",
  "amount": 2500.00,
  "documentNumber": "F-12 | null",
  "description": "Cihaz bakımı | null",
  "requestId": "guid | null"  // tekrar koruması (2026-12-25): aynı kimlik ikinci borç yazmaz, ilk alış döner
}
```

Hatalar: 400 `Suppliers.Validation` (ad boş/uzun, geçersiz VKN/TCKN, uzunluklar; e-posta biçimi standart doğrulama hatası), 400 `SupplierBills.Validation` (ileri tarih,
vade alıştan önce, tutar, uzunluk), 404 `Suppliers.NotFound`, 409 `Suppliers.DuplicateName`, 409 `Suppliers.Inactive`,
409 `SupplierBills.RequestIdConflict` (aynı `requestId` farklı tedarikçi, klinik, gün ya da tutarla).

## 4) `SupplierDto`, `SupplierListDto`, `SupplierBillDto`

```json
{
  "id": "guid", "name": "Anadolu Veteriner Ecza", "taxIdentity": "1234567891 | null",
  "phone": "…", "email": "…", "address": "…", "notes": "…", "isActive": true, "createdAtUtc": "…",
  "currency": "TRY",
  "balance": 600.00,                     // alışlar − ödemeler, artı borcumuz
  "overdueAmount": 300.00,
  "oldestOverdueDueDate": "2026-12-05 | null",
  "nextDueDate": "2026-12-18 | null",
  "lastMovementDate": "2026-12-08 | null"
}
```

`SupplierListDto`: `items`, `page`, `pageSize`, `totalItems`, `totalPages`, `totalBalance`, `totalOverdueAmount` (toplamlar filtreye uyan tüm
tedarikçiler, sayfadan bağımsız). Bakiye alanları okuma kapsamındaki kliniklerdendir.

`SupplierBillDto`: `id`, `supplierId`, `clinicId`, `billDate`, `dueDate`, `amount`, `currency`, `documentNumber`, `description`,
`source` (`Manual` | `GoodsReceipt`), `openAmount` (bugünkü kalan; iptalde 0), `createdByUserId`, `createdByName`, `createdAtUtc`,
`isVoided`, `voidedAtUtc`, `voidReason`.

## 5) Ekstre (`SupplierStatementDto`)

```json
{
  "supplierId": "guid", "supplierName": "…", "taxIdentity": "… | null", "clinicId": "guid | null", "currency": "TRY",
  "from": "2026-12-01 | null", "to": "2026-12-08",
  "openingBalance": 500.00, "purchaseTotal": 300.00, "paymentTotal": 200.00, "closingBalance": 600.00,
  "lines": [
    { "referenceId": "guid", "kind": "Purchase", "date": "2026-12-08", "description": "Cihaz bakımı",
      "documentNumber": "F-12", "dueDate": "2026-12-18", "purchaseAmount": 300.00, "paymentAmount": 0, "balance": 800.00, "openAmount": 300.00 },
    { "referenceId": "guid", "kind": "Payment", "date": "2026-12-08", "description": "Ödeme (Havale-EFT)",
      "documentNumber": null, "dueDate": null, "purchaseAmount": 0, "paymentAmount": 200.00, "balance": 600.00, "openAmount": null }
  ]
}
```

- `from` öncesi açılışa, `[from, to]` satırlara girer; `to` verilmezse bugün; `from` verilmezse açılış 0 ve tüm geçmiş. `from > to` 400
  `SupplierStatements.Validation`. Satır tavanı müşteri ekstresiyle aynı (`SupplierStatements.TooManyRows`).
- Sıra: gün, aynı günde önce alış, sonra kayıt zamanı. `referenceId` alışta `SupplierBill`, ödemede `Expense` kimliğidir.
- Açıklama: alışta açıklama, yoksa `Mal kabul` / `Alış`; ödemede `Ödeme (yöntem)` ve varsa gider açıklaması.
- `openAmount` dönemden bağımsız, bugünkü kalan.
- PDF/Excel: başlıkta klinik (ya da işletme) bilgisi müşteri ekstresiyle aynı kaynaktan; sütunlar Tarih, İşlem, Açıklama, Belge No, Vade,
  Alış, Ödeme, Bakiye; altta "… TL borcumuz" / "… TL alacağımız". Denetim `Suppliers.StatementExport`.

## 6) Tedarikçi borçları raporu (`SupplierPayablesReportResultDto`)

Anlık durum (tarih parametresi yok): bakiyesi > 0 olan tedarikçiler. `onlyOverdue=true` yalnız vadesi geçen borcu olanlar.

```json
{
  "currency": "TRY", "totalCount": 3, "totalBalance": 12400.00, "totalOverdueAmount": 3100.00,
  "items": [
    { "supplierId": "guid", "supplierName": "…", "phone": "…", "balance": 600.00, "overdueAmount": 300.00,
      "oldestOverdueDueDate": "2026-12-05", "daysOverdue": 3, "nextDueDate": "2026-12-18", "lastMovementDate": "2026-12-08" }
  ]
}
```

Sıra: vadesi geçen en eski vade (önce), borç azalan, ad. Dışa aktarma sütunları: Tedarikçi, Telefon, Borç, Vadesi Geçen, Para Birimi,
En Eski Geçmiş Vade, Gecikme (Gün), Sıradaki Vade, Son Hareket.

## 7) Mal kabulden borç

`POST /api/v1/goods-receipts` gövdesine isteğe bağlı `supplierId`, `payableAmount`, `dueDate` (bkz. `GOODS_RECEIPT_API_CONTRACT.md`):

- `supplierId` verilirse aynı işlemde alış (`source=GoodsReceipt`) yazılır; tutar `payableAmount`, verilmezse satırların
  miktar × birim maliyet toplamı (2 ondalığa yuvarlanır). Tutar 0 ise borç yazılmaz. Alış günü fatura günü, yoksa teslim günü, yoksa bugün.
  Belge no fatura numarası. `supplierName` boşsa tedarikçinin adı yazılır.
- Borç yazmak `Expenses.Create` ister; yoksa 403 `GoodsReceipts.SupplierAccountForbidden` (stok girişi de yazılmaz). Pasif tedarikçi 409.
- `payableAmount` ya da `dueDate` tedarikçisiz verilemez (400).
- Aynı `requestId` tekrarında ikinci alış yazılmaz; yanıt aynı `supplierBillId`'yi döner (alışta `(TenantId, RequestId)` benzersiz).
- Yanıt `GoodsReceiptCreateResult.supplierBillId` (borç yazılmadıysa `null`).

## 8) Veri modeli (migration `20261208185130_AddSuppliers`)

- Yeni tablo `Suppliers`: `TenantId`, `Name`, `NameKey` (benzersiz `(TenantId, NameKey)`), `TaxIdentity`, `Phone`, `Email`, `Address`,
  `Notes`, `IsActive`, oluşturma/güncelleme alanları.
- Yeni tablo `SupplierBills`: `TenantId`, `ClinicId` (FK Clinics, Restrict), `SupplierId` (FK Suppliers, Restrict), `BillDate`, `DueDate`,
  `Amount` decimal(18,2) > 0, `Currency`, `DocumentNumber`, `Description`, `Source`, `RequestId`, oluşturma ve iptal alanları,
  `MutationSequence`. Check: tutar > 0, vade ≥ alış günü, iptal üçlüsü birlikte. İndeks `(TenantId, SupplierId, BillDate)`; filtreli benzersiz
  `(TenantId, RequestId)`.
- `Expenses.SupplierId` (null olabilir, FK Suppliers, Restrict); filtreli indeks `(TenantId, SupplierId)`.
- Yalnız ekleyici; mevcut veriye dokunmaz.
- Kiracı veri dışa aktarması: `tedarikciler.csv`, `tedarikci_alislari.csv`; `giderler.csv`'ye `TedarikciId` sütunu.

## 9) Yetkiler ve denetim

Yeni izin yok; gider izinleri: okuma `Expenses.Read`, kart/alış/ödeme `Expenses.Create`, alış iptali `Expenses.Void` (varsayılan yalnız
Admin, Owner, ClinicAdmin). Denetim: `Supplier.Create`, `Supplier.Update`, `SupplierBill.Create`, `SupplierBill.Void`,
`Suppliers.StatementExport`; ödeme `Expense.Create` hedefinde `SupplierId=…`.

## 10) Çalışma varsayımları (koordinatöre raporlandı)

1. Paket: her pakette (gider kaydı gibi). Kart/havale ödemesinin hesap çıkışı M3 kuralıyla Profesyonel ve üstünde.
2. İzin: yeni izin açılmadı, gider izinleri kullanıldı (tedarikçi ödemesi gider kaydıdır).
3. Fazla ödeme yok; avans/alacak ve iade alışı sonraki dilim.
4. Ödeme en eski alıştan kapatır (alışa elle bağlama yok).
5. Mal kabulde ödenecek tutar varsayılanı satır maliyeti toplamı; panel bu tutarı önerir, kullanıcı KDV'li fatura tutarıyla değiştirebilir.
6. Muhasebeci dökümünde VKN/TCKN e-belge sayfasındaki gibi maskelenir.
7. Tek para birimi TRY.

## 11) Testler

- Domain: `SupplierTests` (alanlar, ad anahtarı, VKN/TCKN sağlaması, pasif tedarikçi alış ve ödeme reddi, başka kiracı tedarikçisi,
  alış tarih/vade/tutar/istek kimliği kuralı, gerekçeli iptal).
- Application: `SupplierLedgerTests` (en eski alıştan kapatma, vadesi geçen ve en yakın vade, bugün vadeli, aynı gün sırası, ekstre
  açılışı ve yürüyen bakiye).
- Entegrasyon (`DailyTransactionsReportIntegrationTests` kısmi sınıfı, `SupplierIntegrationTests.cs`): kart, aynı ad 409, geçersiz VKN 400;
  mal kabul borcu ve tekrar isteği; elle alış; kısmi ödeme, fazla ödeme 409; ekstre, dönemli açılış, PDF/Excel; borç raporu ve dışa
  aktarmalar; gider listesi `supplierId` filtresi; muhasebeci dökümü Tedarikçiler sayfası (maskeli TCKN); ödemeli alış iptali 409, ödeme
  iptalinden sonra 204; pasif tedarikçi, yalnız stok yetkisiyle borç 403, tedarikçisiz tutar 400, okuma yetkisi 403, kiracı izolasyonu 404.
