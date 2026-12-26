# Mesh saha testi olcumu. Bu PC'de (yonetici gerekmez) mesh uzerinden karsi dugume ping atar,
# yerel meshd'nin /status'unu okur ve karsi PC'de (ssh, yonetici) meshd'nin UDP'sini guvenlik
# duvariyla engelleyip kaldirarak yol degisimlerini olcer. Sonuclar $Root\sonuc altina.
#   Fazlar: dogal -> (istege bagli) ek engel -> tum UDP engelli (DERP) -> geri (dogrudan)
#   -EkEngel   1. fazda karsi PC'de engellenecek uzak adresler (orn. Tailscale fd7a:115c:a1e0::/48)
#   -SshHost   karsi PC'nin ssh adi (~/.ssh/config); o PC'de oturum yonetici olmali
#   -Hiz       her fazin sonunda "meshctl hiz" ile iki yonde hiz olcer (faz basina ~15 sn)
# Windows'un ping'i 1 sn'nin altindaki zaman asimlarini 500 ms'lik tiklerle sayar: 800 ms istenince
# yanit suresi bir tike denk gelen ping'ler erkenden "zaman asimi" olur (RTT/500 ms kadar sahte kayip).
# Bu yuzden -PingZamanAsimi en az 1000'dir ve ping'ler birbirini beklemeden gonderilir.
param(
    [Parameter(Mandatory = $true)][string]$Root,
    [Parameter(Mandatory = $true)][string]$SshHost,
    [string[]]$EkEngel = @('fd7a:115c:a1e0::/48'),
    [string]$EkEngelAdi = 'tailscale',
    [int]$FazSaniye = 45,
    [int]$DerpSaniye = 60,
    [ValidateRange(1000, 10000)][int]$PingZamanAsimi = 2000,
    [switch]$Hiz,
    [string]$Meshctl = ''
)
$ErrorActionPreference = 'Continue'
$out = Join-Path $Root 'sonuc'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$summary = Join-Path $out "olcum-$stamp.txt"
$pingCsv = Join-Path $out "olcum-$stamp-ping.csv"
$statCsv = Join-Path $out "olcum-$stamp-yol.csv"
"Olcum $(Get-Date -Format s) $env:COMPUTERNAME" | Set-Content -Encoding UTF8 $summary
function Note([string]$text) { $line = ("{0} {1}" -f (Get-Date -Format 'HH:mm:ss.fff'), $text); Add-Content -Path $summary -Value $line -Encoding UTF8; $line }
"t_ms,faz,ok,rtt_ms,durum" | Set-Content $pingCsv
"t_ms,faz,path,addr,latency_ms,derp,candidates" | Set-Content $statCsv

function Status { try { Invoke-RestMethod -TimeoutSec 2 'http://127.0.0.1:41112/status' } catch { $null } }
function Remote([string]$ps) {
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($ps))
    ssh -o BatchMode=yes $SshHost "powershell -NoProfile -NonInteractive -EncodedCommand $enc" 2>&1
}
function Block([string]$name, [string[]]$addrs) {
    $list = if ($addrs) { "-RemoteAddress @('" + ($addrs -join "','") + "')" } else { '' }
    Remote ("`$p = (Get-Process meshd -ErrorAction Stop | Select-Object -First 1).Path; " +
        "foreach (`$d in 'Inbound','Outbound') { New-NetFirewallRule -Name ('UzakEkranMeshSaha-olcum-$name-' + `$d) -DisplayName ('UzakEkranMeshSaha olcum $name ' + `$d) " +
        "-Direction `$d -Program `$p -Protocol UDP -Action Block $list | Out-Null }; 'engel $name tamam'")
}
function Unblock([string]$name) {
    Remote "Get-NetFirewallRule -Name 'UzakEkranMeshSaha-olcum-$name-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; 'engel $name kalkti'"
}

