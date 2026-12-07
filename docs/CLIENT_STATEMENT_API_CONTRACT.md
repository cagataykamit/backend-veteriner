# Müşteri hesap ekstresi API sözleşmesi — M4

Backend tek doğruluk kaynağıdır. Kaynak: muhasebe eşik analizi M4 (ürün deposu `roadmap/MUHASEBE-ESIK-ANALIZI-2026-12.md`), backlog FIN-013 (ürün deposu). İlgili: `CLIENT_BALANCE_API_CONTRACT.md`, `CLIENT_CREDIT_API_CONTRACT.md`, `IMPORT_API_CONTRACT.md` §12.7, `REPORT_PDF_EXPORT_API_CONTRACT.md`, `PORTAL_API_CONTRACT.md` §13.2. Hata zarfı standart `ProblemDetails` + `extensions.code`.

> **Durum:** uygulandı, dal `feature/musteri-ekstresi`. **Migration yok, yeni izin yok**, paket kapısı yok (her pakette açık).

---

## 1) Kurallar

- **Satırlar** (`kind`, yön): `Charge` ücret (borç), `Payment` tahsilat (alacak), `Credit` devir alacağı (alacak), `Refund` kredi iadesi (borç).
  - Ücret: devir bakiyesi ücreti dahil tüm ücretler, tarih `createdAtUtc`, açıklama ücretin açıklaması, hasta adı varsa `petName`.
  - Tahsilat: tutar **alınan paradır** (fazla ödeme ve avans dahil; artan kısım zaten alacak olarak bakiyeye yansır), tarih `paidAtUtc`, açıklama `Tahsilat (Nakit|Kart|Havale-EFT)`. Ödeme notu ekstreye yazılmaz (iç not olabilir).
  - Kredi: yalnız eski programdan devreden alacak (`ClientCredit.Source = OpeningBalance`), tarih oluşturma anı. Ödemeden doğan kredi ayrı satır üretmez.
  - İade: iade edilen kredi (kaynağı ne olursa olsun), tarih `refundedAtUtc`, tutar iade edilen tutar, açıklama `Kredi iadesi (yöntem)`.
- **Bakiye** = ücretler − tahsilatlar − devir alacakları + kredi iadeleri. **Artı borç, eksi alacak.** Krediden mahsup para hareketi değildir, satır üretmez ve bakiyeyi değiştirmez.
- **İptal edilmiş** ücret ve ödeme ekstreye girmez (hiç yazılmamış sayılır; sistemin diğer bakiye okumalarıyla aynı). İptal edilen ödemenin kredisi de iptaldir.
- **Yalnız TRY.** TRY olmayan eski ödemeler ekstreye girmez.
- **Bakiye ucuyla eşitlik:** `closingBalance` (bugüne kadar) = `GET /clients/{id}/balance` için `outstandingAmount − creditBalance − unallocatedPayments.totalAmount` (entegrasyon testiyle doğrulanır). Bakiye ucu tutarları ayrı verir; ekstre tek net bakiye verir.
- **Eski program hareketleri** (`ImportedAccountEntry`, ADR-048 T4) bakiyeye ve satırlara **girmez**; `legacyEntries` altında bilgi özeti olarak döner (tüm dönemler).
- **Tarih aralığı** İstanbul günleridir, iki uç dahil. `from` öncesindeki tüm hareketler **açılış bakiyesi**dir. `from` yoksa ilk hareketten başlanır (açılış 0); `to` yoksa bugündür. `to` sonrasındaki hareketler yok sayılır.
- **Sıra:** tarih, aynı anda ücret → kredi → tahsilat → iade, sonra kimlik.
- **Kapsam:** bakiye ucuyla aynı çözümleyici; aktif klinik bağlamı varsa o klinik, yoksa erişilebilir klinikler (`clinicId` yanıtta `null`).
- Kural tek yerde: `ClientStatementLedger` (Application/Clients/Statements). Okuma `ClientStatementReader`; ekran, PDF, e-posta ve WhatsApp aynı okuyucuyu kullanır.

