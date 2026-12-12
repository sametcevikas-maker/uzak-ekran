# Mesh saha testi: paketli ajani $Root\ajan klasorune acar ve test ayarlarini yazar.
# Yonetici gerekmez, hicbir sey baslatmaz. Ajani ajan-calistir.ps1 (yonetici) baslatir.
#   -Zip           CI'nin "uzakekran-agent-win-x64" paketi (icindeki UzakEkran-Agent-*.zip ya da onun acilmis hali)
#   -NodeId        bu PC'nin test dugum adi (mesh-saha-ev, mesh-saha-dis ...)
#   -EnrollmentKey test control plane'inin kayit anahtari (sunucu-basla.ps1'in gizli.json'u)
#   -ControlPlane  test control plane adresi (orn. http://<sunucu>:18080)
param(
    [Parameter(Mandatory = $true)][string]$Root,
    [Parameter(Mandatory = $true)][string]$Zip,
    [Parameter(Mandatory = $true)][string]$NodeId,
    [Parameter(Mandatory = $true)][string]$EnrollmentKey,
    [Parameter(Mandatory = $true)][string]$ControlPlane,
    [string]$PrivateKey = '',
    [string]$PublicKey = ''
)
$ErrorActionPreference = 'Stop'
$agentDir = Join-Path $Root 'ajan'
$out = Join-Path $Root 'sonuc'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$summary = Join-Path $out "ajan-kur-$env:COMPUTERNAME.txt"
"Ajan kur $(Get-Date -Format s) $env:COMPUTERNAME" | Set-Content -Encoding UTF8 $summary
function Note([string]$text) { $line = $text; Add-Content -Path $summary -Value $line -Encoding UTF8; $line }

$running = Get-Process -Name UzakEkran.Agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($agentDir) }
if ($running) { Note 'HATA: test ajani calisiyor; once durdurun (dur.txt)'; exit 2 }

