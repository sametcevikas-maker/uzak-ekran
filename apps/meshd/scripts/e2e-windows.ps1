<#
.SYNOPSIS
  Mesh VPN'in Windows uçtan uca testi: control plane + DERP + iki meshd; A, Wintun
  bağdaştırıcısıyla (sistem TUN), B userspace kipinde.

.DESCRIPTION
  Yönetici olarak çalıştırılmalı (Wintun bağdaştırıcısı ve güvenlik duvarı kuralı).
  Go ve internet gerekir (wintun.dll indirilir, imzası doğrulanır).

  Denetlenenler:
    1. A ve B kaydolur, birbirini eş olarak görür.
    2. A'nın bağdaştırıcısında A_IP/32 var; B için /32 rota var; 100.64.0.0/10'un tamamı yönlendirilmemiş.
    3. Windows'un kendi ping'i bağdaştırıcıdan geçip B'ye ulaşır.
    4. B, A'nın adresine ping atar (gelen trafik güvenlik duvarından geçer).
    5. A kapanınca bağdaştırıcı kalkar; A yeniden başlayınca aynı adresi alır ve ping yine geçer.
  Sonunda süreçler durdurulur ve testin güvenlik duvarı kuralları silinir.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File apps\meshd\scripts\e2e-windows.ps1
#>
param(
    [string]$GoExe = "go",
    [switch]$Keep
)
$ErrorActionPreference = "Stop"
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Yönetici olarak çalıştırın (Wintun bağdaştırıcısı ve güvenlik duvarı kuralı gerekir)"
}

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("uzak-mesh-e2e-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
$ifname = "UzakMeshE2E"
$cpPort = 18080; $derpPort = 18081; $stunPort = 13478
$aApi = "127.0.0.1:18181"; $bApi = "127.0.0.1:18182"
$procs = New-Object System.Collections.ArrayList

function Rand([int]$n) { -join ((1..$n) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) }) }
$verifyKey = Rand 24; $enrollKey = Rand 12; $adminPass = Rand 12; $jwt = Rand 32

function Stop-All {
    foreach ($p in $procs) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } }
    foreach ($n in @("UzakEkran-Mesh-In-$ifname", "UzakEkran-Mesh-UDP-$ifname", "UzakEkran-Mesh-ICMP4-$ifname", "UzakEkran-Mesh-ICMP6-$ifname")) {
        Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    }
}
function Fail([string]$msg) {
    Write-Host "HATA: $msg" -ForegroundColor Red
    Get-ChildItem $work -Filter *.log | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Tail 40 }
    Stop-All
    exit 1
}
function Start-Bg([string]$name, [string]$exe, [string[]]$arguments) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $work "$name.out.log") -RedirectStandardError (Join-Path $work "$name.log")
    [void]$procs.Add($p)
    return $p
}
function Status([string]$api) {
    try { return Invoke-RestMethod -UseBasicParsing -TimeoutSec 3 "http://$api/status" } catch {
        if ($_.Exception.Response) {
            $r = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())
            try { return ($r.ReadToEnd() | ConvertFrom-Json) } catch { return $null }
        }
        return $null
    }
}
function PeerCount([string]$api) { $s = Status $api; if ($s -and $s.peers) { return @($s.peers).Count }; return 0 }
function WaitPeers([string]$api, [int]$want) {
    for ($i = 0; $i -lt 150; $i++) { if ((PeerCount $api) -eq $want) { return $true }; Start-Sleep -Milliseconds 200 }
    return $false
}
function SysPing([string]$ip) {
    $ping = New-Object Net.NetworkInformation.Ping
    for ($i = 0; $i -lt 10; $i++) {
        try { if ($ping.Send($ip, 2000).Status -eq "Success") { return $true } } catch { }
        Start-Sleep -Milliseconds 500
    }
    return $false
}
function ApiPing([string]$api, [string]$ip) {
    for ($i = 0; $i -lt 20; $i++) {
        try { $r = Invoke-RestMethod -UseBasicParsing -TimeoutSec 8 "http://$api/ping?ip=$ip"; if ($r.rtt_ms -ne $null) { return $true } } catch { }
        Start-Sleep -Milliseconds 500
    }
    return $false
}

