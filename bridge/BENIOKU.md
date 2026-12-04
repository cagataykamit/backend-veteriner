# Vetinity Köprü

Klinikteki cihazlardan (DICOM röntgen, HL7 hemogram, ham TCP/HTTP biyokimya) gelen sonuçları yerel ağda alan ve Vetinity sunucusuna **yalnız giden HTTPS** ile ileten Windows hizmeti. Karar: ürün deposu `decisions/ADR-059-cihaz-entegrasyonu-klinik-koprusu.md`. Sunucu sözleşmesi: `../docs/DEVICE_INTEGRATION_API_CONTRACT.md`.

Backend çözümünden (`Veteriner.sln`) ayrıdır; kendi çözümü `VetinityBridge.sln`.

## Yapı

| Klasör | İçerik |
|---|---|
| `src/Vetinity.Bridge` | Hizmet (`VetinityKopru.exe`): DICOM C-STORE/C-ECHO alıcısı (fo-dicom), HL7 MLLP dinleyici/istemci (kendi ayrıştırıcı), ham TCP ve HTTP POST alıcıları, dosya kuyruğu, yükleyici, durum bildirimi, DPAPI anahtar deposu. |
| `src/Vetinity.Bridge.Simulator` | Gerçek cihaz yokken sentetik veri gönderen konsol (`hl7`, `hl7-cihaz`, `dicom`, `ham`, `http`). |
| `tests/Vetinity.Bridge.Tests` | HL7/MLLP, kuyruk, yükleme sınıflaması, gerçek yerel soketlerle dinleyiciler. |
| `kurulum` | `kur.ps1`, `kaldir.ps1`, `KURULUM.txt` (klinik), `paketle.ps1` (geliştirici). |

## Davranış özeti

- **Kuyruk** `%ProgramData%\Vetinity\Kopru\kuyruk`: her kayıt `.bin` + `.json`; gönderilen `gonderildi\yyyyMMdd` (7 gün), sunucunun reddettiği `hatali` (gerekçe `.hata.txt`).
- **Gönderim** sıralı. Ağ/5xx → aynı kayıt 5 sn'den 15 dk'ya katlanarak yeniden; 400/413 → `hatali`; 401/403/409 → bekle (anahtar, paket, abonelik), kuyruk korunur.
- **Durum bildirimi** dakikada bir: sürüm, bilgisayar adı, kuyruk uzunluğu, son hata, dinleyiciler. Panel "çevrimiçi"yi buradan görür.
- **DICOM** yalnız sıkıştırılmamış sözdizimlerini kabul eder; hedef AE Title `VETINITY` (ayarla değişir, boşsa her ad kabul).
- **HL7** her mesaja ACK döner (kuyruğa yazılamazsa AE). Adaylar: PID-3, PID-2, PID-4, OBR-3, OBR-2, SPM-2. Gömülü veri (ED/RP, histogram) satıra alınmaz.
- **Ham TCP / HTTP POST** ayrıştırılmaz (MNCHIP biçimi bilinmiyor); sunucuda ham saklanır.
- **Anahtar** yalnız `anahtar.dat` içinde DPAPI (LocalMachine) ile; ayar dosyalarına, günlüğe, komut satırına yazılmaz.

## Ayarlar

`appsettings.json` (kurulum klasörü) varsayılanları; kliniğe özel değişiklik `%ProgramData%\Vetinity\Kopru\ayarlar.json` (yeniden kurulumda korunur). Ortam değişkeni de olur: `Bridge__Hl7__Mode=Connect`.

| Anahtar | Varsayılan |
|---|---|
| `Bridge:ServerUrl` | `https://api.vetinity.com` (kurulumda `-Sunucu` ile) |
| `Bridge:Dicom` | açık, port 104, AE `VETINITY` |
| `Bridge:Hl7` | açık, `Listen` port 2575; `Connect` kipinde `DeviceHost` + `DevicePort` |
| `Bridge:RawTcp` | açık, port 5100 |
| `Bridge:HttpPost` | kapalı, port 5101 |

## Geliştirici komutları

```powershell
dotnet build bridge\VetinityBridge.sln
```

```powershell
dotnet test bridge\tests\Vetinity.Bridge.Tests
```

```powershell
powershell -ExecutionPolicy Bypass -File bridge\kurulum\paketle.ps1
```

Simülatör (köprü konsolda çalışırken): `dotnet run --project bridge\src\Vetinity.Bridge.Simulator -- hl7 --port 2575 --kod 100008`.

## Lisanslar

| Paket | Lisans |
|---|---|
| fo-dicom 5.2.6 | MS-PL |
| CommunityToolkit.HighPerformance (fo-dicom bağımlılığı) | MIT |
| Microsoft.Extensions.* (Hosting, WindowsServices, Http), System.Security.Cryptography.ProtectedData | MIT |
| xunit.v3, AwesomeAssertions (yalnız test) | Apache-2.0 |

nHapi kullanılmadı (ADR-059 K12). MS-PL ve MIT metinleri `kurulum/LISANSLAR.txt` içindedir ve pakete eklenir.

## Sonraya kalanlar (ADR-059 K13)

MWL, MNCHIP ayrıştırıcısı, histogramlar, ASTM/seri port, otomatik güncelleme, kod imzalama.
