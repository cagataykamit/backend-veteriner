#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Vetinity Köprü'yü kaldırır: hizmeti durdurup siler, güvenlik duvarı kurallarını ve program dosyalarını kaldırır.
.DESCRIPTION
    Kuyruk ve anahtar (%ProgramData%\Vetinity\Kopru) varsayılan olarak korunur; gönderilmemiş sonuç kaybolmasın.
    -VeriyiSil verilirse onlar da silinir (gönderilmemiş sonuçlar kaybolur). Panelden köprüyü ayrıca iptal edin.
#>
param(
    [string]$Hedef = (Join-Path $env:ProgramFiles 'Vetinity\Kopru'),
    [switch]$VeriyiSil
)

$ErrorActionPreference = 'Stop'
$hizmet = 'VetinityKopru'

$mevcut = Get-Service -Name $hizmet -ErrorAction SilentlyContinue
if ($mevcut) {
    if ($mevcut.Status -ne 'Stopped') { Stop-Service -Name $hizmet -Force }
    sc.exe delete $hizmet | Out-Null
    Write-Host 'Hizmet kaldırıldı.'
}

Get-NetFirewallRule -Group 'Vetinity Köprü' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Write-Host 'Güvenlik duvarı kuralları kaldırıldı.'

if (Test-Path $Hedef) {
    Remove-Item -Path $Hedef -Recurse -Force
    Write-Host "Program dosyaları silindi: $Hedef"
}

$veri = Join-Path $env:ProgramData 'Vetinity\Kopru'
if ($VeriyiSil -and (Test-Path $veri)) {
    Remove-Item -Path $veri -Recurse -Force
    Write-Host "Kuyruk ve anahtar silindi: $veri"
} elseif (Test-Path $veri) {
    Write-Host "Kuyruk ve anahtar korundu: $veri"
}
