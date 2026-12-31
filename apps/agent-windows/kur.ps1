<#
.SYNOPSIS
  Uzak Ekran Windows ajanını bu bilgisayara kurar, günceller ya da kaldırır.

.DESCRIPTION
  Paketin (UzakEkran-Agent-<sürüm>-win-x64.zip) açıldığı klasörden çalıştırın; kur.cmd
  aynı şeyi çift tıkla yapar. Yönetici izni ister (yoksa kendini yükseltir).

  Kurulum:
  1. UzakEkran.Agent.exe ve meshctl.exe %ProgramFiles%\UzakEkran altına kopyalanır.
     Klasör korumalıdır (yalnız yöneticiler yazabilir): ajan yönetici olarak çalıştığı
     için başka bir kullanıcı exe'yi değiştirememeli.
  2. appsettings.json hazırlanır: varsa kurulu olan korunur (güncelleme), yoksa paketteki
     şablondan yazılır. Bilgisayar kimliği (NodeId) ve ECDSA P-256 anahtar çifti yoksa
     üretilir; control plane adresi, kayıt anahtarı ve video yüksekliği verildiyse yazılır.
  3. "UzakEkran Ajan" zamanlanmış görevi kurulur: bu kullanıcı oturum açınca ajan en
     yüksek yetkiyle (mesh VPN yönetici ister) ve kullanıcının masaüstünde başlar (ekran
     yakalama ve pano kullanıcı oturumunda çalışır; Windows servisi olarak çalışmaz).
     Ajan kapanırsa başlatıcı onu yeniden açar.
  4. "UzakEkran Guncelle" görevi kurulur: panelden "Güncelle" denince guncelle.ps1'i SYSTEM
     olarak çalıştırır (docs/adr/008).
  5. Panelin penceresi kurulur (docs/adr/015): Başlat menüsüne "Uzak Ekran" kısayolu ve
     "UzakEkran Pencere" görevi. Pencere yönetici yetkisi olmadan çalışır; bir kez
     açıldıktan sonra oturum açılınca saatin yanında başlar, aramalar pencere kapalıyken de çalar.
  6. Ajan hemen başlatılır ve sunucuya kaydı denenir.

  Loglar: %ProgramData%\UzakEkran\Logs\ajan.log (her açılışta öncekisi ajan-onceki.log
  olur; ajan-onceki-2.log ... ajan-onceki-5.log daha eskileridir).

.EXAMPLE
  .\kur.ps1 -ControlPlaneUrl http://sunucu:8080 -KayitAnahtari <anahtar>
  İlk kurulum. <anahtar>: panelde "Cihaz Kaydı" sayfasından alınan tek kullanımlık anahtar
  (UZK-...) ya da sunucudaki UZEK_ENROLLMENT_KEY.

.EXAMPLE
  .\kur.ps1 -ControlPlaneUrl http://sunucu:8080 -Eposta ornek@ornek.com
  Kayıt anahtarı yerine panel hesabıyla kurulum: hesabın şifresini sorar ve bilgisayarı o
  hesabın firmasına ekler. Aynı hesapla eklenen bilgisayarlar birbirine izin istemeden bağlanır.
  Başka bir hesapta kayıtlı bilgisayarı taşımak için önce onu o hesabın panelinden silin.

.EXAMPLE
  .\kur.ps1 -ControlPlaneUrl http://sunucu:8080 -AnahtarDosyasi \\sunucu\paylasim\.env -MaxVideoHeight 720
  Kayıt anahtarını control plane'in .env dosyasından (UZEK_ENROLLMENT_KEY) okur;
  zayıf işlemcili bilgisayarda görüntüyü 720p kodlar.

.EXAMPLE
  .\kur.ps1
  Güncelleme: yeni paketin klasöründen çalıştırın; ayarlar ve kimlik korunur.

.EXAMPLE
  .\kur.ps1 -Durdur      # ajanı durdurur, pencere açık kalır (oturum yeniden açılınca yine başlar)
  .\kur.ps1 -Baslat      # ajanı başlatır
  .\kur.ps1 -Kaldir      # görevi, ajanı ve %ProgramFiles%\UzakEkran klasörünü kaldırır
#>
param(
    [string]$ControlPlaneUrl = "",
    [string]$KayitAnahtari = "",
    # UZEK_ENROLLMENT_KEY=... satırı olan bir dosya (control plane'in .env'i)
    [string]$AnahtarDosyasi = "",
    # Panel hesabının e-postası: şifresi sorulur, kayıt anahtarı sunucudan alınır
    [string]$Eposta = "",
    # 0: değiştirme. 720: zayıf işlemcide daha akıcı görüntü.
    [int]$MaxVideoHeight = 0,
    [string]$NodeId = "",
    # Başka bir ajanın appsettings.json'u: NodeId ve anahtar çifti oradan alınır (kimliği koru)
    [string]$KimlikKaynagi = "",
    [string]$Kaynak = "",
    [string]$Hedef = "",
    # Başka klasörden çalışan UzakEkran ajanlarını durdur (yoksa kurulum durur: aynı anda tek ajan çalışabilir)
    [switch]$DigerAjanlariDurdur,
    [switch]$BaslatmaYok,
    [switch]$Durdur,
    [switch]$Baslat,
    [switch]$Kaldir,
    # Ajan görevinin çalışacağı kullanıcı (varsayılan: betiği çalıştıran)
    [string]$Kullanici = "",
    # guncelle.ps1 verir: güncelleyiciye ve görevine dokunulmaz, kayıt denemesi yapılmaz
    [switch]$Guncelleme
)
$ErrorActionPreference = "Stop"
$GorevAdi = "UzakEkran Ajan"
$FirewallKuralAdi = "UzakEkran Ajan"
$GuncelleyiciGorevAdi = "UzakEkran Guncelle"
$PencereGorevAdi = "UzakEkran Pencere"
$PencereKisayolu = Join-Path ([Environment]::GetFolderPath("CommonPrograms")) "Uzak Ekran.lnk"

