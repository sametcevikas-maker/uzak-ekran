<#
.SYNOPSIS
  Uzak Ekran ajanını panelden istenen sürüme günceller; yeni sürüm sunucuya bağlanamazsa
  eskisine döner (docs/adr/008-ajan-kendini-gunceller.md).

.DESCRIPTION
  "UzakEkran Guncelle" görevi bu betiği SYSTEM olarak çalıştırır: ajan istek yazınca ve
  bilgisayar açılınca (yarım kalan güncellemeyi geri almak için). Elle çalıştırmak gerekmez.

  Çalışma klasörü %ProgramFiles%\UzakEkran\guncelleme (yalnız SYSTEM ve yöneticiler):
    istek.json   ajanın isteği {id, version, time}
    durum.json   sürmekte olan güncelleme
    saglik.json  çalışan yeni ajanın yazdığı {version, pid}
    sonuc.json   ajanın sunucuya bildirdiği sonuç {id, version, from, state, message}
    yedek\       bir önceki sürüm
    guncelle.log
#>
param(
    [string]$Hedef = "",
    # Yalnız testler (görev parametre vermez): GitHub'dan indirmek yerine bu artifact zip'i
    # kullanılır ve ajan görevle değil doğrudan başlatılır.
    [string]$DenemePaketi = "",
    [int]$KurulumSiniriSn = 300,
    [int]$SaglikSiniriSn = 300,
    [int]$KararlilikSn = 60
)
# Modüller ve programlar yalnız Windows'tan.
$env:PSModulePath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\Modules"
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Depo = "sametcevikas-maker/uzak-ekran"
$AjanGorevi = "UzakEkran Ajan"
$PencereGorevi = "UzakEkran Pencere"
$powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
if (-not $Hedef) { $Hedef = Split-Path -Parent $MyInvocation.MyCommand.Path }
$klasor = Join-Path $Hedef "guncelleme"
$istekYolu = Join-Path $klasor "istek.json"
$durumYolu = Join-Path $klasor "durum.json"
$saglikYolu = Join-Path $klasor "saglik.json"
$sonucYolu = Join-Path $klasor "sonuc.json"
$gunluk = Join-Path $klasor "guncelle.log"
$yedek = Join-Path $klasor "yedek"
$indirme = Join-Path $klasor "indirme"
# Yedeklenen ve geri konan dosyalar
$Dosyalar = @("UzakEkran.Agent.exe", "meshctl.exe", "kur.ps1", "kur.cmd", "guncelle.ps1", "baslat.ps1", "appsettings.json")

function Yaz {
    param([string]$Metin)
    Add-Content -LiteralPath $gunluk -Value ("{0} {1}" -f (Get-Date -Format s), $Metin) -Encoding UTF8
    Write-Host $Metin
}

function Read-Json {
    param([string]$Yol)
    if (-not (Test-Path -LiteralPath $Yol)) { return $null }
    try { return (Get-Content -Raw -Encoding UTF8 -LiteralPath $Yol | ConvertFrom-Json) } catch { return $null }
}

# Yarım dosya kalmasın: önce yanına yaz, sonra yerine koy.
function Write-Json {
    param([string]$Yol, $Nesne)
    $gecici = "$Yol.tmp"
    [IO.File]::WriteAllText($gecici, ($Nesne | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding $false))
    Move-Item -LiteralPath $gecici -Destination $Yol -Force
}

function Write-Sonuc {
    param([string]$Id, [string]$Surum, [string]$Eski, [string]$Durum, [string]$Mesaj)
    Yaz "Sonuç: $Durum $Mesaj"
    Write-Json $sonucYolu @{ id = $Id; version = $Surum; from = $Eski; state = $Durum; message = $Mesaj }
}

function Get-SurumNo {
    # 1.0.N biçimindeki exe sürümünden N; elle derlenen paketlerde 0.
    param([string]$Exe)
    $v = (Get-Item -LiteralPath $Exe).VersionInfo
    if ($v.FileMajorPart -ne 1 -or $v.FileMinorPart -ne 0) { return 0 }
    return $v.FileBuildPart
}

function Set-YalnizYonetici {
    param([string]$Dosya)
    $acl = New-Object Security.AccessControl.FileSecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in "S-1-5-18", "S-1-5-32-544") {
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule (New-Object Security.Principal.SecurityIdentifier $sid), "FullControl", "Allow"))
    }
    Set-Acl -LiteralPath $Dosya -AclObject $acl
}

