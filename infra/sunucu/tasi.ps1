<#
.SYNOPSIS
  Uzak Ekran sunucusunun verisini kiralık sunucuya taşımak için tek dosyaya alır.

.DESCRIPTION
  Bugünkü sunucuda (Docker Desktop'lu Windows) çalıştırılır. Hesaplar, bilgisayarlar,
  sohbetler, gönderilen dosyalar, toplantılar ve kayıtlar bir .tar.gz dosyasına yazılır.
  Kopya yarım kalmasın diye control plane o sırada (veri çoksa birkaç dakika) durur,
  sonra yeniden başlar. Veride hiçbir şey değişmez.

  Dosyada şifre özetleri ve yazışmalar vardır: yükledikten sonra silin.

.EXAMPLE
  .\tasi.ps1
  Deneme: veriyi alır, eski sunucu çalışmayı sürdürür.

.EXAMPLE
  .\tasi.ps1 -Kapat
  Son geçiş: eski control plane kapalı kalır, arada yazılan bir şey kaybolmaz.
#>
param(
    [string]$Cikti = "uzak-ekran-tasima.tar.gz",
    # Compose'un verdiği adlar: docker ps, docker volume ls
    [string]$Servis = "docker-control-plane-1",
    [string]$Birim = "docker_control-plane-data",
    [switch]$Kapat
)
$ErrorActionPreference = "Stop"

function Invoke-Docker {
    # Windows PowerShell 5.1 docker'ın hata akışına yazdığı her satırı hata sayar.
    $ErrorActionPreference = "Continue"
    $yanit = & docker @args 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "docker $($args[0]) başarısız: $($yanit -join ' ')" }
    return $yanit
}

$tam = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Cikti)
if (Test-Path $tam) { throw "$tam zaten var; başka bir ad verin ya da onu taşıyın." }
$klasor = Split-Path $tam
$dosya = Split-Path $tam -Leaf
if ($dosya -notmatch '^[\w.-]+$') { throw "Dosya adında yalnız harf, rakam, nokta ve tire olsun: $dosya" }

Invoke-Docker volume inspect $Birim | Out-Null
$imaj = Invoke-Docker inspect --format "{{.Image}}" $Servis
$calisiyordu = (Invoke-Docker inspect --format "{{.State.Running}}" $Servis) -eq "true"

Write-Host "Control plane durduruluyor..."
Invoke-Docker stop $Servis | Out-Null
try {
    Write-Host "Veri alınıyor..."
    Invoke-Docker run --rm --user root --network none --entrypoint sh `
        -v "${Birim}:/data:ro" -v "${klasor}:/cikti" $imaj `
        -c 'test -f /data/uzek.db && tar -czf "/cikti/$0" -C /data . && gzip -t "/cikti/$0"' $dosya | Out-Null
}
catch {
    # Yarım dosya sağlam sanılmasın; servis -Kapat verilmiş olsa da geri gelsin.
    Remove-Item $tam -ErrorAction SilentlyContinue
    $Kapat = $false
    throw
}
finally {
    if ($calisiyordu -and -not $Kapat) {
        Invoke-Docker start $Servis | Out-Null
        Write-Host "Control plane yeniden çalışıyor."
    }
}

$mb = [math]::Round((Get-Item $tam).Length / 1MB, 1)
Write-Host ""
Write-Host "Hazır: $tam ($mb MB)"
Write-Host "Yeni sunucuya gönderin ve orada yükleyin:"
Write-Host "  scp `"$tam`" root@SUNUCU:/root/"
Write-Host "  sudo ./sunucu.sh geri-yukle /root/$dosya"
if ($Kapat) { Write-Host "Eski control plane KAPALI. Geri dönmek için: docker start $Servis" }