# PowerShell 5.1'de $PSScriptRoot param varsayılanında boş kalabiliyor.
$betikYolu = $MyInvocation.MyCommand.Path
if (-not $Kaynak) { $Kaynak = Split-Path -Parent $betikYolu }
if (-not $Hedef) { $Hedef = Join-Path $env:ProgramFiles "UzakEkran" }
$logKlasoru = Join-Path $env:ProgramData "UzakEkran\Logs"

function Test-Yonetici {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Yonetici)) {
    Write-Host "Yönetici izni gerekiyor; izin penceresi açılıyor..."
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-NoExit", "-File", "`"$betikYolu`"")
    foreach ($p in $PSBoundParameters.GetEnumerator()) {
        if ($p.Value -is [switch]) {
            if ($p.Value.IsPresent) { $argList += "-$($p.Key)" }
        } else {
            $argList += "-$($p.Key)"
            $argList += "`"$($p.Value)`""
        }
    }
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList $argList
    return
}

# İçinde özel anahtar ve kayıt anahtarı olan dosya (appsettings.json ve her kopyası):
# yalnız SYSTEM ve Administrators okusun, klasörden izin devralınmasın. Copy-Item kopyayı
# klasörün izinleriyle (Users okuyabilir) oluşturur; kopyalardan sonra bu çağrılmalı.
function Set-GizliDosya {
    param([string]$Yol)
    $acl = New-Object Security.AccessControl.FileSecurity
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule (New-Object Security.Principal.SecurityIdentifier "S-1-5-18"), "FullControl", "Allow"))
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule (New-Object Security.Principal.SecurityIdentifier "S-1-5-32-544"), "FullControl", "Allow"))
    Set-Acl -Path $Yol -AclObject $acl
}

function Get-AjanSurecleri {
    param([string]$Klasor)
    Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and ($_.ProcessName -eq "UzakEkran.Agent" -or $_.ProcessName -eq "meshd") -and
        (-not $Klasor -or $_.Path.StartsWith($Klasor + "\", [StringComparison]::OrdinalIgnoreCase))
    }
}

function Get-Baslaticilar {
    # Bu kurulumun başlatıcısını çalıştıran powershell süreçleri
    $baslatici = Join-Path $Hedef "baslat.ps1"
    Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($baslatici, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
}

# Panelin penceresi: aynı exe, "panel" komutuyla.
function Get-PencereSurecleri {
    Get-CimInstance Win32_Process -Filter "Name = 'UzakEkran.Agent.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Hedef + "\", [StringComparison]::OrdinalIgnoreCase) -and
            $_.CommandLine -match '\.exe"?\s+panel(\s|$)'
        }
}

function Stop-Ajan {
    # Dosyalar değişecekse pencere de kapanmalı: aynı exe'yi kullanır.
    param([switch]$PencereKalsin)
    $kalan = @()
    if ($PencereKalsin) { $kalan = @(Get-PencereSurecleri | ForEach-Object { $_.ProcessId }) }
    function Get-Durdurulacak { Get-AjanSurecleri -Klasor $Hedef | Where-Object { $kalan -notcontains $_.Id } }
    $gorev = Get-ScheduledTask -TaskName $GorevAdi -ErrorAction SilentlyContinue
    if ($gorev) { Stop-ScheduledTask -TaskName $GorevAdi -ErrorAction SilentlyContinue }
    # Önce başlatıcı (yoksa ajanı yeniden açar), sonra ajan; meshd ajanla birlikte kapanır.
    Get-Baslaticilar | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-Durdurulacak | Where-Object { $_.ProcessName -eq "UzakEkran.Agent" } |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    $son = (Get-Date).AddSeconds(15)
    while ((Get-Durdurulacak) -and (Get-Date) -lt $son) { Start-Sleep -Milliseconds 500 }
    Get-Durdurulacak | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
}

function Start-Ajan {
    Start-ScheduledTask -TaskName $GorevAdi
    Write-Host "Ajan başlatıldı. Log: $logKlasoru\ajan.log"
}

if ($Durdur) {
    Stop-Ajan -PencereKalsin
    Write-Host "Ajan durduruldu. Oturum yeniden açılınca yine başlar; hemen başlatmak için: .\kur.ps1 -Baslat"
    return
}
if ($Baslat) {
    if (-not (Get-ScheduledTask -TaskName $GorevAdi -ErrorAction SilentlyContinue)) { throw "'$GorevAdi' görevi yok: önce kurun." }
    Start-Ajan
    return
}

if ($Kaldir) {
    Stop-Ajan
    $exe = Join-Path $Hedef "UzakEkran.Agent.exe"
    if (Test-Path $exe) {
        # Explorer "Gönder" menüsü kullanıcıya ait; bu kullanıcı için kaldırılır.
        Start-Process -FilePath $exe -ArgumentList "shell-uninstall" -Wait -WindowStyle Hidden -ErrorAction SilentlyContinue
    }
    Unregister-ScheduledTask -TaskName $GorevAdi -Confirm:$false -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $GuncelleyiciGorevAdi -Confirm:$false -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $PencereGorevAdi -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item $PencereKisayolu -ErrorAction SilentlyContinue
    # Pencerenin ayarları ve paneldeki oturumu da kullanıcıya ait; bu kullanıcınınki silinir.
    Remove-Item -Recurse -Force (Join-Path $env:LOCALAPPDATA "UzakEkran") -ErrorAction SilentlyContinue
    Get-NetFirewallRule -DisplayName $FirewallKuralAdi -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    # meshd'nin mesh bağdaştırıcısı için eklediği kurallar (apps/meshd/ostun/firewall.go)
    Get-NetFirewallRule -Name "UzakEkran-Mesh-*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    $yedek = Join-Path $env:ProgramData "UzakEkran\appsettings-kaldirilan-$(Get-Date -Format yyyyMMdd-HHmmss).json"
    $ayar = Join-Path $Hedef "appsettings.json"
    if (Test-Path $ayar) {
        New-Item -ItemType Directory -Force -Path (Split-Path $yedek) | Out-Null
        Copy-Item $ayar $yedek
        Set-GizliDosya $yedek
        Write-Host "Ayarlar (kimlik dahil) saklandı: $yedek  (yeniden kurarken -KimlikKaynagi ile verilebilir)"
    }
    Remove-Item -Recurse -Force $Hedef -ErrorAction SilentlyContinue
    Write-Host "Kaldırıldı. Mesh durum klasörü (%ProgramData%\UzakEkranMesh) ve loglar duruyor."
    Write-Host "Bilgisayarı paneldeki listeden de silebilirsiniz."
    return
}

# ---------------------------------------------------------------- kurulum / güncelleme

$kaynakExe = Join-Path $Kaynak "UzakEkran.Agent.exe"
if (-not (Test-Path $kaynakExe)) { throw "$kaynakExe yok: kur.ps1'i paketin açıldığı klasörden çalıştırın." }

# Aynı anda tek ajan çalışabilir (Global\UzakEkranAgentSingleInstance).
$digerleri = @(Get-AjanSurecleri | Where-Object {
    $_.ProcessName -eq "UzakEkran.Agent" -and -not $_.Path.StartsWith($Hedef + "\", [StringComparison]::OrdinalIgnoreCase) })
if ($digerleri.Count -gt 0) {
    $digerleri | ForEach-Object { Write-Host ("Başka bir ajan çalışıyor: PID {0} {1}" -f $_.Id, $_.Path) }
    if (-not $DigerAjanlariDurdur) {
        throw "Önce o ajanı kapatın ya da -DigerAjanlariDurdur ile çalıştırın (o ajanı otomatik başlatan görev/servis varsa onu da kapatın)."
    }
    $digerleri | ForEach-Object { Stop-Process -Id $_.Id -Force }
    Start-Sleep -Seconds 2
}

if ($AnahtarDosyasi) {
    $satir = Get-Content $AnahtarDosyasi | Where-Object { $_ -cmatch '^\s*UZEK_ENROLLMENT_KEY\s*=' } | Select-Object -Last 1
    if (-not $satir) { throw "$AnahtarDosyasi içinde UZEK_ENROLLMENT_KEY yok." }
    $KayitAnahtari = ($satir -replace '^\s*UZEK_ENROLLMENT_KEY\s*=\s*', '').Trim().Trim('"').Trim("'")
    if (-not $KayitAnahtari) { throw "$AnahtarDosyasi içinde UZEK_ENROLLMENT_KEY boş." }
}

function Invoke-Sunucu {
    param([string]$Adres, $Govde, [string]$Jeton = "")
    $baslik = @{}
    if ($Jeton) { $baslik["Authorization"] = "Bearer $Jeton" }
    # Bayt olarak: PowerShell 5.1 metin gövdeyi UTF-8 göndermez, şifredeki Türkçe harf bozulurdu.
    $bayt = [Text.Encoding]::UTF8.GetBytes(($Govde | ConvertTo-Json -Compress))
    return Invoke-RestMethod -Method Post -Uri $Adres -Headers $baslik -ContentType "application/json; charset=utf-8" -Body $bayt -TimeoutSec 30
}

function Get-HesapAnahtari {
    # Panel hesabıyla giriş yapar ve bu bilgisayar için tek kullanımlık bir kayıt anahtarı alır.
    # Şifre hiçbir yere yazılmaz; parametre de değildir (komut geçmişinde ve süreç listesinde kalırdı).
    param([string]$Sunucu, [string]$Posta)
    $gizli = Read-Host "$Posta hesabının panel şifresi" -AsSecureString
    $sifre = (New-Object Net.NetworkCredential("", $gizli)).Password
    # PowerShell 5.1 TLS 1.2'yi kendiliğinden kullanmayabilir.
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $adim = "giriş"
    try {
        $oturum = Invoke-Sunucu "$Sunucu/api/v1/auth/login" @{ email = $Posta; password = $sifre }
        $adim = "kod"
        # İki adımlı giriş açıksa şifre yalnız bir bilet verir (ADR-022).
        while ($oturum.PSObject.Properties["ticket"]) {
            $girilen = Read-Host "Telefonunuzdaki uygulamanın kodu (ya da bir kurtarma kodu)"
            try {
                $oturum = Invoke-Sunucu "$Sunucu/api/v1/auth/login/code" @{ ticket = $oturum.ticket; code = $girilen }
            } catch {
                $yanit = $_.Exception.PSObject.Properties["Response"]
                if (-not $girilen -or -not $yanit -or -not $yanit.Value -or [int]$yanit.Value.StatusCode -ne 400) { throw }
                Write-Host "Kod yanlış ya da daha önce kullanıldı. Uygulamada yeni kod çıkınca onu yazın."
            }
        }
        $adim = "anahtar"
        $anahtar = Invoke-Sunucu "$Sunucu/api/v1/enrollment-keys" @{ label = [string]$env:COMPUTERNAME; expires_in = 3600 } $oturum.access_token
    } catch {
        $yanit = $_.Exception.PSObject.Properties["Response"]
        $kod = if ($yanit -and $yanit.Value) { [int]$yanit.Value.StatusCode } else { 0 }
        $neden = switch ("$adim $kod") {
            "giriş 401" { "e-posta ya da şifre hatalı." }
            "giriş 429" { "çok fazla hatalı deneme yapıldı; 15 dakika sonra, olmazsa yarın yeniden deneyin." }
            "kod 400" { "kod girilmedi." }
            "kod 410" { "süre doldu; komutu yeniden çalıştırın." }
            "kod 429" { "bugün çok fazla yanlış kod yazıldı; yarın yeniden deneyin ya da panelden şifrenizi değiştirin." }
            "anahtar 403" { "bu hesap bilgisayar ekleyemez; firmanızın yöneticisinden kayıt anahtarı isteyin." }
            "anahtar 409" { "sunucuda kalıcı depolama kapalı; tek kullanımlık anahtar verilemiyor." }
            "anahtar 422" { "bu hesap en çok kaç bilgisayar ekleyebiliyorsa o kadarını eklemiş; önce panelden kullanmadığınız birini silin." }
            default { $_.Exception.Message }
        }
        throw "$Posta ile bilgisayar eklenemedi: $neden"
    }
    # Zaten kayıtlı bilgisayar anahtarı kullanmaz, bulunduğu hesapta kalır.
    Write-Host "Giriş yapıldı. Bu bilgisayar sunucuda kayıtlı değilse $Posta hesabına eklenecek."
    return [string]$anahtar.key
}

# Ajan durdurulmadan önce: şifre yanlışsa kurulu olan çalışmaya devam eder.
if ($Eposta) {
    $sunucu = $ControlPlaneUrl
    $kuruluAyar = Join-Path $Hedef "appsettings.json"
    if (-not $sunucu -and (Test-Path $kuruluAyar)) {
        $sunucu = [string](Get-Content -Raw -Encoding UTF8 $kuruluAyar | ConvertFrom-Json).Agent.ControlPlaneUrl
    }
    if (-not $sunucu) { throw "Control plane adresi yok: -ControlPlaneUrl http://sunucu:8080 verin." }
    $KayitAnahtari = Get-HesapAnahtari -Sunucu $sunucu.TrimEnd("/") -Posta $Eposta.Trim()
}

$pencereAcikti = @(Get-PencereSurecleri).Count -gt 0
Stop-Ajan

# Klasör: SYSTEM ve Administrators tam denetim, Users okuma/çalıştırma, devralma yok.
function Set-KorumaliKlasor {
    param([string]$Yol, [bool]$KullaniciOkur = $true)
    New-Item -ItemType Directory -Force -Path $Yol | Out-Null
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $miras = [Security.AccessControl.InheritanceFlags]"ContainerInherit, ObjectInherit"
    $yay = [Security.AccessControl.PropagationFlags]::None
    $sistem = New-Object Security.Principal.SecurityIdentifier "S-1-5-18"
    $yoneticiler = New-Object Security.Principal.SecurityIdentifier "S-1-5-32-544"
    $kullanicilar = New-Object Security.Principal.SecurityIdentifier "S-1-5-32-545"
    $acl.SetOwner($yoneticiler)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule $sistem, "FullControl", $miras, $yay, "Allow"))
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule $yoneticiler, "FullControl", $miras, $yay, "Allow"))
    if ($KullaniciOkur) {
        $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule $kullanicilar, "ReadAndExecute", $miras, $yay, "Allow"))
    }
    Set-Acl -Path $Yol -AclObject $acl
}

Set-KorumaliKlasor -Yol $Hedef
# Ajan yönetici olarak log yazar: kullanıcılar log klasörüne dosya (ör. bağlantı) koyamamalı.
Set-KorumaliKlasor -Yol $logKlasoru
# Güncelleme isteği, indirme ve yedek (içinde özel anahtar var): yalnız SYSTEM ve yöneticiler.
Set-KorumaliKlasor -Yol (Join-Path $Hedef "guncelleme") -KullaniciOkur $false

# Kurulu klasördeki kur.ps1 ile çalıştırılınca yalnız ayarlar ve görev yenilenir.
$ayniKlasor = [string]::Equals((Resolve-Path $Kaynak).Path.TrimEnd("\"), $Hedef.TrimEnd("\"), [StringComparison]::OrdinalIgnoreCase)
# Kapanan ajanın exe'si bir süre daha kilitli kalabiliyor (sahada güncelleme "dosya kullanımda"
# ile durdu; ör. virüs tarayıcısı ya da yeniden açan bir başlatıcı): kapatıp yeniden dene.
function Copy-Kilitliyse {
    param([string]$Dosya)
    for ($deneme = 1; ; $deneme++) {
        try { Copy-Item $Dosya $Hedef -Force -ErrorAction Stop; return }
        catch {
            if ($deneme -ge 30) { throw }
            if ($deneme -eq 1) { Write-Host ("{0} kullanımda, ajanın kapanması bekleniyor..." -f (Split-Path -Leaf $Dosya)) }
            Stop-Ajan
            Start-Sleep -Seconds 1
        }
    }
}

if (-not $ayniKlasor) {
    Copy-Kilitliyse $kaynakExe
    $ekler = @("meshctl.exe", "kur.ps1", "kur.cmd")
    # Güncellemede guncelle.ps1'i yeni sürüm sağlam çıkınca güncelleyici kendisi yeniler.
    if (-not $Guncelleme) { $ekler += "guncelle.ps1" }
    foreach ($ek in $ekler) {
        $f = Join-Path $Kaynak $ek
        if (Test-Path $f) { Copy-Kilitliyse $f }
    }
}
Get-ChildItem $Hedef -File | Unblock-File -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- appsettings.json

function Set-Alan {
    # JSON anahtarları büyük/küçük harf duyarsız (sihirbaz "nodeId" yazar): varsa onu değiştir.
    param($Nesne, [string]$Ad, $Deger)
    $p = $Nesne.PSObject.Properties[$Ad]
    if ($p) { $p.Value = $Deger } else { $Nesne | Add-Member -NotePropertyName $Ad -NotePropertyValue $Deger }
}
function Get-Alan {
    param($Nesne, [string]$Ad)
    if ($null -eq $Nesne) { return $null }
    $p = $Nesne.PSObject.Properties[$Ad]
    if ($p) { return $p.Value }
    return $null
}
function Get-AltNesne {
    param($Nesne, [string]$Ad)
    $v = Get-Alan $Nesne $Ad
    if ($null -eq $v) {
        $v = [pscustomobject]@{}
        Set-Alan $Nesne $Ad $v
    }
    return $v
}

function Test-GecerliAnahtar {
    # Sihirbazın yazdığı biçim: base64 SEC1 (ECPrivateKey) ya da PKCS#8, P-256.
    param([string]$Deger)
    if (-not $Deger) { return $false }
    try { $der = [Convert]::FromBase64String($Deger) } catch { return $false }
    return ($der.Length -ge 100 -and $der[0] -eq 0x30)
}

function ConvertTo-AnahtarDer {
    # P-256 noktası (X, Y) ve özel sayı (d) -> base64 SEC1 ECPrivateKey ve SubjectPublicKeyInfo
    param([byte[]]$X, [byte[]]$Y, [byte[]]$D)
    if ($X.Length -ne 32 -or $Y.Length -ne 32 -or $D.Length -ne 32) { throw "P-256 anahtar uzunluğu hatalı" }
    $p256 = [byte[]](0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07)
    $ecPublicKey = [byte[]](0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01)
    $nokta = [byte[]](@(0x04) + $X + $Y)
    $sec1 = [byte[]](@(0x30, 0x77, 0x02, 0x01, 0x01, 0x04, 0x20) + $D + @(0xa0, 0x0a) + $p256 +
        @(0xa1, 0x44, 0x03, 0x42, 0x00) + $nokta)
    $spki = [byte[]](@(0x30, 0x59, 0x30, 0x13) + $ecPublicKey + $p256 + @(0x03, 0x42, 0x00) + $nokta)
    return @{ Private = [Convert]::ToBase64String($sec1); Public = [Convert]::ToBase64String($spki) }
}

function New-AnahtarCifti {
    # .NET Framework'te (PowerShell 5.1) ExportECPrivateKey yok: CNG ile P-256 üretip
    # DER'i elle yazar; ajan bunu ImportECPrivateKey ile okur (sihirbazın biçimi).
    $prm = New-Object Security.Cryptography.CngKeyCreationParameters
    $prm.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    # Adsız (kalıcı olmayan) anahtar. PowerShell $null'u metne "" diye geçirir; "" adlı anahtar
    # kullanıcının anahtar deposunda kalır ve ikinci üretim "Object already exists" ile düşerdi.
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $prm)
    try {
        $blob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
    } finally { $key.Dispose() }
    # BCRYPT_ECCKEY_BLOB: magic(4) cbKey(4) X(32) Y(32) d(32)
    if ($blob.Length -ne 104) { throw "Beklenmeyen anahtar biçimi ($($blob.Length) bayt)" }
    return ConvertTo-AnahtarDer -X $blob[8..39] -Y $blob[40..71] -D $blob[72..103]
}

$ayarYolu = Join-Path $Hedef "appsettings.json"
# Adı -Guncelleme parametresinden ayrı olmalı: PowerShell büyük/küçük harf ayırmaz.
$mevcutKurulum = Test-Path $ayarYolu
$sablon = if ($mevcutKurulum) { $ayarYolu } else { Join-Path $Kaynak "appsettings.json" }
if (-not (Test-Path $sablon)) { throw "$sablon yok." }
$kok = Get-Content -Raw -Encoding UTF8 $sablon | ConvertFrom-Json
$ajan = Get-AltNesne $kok "Agent"

if ($KimlikKaynagi) {
    $kk = Get-Content -Raw -Encoding UTF8 $KimlikKaynagi | ConvertFrom-Json
    $kka = Get-Alan $kk "Agent"
    if (-not (Test-GecerliAnahtar (Get-Alan $kka "PrivateKey"))) { throw "$KimlikKaynagi içinde geçerli PrivateKey yok." }
    Set-Alan $ajan "NodeId" (Get-Alan $kka "NodeId")
    Set-Alan $ajan "PrivateKey" (Get-Alan $kka "PrivateKey")
    Set-Alan $ajan "PublicKey" (Get-Alan $kka "PublicKey")
    Write-Host "Kimlik alındı: $(Get-Alan $kka 'NodeId')"
}

$mevcutNode = [string](Get-Alan $ajan "NodeId")
if ($NodeId) {
    Set-Alan $ajan "NodeId" $NodeId
} elseif (-not $mevcutNode -or $mevcutNode -eq "test-node-001") {
    # Kurulum sihirbazıyla aynı biçim
    Set-Alan $ajan "NodeId" ("PC{0}-{1}" -f $env:COMPUTERNAME, [Guid]::NewGuid().ToString().Substring(0, 8))
}

if (-not (Test-GecerliAnahtar ([string](Get-Alan $ajan "PrivateKey")))) {
    $cift = New-AnahtarCifti
    Set-Alan $ajan "PrivateKey" $cift.Private
    Set-Alan $ajan "PublicKey" $cift.Public
    Write-Host "Yeni anahtar çifti üretildi (ECDSA P-256)."
}

# Eski kur.ps1'in "" adıyla bıraktığı anahtarı kullanıcının yükseltilmemiş programları da
# okuyabilir. Bu ajanın anahtarının kopyasıysa sil.
try {
    if ([Security.Cryptography.CngKey]::Exists("")) {
        $artik = [Security.Cryptography.CngKey]::Open("")
        $nokta = $artik.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
        $spki = [Convert]::FromBase64String([string](Get-Alan $ajan "PublicKey"))
        if ($nokta.Length -eq 72 -and $spki.Length -ge 64 -and
            [Convert]::ToBase64String([byte[]]$nokta[8..71]) -ceq [Convert]::ToBase64String([byte[]]$spki[($spki.Length - 64)..($spki.Length - 1)])) {
            $artik.Delete()
            Write-Host "Eski kurulumun anahtar kopyası silindi."
        } else {
            $artik.Dispose()
        }
    }
} catch {
    Write-Warning "Eski anahtar kopyası denetlenemedi: $($_.Exception.Message)"
}

if ($ControlPlaneUrl) { Set-Alan $ajan "ControlPlaneUrl" $ControlPlaneUrl.TrimEnd("/") }
$url = [string](Get-Alan $ajan "ControlPlaneUrl")
if (-not $url -or $url -cmatch '^https?://(localhost|127\.0\.0\.1)(:|/|$)') {
    throw "Control plane adresi yok: -ControlPlaneUrl http://sunucu:8080 verin."
}
if ($KayitAnahtari) { Set-Alan $ajan "EnrollmentKey" $KayitAnahtari.Trim() }
if (-not [string](Get-Alan $ajan "EnrollmentKey")) {
    Write-Warning "Kayıt anahtarı yok: bu bilgisayar sunucuda kayıtlı değilse kayıt reddedilir. Panelde 'Cihaz Kaydı' sayfasından anahtar alıp -KayitAnahtari ile ya da panel hesabınızı -Eposta ile verin."
}
if ($MaxVideoHeight -gt 0) { Set-Alan (Get-AltNesne $ajan "Network") "MaxVideoHeight" $MaxVideoHeight }

# Ajanın konsol logu her şeyi (Trace) yazar; günlük kullanımda Information yeter.
# Ayrıntı gerekirse burada "Default": "Debug" yapın (ajan dosyayı canlı okur).
$logging = Get-AltNesne $kok "Logging"
$logLevel = Get-AltNesne $logging "LogLevel"
if (-not (Get-Alan $logLevel "Default")) { Set-Alan $logLevel "Default" "Information" }

$json = $kok | ConvertTo-Json -Depth 32
if ($mevcutKurulum) {
    Copy-Item $ayarYolu "$ayarYolu.onceki" -Force
    Set-GizliDosya "$ayarYolu.onceki"
}
[IO.File]::WriteAllText($ayarYolu, $json, (New-Object Text.UTF8Encoding $false))
# İçinde özel anahtar ve kayıt anahtarı var: yalnız SYSTEM ve yöneticiler okusun.
Set-GizliDosya $ayarYolu
# Önceki sürümlerin bıraktığı ya da elle alınan ayar kopyaları (appsettings.json.onceki,
# appsettings.oncesi-*.json, kaldırmadan kalan appsettings-kaldirilan-*.json) aynı korumayı alsın:
# eski kur.ps1 bunları Users okuyabilecek izinlerle bırakıyordu.
foreach ($klasor in @($Hedef, (Join-Path $env:ProgramData "UzakEkran"))) {
    if (Test-Path $klasor) {
        Get-ChildItem -Path $klasor -File -Filter "appsettings*" -ErrorAction SilentlyContinue |
            ForEach-Object {
                try { Set-GizliDosya $_.FullName }
                catch { Write-Warning "İzinler kısıtlanamadı: $($_.FullName): $($_.Exception.Message)" }
            }
    }
}

# ---------------------------------------------------------------- başlatıcı + görev

$baslatici = @'
# Uzak Ekran ajan başlatıcısı (kur.ps1 yazar). Ajanı başlatır, logunu dosyaya yönlendirir,
# kapanırsa yeniden açar. Ajan aynı anda tek kopya çalışır; başkası çalışıyorsa çıkar.
$ErrorActionPreference = "Continue"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir "UzakEkran.Agent.exe"
$logDir = Join-Path $env:ProgramData "UzakEkran\Logs"
$log = Join-Path $logDir "ajan.log"
$cikis = Join-Path $logDir "ajan-cikis.log"
$olay = Join-Path $logDir "baslatici.log"
$hizliHata = 0
while ($true) {
    if (Test-Path $log) {
        # Son beş açılışın logu durur: ajan-onceki.log en yenisi, ajan-onceki-5.log en eskisi.
        $adlar = @("ajan-onceki.log") + (2..5 | ForEach-Object { "ajan-onceki-$_.log" })
        for ($i = 4; $i -gt 0; $i--) {
            $yeni = Join-Path $logDir $adlar[$i - 1]
            if (Test-Path $yeni) { Move-Item -Force $yeni (Join-Path $logDir $adlar[$i]) }
        }
        Move-Item -Force $log (Join-Path $logDir $adlar[0])
    }
    if (Test-Path $cikis) { Move-Item -Force $cikis (Join-Path $logDir "ajan-cikis-onceki.log") }
    $basla = Get-Date
    Add-Content -Path $olay -Value ("{0} ajan başlıyor" -f (Get-Date -Format s))
    $p = Start-Process -FilePath $exe -WorkingDirectory $dir -NoNewWindow -PassThru `
        -RedirectStandardError $log -RedirectStandardOutput $cikis
    $null = $p.Handle
    $p.WaitForExit()
    $kod = $p.ExitCode
    $sure = ((Get-Date) - $basla).TotalSeconds
    Add-Content -Path $olay -Value ("{0} ajan kapandı: kod {1}, {2:N0} sn çalıştı" -f (Get-Date -Format s), $kod, $sure)
    if ((Test-Path $cikis) -and (Select-String -Path $cikis -SimpleMatch "Another instance is already running" -Quiet)) {
        Add-Content -Path $olay -Value ("{0} başka bir ajan çalışıyor; başlatıcı çıkıyor" -f (Get-Date -Format s))
        break
    }
    if ($sure -lt 60) { $hizliHata++ } else { $hizliHata = 0 }
    if ($hizliHata -ge 5) { Start-Sleep -Seconds 300; $hizliHata = 0 } else { Start-Sleep -Seconds 10 }
}
'@
$baslaticiYolu = Join-Path $Hedef "baslat.ps1"
[IO.File]::WriteAllText($baslaticiYolu, $baslatici, (New-Object Text.UTF8Encoding $true))

if (-not $Kullanici) { $Kullanici = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
$eylem = New-ScheduledTaskAction -Execute "powershell.exe" `
    -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$baslaticiYolu`"" `
    -WorkingDirectory $Hedef
$tetik = New-ScheduledTaskTrigger -AtLogOn -User $Kullanici
$sorumlu = New-ScheduledTaskPrincipal -UserId $Kullanici -LogonType Interactive -RunLevel Highest
$ayarlar = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -StartWhenAvailable `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName $GorevAdi -Action $eylem -Trigger $tetik -Principal $sorumlu -Settings $ayarlar `
    -Description "Uzak Ekran ajanı: oturum açılınca başlar ($Hedef)" -Force | Out-Null
Write-Host "Zamanlanmış görev: '$GorevAdi' ($Kullanici oturum açınca, en yüksek yetkiyle)"

# Güncelleyici: ajanın görevinden ayrı (güncelleme ajanı durdurur) ve SYSTEM olarak (kullanıcının
# ortam değişkenlerini almaz). Ajan istek yazınca başlatır; açılışta yarım kalan güncellemeyi geri alır.
$guncelleyici = Join-Path $Hedef "guncelle.ps1"
if (-not $Guncelleme -and (Test-Path $guncelleyici)) {
    $gEylem = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
        -Argument "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$guncelleyici`"" `
        -WorkingDirectory $Hedef
    $gTetik = New-ScheduledTaskTrigger -AtStartup
    $gSorumlu = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
    $gAyarlar = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 1) -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -StartWhenAvailable
    Register-ScheduledTask -TaskName $GuncelleyiciGorevAdi -Action $gEylem -Trigger $gTetik -Principal $gSorumlu `
        -Settings $gAyarlar -Description "Uzak Ekran ajanını panelden istenince günceller" -Force | Out-Null
}

# Panelin penceresi. Yönetici olarak çalışmaz (RunLevel Limited): içinde web sayfası gösterir.
# İlk açılışta panelin adresini sorar; adresi pencere.json'daki sunucudan öğrenip önerebilir
# (appsettings.json'u kullanıcılar okuyamaz).
$pencereExe = Join-Path $Hedef "UzakEkran.Agent.exe"
[IO.File]::WriteAllText((Join-Path $Hedef "pencere.json"), (@{ ControlPlaneUrl = $url } | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
$pEylem = New-ScheduledTaskAction -Execute $pencereExe -Argument "panel --arka-planda" -WorkingDirectory $Hedef
$pTetik = New-ScheduledTaskTrigger -AtLogOn -User $Kullanici
$pSorumlu = New-ScheduledTaskPrincipal -UserId $Kullanici -LogonType Interactive -RunLevel Limited
# Öncelik 4: görevlerin varsayılanı (7) normalin altındadır; görüntülü görüşme takılırdı.
$pAyarlar = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -Priority 4
Register-ScheduledTask -TaskName $PencereGorevAdi -Action $pEylem -Trigger $pTetik -Principal $pSorumlu -Settings $pAyarlar `
    -Description "Uzak Ekran penceresi: oturum açılınca saatin yanında başlar" -Force | Out-Null
$kisayol = (New-Object -ComObject WScript.Shell).CreateShortcut($PencereKisayolu)
$kisayol.TargetPath = $pencereExe
$kisayol.Arguments = "panel"
$kisayol.WorkingDirectory = $Hedef
$kisayol.IconLocation = "$pencereExe,0"
$kisayol.Description = "Bilgisayarlar, sohbet, aramalar ve toplantılar"
$kisayol.Save()

# WebRTC için gelen UDP: özel ve etki alanı ağlarında ajana izin (Windows'un ilk açılıştaki sorusunu önler).
Get-NetFirewallRule -DisplayName $FirewallKuralAdi -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $FirewallKuralAdi -Direction Inbound -Action Allow `
    -Program (Join-Path $Hedef "UzakEkran.Agent.exe") -Profile Private, Domain | Out-Null

# ---------------------------------------------------------------- kayıt denemesi ve başlatma

$ajanExe = Join-Path $Hedef "UzakEkran.Agent.exe"
if (-not $Guncelleme) {
$kayitCikti = Join-Path $env:TEMP "uzakekran-kayit.txt"
$kp = Start-Process -FilePath $ajanExe -ArgumentList "register" -WorkingDirectory $Hedef -NoNewWindow -Wait -PassThru `
    -RedirectStandardOutput $kayitCikti -RedirectStandardError "$kayitCikti.err"
Get-Content $kayitCikti -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  $_" }
Remove-Item $kayitCikti, "$kayitCikti.err" -ErrorAction SilentlyContinue
if ($kp.ExitCode -ne 0) {
    Write-Warning "Sunucu kaydı başarısız (yukarıdaki nedene bakın). Ajan yine kuruldu; sorun giderilince kendisi yeniden dener."
}
}

if (-not $BaslatmaYok) {
    Start-Ajan
    if ($pencereAcikti) { Start-ScheduledTask -TaskName $PencereGorevAdi }
}
Write-Host ""
Write-Host ("TAMAM: {0} {1}" -f ($(if ($mevcutKurulum) { "güncellendi" } else { "kuruldu" })), $Hedef)
Write-Host ("Bilgisayar kimliği: {0}" -f (Get-Alan $ajan "NodeId"))
if (-not $Guncelleme) { Write-Host "Paneli kendi penceresinde açmak için: Başlat menüsü > Uzak Ekran" }
Write-Host "Durdurmak: .\kur.ps1 -Durdur   Kaldırmak: .\kur.ps1 -Kaldir   (klasör: $Hedef)"