# CI artifact'i bir zip icinde zip olabilir: icteki UzakEkran-Agent-*.zip'i bul
$tmp = Join-Path $Root 'paket-acik'
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
Expand-Archive -Path $Zip -DestinationPath $tmp -Force
$inner = Get-ChildItem $tmp -Recurse -Filter 'UzakEkran-Agent-*.zip' | Select-Object -First 1
if ($inner) {
    Note ("ic paket: " + $inner.Name)
    $sha = Get-ChildItem $tmp -Recurse -Filter ($inner.Name + '.sha256') | Select-Object -First 1
    if ($sha) {
        $want = ((Get-Content $sha.FullName -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        $got = (Get-FileHash -Algorithm SHA256 $inner.FullName).Hash.ToLowerInvariant()
        Note ("SHA-256 " + $(if ($want -eq $got) { 'dogru' } else { "UYUSMUYOR beklenen $want bulunan $got" }))
        if ($want -ne $got) { exit 3 }
    }
    Remove-Item -Recurse -Force $agentDir -ErrorAction SilentlyContinue
    Expand-Archive -Path $inner.FullName -DestinationPath $agentDir -Force
} else {
    Remove-Item -Recurse -Force $agentDir -ErrorAction SilentlyContinue
    Move-Item $tmp $agentDir
}
Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
foreach ($f in 'UzakEkran.Agent.exe', 'appsettings.json', 'meshctl.exe') {
    if (-not (Test-Path (Join-Path $agentDir $f))) { Note "HATA: pakette $f yok"; exit 4 }
}
Note ("UzakEkran.Agent.exe " + (Get-Item (Join-Path $agentDir 'UzakEkran.Agent.exe')).Length + " bayt, surum " + (Get-Item (Join-Path $agentDir 'UzakEkran.Agent.exe')).VersionInfo.ProductVersion)

# Dugum anahtari (ECDSA P-256): ajan ECPrivateKey (SEC1) ya da PKCS#8 base64 bekliyor.
# Bir kere uretilir, sonra $Root\dugum-anahtar.json'dan okunur.
$keyFile = Join-Path $Root 'dugum-anahtar.json'
if (-not $PrivateKey) {
    if (Test-Path $keyFile) {
        $k = Get-Content $keyFile -Raw | ConvertFrom-Json
        $PrivateKey = $k.private_key; $PublicKey = $k.public_key
    } else {
        function Pad32([byte[]]$b) { if ($b.Length -ge 32) { return $b[($b.Length - 32)..($b.Length - 1)] }; return [byte[]](@(0) * (32 - $b.Length)) + $b }
        $ec = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        $p = $ec.ExportParameters($true)
        $d = Pad32 $p.D; $x = Pad32 $p.Q.X; $y = Pad32 $p.Q.Y
        $oidCurve = [byte[]](0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07)
        [byte[]]$sec1 = [byte[]](0x30, 0x77, 0x02, 0x01, 0x01, 0x04, 0x20) + $d + [byte[]](0xA0, 0x0A) + $oidCurve + [byte[]](0xA1, 0x44, 0x03, 0x42, 0x00, 0x04) + $x + $y
        [byte[]]$spki = [byte[]](0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01) + $oidCurve + [byte[]](0x03, 0x42, 0x00, 0x04) + $x + $y
        if ($sec1.Length -ne 121 -or $spki.Length -ne 91) { Note "HATA: anahtar uzunlugu $($sec1.Length)/$($spki.Length)"; exit 5 }
        $PrivateKey = [Convert]::ToBase64String($sec1); $PublicKey = [Convert]::ToBase64String($spki)
        @{ node_id = $NodeId; private_key = $PrivateKey; public_key = $PublicKey } | ConvertTo-Json | Set-Content -Encoding ASCII $keyFile
        Note 'dugum anahtari uretildi (dugum-anahtar.json)'
    }
}

# appsettings.json'u metin olarak degistir (PS 5.1 ConvertTo-Json bos nesneleri bozabiliyor)
$cfgPath = Join-Path $agentDir 'appsettings.json'
$text = [IO.File]::ReadAllText($cfgPath)
function SetFirst([string]$name, [string]$value) {
    $re = New-Object System.Text.RegularExpressions.Regex ('"' + $name + '"\s*:\s*"[^"]*"')
    if (-not $re.IsMatch($script:text)) { Note "HATA: appsettings'te $name yok"; exit 6 }
    $script:text = $re.Replace($script:text, ('"' + $name + '": "' + $value + '"'), 1)
}
SetFirst 'NodeId' $NodeId
SetFirst 'ControlPlaneUrl' $ControlPlane
SetFirst 'EnrollmentKey' $EnrollmentKey
SetFirst 'PrivateKey' $PrivateKey
SetFirst 'PublicKey' $PublicKey
# Mesh durumu ayri klasorde: test bitince tamamen silinir
SetFirst 'StateDirectory' '%ProgramData%\\UzakEkranMeshSaha'
[IO.File]::WriteAllText($cfgPath, $text, (New-Object System.Text.UTF8Encoding($false)))
$null = [IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json
Note "appsettings: NodeId=$NodeId ControlPlaneUrl=$ControlPlane Mesh.StateDirectory=%ProgramData%\UzakEkranMeshSaha (anahtarlar yazildi, gosterilmiyor)"
$mesh = ([IO.File]::ReadAllText($cfgPath) | ConvertFrom-Json).Agent.Mesh
Note ("Mesh: Enabled=" + $mesh.Enabled + " InterfaceName=" + $mesh.InterfaceName + " StatusAddress=" + $mesh.StatusAddress + " WindowsFirewall=" + $mesh.WindowsFirewall)

Note '--- control plane erisimi'
try { $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 "$ControlPlane/healthz"; Note ("healthz " + $r.StatusCode) } catch { Note ("healthz HATA " + $_.Exception.Message) }
Note "Hazir $(Get-Date -Format s)"
