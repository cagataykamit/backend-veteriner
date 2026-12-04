<#
.SYNOPSIS
    Geliştirici: kliniğe verilecek imzasız zip paketini üretir (ADR-059 K11).
.DESCRIPTION
    Kendi .NET çalışma zamanını içeren tek dosya (win-x64) yayımlar; kurulum betikleri ve kurulum notuyla zipler.
    Çıktı: bridge\out\VetinityKopru-<sürüm>.zip. İmza yok: kur.ps1 indirme işaretini kaldırır; uyarı çıkarsa "Yine de çalıştır" ile geçilir.
#>
param([string]$Yapilandirma = 'Release')

$ErrorActionPreference = 'Stop'
$kok = Split-Path $PSScriptRoot -Parent
$proje = Join-Path $kok 'src\Vetinity.Bridge\Vetinity.Bridge.csproj'
$cikti = Join-Path $kok 'out'
$paket = Join-Path $cikti 'paket'

if (Test-Path $paket) { Remove-Item $paket -Recurse -Force }
New-Item -ItemType Directory -Force -Path $paket | Out-Null

dotnet publish $proje -c $Yapilandirma -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o (Join-Path $paket 'uygulama')
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish başarısız.' }

Copy-Item (Join-Path $PSScriptRoot 'kur.ps1') $paket
Copy-Item (Join-Path $PSScriptRoot 'kaldir.ps1') $paket
Copy-Item (Join-Path $PSScriptRoot 'KURULUM.txt') $paket
Copy-Item (Join-Path $PSScriptRoot 'LISANSLAR.txt') $paket

[xml]$csproj = Get-Content $proje
$surum = $csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$zip = Join-Path $cikti "VetinityKopru-$surum.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $paket '*') -DestinationPath $zip
Write-Host "Paket hazır: $zip"
