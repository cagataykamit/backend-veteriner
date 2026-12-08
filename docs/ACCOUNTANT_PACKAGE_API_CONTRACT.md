# Muhasebeci dökümü — API sözleşmesi (M6)

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `roadmap/MUHASEBE-ESIK-ANALIZI-2026-12.md` (M6 "Muhasebeciye dönem dökümü").
Klinik ay sonunda (ya da seçilen aralıkta) mali müşavirine **tek Excel dosyası** verir: e-belgeler, tahsilatlar, giderler, kasa ve banka
hareketleri. İlgili: `E_DOCUMENTS_API_CONTRACT.md`, `DAILY_TRANSACTIONS_REPORT_API_CONTRACT.md` (kasa özeti),
`EXPENSES_API_CONTRACT.md` (gider, gelir-gider), `CASH_REGISTERS_API_CONTRACT.md` (kasa hareketleri raporu, M3).

> **Durum:** Uygulandı (kod + test), dal `feature/muhasebeci-dokumu`. Migration yok. Yeni izin yok. Paket kilidi yok.
>
> **Kapsam dışı:** resmî defter (yevmiye, mizan, kebir), beyanname, hesap planı. Dosya yönetim dökümüdür; ilk sayfada bu yazılır.

---

## 1) Uç

| Uç | İzin | Açıklama |
|---|---|---|
| `GET /api/v1/reports/accountant-package/export-xlsx?from&to&clinicId?` | `Expenses.Read` | Excel, `muhasebeci-dokumu-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx`. |

- `from`/`to`: İstanbul takvim günleri, ikisi dahil, en çok 366 gün (gün sonu raporlarıyla aynı doğrulama; hatalı aralık 400).
- **Tek klinik:** `clinicId` ya da aktif klinik bağlamı (gider ve kasa raporuyla aynı kural). Belirlenemezse 400
  `AccountantPackage.ClinicScopeRequired`; erişilemeyen klinik 403/404 (ortak çözümleyici).
- Her pakette açık. Uç `Expenses.Read` ister (Admin, Owner, ClinicAdmin); Sekreter ve Veteriner 403.
- JSON önizleme ucu yok; ekran yalnız dosyayı indirir.

## 2) Sayfalar

Her bölüm kendi okuma iznine bağlıdır. İzin yoksa sayfa **eklenmez**, Özet'te o bölüm için "Yetkiniz olmadığı için dökümde yok" satırı
yazılır (gelir-gider raporundaki gizli tahsilatla aynı yaklaşım). Varsayılan rollerde (Admin, Owner, ClinicAdmin) dört bölüm de açıktır.

| Sayfa | İzin | Kaynak (kural tek yerde) |
|---|---|---|
| Özet | — | Aşağıdaki bölümlerin toplamları. |
| e-Belgeler | `EDocuments.Read` | `EDocument` (aşağıda). Matrah/KDV `EDocumentAmounts`. |
| Tahsilatlar | `Payments.Read` + para yetkisi (`FinanceReportAccess.CanSeeCollections`) | Kasa özetinin olay kaynağı `ICashEventsReader` ve `CashSummaryBuilder` (gün sonu kasa özetiyle aynı net). |
| Giderler | `Expenses.Read` | Gider listesi (`ExpensesFilteredSpec`, `ExpenseNames`); iptal edilenler hariç (gelir-gider raporuyla aynı). |
| Tedarikçiler (M5) | `Expenses.Read` | Tedarikçi cari (`SupplierLedger`). Dönemde hareketi ya da bakiyesi olan tedarikçi yoksa sayfa ve Özet bölümü hiç eklenmez. |
| Kasa ve Banka | `CashRegisters.Read` | Kasa hareketleri raporu (`CashRegisterReportLoader`), klinikteki tüm hesaplar; sütunlar o raporun Excel'iyle aynı. |

### Özet

Başlık satırları: "Muhasebeci Dökümü", klinik adı, dönem, hazırlanma zamanı (İstanbul), "Bu dosya yönetim dökümüdür; resmî defter (yevmiye,
mizan) yerine geçmez." Tablo sütunları: **Bölüm, Kalem, Adet, Tutar**.

| Bölüm | Kalemler |
|---|---|
| e-Belgeler | Türe göre geçerli belge adedi ve toplamı (e-Fatura, e-Arşiv, e-SMM); KDV oranına göre matrah ve KDV; stopaj (varsa); iptal edilen / reddedilen belge adedi ve toplamı. |
| Tahsilatlar | Yönteme göre net tahsilat (Nakit, Kart, Havale; tahsilat adediyle); tahsilat, iptal, kredi iadesi, net tahsilat. |
| Giderler | Türe göre gider (tutar azalan); yönteme göre gider; toplam gider. |
| Tedarikçiler | Devreden borç, dönem alışı, dönem ödemesi (giderlerde de var), dönem sonu borç. |
| Kasa ve Banka | Hesap başına devreden, tahsilat (net), dönem sonu bakiye; giriş, çıkış ve aktarım satırları yalnız o hesapta hareket varsa yazılır. |

