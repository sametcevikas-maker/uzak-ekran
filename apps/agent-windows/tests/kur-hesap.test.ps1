# kur.ps1 -Eposta'nın sunucuyla konuşmasını sahte bir sunucuyla dener: giriş, anahtar alma ve
# hata iletileri. Hiçbir şey kurmaz. Windows PowerShell 5.1 ve PowerShell 7 ile çalışır.
$ErrorActionPreference = "Stop"
$betik = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) "kur.ps1"

# Betiğin tamamı değil, yalnız denenen iki işlev çalıştırılır.
$agac = [Management.Automation.Language.Parser]::ParseFile($betik, [ref]$null, [ref]$null)
foreach ($ad in "Invoke-Sunucu", "Get-HesapAnahtari") {
    $islev = $agac.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $ad }, $true)
    if (-not $islev) { throw "kur.ps1 içinde $ad yok" }
    . ([ScriptBlock]::Create($islev.Extent.Text))
}
$script:sifre = ""
$script:kodlar = @()
function Read-Host {
    param([string]$Prompt, [switch]$AsSecureString)
    if ($AsSecureString) { return ConvertTo-SecureString $script:sifre -AsPlainText -Force }
    $ilk, $script:kodlar = $script:kodlar
    return $ilk
}

$port = Get-Random -Minimum 20000 -Maximum 40000
$sunucu = Start-Job -ArgumentList $port -ScriptBlock {
    param($port)
    $dinleyici = New-Object Net.HttpListener
    $dinleyici.Prefixes.Add("http://localhost:$port/")
    $dinleyici.Start()
    while ($true) {
        $c = $dinleyici.GetContext()
        # Bekleyen GetContext Stop-Job'u da bekletir: sunucu istekle kapanır.
        if ($c.Request.Url.AbsolutePath -eq "/dur") { $c.Response.Close(); break }
        $govde = (New-Object IO.StreamReader $c.Request.InputStream, ([Text.Encoding]::UTF8)).ReadToEnd() | ConvertFrom-Json
        $kod = 200; $yanit = @{}
        if ($c.Request.Url.AbsolutePath -eq "/api/v1/auth/login") {
            # Türkçe harfli şifre bozulmadan gelmeli: ş, ğ, İ (kod noktalarıyla: bu işin betiği başka kodlamayla okunabilir)
            $dogru = [string][char]0x15F + [char]0x11F + [char]0x130 + "-123456"
            if ($govde.password -cne $dogru) { $kod = 401 }
            elseif ($govde.email -like "iki-adim*") { $kod = 202; $yanit = @{ two_factor = $true; ticket = $govde.email } }
            else { $yanit = @{ access_token = $govde.email } }
        } elseif ($c.Request.Url.AbsolutePath -eq "/api/v1/auth/login/code") {
            if ($govde.ticket -like "*gec@ornek.com") { $kod = 410 }
            elseif ($govde.code -ne "123456") { $kod = 400 }
            else { $yanit = @{ access_token = $govde.ticket } }
        } elseif ($c.Request.Headers["Authorization"] -eq "Bearer uye@ornek.com") { $kod = 403 }
        elseif ($c.Request.Headers["Authorization"] -eq "Bearer dolu@ornek.com") { $kod = 422 }
        else { $kod = 201; $yanit = @{ key = "UZK-" + $govde.expires_in + "-" + $c.Request.Headers["Authorization"] } }
        $b = [Text.Encoding]::UTF8.GetBytes(($yanit | ConvertTo-Json -Compress))
        $c.Response.StatusCode = $kod
        $c.Response.ContentType = "application/json"
        $c.Response.OutputStream.Write($b, 0, $b.Length)
        $c.Response.Close()
    }
}
try {
    for ($i = 0; $i -lt 60; $i++) {
        try { (New-Object Net.Sockets.TcpClient "localhost", $port).Close(); break } catch { Start-Sleep -Milliseconds 500 }
    }
    $adres = "http://localhost:$port"
    $script:sifre = [string][char]0x15F + [char]0x11F + [char]0x130 + "-123456"
    $anahtar = Get-HesapAnahtari -Sunucu $adres -Posta "ali@ornek.com"
    if ($anahtar -cne "UZK-3600-Bearer ali@ornek.com") { throw "anahtar: $anahtar" }

    # İki adımlı giriş: yanlış kod yeniden sorulur
    $script:kodlar = "000000", "123456"
    $anahtar = Get-HesapAnahtari -Sunucu $adres -Posta "iki-adim@ornek.com"
    if ($anahtar -cne "UZK-3600-Bearer iki-adim@ornek.com") { throw "iki adımlı giriş: $anahtar" }

    function Test-Hata {
        param([string]$Adres, [string]$Posta, [string]$Beklenen)
        $hata = ""
        try { $null = Get-HesapAnahtari -Sunucu $Adres -Posta $Posta } catch { $hata = $_.Exception.Message }
        if ($hata -notmatch $Beklenen) { throw "beklenen '$Beklenen', gelen '$hata'" }
        if ($hata.Contains($script:sifre)) { throw "hata iletisinde şifre var" }
    }
    Test-Hata $adres "uye@ornek.com" "bilgisayar ekleyemez"
    Test-Hata $adres "dolu@ornek.com" "panelden kullan"
    Test-Hata $adres "iki-adim@ornek.com" "kod girilmedi"
    $script:kodlar = , "123456"
    Test-Hata $adres "iki-adim-gec@ornek.com" "doldu"
    Test-Hata "http://localhost:1" "ali@ornek.com" "bilgisayar eklenemedi"
    $script:sifre = "yanlis-sifre"
    Test-Hata $adres "ali@ornek.com" "hatal"
    "kur.ps1 -Eposta testi geçti"
} finally {
    try { $null = Invoke-WebRequest -UseBasicParsing "http://localhost:$port/dur" -TimeoutSec 10 } catch { }
    $null = Wait-Job $sunucu -Timeout 10
    Remove-Job $sunucu -Force
}