function Get-AjanSurecleri {
    Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and ($_.ProcessName -eq "UzakEkran.Agent" -or $_.ProcessName -eq "meshd") -and
        $_.Path.StartsWith($Hedef + "\", [StringComparison]::OrdinalIgnoreCase)
    }
}

# Panelin penceresi de aynı exe'dir ("panel" komutu) ve güncellemede kapanır. Yeni sürümü
# kuran kur.ps1 onu yeniden açar; geri dönülürse açan bu betiktir.
function Test-PencereAcik {
    [bool](Get-CimInstance Win32_Process -Filter "Name = 'UzakEkran.Agent.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Hedef + "\", [StringComparison]::OrdinalIgnoreCase) -and
            $_.CommandLine -match '\.exe"?\s+panel(\s|$)'
        })
}

function Stop-Ajan {
    if (-not $DenemePaketi) { Stop-ScheduledTask -TaskName $AjanGorevi -ErrorAction SilentlyContinue }
    # Önce başlatıcı (yoksa ajanı yeniden açar), sonra ajan.
    $baslatici = Join-Path $Hedef "baslat.ps1"
    Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -and $_.CommandLine.IndexOf($baslatici, [StringComparison]::OrdinalIgnoreCase) -ge 0 } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $son = (Get-Date).AddSeconds(30)
    while ((Get-AjanSurecleri) -and (Get-Date) -lt $son) {
        Get-AjanSurecleri | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 500
    }
}

function Start-Ajan {
    if ($DenemePaketi) {
        Start-Process -FilePath (Join-Path $Hedef "UzakEkran.Agent.exe") -WorkingDirectory $Hedef -WindowStyle Hidden
    } else {
        Start-ScheduledTask -TaskName $AjanGorevi -ErrorAction SilentlyContinue
    }
}

function Copy-Israrla {
    # Kapanan ajanın exe'si bir süre daha kilitli kalabiliyor.
    param([string]$Kaynak, [string]$Yere)
    for ($deneme = 1; ; $deneme++) {
        try { Copy-Item -LiteralPath $Kaynak -Destination $Yere -Force; return }
        catch {
            if ($deneme -ge 30) { throw }
            Stop-Ajan
            Start-Sleep -Seconds 1
        }
    }
}

function New-Yedek {
    $gecici = "$yedek.yeni"
    Remove-Item -LiteralPath $gecici -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $gecici | Out-Null
    foreach ($ad in $Dosyalar) {
        $f = Join-Path $Hedef $ad
        if (-not (Test-Path -LiteralPath $f)) { continue }
        $k = Join-Path $gecici $ad
        Copy-Item -LiteralPath $f -Destination $k
        if ((Get-FileHash -LiteralPath $f).Hash -ne (Get-FileHash -LiteralPath $k).Hash) { throw "$ad yedeklenemedi" }
    }
    $gorev = Export-ScheduledTask -TaskName $AjanGorevi
    [IO.File]::WriteAllText((Join-Path $gecici "gorev.xml"), ($gorev -join "`r`n"), [Text.Encoding]::Unicode)
    Remove-Item -LiteralPath $yedek -Recurse -Force -ErrorAction SilentlyContinue
    Rename-Item -LiteralPath $gecici -NewName (Split-Path -Leaf $yedek)
}

function Restore-Yedek {
    Yaz "Önceki sürüm geri konuyor"
    Stop-Ajan
    foreach ($ad in $Dosyalar) {
        $k = Join-Path $yedek $ad
        if (Test-Path -LiteralPath $k) { Copy-Israrla $k (Join-Path $Hedef $ad) }
    }
    $ayar = Join-Path $Hedef "appsettings.json"
    if (Test-Path -LiteralPath $ayar) { Set-YalnizYonetici $ayar }
    $gorevXml = Join-Path $yedek "gorev.xml"
    if (Test-Path -LiteralPath $gorevXml) {
        Register-ScheduledTask -TaskName $AjanGorevi -Xml (Get-Content -Raw -LiteralPath $gorevXml) -Force | Out-Null
    }
    Start-Ajan
    if ($pencereAcikti) { Start-ScheduledTask -TaskName $PencereGorevi -ErrorAction SilentlyContinue }
}

