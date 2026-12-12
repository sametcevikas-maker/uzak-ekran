<#
.SYNOPSIS
  meshd.exe ve meshctl.exe'yi derler, wintun.dll'i indirir; üçünü tek klasöre koyar.

.DESCRIPTION
  - meshd.exe: apps/meshd'den GOOS=windows GOARCH=amd64 ile derlenir (Go gerekir;
    -GoExe ile go.exe'nin yolu verilebilir).
  - wintun.dll: https://www.wintun.net/builds/wintun-0.14.1.zip içinden amd64 sürümü.
    Zip'in SHA-256'sı sabitlenmiştir; ayrıca dll'in Authenticode imzası geçerli ve
    imzalayan "WireGuard LLC" olmalı. Biri tutmazsa betik durur.

  Ajan paketi (apps/agent-windows/paketle.ps1) bu betikle üç dosyayı ajanın içine
  gömer. Elle denemek için dosyalar UzakEkran.Agent.exe'nin yanına da konabilir: ajan
  önce yanındaki meshd.exe'yi kullanır.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File apps\meshd\scripts\windows-hazirla.ps1 -Cikti C:\UzakEkran
#>
param(
    [Parameter(Mandatory = $true)][string]$Cikti,
    [string]$GoExe = "go",
    [string]$Surum = "dev",
    # wintun-0.14.1.zip'in SHA-256'sı (12 Ara 2026'da CI'da ve diğer PC'de doğrulandı).
    [string]$WintunSha256 = "07C256185D6EE3652E09FA55C0B673E2624B565E02C4B9091C79CA7D2F24EF51"
)
$ErrorActionPreference = "Stop"
$meshdDir = Split-Path -Parent $PSScriptRoot
New-Item -ItemType Directory -Force -Path $Cikti | Out-Null
$Cikti = (Resolve-Path $Cikti).Path

Write-Host "== meshd.exe ve meshctl.exe derleniyor"
$env:GOOS = "windows"; $env:GOARCH = "amd64"; $env:CGO_ENABLED = "0"
Push-Location $meshdDir
try {
    foreach ($cmd in @("meshd", "meshctl")) {
        & $GoExe build -trimpath -ldflags "-s -w -X main.version=$Surum" -o (Join-Path $Cikti "$cmd.exe") "./cmd/$cmd"
        if ($LASTEXITCODE -ne 0) { throw "go build $cmd başarısız ($LASTEXITCODE)" }
    }
} finally {
    Pop-Location
    Remove-Item Env:GOOS, Env:GOARCH, Env:CGO_ENABLED -ErrorAction SilentlyContinue
}

Write-Host "== wintun.dll indiriliyor"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("wintun-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $zip = Join-Path $tmp "wintun.zip"
    Invoke-WebRequest -UseBasicParsing -Uri "https://www.wintun.net/builds/wintun-0.14.1.zip" -OutFile $zip
    $hash = (Get-FileHash -Algorithm SHA256 $zip).Hash
    if ($hash -ne $WintunSha256) {
        throw "wintun zip SHA-256 beklenen değil: $hash (beklenen $WintunSha256)"
    }
    Write-Host "   zip SHA-256 doğru: $hash"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $tmp)
    $dll = Join-Path $tmp "wintun\bin\amd64\wintun.dll"
    $sig = Get-AuthenticodeSignature $dll
    $imzalayan = if ($sig.SignerCertificate) { $sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) } else { "" }
    if ($sig.Status -ne "Valid" -or $imzalayan -cne "WireGuard LLC") {
        throw "wintun.dll imzası doğrulanamadı: $($sig.Status) $($sig.SignerCertificate.Subject)"
    }
    Copy-Item $dll (Join-Path $Cikti "wintun.dll") -Force
    Write-Host "   imza geçerli: $($sig.SignerCertificate.Subject)"
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}

Write-Host "TAMAM: $Cikti içinde meshd.exe, meshctl.exe ve wintun.dll hazır"