## 2) Yetki

Üç uç da **`Charges.Read` + `Payments.Read`** ister (ikisi birlikte; yeni izin yok). Kiracıya ait olmayan müşteri 404 `Clients.NotFound`.

## 3) `GET /api/v1/clients/{id}/statement?from=yyyy-MM-dd&to=yyyy-MM-dd`

`Cache-Control: no-store`. Yanıt `ClientStatementDto`:

| Alan | Tip | Not |
|---|---|---|
| `clientId`, `clientName` | guid, string | |
| `clinicId` | guid? | Tek klinik kapsamında klinik, yoksa `null` |
| `currency` | string | `TRY` |
| `from` | date? | İstek `from`; yoksa `null` |
| `to` | date | İstek `to`; yoksa bugün |
| `openingBalance` | decimal | `from` öncesi bakiye (`from` yoksa 0) |
| `debitTotal`, `creditTotal` | decimal | Dönem satırlarının borç ve alacak toplamı |
| `closingBalance` | decimal | `openingBalance + debitTotal − creditTotal` |
| `lines` | `ClientStatementLineDto[]` | Dönem satırları |
| `legacyEntries` | `ClientStatementLegacyEntriesDto` | Eski program özeti |

`ClientStatementLineDto`: `referenceId` (ücret, ödeme ya da kredi kimliği), `kind` (`Charge|Payment|Credit|Refund`, metin), `occurredAtUtc`, `description`, `petName?`, `debit`, `credit` (biri 0), `balance` (satırdan sonraki yürüyen bakiye), `isImported` (devir ücreti ya da devir alacağı).

`ClientStatementLegacyEntriesDto`: `count`, `debitTotal`, `creditTotal`, `firstOccurredOn?`, `lastOccurredOn?` (bilgi; bakiyeye katılmaz).

```json
{ "clientId": "…", "clientName": "…", "clinicId": null, "currency": "TRY", "from": "2026-11-01", "to": "2026-12-04",
  "openingBalance": 150.00, "debitTotal": 1250.00, "creditTotal": 400.00, "closingBalance": 1000.00,
  "lines": [ { "referenceId": "…", "kind": "Charge", "occurredAtUtc": "2026-11-12T08:30:00Z", "description": "Muayene",
               "petName": "Pamuk", "debit": 1250.00, "credit": 0, "balance": 1400.00, "isImported": false } ],
  "legacyEntries": { "count": 0, "debitTotal": 0, "creditTotal": 0, "firstOccurredOn": null, "lastOccurredOn": null } }
```

## 4) `GET /api/v1/clients/{id}/statement/pdf?from&to`

Aynı ekstre, `application/pdf`, dosya adı `hesap-ekstresi-{from}-{to}.pdf` (`from` yoksa `hesap-ekstresi-{to}.pdf`). A4 dikey: düzenleyen (tek klinik kapsamında klinik adı, telefonu, adresi; yoksa işletme adı), müşteri, dönem, özet (açılış, borç, alacak, dönem sonu), satır tablosu (`Tarih | İşlem | Açıklama · Hasta | Borç | Alacak | Bakiye`, ilk satır açılış bakiyesi, başlık her sayfada), "Bakiye artı ise borç, eksi ise alacaktır." notu ve varsa eski program notu. Yazı tipi ve altbilgi rapor PDF'iyle aynı (REPORT-007; yazı tipi yoksa 500). Denetim: `Clients.StatementPdf`.

## 5) `POST /api/v1/clients/{id}/statement/send-email`

