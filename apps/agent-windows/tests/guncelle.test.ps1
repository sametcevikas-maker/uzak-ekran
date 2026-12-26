# guncelle.ps1'i gerçek kur.ps1 ile ve sahte bir ajanla dener: başarılı güncelleme, açılmayan,
# ayakta kalmayan ve takılan sürümden geri dönüş, eski sürüm isteği, yarıda kesilme.
# Yönetici Windows PowerShell 5.1 ister ve %ProgramFiles%\UzakEkran'ı kurup kaldırır: yalnız CI'da koşun.
param([Parameter(Mandatory = $true)][string]$Paket)
$ErrorActionPreference = "Stop"
$hedef = Join-Path $env:ProgramFiles "UzakEkran"
$klasor = Join-Path $hedef "guncelleme"
$exe = Join-Path $hedef "UzakEkran.Agent.exe"
$is = Join-Path $env:TEMP "uzakekran-guncelle-test"
Remove-Item -Recurse -Force $is -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $is | Out-Null

function New-Paket {
    # Davranış: saglam (saglik.json yazar ve çalışır), acilmaz (hemen çıkar), dayanmaz (yazıp çıkar)
    param([int]$No, [string]$Davranis)
    $k = Join-Path $is "paket-$No"
    New-Item -ItemType Directory -Force $k | Out-Null
    $kod = @"
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
[assembly: AssemblyFileVersion("1.0.$No.0")]
static class SahteAjan
{
    // Sabit değil: derleyici "erişilemeyen kod" uyarısını hata sayar.
    static readonly string Davranis = "$Davranis";
    static int Main(string[] args)
    {
        if (args.Length > 0) return 0;
        if (Davranis == "acilmaz") return 1;
        var ben = Process.GetCurrentProcess();
        var dir = Path.GetDirectoryName(ben.MainModule.FileName);
        File.WriteAllText(Path.Combine(dir, "guncelleme\\saglik.json"), "{\"version\":\"1.0.$No\",\"pid\":" + ben.Id + "}");
        if (Davranis == "dayanmaz") return 1;
        Thread.Sleep(600000);
        return 0;
    }
}
"@
    Add-Type -OutputType ConsoleApplication -OutputAssembly (Join-Path $k "UzakEkran.Agent.exe") -TypeDefinition $kod
    foreach ($f in "kur.ps1", "kur.cmd", "guncelle.ps1") { Copy-Item (Join-Path $Paket $f) $k }
    Set-Content (Join-Path $k "appsettings.json") '{"Agent":{}}' -Encoding Ascii
    return $k
}

function New-Artifact {
    # CI artifact'ı gibi: paket zip'ini içeren zip
    param([int]$No, [string]$Klasor)
    $ic = Join-Path $is "ic-$No"
    New-Item -ItemType Directory -Force $ic | Out-Null
    Compress-Archive -Path "$Klasor\*" -DestinationPath (Join-Path $ic "UzakEkran-Agent-1.0.$No-win-x64.zip") -Force
    $dis = Join-Path $is "artifact-$No.zip"
    Compress-Archive -Path "$ic\*" -DestinationPath $dis -Force
    return $dis
}