### e-Belgeler

- Dönem **kesilme zamanına** (`IssuedAtUtc`, İstanbul günü) göredir.
- Alınan durumlar: `Issued`, `CancelRequested`, `CancelRejected` (geçerli) ve `Cancelled`, `RejectedByBuyer` (geçersiz, satırda durumuyla).
  Taslak, gönderiliyor, hatalı ve vazgeçilen belge kesilmemiştir, alınmaz. **Test ortamı belgesi alınmaz.**
- Sütunlar: Belge Tarihi, Belge No, ETTN, Tür, Durum, İptal Tarihi, Alıcı, Alıcı Türü, VKN/TCKN (panelle aynı maskeli), KDV Oranı, Matrah,
  KDV, Stopaj, Toplam.
- Matrah satır başına `EDocumentAmounts.NetLineAmount` (belgeye gönderilen KDV hariç tutar); KDV ve stopaj satır matrahı × oran, 2 ondalık
  (`EDocumentAmounts.TaxAmount`). Toplam müşterinin ödediği tutardır. Sağlayıcının kuruş yuvarlaması farklı olabilir; resmî tutar
  sağlayıcıdaki belgededir.
- Özet toplamlarına yalnız geçerli belgeler girer; iptal edilen / reddedilen ayrı satırdır.

### Tahsilatlar

- Kasa özetiyle aynı olaylar: tahsilat (ödeme zamanı), tahsilat iptali (iptal zamanı), kredi iadesi. Zaman sıralı.
- Sütunlar: Tarih Saat, Hareket, Müşteri, Ödeme Yöntemi, Hesap, Tutar, Kaynak, İşlemi Yapan, Gerekçe.
- **Tutar işaretlidir:** tahsilat artı, iptal ve kredi iadesi eksi; sütun toplamı net tahsilattır.
- Hesap: kayıtlı hesap; kasası boş nakit Ana kasanındır; hesapsız kart/havale boş (`CashRegisterRules.LoadForPaymentsAsync`).

### Giderler

- Sütunlar: Tarih, Tür, Açıklama, Belge No, Ödeme Yöntemi, Hesap, Tutar, Belge Eki (adet), Kaydeden. Gün, sonra kayıt zamanı artan.

### Tedarikçiler

- Sütunlar: Tedarikçi, VKN / TCKN (e-belge sayfasındaki gibi maskeli), Devreden Borç, Dönem Alışı, Dönem Ödemesi, Dönem Sonu Borç. Ada göre.
  Bakiye kuralı `SUPPLIERS_API_CONTRACT.md` §1; ödemeler Giderler sayfasında da yer alır (ayrı gider değildir).

### Kasa ve Banka

- Kasa hareketleri raporunun Excel satırları (devreden, dönemin hareketleri yürüyen bakiyeyle, dönem sonu). Kasa seçilmez; tüm hesaplar.

## 3) Sınırlar ve hatalar

| Durum | Yanıt |
|---|---|
| Bir sayfanın satırı dışa aktarma tavanını aşar | Deneme kiracısında 403 `Trial.ExportLimitExceeded`; ücretlide 400 `AccountantPackage.TooManyRows` ("tarih aralığını daraltın"). |
| Kasa özeti ya da kasa raporu kendi tavanını aşar | O raporun hatası (`CashSummary.TooManyRows`, `CashRegisters.TooManyRows`). |
| Klinik belirlenemez | 400 `AccountantPackage.ClinicScopeRequired`. |

## 4) Denetim

Okuma ucudur; denetim kaydı yazılmaz (diğer rapor dışa aktarmalarıyla aynı).

## 5) Testler

- Domain: `EDocumentTests` (`EDocumentAmounts.TaxAmount` vergi tutarı yuvarlaması).
- Application: `AccountantPackageTests` (e-belge satırı matrah/KDV/stopaj ve durum etiketi, özet satırları, izinsiz bölüm satırı, çok sayfalı
  çalışma kitabı ve başlık satırları, hareketsiz kasa satırlarının atlanması).
- Entegrasyon (`DailyTransactionsReportIntegrationTests` kısmi sınıfı, `AccountantPackageIntegrationTests.cs`): tahsilat, iptal, gider, e-belge
  (geçerli, iptal edilen, test ortamı) ile dosya; sayfa adları, işaretli tahsilat, özet toplamları; Sekreter 403; klinik kapsamı.
