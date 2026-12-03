# Klinik özellik durumu — API sözleşmesi

Backend tek doğruluk kaynağıdır. Kaynak: ürün deposu `ozellik-tanitma` önerisi, Seçenek B "yerinde köprüler" (ürün sahibi onayı 2026-12-03), B-3 "Ayarlar kartlarında durum etiketi". İlgili: `ONLINE_APPOINTMENT_API_CONTRACT.md`, `CLINIC_SITE_API_CONTRACT.md`, `VET_FINDER_API_CONTRACT.md`, `E_DOCUMENTS_API_CONTRACT.md`, `AUTOMATED_REMINDERS_API_CONTRACT.md`, `WHATSAPP_API_CONTRACT.md`, `AI_HISTORY_SUMMARY_API_CONTRACT.md` §3a, `PORTAL_API_CONTRACT.md` §12.

> **Durum:** Uygulandı (kod + test), dal `feature/ozellik-durumu`. Migration yok, yeni tablo yok, **yeni izin yok**, yeni iş kuralı yok.

---

## 1) Kapsam

Panel, Ayarlar kartlarında her özelliğin açık mı kapalı mı olduğunu gösterir. Durumlar tek çağrıda gelir; panel yedi ayrı ayar ucunu çağırmaz. Uç **yalnız okur** ve her alanı o özelliğin kendi ayar ucunun döndürdüğü değerle aynı kuraldan üretir:

| Alan | Anlam | Kaynak (kural tek yerde) |
|---|---|---|
| `onlineBooking.isEnabled` | Online randevu açık | `ClinicOnlineBookingSettings`; kayıt yoksa kapalı (ADR-042) |
| `clinicSite.state` | Web sayfası durumu (§3) | `ClinicSite` + abonelik yazma kapısı (`PublicSiteResolver` ile aynı sıra) |
| `clinicSite.slug` | Sitenin adresi (`/k/{slug}`); site kaydı yoksa `null` | `ClinicSite.Slug` (site ucundaki `slug` ile aynı) |
| `vetFinder.isListed` | Veteriner bul'da listeleniyor | `ClinicVetFinderListing`; kayıt yoksa kapalı (ADR-047 K4) |
| `eDocument.status` | e-Belge bağlantısı | `EDocumentConnection.Status`; kayıt yoksa `NotConnected` |
| `reminders` | E-posta hatırlatmaları (§4) | `TenantReminderSettings`; kayıt yoksa varsayılan |
| `whatsApp` | WhatsApp bağlantısı ve otomatik gönderim | `WhatsAppConnection.Status`, `SendingEnabled`, `CanSendReminders` |
| `ai` | Yapay zekâ açık ve kullanılabilir | `AiUsageGuard.GetAvailabilityAsync` (`/ai-settings` ile aynı) |
| `ownerPortal.isEnabled` | Hasta sahibi portalı açık | `ClinicPortalSettings.IsEnabledOrDefault`; kayıt yoksa açık (PORTAL-009) |

Paket kilidi bu uçta yoktur. Pakette olmayan özellik (ör. portal) panelde zaten "Üst pakette" ile görünür; panel o kartta durum etiketi göstermez.

## 2) Uç

`GET /api/v1/clinics/{clinicId}/feature-status`

Yetki: `Clinics.Read` (diğer klinik ayar okuma uçlarıyla aynı). Kiracı filtresi ve klinik ataması uygulanır (`ClinicDefinitionAccess`).

```json
{
  "clinicId": "…",
  "onlineBooking": { "isEnabled": true },
  "clinicSite": { "state": "Published", "slug": "ornek-veteriner" },
  "vetFinder": { "isListed": false },
  "eDocument": { "status": "NotConnected" },
  "reminders": { "appointmentRemindersEnabled": true, "vaccinationRemindersEnabled": false },
  "whatsApp": { "status": "Connected", "sendingEnabled": true, "canSendReminders": true },
  "ai": { "isEnabled": true, "isAvailable": false },
  "ownerPortal": { "isEnabled": true }
}
```

