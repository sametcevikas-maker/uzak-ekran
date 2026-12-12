# Mesh saha testi: $Root\ajan\UzakEkran.Agent.exe'yi YONETICI olarak calistirir ve bekler.
# Durdurmak icin yonetici gerekmez: $Root\dur.txt dosyasini olusturun. -Dakika dolunca da durur.
# Durunca (varsayilan) test kalintilarini siler: %ProgramData%\UzakEkranMeshSaha, meshd'nin
# UzakMesh guvenlik duvari kurallari, UzakEkranMeshSaha-* engel kurallari ve test baslamadan once
# yoksa %ProgramFiles%\UzakEkran\mesh. Loglar $Root\sonuc altinda kalir.
param(
    [Parameter(Mandatory = $true)][string]$Root,
    [int]$Dakika = 120,
    [switch]$Birak
)
$ErrorActionPreference = 'Continue'
$agentDir = Join-Path $Root 'ajan'
$agentExe = Join-Path $agentDir 'UzakEkran.Agent.exe'
$out = Join-Path $Root 'sonuc'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$summary = Join-Path $out "ajan-calistir-$env:COMPUTERNAME.txt"
$log = Join-Path $out "ajan-$env:COMPUTERNAME.log"
$stop = Join-Path $Root 'dur.txt'
"Ajan calistir $(Get-Date -Format s) $env:COMPUTERNAME" | Set-Content -Encoding UTF8 $summary
function Note([string]$text) { $line = ("{0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $text); Add-Content -Path $summary -Value $line -Encoding UTF8; $line }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Note 'HATA: yonetici degil; mesh icin ajan yonetici olarak calismali'; exit 2
}
if (-not (Test-Path $agentExe)) { Note "HATA: $agentExe yok (once ajan-kur.ps1)"; exit 3 }
$other = Get-Process -Name UzakEkran.Agent -ErrorAction SilentlyContinue | Where-Object { -not ($_.Path -and $_.Path.StartsWith($agentDir)) }
if ($other) {
    $other | ForEach-Object { Note ("HATA: baska bir ajan calisiyor, dokunulmadi: " + $_.Id + " " + $_.Path) }
    exit 4
}
Remove-Item $stop -ErrorAction SilentlyContinue

$meshDir = Join-Path $env:ProgramFiles 'UzakEkran\mesh'
$marker = Join-Path $Root 'mesh-klasoru-onceden.txt'
if (-not (Test-Path $marker)) { (Test-Path $meshDir).ToString() | Set-Content $marker }
Note ("ProgramFiles mesh klasoru onceden vardi: " + (Get-Content $marker))

Note "ajan baslatiliyor ($Dakika dk sinir)"
$proc = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', "`"$agentExe`" > `"$log`" 2>&1" -WorkingDirectory $agentDir -WindowStyle Hidden -PassThru
$deadline = (Get-Date).AddMinutes($Dakika)
$reported = $false
while ($true) {
    Start-Sleep -Seconds 2
    $agent = Get-Process -Name UzakEkran.Agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($agentDir) }
    if (-not $agent) { Note 'ajan kendiliginden durdu'; break }
    if (-not $reported) {
        try {
            $s = Invoke-RestMethod -TimeoutSec 2 'http://127.0.0.1:41112/status'
            Note ("meshd hazir: adres " + ($s.addresses -join ',') + " tun " + $s.tun + " es " + @($s.peers).Count)
            $reported = $true
        } catch { }
    }
    if (Test-Path $stop) { Note 'dur.txt goruldu'; break }
    if ((Get-Date) -gt $deadline) { Note 'sure doldu'; break }
}

Note 'ajan ve meshd durduruluyor'
Get-Process -Name UzakEkran.Agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($agentDir) } | ForEach-Object { Stop-Process -Id $_.Id -Force }
Start-Sleep -Seconds 2
Get-Process -Name meshd -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($meshDir) } | ForEach-Object { Note ("meshd kapatiliyor " + $_.Id); Stop-Process -Id $_.Id -Force }
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }

if (-not $Birak) {
    Note 'kalintilar siliniyor'
    Get-NetFirewallRule -Name 'UzakEkranMeshSaha-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    foreach ($n in 'UzakEkran-Mesh-In-UzakMesh', 'UzakEkran-Mesh-UDP-UzakMesh', 'UzakEkran-Mesh-ICMP4-UzakMesh', 'UzakEkran-Mesh-ICMP6-UzakMesh') {
        Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    }
    Remove-Item -Recurse -Force (Join-Path $env:ProgramData 'UzakEkranMeshSaha') -ErrorAction SilentlyContinue
    if ((Get-Content $marker) -eq 'False') { Remove-Item -Recurse -Force $meshDir -ErrorAction SilentlyContinue }
    Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'UzakMesh' } | ForEach-Object { Note ("UYARI: UzakMesh bagdastiricisi hala var: " + $_.Status) }
}
Remove-Item $stop -ErrorAction SilentlyContinue
Note 'bitti'