function Invoke-Guncelle {
    param([string]$Artifact, [string]$Surum, [int]$KurulumSiniri = 120)
    Remove-Item (Join-Path $klasor "sonuc.json") -ErrorAction SilentlyContinue
    if ($Surum) {
        $istek = @{ id = "test-$Surum"; version = $Surum; time = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() } | ConvertTo-Json -Compress
        Set-Content (Join-Path $klasor "istek.json") $istek -Encoding Ascii
    }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $hedef "guncelle.ps1") -Hedef $hedef `
        -DenemePaketi $Artifact -KurulumSiniriSn $KurulumSiniri -SaglikSiniriSn 45 -KararlilikSn 5 | ForEach-Object { Write-Host "  $_" }
    $s = Join-Path $klasor "sonuc.json"
    if (-not (Test-Path $s)) { throw "$Surum için sonuc.json yazılmadı" }
    return (Get-Content -Raw $s | ConvertFrom-Json)
}

function Assert-Durum {
    param($Sonuc, [string]$Durum, [int]$KuruluNo, [bool]$Calisiyor = $true)
    if ($Sonuc.state -cne $Durum) { throw "beklenen $Durum, gelen $($Sonuc.state): $($Sonuc.message)" }
    $no = (Get-Item $exe).VersionInfo.FileBuildPart
    if ($no -ne $KuruluNo) { throw "kurulu sürüm $no, beklenen $KuruluNo" }
    if ($Calisiyor -and -not (Get-Process -Name "UzakEkran.Agent" -ErrorAction SilentlyContinue)) { throw "ajan çalışmıyor" }
    Write-Host "OK: $Durum, kurulu 1.0.$no"
}

try {
    $ilk = New-Paket 1 "saglam"
    & (Join-Path $ilk "kur.ps1") -ControlPlaneUrl http://uzak-ekran-ci.invalid:8080 -KayitAnahtari ci-kayit-anahtari-0123456789 -BaslatmaYok
    $gorev = Get-ScheduledTask -TaskName "UzakEkran Guncelle"
    if ($gorev.Principal.UserId -notin "SYSTEM", "S-1-5-18") { throw "güncelleyici SYSTEM değil: $($gorev.Principal.UserId)" }
    foreach ($r in (Get-Acl $klasor).Access) {
        $sid = $r.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
        if ($sid -ne "S-1-5-18" -and $sid -ne "S-1-5-32-544") { throw "guncelleme klasöründe beklenmeyen izin: $($r.IdentityReference)" }
    }
    $kimlik = (Get-Content -Raw (Join-Path $hedef "appsettings.json") | ConvertFrom-Json).Agent.PrivateKey

    Write-Host "== sağlam sürüm"
    $a2 = New-Artifact 2 (New-Paket 2 "saglam")
    Assert-Durum (Invoke-Guncelle $a2 "1.0.2") "tamam" 2
    if ((Get-Content -Raw (Join-Path $hedef "appsettings.json") | ConvertFrom-Json).Agent.PrivateKey -cne $kimlik) { throw "güncellemede kimlik değişti" }

    Write-Host "== eski sürüm isteği"
    Assert-Durum (Invoke-Guncelle $a2 "1.0.2") "hata" 2

    Write-Host "== numarası uymayan paket"
    Assert-Durum (Invoke-Guncelle $a2 "1.0.3") "hata" 2

    Write-Host "== açılmayan sürüm"
    Assert-Durum (Invoke-Guncelle (New-Artifact 3 (New-Paket 3 "acilmaz")) "1.0.3") "geri-alindi" 2

    Write-Host "== ayakta kalmayan sürüm"
    Assert-Durum (Invoke-Guncelle (New-Artifact 4 (New-Paket 4 "dayanmaz")) "1.0.4") "geri-alindi" 2

    Write-Host "== takılan kurulum"
    $takilan = New-Paket 5 "saglam"
    Set-Content (Join-Path $takilan "kur.ps1") "param([string]`$Kaynak,[string]`$Hedef,[string]`$Kullanici,[switch]`$Guncelleme,[switch]`$BaslatmaYok)`r`nStart-Sleep -Seconds 600" -Encoding Ascii
    Assert-Durum (Invoke-Guncelle (New-Artifact 5 $takilan) "1.0.5" 20) "geri-alindi" 2

    Write-Host "== yarıda kesilen güncelleme"
    Get-Process -Name "UzakEkran.Agent" -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    Copy-Item (Join-Path $is "paket-3\UzakEkran.Agent.exe") $exe -Force
    Set-Content (Join-Path $klasor "durum.json") '{"asama":"yedek-hazir","id":"test-kesik","version":"1.0.9","from":"1.0.2"}' -Encoding Ascii
    Assert-Durum (Invoke-Guncelle $a2 "") "geri-alindi" 2
    "guncelle.ps1 testi geçti"
}
finally {
    Get-Content (Join-Path $klasor "guncelle.log") -ErrorAction SilentlyContinue
    Get-Content (Join-Path $klasor "kur-hata.log") -ErrorAction SilentlyContinue
    if (Test-Path (Join-Path $hedef "kur.ps1")) { & (Join-Path $hedef "kur.ps1") -Kaldir }
    if (Get-ScheduledTask -TaskName "UzakEkran Guncelle" -ErrorAction SilentlyContinue) { throw "güncelleyici görevi silinmedi" }
}
