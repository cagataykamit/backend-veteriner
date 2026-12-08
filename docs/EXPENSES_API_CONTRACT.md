# Gider kaydı ve gelir-gider raporu — API sözleşmesi (M1, M2)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `roadmap/MUHASEBE-ESIK-ANALIZI-2026-12.md` (M1 gider kaydı, M2 gelir-gider raporu),
koordinatör kararı 2026-12-03: **gider kaydı her pakette açık**; çoklu kasa Profesyonel ve Kurumsal'da kalır. İlgili:
`CASH_REGISTERS_API_CONTRACT.md` (gelir/gider türü, kasa çıkışı), `PERFORMANCE_SUMMARY_API_CONTRACT.md` (gelir-gider bölümü),
`IMAGING_API_CONTRACT.md` §5 (dosya katmanı), `REPORT_PDF_EXPORT_API_CONTRACT.md`, `DATA_EXPORT_API_CONTRACT.md`.

> **Durum:** Uygulandı (kod + test), dal `feature/gider-kaydi`. Migration `AddExpenses` (yalnız yerel geliştirme; paylaşılan/üretim DB'ye
> uygulanmadı). **Yeni izinler** `Expenses.Read`, `Expenses.Create`, `Expenses.Void`. Paket kilidi yok.

---

## 1) Kavramlar

