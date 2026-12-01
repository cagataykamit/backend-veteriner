# WhatsApp hatırlatma listesi API sözleşmesi

Backend tek doğruluk kaynağıdır. Kapsam: personelin kendi WhatsApp'ından tek tıkla gönderdiği randevu ve aşı hatırlatmaları
(pilot klinik isteği, 2026-12-01). Sistem mesaj göndermez, teslim durumu bilmez; hazır metinli `wa.me` bağlantısını üretir ve
"gönderildi" kaydını (kim, ne zaman) tutar. Metin ve uygunluk kuralı tek yerdedir: `GetClientWhatsAppLinkQuery`
(`GET /api/v1/clients/{clientId}/whatsapp-link`, PORTAL-010). Hata zarfı standart `ProblemDetails` + `extensions.code`.

Otomatik gönderim (Meta Cloud API, ADR-057, `WHATSAPP_API_CONTRACT.md`) satır durumu olarak görünür (`autoSent`); otomatik gönderilen
hatırlatma elle ikinci kez gönderilmez.

## 1) Yetki

İki uç da `Clients.Read` ister (bağlantı ucuyla aynı). Liste bölümleri ayrıca okuma iznine bağlıdır: randevu bölümü
`Appointments.Read`, aşı bölümü `Vaccinations.Read`; izin yoksa bölüm `null` döner. Varsayılan rollerde Sekreter (Resepsiyon)
üçüne de sahiptir. Seed gerekmez.

## 2) `GET /api/v1/reminders/whatsapp`

Sorgu (hepsi isteğe bağlı):

| Ad | Tür | Varsayılan | Not |
|---|---|---|---|
| `clinicId` | Guid | aktif klinik | Aktif klinikle çelişirse `400`. İkisi de yoksa `400 Reminders.ClinicScopeRequired`. Atanmamış klinik `403 Clinics.AccessDenied`. |
| `appointmentDate` | `yyyy-MM-dd` | yarın (İstanbul) | Bu gündeki `Scheduled` randevular, saate göre. |
| `vaccinationsFrom` | `yyyy-MM-dd` | bugün | Aşı aralığının ilk günü. |
| `vaccinationDays` | int 1–31 | 7 | Aralık uzunluğu (ilk gün dahil). |
| `overdueScope` | `Recent` \| `All` | yok | Verilirse gecikmiş aşılar da gelir: `Recent` son 1 ay, `All` tamamı (ADR-028 eki: 1 ay sınırı yalnız uyarıdadır; veri gizlenmez). |

Aşı satırları "açık vade" kuralıyla gelir (`VaccinationDueRule`): planlı aşı ya da karşılanmamış sonraki doz. Vefat etmiş /
bakım dışı hastanın satırı gelmez.

Yanıt `200`:

```json
{
  "appointmentDate": "2026-12-02",
  "vaccinationsFrom": "2026-12-01",
  "vaccinationsTo": "2026-12-07",
  "appointments": [ /* WhatsAppReminderItem */ ],
  "vaccinations": [ /* WhatsAppReminderItem */ ],
  "truncated": false
}
```

`WhatsAppReminderItem`:

| Alan | Tür | Not |
|---|---|---|
| `targetType` | `"Appointment"` \| `"Vaccination"` | |
| `targetId` | Guid | Randevu ya da aşı kaydı. |
| `atUtc` | DateTime (UTC) | Randevuda başlangıç, aşıda vade. |
| `isOverdue` | bool | Yalnız aşıda ve `overdueScope` verildiğinde anlamlı. |
| `clientId`, `clientName`, `petId`, `petName` | | |
| `title` | string? | Aşı adı; randevuda `null`. |
| `appointmentType` | string? | Randevu türü (enum adı); aşıda `null`. |
| `blocked` | `"PhoneMissing"` \| `"RemindersOptedOut"` \| `"AutoSent"` \| `null` | Doluysa satır gönderilemez; düğme pasif, neden yazılır. `AutoSent`: otomatik ileti sırada, gönderiliyor ya da Meta kabul etti / teslim / okundu. |
| `lastSent` | `{ sentAtUtc, sentByName }` \| `null` | Son elle WhatsApp gönderimi. |
| `autoSent` | `{ atUtc, status, errorMessage }` \| `null` | Otomatik (Meta) hatırlatma: `atUtc` Meta'nın kabul ettiği an (yoksa iletinin yazıldığı an); `status` `Pending`, `Sending`, `Accepted`, `Sent`, `Delivered`, `Read`, `Failed`; `errorMessage` yalnız `Failed`'da (Türkçe). Atlanan ileti ve hedefin eski zamanına (yeniden zamanlanan randevu) yazılmış ileti gösterilmez. Başarısız ileti elle gönderimi engellemez. |

Bölüm başına en çok 500 satır; fazlası varsa `truncated: true`.

## 3) `POST /api/v1/reminders/whatsapp/sends`

Gövde: `{ "clientId": Guid, "targetType": "Appointment" | "Vaccination", "targetId": Guid }`.

Yanıt `200`: `{ "url": "https://wa.me/90…?text=…", "text": "…", "phoneE164": "+90…", "sent": { "sentAtUtc", "sentByName" } }`.
İstemci `url`'yi yeni sekmede açar; personel mesajı WhatsApp'tan gönderir. Bağlantı üretildiğinde gönderim kaydedilir
(gönderilip gönderilmediğini sistem bilemez; satırda "gönderildi" bu andır). Aynı hedefe yeniden gönderim engellenmez, yeni
kayıt yazılır; liste son kaydı gösterir.

Hatalar (bağlantı ucuyla aynı kodlar):

- `409 Clients.WhatsAppPhoneInvalid` — geçerli Türkiye cep telefonu yok.
- `409 Clients.RemindersOptedOut` — müşteri hatırlatma istemiyor.
- `409 Reminders.WhatsAppAutoSent` — bu hatırlatma (hedefin şimdiki zamanı için) otomatik gönderildi ya da sırada; kayıt yazılmaz.
- `404 Clients.NotFound`, `404 Clients.WhatsAppTargetNotFound` — müşteri yok ya da hedef müşteriye ait planlı randevu / açık
  vadeli aşı değil.
- `403 Clinics.AccessDenied` — hedef kayıt kullanıcının atanmadığı klinikte.

Denetim kaydı: `Reminders.WhatsAppSent` (hedef: müşteri, tür, kayıt) ve iç bağlantı üretimi için `Clients.WhatsAppLink`.

Metin (asgari veri, teşhis yok): randevuda `Merhaba, {hayvan} için {gg.aa.yyyy ss:dd} randevunuzu hatırlatırız. {klinik}`;
aşıda `… {aşı} aşısının zamanı yaklaşıyor ({gg.aa.yyyy}). {klinik}`, vadesi geçmişse `zamanı geldi`.

## 4) Veri

Tablo `WhatsAppReminderSends` (kiracıya ait, klinik FK Restrict): `ClinicId`, `ClientId`, `TargetType` (int; `Appointment=0`,
`Vaccination=1`), `TargetId`, `SentByUserId?`, `SentByName` (gönderim anındaki görünen ad, en çok 200), `SentAtUtc`. Migration
`AddWhatsAppReminderSends`.
