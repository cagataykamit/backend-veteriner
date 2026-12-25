# Güvenlik ve sağlamlık incelemesi (2026-12-25)

Kapsam: 2026-11-11 sonrasında eklenen backend, panel ve portal kodu (taban `ea286a0c`, incelenen `e0539b6e`; ön yüz `336d5b0a`).
Dal: iki depoda `fix/guvenlik-2026-12`. Canlı sunucuya hiçbir istek gönderilmedi; her şey kod okuma ve yerel testle yapıldı.
`feature/sovos-e-belge` kapsam dışıdır.

Kaynak sütunu: **test** = düşen testle gösterildi; **kod** = kesin kod yolu okundu, test yazılmadı; **tarama** = salt okuma alt incelemesinde
dosya ve satırıyla bulundu, ayrıca doğrulanmadı.

## 1) Özet

| Önem | Bulgu | Düzeltilen | Açık |
|---|---|---|---|
| Kritik | 0 | 0 | 0 |
| Yüksek | 1 | 1 | 0 |
| Orta | 11 | 10 | 1 (migration onayı ister) |
| Düşük | 18 | 0 (yalnız liste) | 18 |

Ayrıca 6 ürün kararı (§4), 5 kanıtlanmamış şüphe (§5) ve paket güncellemeleri (§6).

Son doğrulama (`e0c8bab8`): çözüm derlemesi 0 hata; hedefli testler 639/639 (uygulama) ve 52/52 (entegrasyon). Tam test paketi çalıştırılmadı.
Panel (`ffffd897`): gider bölümü testleri 18/18; tam panel derlemesi yapılmadı.

## 2) Yüksek ve orta bulgular

| No | Önem | Bulgu | Kanıt | Durum |
|---|---|---|---|---|
| Y1 | Yüksek | `GET /api/v1/tenants` ve `/tenants/{id}` kiracı okuma izni olan her klinik kullanıcısına tüm müşterilerin adını, durumunu ve açılış gününü veriyordu. | test: `TenantDirectoryAccessIntegrationTests` | `9f5b2c77`: yalnız platform yöneticisi. Panel bu uçları kullanmıyor. |
| O1 | Orta | Klinik yöneticisi, yönetmediği klinikte de çalışan personeli çıkarabiliyor ve rolünü değiştirebiliyordu. | test: `ClinicAdminInviteIntegrationTests` | `84f4c62b` |
| O2 | Orta | Bekleme listesi `clinicId` verilmeden çağrılınca atanmamış kliniklerin kayıtlarını da dönüyordu. | test | `f862924d` |
| O3 | Orta | Atanmamış kliniğin lab istemi için cihaz numarası üretilebiliyordu. | test | `8fe609d7` |
| O4 | Orta | Dönem bittikten sonra ödenen küçük yükseltme farkı tam yeni dönem açıyordu (gelir kaybı). | test: `SubscriptionCheckoutActivationServiceTests` | `43148d64`. Eski ödeme sayfasının yeniden kullanılmaması için yazılan test düzeltmeyle birlikte eklendi, düşerken görülmedi. |
| O5 | Orta | Entegratörün "kesildi" dediği e-belgeden vazgeçilebiliyor, ücretler serbest kalıp ikinci kez faturalanabiliyordu. | test: `EDocumentsIntegrationTests` | `6558748c` |
| O6 | Orta | Otomatik kesme, belgesi iptal edilen ücreti kendiliğinden yeniden faturalıyordu. | test: `EDocumentsIntegrationTests` | `098a45b8` |
| O7 | Orta | Küçük sıkıştırılmış DICOM dosyası API belleğinde çok büyüyebiliyordu; 40 MP önizleme yaklaşık 443 MB ayırıyordu. | test: `FoDicomInstanceReaderTests` | `c1ea3fc5` |
| O8 | Orta | Elle tedarikçi alışında tekrar koruması yoktu; yanıtı kaybolan istek borcu iki kez yazıyordu. | test: `SupplierIntegrationTests` | `435d3dc6`, panel `ffffd897` (panel testi düzeltmeyle birlikte eklendi). |
| O9 | Orta | Tedarikçinin VKN/TCKN'si denetim kaydına açık yazılıyordu. | test: `SupplierAuditMaskingTests` | `19145388` |
| O10 | Orta | Ham davet anahtarı istek logunda ve `AuditLogs.Route`'ta, randevu doğrulama kodu denetim içeriğinde açık duruyordu. | test: `SecretRoutePathEnricherTests`, `AuditEndToEndIntegrationTests`, `OnlineBookingAuditMaskingTests` | `e0c8bab8`. Eski kayıtlar temizlenmedi. |
| O11 | Orta | Gider, kasa hareketi ve kasa aktarımında tekrar koruması yok; yanıtı kaybolan istek ikinci kayıt yazar. | kod: `Expenses/ExpenseFeatures.cs` `CreateExpenseCommand`, `CashRegisters/CashMovementFeatures.cs` `CreateCashMovementCommand`, `CreateCashTransferCommand` | **Açık.** `RequestId` sütunu ve `(TenantId, RequestId)` benzersiz indeksi, yani migration ister; O8 ile aynı desen. Tedarikçi ödemesi borcu aşamadığı için orada etki sınırlıdır. |