| Kavram | Kural |
|---|---|
| Gider | Kliniğin yaptığı ödeme: kira, maaş, fatura, malzeme. Alanlar: gün (`expenseDate`, İstanbul günü), tür, tutar, ödeme yöntemi, açıklama (isteğe bağlı, en çok 500), belge no (isteğe bağlı, en çok 50), belge eki (isteğe bağlı, dosya katmanı). Tek klinik. |
| Tür | Kasa ile **aynı liste** (`CashMovementCategory`, `GET /cash-movements/categories`, `CashRegisters.Read` ya da `Expenses.Read`); ikinci liste yok. Pasif tür seçilemez (400). Varsayılanlara gider türleri eklendi: Kira, Maaş, Elektrik, su, doğalgaz, İnternet ve telefon, Malzeme ve ilaç alımı, Vergi ve SGK (§6). Tür ekleme ve düzenleme (`POST/PUT /cash-movements/categories`) gider kaydının parçası: `CashRegisters.Manage` ya da `Expenses.Create`, **her pakette** (paket kilidi yok). |
| Tutar | > 0, en çok 10.000.000, en çok 2 ondalık, TRY. İleri tarih girilemez; geçmiş gün girilebilir. |
| Ödeme yöntemi | `Cash`, `Card`, `Transfer` (tahsilatla aynı `PaymentMethod`; JSON'da ad olarak). |
| Nakit gider | Aynı işlemde kasadan çıkış (`CashMovement`, `kind=Out`, gün/tutar/tür/açıklama giderden) yazılır ve `expenseId` ile gidere bağlanır. Kasa verilmezse kliniğin Ana kasası (yoksa açılır). Ana kasa dışındaki kasa `CashManagement` paketini ister (403 `Subscriptions.FeatureNotInPlan`); pasif kasa 409. |
| Kart, havale gider (M3, 2026-12-03) | Tahsilatla aynı kural (`CASH_REGISTERS_API_CONTRACT.md` §4): Profesyonel ve üstünde hesaptan çıkış yazılır; kart POS'tan, havale bankadan. `cashRegisterId` verilmezse türün varsayılan hesabı, o da yoksa çıkış yazılmaz. Temel'de çıkış yazılmaz; hesap verilirse 403. Uymayan hesap 400 `CashRegisters.MethodMismatch`, olmayan hesap 404. Bağlı çıkış nakitteki gibi yalnız giderle iptal edilir. |
| Düzeltme | Kayıt ezilmez: gerekçeli iptal (5–500 karakter) ve yeni kayıt. İptal edilen gider listede varsayılan gizli, toplama ve rapora girmez; kaydı kalır. |
| Bağlı kasa çıkışı | Yalnız giderle birlikte iptal edilir. `POST /cash-movements/{id}/void` ile denenirse 409 `CashMovements.LinkedToExpense`. Gider iptali çıkışı aynı gerekçe, kullanıcı ve zamanla iptal eder. |
| Tedarikçiye ödeme (M5, 2026-12-08) | `supplierId` verilirse gider tedarikçiye ödemedir ve tedarikçi borcunu en eski alıştan kapatır (`SUPPLIERS_API_CONTRACT.md`). Kısmi ödeme serbest; ödemeyi yapan kliniğin borcundan fazlası 409 `Suppliers.PaymentExceedsOutstanding`; pasif tedarikçi 409 `Suppliers.Inactive`; başka kiracının tedarikçisi 404 `Suppliers.NotFound`. Hesap çıkışı yukarıdaki kuralla aynı. İptal edilen ödeme borcu geri açar. |
| Belge eki | `StoredFileOwnerType.Expense` (3). JPEG, PNG, WebP, PDF; kayıt başına dosya sınırı ve boyut dosya katmanıyla aynı. İptal edilmiş gidere eklenmez (409 `Expenses.AlreadyVoided`); iptal edilen giderin belgesi silinmez. |

## 2) Uçlar

| Uç | İzin | Açıklama |
|---|---|---|
| `GET /api/v1/expenses?from&to&clinicId?&categoryId?&method?&supplierId?&includeVoided=false&page=1&pageSize=50` | `Expenses.Read` | Tek klinik, en çok 366 gün. `supplierId` (M5) o tedarikçiye ödemeler. Gün, sonra kayıt zamanı azalan. `ExpenseListDto`. |
| `GET /api/v1/expenses/{id}` | `Expenses.Read` | `ExpenseDto`. Başka kiracı/klinik ya da atanmamış klinik 404. |
| `POST /api/v1/expenses` | `Expenses.Create` | Gövde §3. 200 `ExpenseDto`. |
| `POST /api/v1/expenses/{id}/void` | `Expenses.Void` | `{ "reason": "…" }`. 204. Zaten iptal 409 `Expenses.AlreadyVoided`; eşzamanlı değişiklik 409 `Expenses.ConcurrencyConflict`. |
| `GET /api/v1/expenses/{id}/files` | `Expenses.Read` | Hazır belgeler (`StoredFileDto[]`). |
| `POST /api/v1/expenses/{id}/files` | `Expenses.Create` | `multipart/form-data`, alan `file`. 201 `StoredFileDto`. |
| `GET /api/v1/expenses/{id}/files/{fileId}/content?download=false` | `Expenses.Read` | Dosya akışı. |
| `POST /api/v1/expenses/{id}/files/{fileId}/access-url` | `Expenses.Read` | Kısa ömürlü imzalı URL. |
| `GET /api/v1/reports/income-expense?from&to&clinicId?&compare=true` | `Expenses.Read` | Gelir-gider raporu (§5). |
| `GET /api/v1/reports/income-expense/export-xlsx?from&to&clinicId?` | `Expenses.Read` | Excel, `gelir-gider-raporu-{bugün}.xlsx`. |
| `GET /api/v1/reports/income-expense/export-pdf?from&to&clinicId?` | `Expenses.Read` | PDF (A4 yatay, rapor PDF biçimi), `gelir-gider-raporu-{bugün}.pdf`. |

Klinik: `clinicId` ya da aktif klinik bağlamı (gün sonu raporlarıyla aynı çözümleyici). Liste ve kayıtta klinik belirlenemezse 400
`Expenses.ClinicScopeRequired`. Raporda klinik verilmezse kullanıcının erişebildiği tüm klinikler.

## 3) `POST /expenses` gövdesi

```json
{
  "clinicId": "guid | null",
  "expenseDate": "2026-12-03",
  "categoryId": "guid",
  "amount": 12500.00,
  "method": "Cash | Card | Transfer",
  "cashRegisterId": "guid | null (nakitte kasa; kartta POS, havalede banka — M3)",
  "description": "Aralık kirası | null",
  "documentNumber": "F-102 | null",
  "supplierId": "guid | null (M5: tedarikçiye ödeme)"
}
```

Hatalar: 400 `Expenses.Validation` (tutar, tarih, tür boş, uzunluk, pasif tür), 400 `CashRegisters.MethodMismatch` (yönteme uymayan hesap; M3), 404 `CashMovementCategories.NotFound`
(başka kiracının ya da olmayan tür), 404 `CashRegisters.NotFound`, 409 `CashRegisters.Inactive`, 403 `Subscriptions.FeatureNotInPlan` (Ana kasa dışı hesap).

## 4) `ExpenseDto` ve `ExpenseListDto`

```json
{
  "id": "guid", "clinicId": "guid", "expenseDate": "2026-12-03",
  "categoryId": "guid", "categoryName": "Kira",
  "amount": 12500.00, "currency": "TRY", "method": "Cash",
  "description": "Aralık kirası", "documentNumber": "F-102",
  "cashRegisterId": "guid | null", "cashRegisterName": "Ana kasa | null", "cashMovementId": "guid | null",
  "fileCount": 1,
  "createdByUserId": "guid", "createdByName": "…", "createdAtUtc": "…",
  "isVoided": false, "voidedAtUtc": null, "voidedByName": null, "voidReason": null,
  "supplierId": "guid | null", "supplierName": "Anadolu Ecza | null"
}
```

`ExpenseListDto`: `items`, `page`, `pageSize`, `totalItems`, `totalPages` (sayfalı liste biçimi) ve `totalAmount`: filtreye uyan
**iptal edilmemiş** giderlerin toplamı, sayfadan bağımsız (`includeVoided=true` toplamı değiştirmez).

## 5) Gelir-gider raporu (`IncomeExpenseReportDto`)

```json
{
  "currency": "TRY",
  "current": {
    "from": "2026-12-01", "to": "2026-12-31",
    "collectedAmount": 48000.00,
    "expenseAmount": 21300.00, "expenseCount": 9,
    "netAmount": 26700.00,
    "byCategory": [ { "categoryId": "guid", "name": "Kira", "amount": 12500.00, "count": 1 } ],
    "byMethod": [ { "method": "Cash", "amount": 800.00, "count": 3 }, { "method": "Card", … }, { "method": "Transfer", … } ]
  },
  "previous": { … aynı biçim, aynı uzunlukta hemen önceki dönem … } | null
}
```

- **Tek hesap yeri:** `IncomeExpenseLoader`. Rapor ucu, dışa aktarma ve işletme performansı bölümü aynı hesaptan geçer.
- `collectedAmount` = kasa özetinin net tahsilatı (tahsilat − iptal − kredi iadesi; `DAILY_TRANSACTIONS_REPORT_API_CONTRACT.md` kasa özeti
  toplamı), yeniden hesaplanmaz. Tahsilatı görme yetkisi (`Payments.Read` + para yetkisi, `FinanceReportAccess.CanSeeCollections`) yoksa
  `null`; o zaman `netAmount` da `null`.
- `netAmount = collectedAmount − expenseAmount`. Gider = iptal edilmemiş gider kayıtları (gün `expenseDate`). Gidere bağlı olmayan kasa
  çıkışı (bankaya yatırma gibi para aktarımı, eski "Masraf" çıkışları) gider sayılmaz.
- `byCategory` tutar azalan; `byMethod` her zaman üç yöntem.
- Önceki dönem: `compare=true` (varsayılan); performans özetiyle aynı kural (`PreviousPeriod`).
- Dönem en çok 366 gün; `from > to` 400 (gün sonu raporlarıyla aynı süzgeç).
- Dışa aktarma satırları: `Bölüm | Kalem | Bu Dönem | Önceki Dönem | Fark`. Bölümler: Özet (Tahsilat, Gider, Net), Türe göre gider
  (önceki dönemde olup bu dönemde olmayan tür 0 ile), Yönteme göre gider. Satır dökümü değildir, satır tavanı yoktur.

## 6) Veri modeli (migration `AddExpenses`)

- Yeni tablo `Expenses`: `TenantId`, `ClinicId` (FK Clinics, Restrict), `ExpenseDate` (date), `CategoryId` (FK CashMovementCategories,
  Restrict), `Amount` decimal(18,2) > 0, `Currency`, `Method` (int), `Description`, `DocumentNumber`, oluşturma ve iptal alanları
  (iptal üçlüsü birlikte dolu ya da boş, check constraint), `MutationSequence` (eşzamanlılık). İndeks `(TenantId, ClinicId, ExpenseDate)`.
- `CashMovements.ExpenseId` (null olabilir, FK Expenses, Restrict); filtreli benzersiz indeks (giderin en çok bir kasa çıkışı).
- Varsayılan türlerin tek kaynağı `CashMovementCategory.DefaultNames`. Kiracı şu yollarla alır: kayıt (`PublicOwnerSignup`) ve platform
  yönetiminden kiracı açma (`CreateTenant`) açılışta; DbMigrator `seed` adımı (`CashMovementCategorySeeder`, idempotent) hiç türü olmayan
  her kiracıya (platform kiracısı hariç; tohum ve diğer yollar); tanıtım kliniği tohumu aynı kuralla.
- Tür doldurma (`ExpenseCategoryBackfill`, migration içinde bir kez): **türü olan** mevcut kiracılara yeni gider türleri adla eklenir; aynı
  adlı tür varsa dokunulmaz. Hiç türü olmayan kiracıya migration dokunmaz, tam listeyi `seed` adımı verir (liste iki yerde yaşamaz).
- Tanıtım kliniği (`seed-demo-clinic`): geçen ay ve bu ay kira, maaş, malzeme giderleri (havale/kart, kasaya dokunmaz; etiketli, her
  çalıştırmada silinip yeniden yazılır), gelir-gider raporu demoda boş görünmez.
- Kiracı silme: tablo `TenantId` taşır ve yabancı anahtarlarla bağlıdır; silme planı modelden çıkar. Kiracı veri dışa aktarması:
  `giderler.csv`; `kasa_hareketleri.csv`'ye `GiderId` sütunu eklendi.

## 7) Yetkiler

| Rol | `Expenses.Read` | `Expenses.Create` | `Expenses.Void` |
|---|---|---|---|
| Admin, Owner, ClinicAdmin | ✓ | ✓ | ✓ |
| Sekreter, Veteriner | — | — | — |

İzinler `PermissionCatalog` + `RolePermissionBindings` ile tohumlanır (seed). Belge ekleme `Expenses.Create` ister.

## 8) Denetim

`Expense.Create` (hedef `CategoryId=…`), `Expense.Void` (hedef `ExpenseId=…`), `Expense.FileUpload` (hedef `ExpenseId=…`). Nakit giderin
kasa çıkışı ayrıca denetim kaydı yazmaz (aynı komutun parçası).

## 9) Çalışma varsayımları

1. Gider ve gider türü ekleme/düzenleme her pakette (koordinatör kararı, 2026-12-03); Ana kasa dışında kasa seçmek
   (`CashManagement`) Profesyonel'de kalır.
2. Gelir-gider raporu yönetim raporudur, resmî kâr-zarar değildir (M12 dışı).
3. Tedarikçi cari (M5) `SUPPLIERS_API_CONTRACT.md`: tedarikçiye ödeme `supplierId` ile gider kaydıdır; yeni izin ve paket kilidi yok.

## 10) Testler

- Domain: `ExpenseTests` (alanlar, tutar/tarih/tür/uzunluk kuralı, iptal, nakit çıkışın giderle iptali, başka klinik kasası),
  `CashRegisterTests` (varsayılan tür listesi).
- Application: `ExpensesPermissionBindingsTests`, `IncomeExpenseReportTests` (net, gizli tahsilat, türe/yönteme göre, dışa aktarma satırları).
- Entegrasyon (`DailyTransactionsReportIntegrationTests` kısmi sınıfı, `ExpenseIntegrationTests.cs`): Temel pakette nakit gider Ana kasa
  çıkışı, liste toplamı ve filtre, bağlı çıkışın kasadan iptali Temel pakette paket kilidi (403; 409 kuralı alan testinde), rapor ve performans bölümü (tahsilat − gider = net), iptal, iptal
  edilen gidere belge 409, Excel ve PDF; kurallar (ileri tarih, kasa yalnız nakitte), yetki (403) ve kiracı izolasyonu (404); Temel pakette
  gider giren türü ekler ve düzenler, yalnız okuyan 403; `CashMovementCategorySeeder` yalnız türü olmayan kiracıya, iki kez çalışınca
  tekrarlamaz, platform kiracısına yazmaz; `ExpenseCategoryBackfill` yalnız türü olan kiracıya, tekrar çalışınca çoğaltmaz.
