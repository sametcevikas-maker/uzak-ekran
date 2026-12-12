<#
.SYNOPSIS
  meshd.exe'yi derler ve wintun.dll'i indirir; ikisini ajan klasörüne konacak şekilde
  tek klasöre koyar.

.DESCRIPTION
  - meshd.exe: apps/meshd'den GOOS=windows GOARCH=amd64 ile derlenir (Go gerekir;
    -GoExe ile go.exe'nin yolu verilebilir).
  - wintun.dll: https://www.wintun.net/builds/wintun-0.14.1.zip içinden amd64 sürümü.
    Dosyanın Authenticode imzası geçerli ve imzalayan "WireGuard LLC" olmalı; değilse
    betik durur.

  Ajanın meshd'yi başlatması için iki dosya UzakEkran.Agent.exe ile aynı klasörde olmalı
  ve appsettings.json'da Agent:Mesh:Enabled = true olmalı.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File apps\meshd\scripts\windows-hazirla.ps1 -Cikti C:\UzakEkran
#>
param(
    [Parameter(Mandatory = $true)][string]$Cikti,
    [string]$GoExe = "go",
    [string]$Surum = "dev"
)
$ErrorActionPreference = "Stop"
$meshdDir = Split-Path -Parent $PSScriptRoot
New-Item -ItemType Directory -Force -Path $Cikti | Out-Null
$Cikti = (Resolve-Path $Cikti).Path

Write-Host "== meshd.exe derleniyor"
$env:GOOS = "windows"; $env:GOARCH = "amd64"; $env:CGO_ENABLED = "0"
Push-Location $meshdDir
try {
    & $GoExe build -trimpath -ldflags "-s -w -X main.version=$Surum" -o (Join-Path $Cikti "meshd.exe") ./cmd/meshd
    if ($LASTEXITCODE -ne 0) { throw "go build başarısız ($LASTEXITCODE)" }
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
    Write-Host ("   zip SHA-256: " + (Get-FileHash -Algorithm SHA256 $zip).Hash)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $tmp)
    $dll = Join-Path $tmp "wintun\bin\amd64\wintun.dll"
    $sig = Get-AuthenticodeSignature $dll
    if ($sig.Status -ne "Valid" -or $sig.SignerCertificate.Subject -cnotmatch "WireGuard LLC") {
        throw "wintun.dll imzası doğrulanamadı: $($sig.Status) $($sig.SignerCertificate.Subject)"
    }
    Copy-Item $dll (Join-Path $Cikti "wintun.dll") -Force
    Write-Host "   imza geçerli: $($sig.SignerCertificate.Subject)"
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}

Write-Host "TAMAM: $Cikti\meshd.exe ve $Cikti\wintun.dll hazır"