## 3) Düşük bulgular (düzeltilmedi)

| No | Bulgu | Yer | Kaynak |
|---|---|---|---|
| D1 | Bekleyen alacak, finans raporu izni olmayan hekime performans ve klinik özetinde görünür. | `PerformancePeriodLoader.cs:55` | kod |
| D2 | WhatsApp metni başka kliniğin randevu ya da aşısından üretilebilir (aynı kiracı). | `GetClientWhatsAppLinkQuery.cs:153,169` | kod |
| D3 | Yabancı `tenantId` ile abonelik özeti kiracının var olup olmadığını belli eder. | `GetTenantSubscriptionSummaryQueryHandler.cs:80` | tarama |
| D4 | Üye ve davet listeleri klinik yöneticisine tüm kiracının e-posta, rol ve kliniklerini döner. | üye/davet listesi sorguları | tarama |
| D5 | Portal kodunda 5 deneme sınırı eşzamanlı isteklerle aşılabilir. | `OwnerPortalCodeService.cs:60` | tarama |
| D6 | İndirim kodunun kullanım sınırı eşzamanlı iki kullanımda bir aşılabilir. | `DiscountCodeRedemptionService.cs` `RedeemAsync` | kod |
| D7 | Köprü klasörünün erişim izni daraltılmamış; anahtar makine düzeyinde DPAPI ile korunur. | `%ProgramData%\Vetinity\Kopru` | tarama |
| D8 | Ödeme bildirimi ucunda gövde sınırı yok; iyzico imzası sabit sürede karşılaştırılmıyor. | faturalama webhook'u | tarama |
| D9 | Köprünün HTTP dinleyicisi parçalı gövdeyi sınırsız kopyalar (yalnız yerel ağ, varsayılan kapalı). | köprü dinleyicisi | tarama |
| D10 | Stok miktarı, birim maliyet ve ödeme güncellemede üst sınır/ondalık denetimi eksik; toplu fiyatta üst sınır ve eşzamanlılık denetimi yok. | ilgili doğrulayıcılar | tarama |
| D11 | Komisyonun "ödendi" işareti ile tahsilat iptali yarışabilir. | satış ortağı tahsilatları | tarama |
| D12 | Bir kiracının hatası aynı turdaki diğer kiracıların işini durdurabilir. | `ReminderProcessorService`, `WaitlistOfferProcessor` | tarama |
| D13 | Otomatik belge kesme kiracının aktifliğine ve aboneliğin yazma hakkına bakmaz. | `EDocumentAutomation` | kod |
| D14 | Tedarikçi listesi ve kasa açılış bakiyesi tüm geçmişi belleğe yükler; toplam veritabanında alınmalı. | `SupplierRules.LoadEntriesAsync`, `CashMovementAmountsSpec` | kod |
| D15 | Müşteri iletişim notları sayfasız döner. | `ClientContactNotesByClientSpec` | tarama |
| D16 | `AuditLogs (Action, OccurredAtUtc)` indeksi yok. Öneri; migration ister, yazılmadı. | `AuditLogs` | tarama |
| D17 | OTLP dışa aktarımı açılırsa davet anahtarı iz kaydının `url.path` alanına girebilir (doğrulanmadı). | `WebApplicationBuilderExtensions.cs` | kod |
| D18 | Mal kabulün farklı tutarla tekrarı sessizce ilk alışı döner. | `CreateGoodsReceiptCommandHandler.cs` `WriteSupplierBillAsync` | kod |

## 4) Ürün kararı bekleyenler (değiştirilmedi)

