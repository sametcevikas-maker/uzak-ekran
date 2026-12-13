# Mesh saha testi: AYRI bir control plane + DERP'i Docker'da baslatir (bu depodaki kodla).
# Canli yigina (8080/8081/3478) dokunmaz; varsayilan 18080 (HTTP), 18081 (DERP wss) ve
# 13478/udp (STUN) portlarini kullanir. Ikili dosyalar Go ile Linux icin derlenir ve mevcut
# docker-control-plane / docker-derp imajlarinin icinde calistirilir (imaj derlenmez).
# Gizli degerler ilk calismada $Root\gizli.json'a yazilir (depo disinda).
#   -PublicHost   iki PC'nin bu sunucuya ulastigi adres (orn. Tailscale IP'si)
#   -Hazirla      yalniz gizli.json ve ayar dosyalarini uretir; derlemez, baslatmaz
param(
    [Parameter(Mandatory = $true)][string]$Root,
    [Parameter(Mandatory = $true)][string]$PublicHost,
    [string]$Repo = '',
    [int]$HttpPort = 18080,
    [int]$DerpPort = 18081,
    [int]$StunPort = 13478,
    [string]$CpImage = 'docker-control-plane:latest',
    [string]$DerpImage = 'docker-derp:latest',
    [switch]$Hazirla
)
$ErrorActionPreference = 'Continue'
# PS 5.1'de param varsayilaninda betigin yolu bos geliyor: govdede hesapla
if (-not $Repo) { $Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path }
$out = Join-Path $Root 'sonuc'
$cfgDir = Join-Path $Root 'sunucu'
$bin = Join-Path $Root 'bin'
New-Item -ItemType Directory -Force -Path $out, $cfgDir, $bin | Out-Null
$summary = Join-Path $out 'sunucu.txt'
"Sunucu $(Get-Date -Format s) (Hazirla=$Hazirla)" | Add-Content -Encoding UTF8 $summary
function Note([string]$text) { $line = ("{0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $text); Add-Content -Path $summary -Value $line -Encoding UTF8; $line }

function RandHex([int]$bytes) {
    $b = New-Object byte[] $bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    ($b | ForEach-Object { $_.ToString('x2') }) -join ''
}
$gizliPath = Join-Path $Root 'gizli.json'
if (-not (Test-Path $gizliPath)) {
    [ordered]@{
        enrollment_key  = RandHex 24
        derp_verify_key = RandHex 32
        jwt_secret      = RandHex 32
        admin_email     = 'saha@uzak-ekran.local'
        admin_password  = RandHex 12
    } | ConvertTo-Json | Set-Content -Encoding ASCII $gizliPath
    Note 'gizli.json uretildi'
}
$g = Get-Content $gizliPath -Raw | ConvertFrom-Json

# control plane ayari: infra/docker'daki ayar, DERP bolgesi yalniz bu test sunucusu
$src = [IO.File]::ReadAllText((Join-Path $Repo 'infra\docker\config\control-plane.yaml'))
$a = $src.IndexOf('  regions:'); $b = $src.IndexOf("`npolicy:")
if ($a -lt 0 -or $b -lt 0) { Note 'HATA: control-plane.yaml beklenen bicimde degil'; exit 2 }
$regions = @"
  regions:
    - region_id: 1
      region_code: "fra"
      region_name: "Saha testi"
      nodes:
        - name: "saha-1"
          hostname: "$PublicHost"
          url: "wss://${PublicHost}:$DerpPort/derp"
          stun: "${PublicHost}:$StunPort"
          insecure: true   # derp imajinin kendi imzali sertifikasi

"@
$cpCfg = Join-Path $cfgDir 'control-plane.yaml'
[IO.File]::WriteAllText($cpCfg, $src.Substring(0, $a) + $regions.Replace("`r`n", "`n") + $src.Substring($b + 1), (New-Object System.Text.UTF8Encoding($false)))
$derpCfg = Join-Path $cfgDir 'derp.yaml'
Copy-Item (Join-Path $Repo 'infra\docker\config\derp.yaml') $derpCfg -Force
Note "ayarlar: $cpCfg (DERP wss://${PublicHost}:$DerpPort/derp, STUN ${PublicHost}:$StunPort)"
if ($Hazirla) { Note 'hazirlik bitti'; exit 0 }

Note ('--- derleme (Linux, ' + ((& go version) -join '') + ', commit ' + ((git -C $Repo log --oneline -1) -join '') + ')')
$env:CGO_ENABLED = '0'; $env:GOOS = 'linux'; $env:GOARCH = 'amd64'
foreach ($m in 'control-plane', 'derp') {
    $ok = $false
    for ($try = 1; $try -le 3 -and -not $ok; $try++) {
        Push-Location (Join-Path $Repo "apps\$m")
        $res = & go build -trimpath -ldflags '-s -w' -o (Join-Path $bin $m) . 2>&1
        $ok = ($LASTEXITCODE -eq 0)
        Pop-Location
        if (-not $ok) { Note "derleme $m deneme $try basarisiz: $(($res | Select-Object -Last 5) -join ' | ')" }
    }
    if (-not $ok) { Note "HATA: $m derlenemedi"; exit 3 }
    Note ("$m derlendi: " + (Get-Item (Join-Path $bin $m)).Length + ' bayt')
}
Remove-Item Env:GOOS, Env:GOARCH, Env:CGO_ENABLED -ErrorAction SilentlyContinue

# SSH oturumunda Docker kimlik yardimcisi calismiyor: bos bir DOCKER_CONFIG kullan
$env:DOCKER_CONFIG = (New-Item -ItemType Directory -Force (Join-Path $env:TEMP 'dockercfg-mesh-saha')).FullName
Note '--- eski test konteynerleri (yalniz uzek-saha-*)'
foreach ($c in 'uzek-saha-control-plane', 'uzek-saha-derp') { docker rm -f $c 2>&1 | Out-Null }
docker network inspect uzek-mesh-saha 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { docker network create uzek-mesh-saha 2>&1 | ForEach-Object { Note $_ } }

# Saha testi kendi iki PC'mizle: dugumler panel onayi beklemeden katilir
# (onay akisi e2e-control.sh'de sinaniyor).
function RunCp([string]$h) {
    $p = if ($h) { "${h}:${HttpPort}:8080" } else { "${HttpPort}:8080" }
    docker run -d --name uzek-saha-control-plane --network uzek-mesh-saha --network-alias control-plane `
        -p $p -v "${bin}:/saha:ro" -v "${cpCfg}:/app/config.yaml:ro" `
        -e CONFIG_PATH=/app/config.yaml -e GIN_MODE=release `
        -e "UZEK_ADMIN_EMAIL=$($g.admin_email)" -e "UZEK_ADMIN_PASSWORD=$($g.admin_password)" `
        -e "UZEK_JWT_SECRET=$($g.jwt_secret)" -e "UZEK_ENROLLMENT_KEY=$($g.enrollment_key)" `
        -e "UZEK_DERP_VERIFY_KEY=$($g.derp_verify_key)" -e UZEK_MESH_AUTO_APPROVE=true `
        --health-cmd 'wget -q -O- http://127.0.0.1:8080/healthz' `
        --entrypoint /saha/control-plane $CpImage -config /app/config.yaml 2>&1
}
function RunDerp([string]$h) {
    $p1 = if ($h) { "${h}:${DerpPort}:8081" } else { "${DerpPort}:8081" }
    $p2 = if ($h) { "${h}:${StunPort}:3478/udp" } else { "${StunPort}:3478/udp" }
    docker run -d --name uzek-saha-derp --network uzek-mesh-saha `
        -p $p1 -p $p2 -v "${bin}:/saha:ro" -v "${derpCfg}:/app/config.yaml:ro" `
        -e CONFIG_PATH=/app/config.yaml -e "UZEK_DERP_VERIFY_KEY=$($g.derp_verify_key)" `
        --health-cmd 'wget -q --spider --no-check-certificate https://127.0.0.1:8081/healthz' `
        --entrypoint /saha/derp $DerpImage -config /app/config.yaml 2>&1
}

Note "--- control plane (yalniz $PublicHost adresinde dinlemeyi dene)"
$bindHost = $PublicHost
RunCp $bindHost | ForEach-Object { Note $_ }
if ($LASTEXITCODE -ne 0) {
    Note "$PublicHost adresine baglanamadi, tum arayuzlerde dinleniyor"
    docker rm -f uzek-saha-control-plane 2>&1 | Out-Null
    $bindHost = ''
    RunCp $bindHost | ForEach-Object { Note $_ }
}
Note '--- DERP'
RunDerp $bindHost | ForEach-Object { Note $_ }

Note '--- saglik'
$deadline = (Get-Date).AddSeconds(60)
$cpOk = $false; $derpOk = $false
while ((Get-Date) -lt $deadline -and -not ($cpOk -and $derpOk)) {
    Start-Sleep -Seconds 3
    if (-not $cpOk) { $r = curl.exe -s -m 5 "http://${PublicHost}:$HttpPort/healthz"; if ($LASTEXITCODE -eq 0 -and $r) { $cpOk = $true; Note "control plane healthz: $r" } }
    if (-not $derpOk) { $r = curl.exe -s -k -m 5 "https://${PublicHost}:$DerpPort/healthz"; if ($LASTEXITCODE -eq 0 -and $r) { $derpOk = $true; Note "derp healthz: $r" } }
}
if (-not $cpOk) { Note 'HATA: control plane yanit vermedi'; docker logs --tail 40 uzek-saha-control-plane 2>&1 | ForEach-Object { Note $_ } }
if (-not $derpOk) { Note 'HATA: DERP yanit vermedi'; docker logs --tail 40 uzek-saha-derp 2>&1 | ForEach-Object { Note $_ } }
docker ps --filter name=uzek-saha --format '{{.Names}} {{.Ports}} {{.Status}}' 2>&1 | ForEach-Object { Note $_ }
Note '--- control plane logu (son 15)'
docker logs --tail 15 uzek-saha-control-plane 2>&1 | ForEach-Object { Note $_ }
Note 'sunucu hazir'