Gövde `{ "from": "yyyy-MM-dd"?, "to": "yyyy-MM-dd"? }` (boş gövde: bugüne kadar tüm hareketler). Ekstre PDF'i müşterinin kayıtlı e-postasına **ekli** gönderilir (işlemsel ileti; hatırlatma tercihine bakılmaz). E-posta outbox'a yazılır, SMTP'ye arka plan işleyicisi gönderir. Konu `{düzenleyen}: hesap ekstreniz`; gövde dönem ve dönem sonu bakiyesi (`1.250,00 TL borç` / `300,00 TL alacak`), varsa klinik telefonu.

Yanıt **200** `{ "sentAtUtc": "…", "maskedEmail": "a***@example.com" }`. Denetim `Clients.StatementEmail` (alıcı adresi yazılmaz).

| Kod | HTTP | Durum |
|---|---|---|
| `ClientStatements.ClientEmailMissing` | 400 | Müşterinin kayıtlı e-postası yok |
| `Clients.Deleted` | 409 | Silinmiş müşteriye gönderilmez |

**Altyapı eki (geriye uyumlu):** `EmailOutboxPayload.attachments` (`fileName`, `contentType`, `contentBase64`; yoksa `null`) ve `IEmailSender.SendAsync(to, subject, body, attachments)`. Outbox işleyicisi ek varsa anlık göndericinin ekli yolunu kullanır. Eski satırlar (ek alanı yok) değişmeden işlenir.

## 6) WhatsApp bakiye özeti — `GET /api/v1/clients/{id}/whatsapp-link?kind=BalanceSummary`

`PORTAL_API_CONTRACT.md` §13.2'deki uca yeni tür; `targetId` yok. Uç `Clients.Read` ister, bu tür ayrıca `Charges.Read` + `Payments.Read` ister (yoksa 403 `Clients.StatementForbidden`). Metin bugünkü ekstre bakiyesidir (açılış yok, bugüne kadar), PDF eki yoktur:

- Bakiye ≠ 0: "Merhaba, {gg.aa.yyyy} itibarıyla hesap bakiyeniz: 1.250,00 TL borç. Ayrıntılı hesap ekstresini isterseniz e-postayla gönderebiliriz. {düzenleyen}"
- Bakiye 0: "Merhaba, {gg.aa.yyyy} itibarıyla hesabınızda açık bakiye bulunmuyor. {düzenleyen}"

İşlemsel iletidir; hatırlatma tercihine bakılmaz. Telefon kuralı ve denetim aynı uçla ortaktır.

## 7) Hata kodları

| Kod | HTTP |
|---|---|
| `ClientStatements.Validation` (`from` > `to`) | 400 |
| `ClientStatements.TooManyRows` (dönemde 5.000'den fazla satır; aralığı daraltın) | 400 |
| `ClientStatements.ClientEmailMissing` | 400 |
| `Tenants.ContextMissing` | 400 |
| `Clients.StatementForbidden`, `Clinics.AccessDenied` | 403 |
| `Clients.NotFound` | 404 |

## 8) Testler

- Application: `ClientStatementLedgerTests` (yürüyen bakiye dört türle, açılış ve dönem dışı, iptal ve TRY dışı dışlama, aynı anda sıra, hasta adı ve devir işareti, PDF üretimi ve eski program notu, bakiye metni).
- Entegrasyon (LocalDB): `ClientStatementIntegrationTests` (yürüyen bakiye ve bakiye ucuyla eşitlik, ileri tarihli `from` ile açılış, `from` > `to` 400, PDF, ekli e-postanın outbox yükü, e-postasız müşteri 400, WhatsApp bakiye özeti, `Payments.Read` olmadan 403, başka kiracı 404); `OutboxProcessorIntegrationTests.ProcessBatch_Should_Pass_Attachments_To_Immediate_Sender`.

## Borç vadesi (M7, 2026-12-08)

`ClientStatementLineDto` → `dueDate` (yalnız ücret satırında, vadesizse null). PDF'te ücret açıklamasının sonuna `· Vade gg.aa.yyyy` eklenir. Bakiye kuralı değişmez. Ayrıntı: `CHARGE_DUE_DATE_API_CONTRACT.md` §3.