# --- baslangic durumu
$s = Status
if (-not $s) { Note 'HATA: yerel meshd /status yanit vermiyor (127.0.0.1:41112)'; exit 2 }
$peer = @($s.peers) | Select-Object -First 1
if (-not $peer) { Note 'HATA: es yok'; exit 3 }
$peerIp = (($peer.allowed_ips | Where-Object { $_ -like '*.*' } | Select-Object -First 1) -split '/')[0]
Note ("bu dugum: " + ($s.addresses -join ',') + " | es: " + $peer.name + " " + $peerIp)
Note ("bu dugumun adaylari: " + (@($s.endpoints) -join ' '))
Note ("DERP: " + ((@($s.derp) | ForEach-Object { $_.url + ' bagli=' + $_.connected + ' ev=' + $_.home }) -join '; '))
Note ("control: bagli=" + $s.control.connected + " harita=" + $s.control.map_version + " es=" + $s.control.peers)
$r = Remote "(Invoke-RestMethod -TimeoutSec 3 'http://127.0.0.1:41112/status' | ConvertTo-Json -Depth 6 -Compress)"
Note ("karsi dugum /status: " + ($r -join ''))
# Yalniz bu betigin kurallari (UzakEkranMeshSaha-olcum-*) silinir
$clean = "Get-NetFirewallRule -Name 'UzakEkranMeshSaha-olcum-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule"
Remote "$clean; 'eski engeller temizlendi'" | ForEach-Object { Note $_ }
if (-not $Meshctl) { $Meshctl = Join-Path (Join-Path $Root 'ajan') 'meshctl.exe' }
if ($Hiz -and -not (Test-Path $Meshctl)) { Note "HATA: -Hiz icin meshctl.exe gerekli, yok: $Meshctl (-Meshctl <yol>)"; exit 4 }

$sw = [Diagnostics.Stopwatch]::StartNew()
$script:samples = New-Object System.Collections.Generic.List[object]
$script:paths = New-Object System.Collections.Generic.List[object]
$script:phases = New-Object System.Collections.Generic.List[object]

function RunPhase([string]$faz, [int]$seconds) {
    $start = $sw.ElapsedMilliseconds
    $script:phases.Add([pscustomobject]@{ faz = $faz; start = $start })
    Note "--- faz $faz ($seconds sn)"
    $pending = New-Object System.Collections.Generic.List[object]
    $i = 0
    while (($sw.ElapsedMilliseconds - $start) -lt ($seconds * 1000)) {
        $t0 = $sw.ElapsedMilliseconds
        $ping = New-Object System.Net.NetworkInformation.Ping
        $task = $null
        try { $task = $ping.SendPingAsync($peerIp, $PingZamanAsimi) } catch { }
        $pending.Add([pscustomobject]@{ t = $t0; ping = $ping; task = $task })
        if (($i % 5) -eq 0) {
            $st = Status
            $p = if ($st) { @($st.peers) | Select-Object -First 1 } else { $null }
            if ($p) {
                $script:paths.Add([pscustomobject]@{ t = $t0; faz = $faz; path = $p.path; addr = $p.addr; lat = $p.latency_ms })
                "$t0,$faz,$($p.path),$($p.addr),$($p.latency_ms),$($p.derp),$($p.candidates)" | Add-Content $statCsv
            }
        }
        $i++
        $wait = 200 - ($sw.ElapsedMilliseconds - $t0)
        if ($wait -gt 0) { Start-Sleep -Milliseconds $wait }
    }
    foreach ($x in $pending) {
        $ok = 0; $rtt = ''; $durum = 'hata'
        if ($x.task) {
            try {
                $rep = $x.task.Result
                $durum = "$($rep.Status)"
                if ($durum -eq 'Success') { $ok = 1; $rtt = $rep.RoundtripTime }
            } catch { }
        }
        $x.ping.Dispose()
        $script:samples.Add([pscustomobject]@{ t = $x.t; faz = $faz; ok = $ok; rtt = $rtt })
        "$($x.t),$faz,$ok,$rtt,$durum" | Add-Content $pingCsv
    }
}

