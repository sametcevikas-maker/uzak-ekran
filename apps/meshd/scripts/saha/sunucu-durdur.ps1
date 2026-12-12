# Mesh saha testi: diger PC'deki test control plane + DERP konteynerlerini ve agini kaldirir.
# Canli "docker" yiginina dokunmaz.
param([Parameter(Mandatory = $true)][string]$Root)
$env:DOCKER_CONFIG = (New-Item -ItemType Directory -Force (Join-Path $env:TEMP 'dockercfg-mesh-saha')).FullName
$summary = Join-Path $Root 'sonuc\sunucu.txt'
docker logs uzek-saha-control-plane 2>&1 | Set-Content (Join-Path $Root 'sonuc\control-plane.log')
docker logs uzek-saha-derp 2>&1 | Set-Content (Join-Path $Root 'sonuc\derp.log')
foreach ($c in 'uzek-saha-control-plane', 'uzek-saha-derp') { docker rm -f $c 2>&1 | Out-Null }
docker network rm uzek-mesh-saha 2>&1 | Out-Null
$line = "Sunucu durduruldu $(Get-Date -Format s)"; Add-Content -Path $summary -Value $line -Encoding UTF8; $line
docker ps --filter name=uzek-saha --format '{{.Names}}'