function Get-Paket {
    # Release'e değil, master'daki CI koşusuna güvenilir: indirilen dosya o koşunun artifact'ı olmalı.
    param([string]$Surum, [int]$No, [string]$Zip)
    if ($DenemePaketi) { Copy-Item -LiteralPath $DenemePaketi -Destination $Zip; return }
    $api = "https://api.github.com/repos/$Depo"
    $h = @{ "User-Agent" = "uzak-ekran-guncelle"; "Accept" = "application/vnd.github+json" }
    $kosu = $null
    for ($sayfa = 1; $sayfa -le 5 -and -not $kosu; $sayfa++) {
        $yanit = Invoke-RestMethod -TimeoutSec 60 -Headers $h `
            -Uri "$api/actions/workflows/ci.yml/runs?branch=master&event=push&status=success&per_page=100&page=$sayfa"
        if (-not $yanit.workflow_runs) { break }
        $kosu = $yanit.workflow_runs | Where-Object {
            $_.run_number -eq $No -and $_.path -ceq ".github/workflows/ci.yml" -and $_.event -ceq "push" -and
            $_.head_branch -ceq "master" -and $_.head_repository.full_name -ceq $Depo -and $_.conclusion -ceq "success"
        } | Select-Object -First 1
    }
    if (-not $kosu) { throw "$Surum için başarılı bir master CI koşusu yok" }
    $sha = $kosu.head_sha
    $fark = Invoke-RestMethod -TimeoutSec 60 -Headers $h -Uri "$api/compare/$($sha)...master"
    if ($fark.merge_base_commit.sha -cne $sha) { throw "$sha master'da değil" }
    $cikti = (Invoke-RestMethod -TimeoutSec 60 -Headers $h -Uri "$api/actions/runs/$($kosu.id)/artifacts?per_page=100").artifacts |
        Where-Object { $_.name -ceq "uzakekran-agent-win-x64" } | Select-Object -First 1
    if (-not $cikti -or $cikti.digest -cnotmatch '^sha256:[0-9a-f]{64}$') { throw "CI paketinin özeti alınamadı" }

    Yaz "İndiriliyor: agent-v$Surum"
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 900 -OutFile $Zip `
        -Uri "https://github.com/$Depo/releases/download/agent-v$Surum/uzakekran-agent-$Surum.zip"
    $ozet = "sha256:" + (Get-FileHash -Algorithm SHA256 -LiteralPath $Zip).Hash.ToLowerInvariant()
    if ($ozet -cne $cikti.digest) { throw "İndirilen paket CI özetiyle eşleşmiyor" }
    Yaz "Paket doğrulandı (CI koşusu $No, commit $sha)"
}

function Expand-Paket {
    param([string]$Zip, [string]$Surum, [int]$No)
    $dis = Join-Path $indirme "dis"
    Expand-Archive -LiteralPath $Zip -DestinationPath $dis
    $ic = @(Get-ChildItem -LiteralPath $dis -Filter "UzakEkran-Agent-*-win-x64.zip")
    if ($ic.Count -ne 1) { throw "Pakette beklenen zip yok" }
    $paket = Join-Path $indirme "paket"
    Expand-Archive -LiteralPath $ic[0].FullName -DestinationPath $paket
    foreach ($ad in "UzakEkran.Agent.exe", "kur.ps1", "guncelle.ps1") {
        if (-not (Test-Path -LiteralPath (Join-Path $paket $ad))) { throw "Pakette $ad yok" }
    }
    if ((Get-SurumNo (Join-Path $paket "UzakEkran.Agent.exe")) -ne $No) { throw "Paketteki ajanın sürümü $Surum değil" }
    return $paket
}

function Invoke-Kurulum {
    param([string]$Paket, [string]$Kullanici)
    $arg = @("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", "`"$Paket\kur.ps1`"",
        "-Kaynak", "`"$Paket`"", "-Hedef", "`"$Hedef`"", "-Kullanici", "`"$Kullanici`"", "-Guncelleme")
    if ($DenemePaketi) { $arg += "-BaslatmaYok" }
    $p = Start-Process -FilePath $powershell -ArgumentList $arg -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $klasor "kur.log") -RedirectStandardError (Join-Path $klasor "kur-hata.log")
    $null = $p.Handle
    if (-not $p.WaitForExit($KurulumSiniriSn * 1000)) {
        & "$env:SystemRoot\System32\taskkill.exe" /T /F /PID $p.Id | Out-Null
        throw "Kurulum $KurulumSiniriSn saniyede bitmedi"
    }
    if ($p.ExitCode -ne 0) { throw "kur.ps1 hata verdi (kod $($p.ExitCode), ayrıntı guncelleme\kur-hata.log)" }
    if ($DenemePaketi) { Start-Ajan }
}

function Wait-Saglik {
    param([string]$Surum)
    $son = (Get-Date).AddSeconds($SaglikSiniriSn)
    while ((Get-Date) -lt $son) {
        $s = Read-Json $saglikYolu
        if ($s -and $s.version -ceq $Surum) {
            Start-Sleep -Seconds $KararlilikSn
            $surec = Get-Process -Id $s.pid -ErrorAction SilentlyContinue
            if (-not $surec -or -not $surec.Path -or -not $surec.Path.StartsWith($Hedef + "\", [StringComparison]::OrdinalIgnoreCase)) {
                throw "Yeni ajan ayakta kalmadı"
            }
            return
        }
        Start-Sleep -Seconds 2
    }
    throw "Yeni ajan $SaglikSiniriSn saniyede sunucuya bağlanmadı"
}

New-Item -ItemType Directory -Force -Path $klasor | Out-Null
$kilit = New-Object Threading.Mutex($false, "Global\UzakEkranGuncelle")
try { $alindi = $kilit.WaitOne(0) } catch [Threading.AbandonedMutexException] { $alindi = $true }
if (-not $alindi) { return }
$pencereAcikti = Test-PencereAcik
try {
    # Yarım kalan güncelleme (elektrik kesildi, bilgisayar yeniden başladı): yedeğe dön.
    $durum = Read-Json $durumYolu
    if ($durum -and $durum.asama -ceq "yedek-hazir") {
        Restore-Yedek
        Write-Json $durumYolu @{ asama = "bitti" }
        Write-Sonuc $durum.id $durum.version $durum.from "geri-alindi" "Güncelleme yarıda kesildi"
    }

    $istek = Read-Json $istekYolu
    if (-not $istek) { return }
    Remove-Item -LiteralPath $istekYolu -Force
    $id = [string]$istek.id
    $surum = [string]$istek.version
    if ($surum -cnotmatch '^1\.0\.[1-9][0-9]{0,4}$') { Yaz "Geçersiz sürüm isteği"; return }
    $no = [int]($surum.Split(".")[2])
    $yas = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - [long]$istek.time
    if ($yas -gt 600) { Yaz "Eski istek atlandı: $surum"; return }
    # Yeni ajan, sağlık denetimi sürerken önceki denemenin sonucunu bildirmesin.
    Remove-Item -LiteralPath $sonucYolu -Force -ErrorAction SilentlyContinue

    $exe = Join-Path $Hedef "UzakEkran.Agent.exe"
    $eskiNo = Get-SurumNo $exe
    $eski = "1.0.$eskiNo"
    Yaz "İstek: $eski -> $surum"
    try {
        if ($no -le $eskiNo) { throw "Kurulu sürüm $eski; daha eskiye ya da aynı sürüme dönülmez" }
        $gorev = Get-ScheduledTask -TaskName $AjanGorevi
        Remove-Item -LiteralPath $indirme -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Path $indirme | Out-Null
        $zip = Join-Path $indirme "artifact.zip"
        Get-Paket $surum $no $zip
        $paket = Expand-Paket $zip $surum $no
        New-Yedek
    } catch {
        Write-Sonuc $id $surum $eski "hata" $_.Exception.Message
        return
    }

    Write-Json $durumYolu @{ asama = "yedek-hazir"; id = $id; version = $surum; from = $eski }
    try {
        Remove-Item -LiteralPath $saglikYolu -Force -ErrorAction SilentlyContinue
        Invoke-Kurulum $paket $gorev.Principal.UserId
        Wait-Saglik $surum
    } catch {
        $neden = $_.Exception.Message
        Yaz "Güncelleme başarısız: $neden"
        Restore-Yedek
        Write-Json $durumYolu @{ asama = "bitti" }
        Write-Sonuc $id $surum $eski "geri-alindi" $neden
        return
    }
    Write-Json $durumYolu @{ asama = "bitti" }
    # Güncelleyicinin kendisi ancak yeni sürüm sağlam çıkınca yenilenir.
    Copy-Item -LiteralPath (Join-Path $paket "guncelle.ps1") -Destination (Join-Path $Hedef "guncelle.ps1") -Force
    Remove-Item -LiteralPath $indirme -Recurse -Force -ErrorAction SilentlyContinue
    Write-Sonuc $id $surum $eski "tamam" ""
} finally {
    $kilit.ReleaseMutex()
    $kilit.Dispose()
}