function SpeedTest([string]$faz) {
    if (-not $Hiz) { return }
    [Console]::OutputEncoding = [Text.Encoding]::UTF8 # meshctl UTF-8 yazar
    $out = @(& $Meshctl hiz $peerIp 2>&1 | ForEach-Object { "$_" })
    if ($LASTEXITCODE -eq 0) { foreach ($l in ($out | Select-Object -Skip 1)) { Note "hiz ($faz): $l" } }
    else { Note ("hiz ($faz) HATA: " + ($out -join ' ')) }
}

RunPhase 'dogal' $FazSaniye
SpeedTest 'dogal'
if ($EkEngel -and $EkEngel.Count -gt 0) {
    Block $EkEngelAdi $EkEngel | ForEach-Object { Note $_ }
    RunPhase "$EkEngelAdi-engelli" $FazSaniye
    SpeedTest "$EkEngelAdi-engelli"
}
Block 'udp' @() | ForEach-Object { Note $_ }
RunPhase 'udp-engelli' $DerpSaniye
SpeedTest 'udp-engelli'
Unblock 'udp' | ForEach-Object { Note $_ }
RunPhase 'geri' $DerpSaniye
SpeedTest 'geri'
Remote "$clean; 'tum engeller kalkti'" | ForEach-Object { Note $_ }

# --- ozet
Note '=== OZET'
foreach ($ph in $script:phases) {
    $s = @($script:samples | Where-Object { $_.faz -eq $ph.faz })
    $okS = @($s | Where-Object { $_.ok -eq 1 })
    $rtts = @($okS | ForEach-Object { [double]$_.rtt } | Sort-Object)
    $loss = if ($s.Count) { 100.0 * ($s.Count - $okS.Count) / $s.Count } else { 0 }
    $med = if ($rtts.Count) { $rtts[[int][Math]::Floor($rtts.Count / 2)] } else { -1 }
    $avg = if ($rtts.Count) { ($rtts | Measure-Object -Average).Average } else { -1 }
    $mx = if ($rtts.Count) { $rtts[-1] } else { -1 }
    # en uzun kesinti: art arda basarisiz ping suresi
    $longest = 0; $runStart = $null; $firstOk = $null
    foreach ($x in $s) {
        if ($x.ok -eq 0) { if ($null -eq $runStart) { $runStart = $x.t } }
        else {
            if ($null -eq $firstOk) { $firstOk = $x.t }
            if ($null -ne $runStart) { $longest = [Math]::Max($longest, $x.t - $runStart); $runStart = $null }
        }
    }
    if ($null -ne $runStart -and $s.Count) { $longest = [Math]::Max($longest, $s[-1].t - $runStart + 200) }
    $pp = @($script:paths | Where-Object { $_.faz -eq $ph.faz })
    $groups = $pp | Group-Object { "$($_.path) $($_.addr)" } | ForEach-Object { "{0} x{1}" -f $_.Name, $_.Count }
    $last = if ($pp.Count) { $pp[-1] } else { $null }
    $firstLast = $null
    if ($last) { foreach ($x in $pp) { if ($x.path -eq $last.path -and $x.addr -eq $last.addr) { $firstLast = $x.t - $ph.start; break } } }
    Note ("{0}: ping {1}, kayip %{2:N1}, RTT ort {3:N1} / medyan {4} / en cok {5} ms, en uzun kesinti {6} ms" -f $ph.faz, $s.Count, $loss, $avg, $med, $mx, $longest)
    Note ("   yollar: " + ($groups -join '; ') + " | son yol: " + $(if ($last) { "$($last.path) $($last.addr) (meshd gecikmesi $($last.lat) ms), faz basindan {0:N1} sn sonra" -f ($firstLast / 1000.0) } else { '-' }))
}
Note "bitti; ham veri: $pingCsv, $statCsv"
