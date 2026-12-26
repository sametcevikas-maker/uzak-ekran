<#
.SYNOPSIS
  Windows ajanını tek dosya (UzakEkran.Agent.exe) olarak paketler; mesh VPN için
  meshd.exe, meshctl.exe ve wintun.dll ajanın içine gömülür.

.DESCRIPTION
  1. apps\meshd\scripts\windows-hazirla.ps1: meshd.exe ve meshctl.exe derlenir (Go
     gerekir), wintun.dll indirilir; zip'in SHA-256'sı ve dll'in imzası doğrulanır.
     Üçü src\UzakEkran.Agent.Mesh\bundle\ klasörüne konur (git yok sayar).
  2. dotnet publish: tek dosya, self-contained, win-x64. Mesh projesi bundle\'daki
     dosyaları gömülü kaynak olarak alır; ajan ilk açılışta onları
     %ProgramFiles%\UzakEkran\mesh\ altına çıkarır.
  3. Çıktı (varsayılan apps\agent-windows\dist): <Cikti>\UzakEkran-Agent-<sürüm>-win-x64.zip (UzakEkran.Agent.exe,
     appsettings.json, meshctl.exe, kurulum betiği kur.cmd + kur.ps1, güncelleyici guncelle.ps1) ve yanında .sha256 dosyası.

  -MeshsizPaket ile meshd gömülmez (Go gerekmez); o pakette mesh kapalı kalır.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File apps\agent-windows\paketle.ps1 -Surum 1.0.0
#>
param(
    [string]$Cikti = "",
    [string]$Surum = "dev",
    [string]$GoExe = "go",
    [switch]$MeshsizPaket
)
$ErrorActionPreference = "Stop"
$agentDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Cikti) { $Cikti = Join-Path $agentDir "dist" }
$repo = (Resolve-Path (Join-Path $agentDir "..\..")).Path
$bundle = Join-Path $agentDir "src\UzakEkran.Agent.Mesh\bundle"
$publish = Join-Path $agentDir "obj-paket\publish"

Remove-Item -Recurse -Force $bundle, (Join-Path $agentDir "obj-paket") -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $Cikti | Out-Null
$Cikti = (Resolve-Path $Cikti).Path

if (-not $MeshsizPaket) {
    & (Join-Path $repo "apps\meshd\scripts\windows-hazirla.ps1") -Cikti $bundle -GoExe $GoExe -Surum $Surum
    foreach ($f in @("meshd.exe", "meshctl.exe", "wintun.dll")) {
        if (-not (Test-Path (Join-Path $bundle $f))) { throw "$f hazırlanmadı" }
    }
}

Write-Host "== dotnet publish (tek dosya, win-x64)"
$props = @("-p:DebugType=None", "-p:GenerateDocumentationFile=false")
if ($Surum -match '^\d+\.\d+\.\d+') { $props += "-p:Version=$($Matches[0])" }
# Mesh projesi yeniden derlensin: gömülü kaynaklar bundle\ klasörünün şimdiki haliyle gelsin.
$meshProj = Join-Path $agentDir "src\UzakEkran.Agent.Mesh"
Remove-Item -Recurse -Force (Join-Path $meshProj "obj\Release"), (Join-Path $meshProj "bin\Release") -ErrorAction SilentlyContinue
& dotnet publish (Join-Path $agentDir "src\UzakEkran.Agent\UzakEkran.Agent.csproj") -c Release -o $publish @props
if ($LASTEXITCODE -ne 0) { throw "dotnet publish başarısız ($LASTEXITCODE)" }

$exe = Join-Path $publish "UzakEkran.Agent.exe"
if (-not (Test-Path $exe)) { throw "UzakEkran.Agent.exe üretilmedi" }
if (-not $MeshsizPaket) {
    # Gömülü dosyalar exe'nin içinde olmalı: exe en az onların toplamı kadar büyük.
    $gomulu = (Get-ChildItem $bundle | Measure-Object -Property Length -Sum).Sum
    $boyut = (Get-Item $exe).Length
    if ($boyut -lt $gomulu) { throw "UzakEkran.Agent.exe ($boyut bayt) meshd paketini içermiyor ($gomulu bayt)" }
    Copy-Item (Join-Path $bundle "meshctl.exe") $publish
}

# Paketteki appsettings.json kaynaktaki geliştirme yer tutucularını taşımasın
# ("test-node-001", "test-private-key"): onlarla ajan ilk kurulum sihirbazını atlayıp
# geçersiz anahtarla açılırdı. Boş alanları sihirbaz ya da kur.ps1 doldurur.
$paketAyar = Join-Path $publish "appsettings.json"
$ayarMetni = [IO.File]::ReadAllText($paketAyar)
$ayarMetni = $ayarMetni -replace '"(NodeId|PrivateKey|PublicKey)":\s*"test-[^"]*"', '"$1": ""'
$ayarMetni = $ayarMetni -replace '"ControlPlaneUrl":\s*"http://localhost:8080"', '"ControlPlaneUrl": ""'
if ($ayarMetni -match '"test-') { throw "paket appsettings.json'da yer tutucu kaldı" }
[IO.File]::WriteAllText($paketAyar, $ayarMetni, (New-Object Text.UTF8Encoding $false))

# Kurulum betiği: kur.cmd (çift tık) ajanı %ProgramFiles%\UzakEkran'a kurar ve oturum
# açılışında başlatır; ayrıntı kur.ps1'de.
Copy-Item (Join-Path $agentDir "kur.ps1"), (Join-Path $agentDir "kur.cmd"), (Join-Path $agentDir "guncelle.ps1") $publish

$zipName = "UzakEkran-Agent-$Surum-win-x64.zip"
$zip = Join-Path $Cikti $zipName
Remove-Item $zip -ErrorAction SilentlyContinue
$files = Get-ChildItem $publish -File | Where-Object { $_.Extension -notin @(".pdb", ".xml") }
Compress-Archive -Path $files.FullName -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  $zipName" -Encoding ascii

Write-Host "Paket içeriği:"
$files | ForEach-Object { Write-Host ("   {0,-28} {1,12:N0} bayt" -f $_.Name, $_.Length) }
Write-Host "TAMAM: $zip"
Write-Host "SHA-256: $hash"