1. **Sayım sırasında hareket:** fark tamamlama anındaki bakiyeye eklenir (sözleşmedeki kural). Satır sayılmadan önce yapılan hareket iki kez düşer.
2. **Başka şubenin lab koduyla gelen cihaz sonucu** o şubenin istemini doldurur (`DeviceResultLinker.cs:119-131`). Ortak laboratuvar için istenmiş olabilir.
3. **Entegratöre ulaşılamazken e-belgeden vazgeçmek** ücretleri serbest bırakır; belge aslında kesildiyse çift fatura riski vardır.
4. **Cihaz dosyaları zararlı yazılım taramasından geçmez.** Tarayıcı durursa cihaz sonucu beklesin mi?
5. **Panodaki finans özeti** yalnız `Dashboard.Read` ister. Hazır rolleri etkilemez, özel rol tahsilatı görebilir.
6. **Kiracı geneli ayarlar** (hatırlatma, ürün kataloğu ve toplu fiyat, lab testleri, kasa türleri) klinik yöneticisince değiştirilebilir.

## 5) Şüpheler (kanıtlanmadı)

- Aynı anda doğrulanan iki farklı ödeme oturumunun ikisi de tamamlanabilir.
- En eski 200 uygun ücret hiç kesilemezse otomatik kesme sonrakilere sıra vermeyebilir.
- Büyük XLSX içe aktarımı çok bellek kullanabilir (açılmış 100 MB'a kadar).
- Portal ve randevu kodu e-postalarında adres başına günlük üst sınır yok.
- Ters vekil (nginx) erişim logu davet anahtarını yazıyor olabilir; sunucu yapılandırmasına bakılmadı.

## 6) Paketler (yalnız öneri)

| Paket | Durum | Öneri |
|---|---|---|
| `Microsoft.Bcl.Cryptography` 10.0.2 (dolaylı) | Yüksek, GHSA-jhxf-6qff-p2jg: girişsiz hizmet durdurma | 10.0.16'ya sabitle. Aynı uyarı .NET 10 çalışma zamanının 10.0.15 ve öncesini kapsar; **sunucudaki sürüm kontrol edilmeli.** |
| npm (yayına giren) | 3: `domutils`, `parse5` yüksek, `css-what` orta | `npm audit fix`, büyük sürüm atlamadan |
| npm (geliştirme) | Toplam 12 (2 kritik, 3 yüksek, 7 orta; yayına girenler dahil). Vite 8.3.5 yalnız dev sunucusu ağa açılırsa etkiler | Vite 8.3.7 ve `npm audit fix` |

Diğer backend paketlerinde ve köprü projelerinde uyarı çıkmadı.

## 7) Bakılan alanlar, bulgu çıkmayanlar

- Kiracı filtresi çekirdeği, filtresiz varlıklar, arka plan işlerinin kiracı kapsamı, `AsSystem` okumaları.
- Fazla ödeme, klinikler arası ödeme ve avans, avansın iki kez kullanımı, satışın ve stok düşümünün iki kez işlenmesi, bildirim tekrarı.
- WhatsApp imzası, API anahtarı saklama, imzalı dosya adresleri, SSRF, içe aktarma zip sınırları, klinik sitesi doğrulaması, davet kabulü.
- Platform yönetimi uçları, abonelik yazma koruması, kayıt geçmişi görünürlüğü, rapor sayfa ve satır sınırları.
- Ön yüzde XSS noktaları, JSON-LD kaçışı, dönüş adresleri, sunucuda çizilen klinik sitesi.

## 8) Bakılmayan alanlar

- Alacak okuyucu ve performans/rapor merkezi yükleyicilerinin tamamı, içe aktarmada açılış bakiyeleri, ödeme projeksiyonu, ödeme güncelleme.
- Stripe sağlayıcısı, ödeme dönüş işleyicisi, kurum fatura bilgisi; iyzico sağlayıcısı kısmen.
- Yapay zekâ istem ve maliyet yolları, PDF üreticileri, FCM, veteriner bulucu, dış API v1 yetki kapsamı, bildirimler, `MeController`,
  kiracı veri dışa aktarımının içi, hayvan komutları, özel geliştirme talepleri.
- Kısmen: HL7 ayrıştırıcı, E-vet ve Kolayvet dönüştürücüleri, kart belgeleri; muayene, randevu, stok, lab, görüntüleme, tedavi, yatış,
  reçete, aşı ve hatırlatma işleyicilerinde yalnız yük, kapsam ve izin satırları.
- Canlı sunucu, nginx ve işletim sistemi yapılandırması.