- Enum alanları metin döner (`JsonStringEnumConverter`), ayar uçlarındakiyle aynı adlar.
- `reminders`: kullanıcının `Reminders.Read` izni yoksa `null` (hatırlatma ayarı kendi ucunda bu izinle okunur; bu uç yeni veri açmaz). Diğer alanlar her zaman doludur, çünkü kaynak uçları da `Clinics.Read` ister.

## 3) `clinicSite.state`

| Değer | Koşul (bu sırayla) |
|---|---|
| `None` | Kliniğin site kaydı yok (sihirbaz hiç kaydedilmedi) |
| `Draft` | Kayıt var, hiç yayınlanmadı |
| `TemporarilyClosed` | Yayınlanmış, klinik geçici olarak kapattı |
| `ClosedBySubscription` | Yayınlanmış, abonelik yazmaya izin vermiyor (salt okunur ya da iptal); herkese açık sayfa "kapalı" gösterir |
| `Published` | Yayında ve ziyaretçiye açık |

Geçici kapalılık abonelikten önce gelir (`PublicSiteResolver.ResolveStatusAsync` ile aynı). Yayında sitede yayınlanmamış taslak değişiklik olması durumu değiştirmez.

`slug` site kaydı varken her durumda doludur; panel Ayarlar kartındaki "Siteyi aç" bağlantısını yalnız `Published` iken gösterir (adres kuralı panelde `siteRootUrl`). Eklenti 2026-12-03, geriye uyumlu (yeni alan).

## 4) `reminders`

Kiracı ayarıdır (klinik başına değil). Bir hatırlatma ancak hem kendi anahtarı hem e-posta kanalı açıksa gider (`ReminderProcessorService`); alanlar bu etkin değerdir:

- `appointmentRemindersEnabled` = `AppointmentRemindersEnabled && EmailChannelEnabled`
- `vaccinationRemindersEnabled` = `VaccinationRemindersEnabled && EmailChannelEnabled`

Kural domain'de tek yerdedir (`TenantReminderSettings.SendsAppointmentReminders` / `SendsVaccinationReminders`). Kliniğin otomatik hatırlatıcı kuralları (TIER-003, "uzun süredir gelmeyen" vb.) bu alana girmez.

Aynı etkin değerler `GET/PUT /reminders/settings` yanıtında da döner (eklenen alanlar, mevcut alanlar değişmedi): `sendsAppointmentReminders`, `sendsVaccinationReminders`. Aşı kaydından sonraki "sahibine haber gitmeyecek" uyarısı bunu okur; hekim ve sekreter `Clinics.Read` taşımadığı için bu ucu değil `Reminders.Read` ile hatırlatma ayarını okur.

## 5) Hatalar

| Kod | HTTP | Durum |
|---|---|---|
| `Clinics.NotFound` | 404 | Klinik bu kiracıda yok |
| `Clinics.AccessDenied` | 403 | Atanmış klinik kapsamındaki kullanıcı bu kliniğe atanmamış |
| `Tenants.ContextMissing` | 400 | Kiracı yok |
| `Auth.Unauthorized.UserContextMissing` | 401 | Kullanıcı yok |

## 6) Maliyet

Klinik başına sabit sayıda tekil okuma: yedi ayar satırı, bir abonelik değerlendirmesi (yalnız site yayındaysa) ve yapay zekâ kredi özeti (`AiUsageGuard`, `/ai-settings` ile aynı). Dış servis çağrısı yoktur (WhatsApp ve e-Belge sağlayıcısına gidilmez; son bilinen durum okunur). Önbellek yoktur; panel Ayarlar sayfası açılınca bir kez çağırır.

## 7) Testler

- Domain: `TenantReminderSettingsTests` (etkin hatırlatma: e-posta kanalı kapalıyken anahtar açık olsa da gitmez).
- Entegrasyon: `RemindersEndpointTests` (ayar yanıtındaki etkin değerler), `ClinicFeatureStatusIntegrationTests` (yeni klinikte varsayılanlar; ayarlar açılınca alanlar değişir; site durum sırası: yok, taslak, yayında, geçici kapalı; `Reminders.Read` yoksa `reminders` null; başka kiracının kliniği 404).