try {
    Write-Host "== derleme ($work)"
    & (Join-Path $PSScriptRoot "windows-hazirla.ps1") -Cikti (Join-Path $work "bin") -GoExe $GoExe -Surum e2e
    Push-Location (Join-Path $root "apps\control-plane"); & $GoExe build -o (Join-Path $work "control-plane.exe") .; $c1 = $LASTEXITCODE; Pop-Location
    Push-Location (Join-Path $root "apps\derp"); & $GoExe build -o (Join-Path $work "derp.exe") .; $c2 = $LASTEXITCODE; Pop-Location
    if ($c1 -ne 0 -or $c2 -ne 0) { Fail "derleme başarısız" }
    $meshd = Join-Path $work "bin\meshd.exe"
    $w = $work.Replace('\', '/')

    @"
server:
  grpc_addr: "127.0.0.1:0"
  http_addr: "127.0.0.1:$cpPort"
auth:
  token_expiry: "15m"
  refresh_expiry: "168h"
derp:
  default_region: "e2e"
  stun_servers: []
  regions:
    - region_id: 7
      region_code: "e2e"
      region_name: "E2E"
      nodes:
        - name: "e2e-1"
          url: "ws://127.0.0.1:$derpPort/derp"
          stun: "127.0.0.1:$stunPort"
policy:
  default_acl:
    - action: "accept"
      src: ["*"]
      dst: ["*"]
mesh:
  state_file: "$w/mesh-state.json"
  # Onay akisi (yeni dugum panel onayini bekler) e2e-control.sh'de sinaniyor.
  auto_approve: true
telemetry:
  enabled: false
"@ | Set-Content -Encoding ASCII (Join-Path $work "cp.yaml")

    @"
server:
  http_addr: "127.0.0.1:$derpPort"
region:
  id: 7
  code: "e2e"
  name: "E2E"
tls:
  mode: "off"
stun: "127.0.0.1:$stunPort"
private_key_file: "$w/derp.key"
control_url: "http://127.0.0.1:$cpPort"
"@ | Set-Content -Encoding ASCII (Join-Path $work "derp.yaml")

    @{ state_dir = "$w/state-a"; hostname = "e2e-a"; control_url = "http://127.0.0.1:$cpPort"; status_addr = $aApi; tun = $ifname } |
        ConvertTo-Json | Set-Content -Encoding ASCII (Join-Path $work "a.json")
    @{ state_dir = "$w/state-b"; hostname = "e2e-b"; control_url = "http://127.0.0.1:$cpPort"; status_addr = $bApi } |
        ConvertTo-Json | Set-Content -Encoding ASCII (Join-Path $work "b.json")

    Write-Host "== başlatma"
    $env:UZEK_JWT_SECRET = $jwt; $env:UZEK_ENROLLMENT_KEY = $enrollKey; $env:UZEK_DERP_VERIFY_KEY = $verifyKey
    $env:UZEK_ADMIN_EMAIL = "e2e@uzak-ekran.local"; $env:UZEK_ADMIN_PASSWORD = $adminPass
    Start-Bg "control-plane" (Join-Path $work "control-plane.exe") @("-config", (Join-Path $work "cp.yaml")) | Out-Null
    Start-Bg "derp" (Join-Path $work "derp.exe") @("-config", (Join-Path $work "derp.yaml")) | Out-Null
    for ($i = 0; $i -lt 50; $i++) {
        try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 2 "http://127.0.0.1:$cpPort/healthz" | Out-Null; break } catch { Start-Sleep -Milliseconds 200 }
    }
    $a = Start-Bg "meshd-a" $meshd @("-config", (Join-Path $work "a.json"))
    Start-Bg "meshd-b" $meshd @("-config", (Join-Path $work "b.json")) | Out-Null

    Write-Host "== iki düğüm birbirini görmeli"
    if (-not (WaitPeers $aApi 1) -or -not (WaitPeers $bApi 1)) { Fail "eşler görünmedi" }
    $sa = Status $aApi; $sb = Status $bApi
    $aIp = ($sa.addresses[0] -split '/')[0]; $bIp = ($sb.addresses[0] -split '/')[0]
    Write-Host "a=$aIp ($($sa.tun)) b=$bIp ($($sb.tun))"
    if ($sa.tun -cne $ifname) { Fail "A TUN kipinde değil" }

    Write-Host "== bağdaştırıcı, adres ve rotalar"
    $addr = Get-NetIPAddress -InterfaceAlias $ifname -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -eq $aIp }
    if (-not $addr) { Fail "$ifname üzerinde $aIp yok" }
    if ($addr.PrefixLength -ne 32) { Fail "$aIp önek uzunluğu $($addr.PrefixLength), 32 olmalı" }
    if (-not (Get-NetRoute -InterfaceAlias $ifname -DestinationPrefix "$bIp/32" -ErrorAction SilentlyContinue)) { Fail "$bIp/32 rotası yok" }
    if (Get-NetRoute -InterfaceAlias $ifname -DestinationPrefix "100.64.0.0/10" -ErrorAction SilentlyContinue) { Fail "tüm mesh aralığı bağdaştırıcıya yönlendirilmiş" }
    # windows_firewall varsayılan kapalı: yalnız ping ve meshd'nin UDP'si açılır, bağdaştırıcıya her şeyi açan kural yok.
    foreach ($n in @("UzakEkran-Mesh-UDP-$ifname", "UzakEkran-Mesh-ICMP4-$ifname")) {
        if (-not (Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue)) { Fail "güvenlik duvarı kuralı $n yok" }
    }
    if (Get-NetFirewallRule -Name "UzakEkran-Mesh-In-$ifname" -ErrorAction SilentlyContinue) { Fail "windows_firewall kapalıyken her şeyi açan kural eklenmiş" }
    $guid1 = (Get-NetAdapter -Name $ifname).InterfaceGuid

    Write-Host "== Windows ping'i A -> B (bağdaştırıcı üzerinden)"
    if (-not (SysPing $bIp)) { Fail "Windows ping'i $bIp'ye ulaşmadı" }
    Write-Host "== B -> A ping (gelen trafik, güvenlik duvarı)"
    if (-not (ApiPing $bApi $aIp)) { Fail "B, A'ya ping atamadı" }

    $meshctl = Join-Path $work "bin\meshctl.exe"
    Write-Host "== hız ölçümü A (Wintun) -> B, iki yön"
    $hiz = & $meshctl -addr $aApi hiz $bIp -json 2>&1 | Out-String
    try { $h = $hiz | ConvertFrom-Json } catch { Fail "meshctl hiz: $hiz" }
    Write-Host ("indirme {0:N0} Mbit/s (kayıp %{1:N1}), yükleme {2:N0} Mbit/s (kayıp %{3:N1}), gecikme {4:N1} ms" -f $h.down.mbps, $h.down.loss_percent, $h.up.mbps, $h.up.loss_percent, $h.idle_ms)
    if ($h.down.mbps -lt 20 -or $h.up.mbps -lt 20) { Fail "tek makinede hız 20 Mbit/s'nin altında: $hiz" }
    $cpu0 = (Get-Process -Id $a.Id).TotalProcessorTime; Start-Sleep -Seconds 5; $cpu1 = (Get-Process -Id $a.Id).TotalProcessorTime
    Write-Host ("boştaki meshd: bir çekirdeğin %{0:N1}'i" -f (($cpu1 - $cpu0).TotalSeconds / 5 * 100))

    Write-Host "== meshctl ve /metrics"
    $out = & $meshctl -addr $aApi status 2>&1 | Out-String
    Write-Host $out
    if ($out -cnotmatch [regex]::Escape($bIp)) { Fail "meshctl status B'yi göstermedi" }
    $metrics = (Invoke-WebRequest -UseBasicParsing "http://$aApi/metrics").Content
    if ($metrics -cnotmatch "(?m)^uzakmesh_peers 1$") { Fail "/metrics eş sayısını vermedi" }

    Write-Host "== A yeniden başlatılıyor: bağdaştırıcı kalkmalı, aynı adres geri gelmeli"
    Stop-Process -Id $a.Id -Force
    for ($i = 0; $i -lt 50; $i++) { if (-not (Get-NetAdapter -Name $ifname -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Milliseconds 200 }
    if (Get-NetAdapter -Name $ifname -ErrorAction SilentlyContinue) { Fail "meshd kapanınca $ifname kalktı olmalıydı" }
    $a = Start-Bg "meshd-a2" $meshd @("-config", (Join-Path $work "a.json"))
    if (-not (WaitPeers $aApi 1)) { Fail "yeniden başlayan A eşini görmedi" }
    $aIp2 = ((Status $aApi).addresses[0] -split '/')[0]
    if ($aIp2 -ne $aIp) { Fail "A yeni adres aldı ($aIp -> $aIp2)" }
    $guid2 = (Get-NetAdapter -Name $ifname).InterfaceGuid
    if ($guid2 -ne $guid1) { Fail "bağdaştırıcı GUID'i değişti ($guid1 -> $guid2)" }
    if (-not (SysPing $bIp)) { Fail "yeniden başlatmadan sonra ping geçmedi" }

    Write-Host "TAMAM: Windows mesh uçtan uca testi geçti (Wintun, /32 rotalar, iki yönde ping, yeniden başlatma)"
}
finally {
    Stop-All
    Remove-Item Env:UZEK_JWT_SECRET, Env:UZEK_ENROLLMENT_KEY, Env:UZEK_DERP_VERIFY_KEY, Env:UZEK_ADMIN_EMAIL, Env:UZEK_ADMIN_PASSWORD -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
    if ($Keep) { Write-Host "loglar: $work" } else { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}
