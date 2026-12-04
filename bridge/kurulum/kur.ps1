#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Vetinity Köprü kurulumu (ADR-059 K11). Yönetici PowerShell'de, zip'in açıldığı klasörde çalıştırılır.
.DESCRIPTION
    Uygulamayı Program Files altına kopyalar, panelden alınan köprü anahtarını sorar (ekrana ve komut satırına yazılmaz,
    bilgisayarda DPAPI ile şifreli saklanır), Windows hizmetini kurar, güvenlik duvarında yalnız yerel alt ağa port açar ve
    hizmeti başlatır. Yeniden çalıştırmak güvenlidir (güncelleme ve yeniden eşleştirme).
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\kur.ps1
#>
param(
    [string]$Sunucu = 'https://api.vetinity.com',
    [string]$Hedef = (Join-Path $env:ProgramFiles 'Vetinity\Kopru')
)

$ErrorActionPreference = 'Stop'
$hizmet = 'VetinityKopru'
$kural = 'Vetinity Köprü'
$kaynak = Join-Path $PSScriptRoot 'uygulama'
$exe = Join-Path $Hedef 'VetinityKopru.exe'

if (-not (Test-Path (Join-Path $kaynak 'VetinityKopru.exe'))) {
    throw "Uygulama dosyaları bulunamadı: $kaynak. Zip'in tamamını açıp bu betiği o klasörden çalıştırın."
}

Write-Host '1/5 Uygulama kopyalanıyor...'
# Panelden indirilen zip'in dosyaları Windows'ta "internetten indirildi" işaretli gelir; kalırsa uyarı çıkabilir.
Get-ChildItem -Path $PSScriptRoot -Recurse -File | Unblock-File
$mevcut = Get-Service -Name $hizmet -ErrorAction SilentlyContinue
if ($mevcut -and $mevcut.Status -ne 'Stopped') {
    Stop-Service -Name $hizmet -Force
}
New-Item -ItemType Directory -Force -Path $Hedef | Out-Null
Copy-Item -Path (Join-Path $kaynak '*') -Destination $Hedef -Recurse -Force
Get-ChildItem -Path $Hedef -Recurse -File | Unblock-File

Write-Host '2/5 Köprü eşleştiriliyor...'
$guvenli = Read-Host 'Panelde (Ayarlar > Cihazlar ve köprü) gösterilen köprü anahtarını yapıştırın' -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($guvenli)
try {
    $anahtar = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}
$anahtar | & $exe eslestir --sunucu $Sunucu
$sonuc = $LASTEXITCODE
Remove-Variable anahtar
if ($sonuc -ne 0) {
    throw 'Eşleştirme başarısız. Anahtarı panelden yeniden kopyalayıp betiği tekrar çalıştırın.'
}

Write-Host '3/5 Windows hizmeti kuruluyor...'
if (-not $mevcut) {
    New-Service -Name $hizmet -BinaryPathName "`"$exe`"" -DisplayName 'Vetinity Köprü' `
        -Description 'Klinik cihazlarından (röntgen, hemogram, biyokimya) gelen sonuçları Vetinity''ye iletir.' `
        -StartupType Automatic | Out-Null
}
# Çökerse 1 dakika sonra yeniden başlat.
sc.exe failure $hizmet reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null

Write-Host '4/5 Güvenlik duvarı kuralları (yalnız yerel ağ)...'
$ayar = (Get-Content (Join-Path $Hedef 'appsettings.json') -Raw -Encoding UTF8 | ConvertFrom-Json).Bridge
$ozelDosya = Join-Path $env:ProgramData 'Vetinity\Kopru\ayarlar.json'
$ozel = if (Test-Path $ozelDosya) { (Get-Content $ozelDosya -Raw -Encoding UTF8 | ConvertFrom-Json).Bridge } else { $null }

function Get-Dinleyici([string]$bolum) {
    $temel = $ayar.$bolum
    $deger = $null
    if ($ozel) { $deger = $ozel.$bolum }
    $etkin = if ($deger -and $null -ne $deger.Enabled) { $deger.Enabled } else { $temel.Enabled }
    $port = if ($deger -and $deger.Port) { $deger.Port } else { $temel.Port }
    $kip = if ($deger -and $deger.Mode) { $deger.Mode } else { $temel.Mode }
    [pscustomobject]@{ Etkin = [bool]$etkin; Port = [int]$port; Kip = $kip }
}

Get-NetFirewallRule -Group $kural -ErrorAction SilentlyContinue | Remove-NetFirewallRule
$portlar = @(
    @{ Ad = 'DICOM'; Bolum = 'Dicom' },
    @{ Ad = 'HL7'; Bolum = 'Hl7' },
    @{ Ad = 'Ham TCP'; Bolum = 'RawTcp' },
    @{ Ad = 'HTTP'; Bolum = 'HttpPost' }
)
foreach ($p in $portlar) {
    $d = Get-Dinleyici $p.Bolum
    if (-not $d.Etkin -or $d.Kip -eq 'Connect') { continue }
    New-NetFirewallRule -DisplayName "$kural $($p.Ad) ($($d.Port))" -Group $kural -Direction Inbound -Protocol TCP `
        -LocalPort $d.Port -RemoteAddress LocalSubnet -Program $exe -Action Allow -Profile Any | Out-Null
    Write-Host "   $($p.Ad): TCP $($d.Port) yalnız yerel ağdan açık"
}

Write-Host '5/5 Hizmet başlatılıyor...'
Start-Service -Name $hizmet
Start-Sleep -Seconds 3
& $exe durum
Write-Host ''
Write-Host 'Kurulum tamam. Bir dakika içinde panelde köprü "Çevrimiçi" görünmelidir.'
