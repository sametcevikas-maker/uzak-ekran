# Uzak Ekran - Kullanım Kılavuzu

> **Uzak Masaüstü Erişim ve Kontrol Çözümü**  
> Geliştirme sürümü | Son güncelleme: 26 Aralık 2026

> ℹ️ **Video (20 Aralık 2026):** ajan, ekran kartının H.264 donanım kodlayıcısı (Intel QSV,
> NVIDIA NVENC, AMD AMF) varsa görüntüyü H.264 olarak, yoksa libvpx ile VP8 olarak kodluyor
> (H.264: PR #38, sahada henüz denenmedi). Açık işler:
> [Proje Yol Haritası](PROJE_YOL_HARITASI.md#bilinen-sorunlar).

---

## 📋 İçindekiler

1. [Genel Bakış](#genel-bakış)
2. [Sistem Gereksinimleri](#sistem-gereksinimleri)
3. [Hızlı Başlangıç (3 Adım)](#hızlı-başlangıç-3-adım)
4. [Kurulum Detayları](#kurulum-detayları)
5. [Yapılandırma](#yapılandırma)
6. [Kullanım](#kullanım)
7. [Gelişmiş Özellikler](#gelişmiş-özellikler)
8. [Sorun Giderme](#sorun-giderme)
9. [Güvenlik](#güvenlik)
10. [Destek](#destek)

---

## 🎯 Genel Bakış

**Uzak Ekran**, AnyDesk ve TeamViewer benzeri, **WebRTC tabanlı** bir uzak masaüstü çözümüdür. Modern peer-to-peer (P2P) teknolojisi kullanarak, merkezi sunucuya bağımlı olmadan doğrudan bilgisayarlar arası bağlantı sağlar.

### ✨ Temel Özellikler

| Özellik | Açıklama |
|---------|----------|
| 🎥 **Ekran Görüntüleme** | WebRTC video akışı (H.264 donanım kodlayıcı varsa H.264, yoksa VP8/libvpx) |
| ⌨️ **Klavye/Fare Kontrolü** | Tam fare, klavye ve metin girişi desteği |
| 📁 **Dosya Aktarımı** | Kaldığı yerden devam eden, BLAKE3 doğrulamalı transfer; uzak dosya gezgini, Explorer "Gönder" menüsü |
| 📋 **Ortak Pano** | Metin, HTML, RTF ve görsel; ajandan kopyalanan dosyalar panelde liste olarak |
| 🔒 **Özel Mod** | Karşı ekran kilitliyken yalnız sizin gördüğünüz Windows oturumu; giriş ekranındaki bilgisayara da bağlanır (Windows Pro) |
| 🖱️ **Çoklu Ekran (KVM)** | Tek fare ve klavyeyle ekran kenarından öbür bilgisayara geçiş |
| 🔐 **Güvenli Bağlantı** | Panelde kullanıcı girişi; ajan kaydı **ECDSA P-256** imzalı; JWT erişim/yenileme token'ları |
| 🌐 **NAT Traversal** | STUN/TURN, ICE (All/Relay/NoHost) destekli |
| ⏻ **Uyandırma** | Uyuyan bilgisayarı kartındaki "Uyandır" düğmesiyle açar; aynı ağda açık bir bilgisayar gerekir |
| ⏺️ **Oturum kaydı** | Uzak ekranı videoya kaydeder; panelde, telefonda da izlenir (sessiz) |
| 🎥 **Toplantılar** | Panelde görüntülü ve sesli toplantı, ekran paylaşımı, yazışma, kayıt, takvim; bilgisayarınızı toplantıda paylaşıp kontrolünü verebilirsiniz. Telefondan da katılınır, bilgisayarlarla çalışırken köşede sürer |
| 💬 **Sohbet ve arama** | Kişi listesi, birebir ve grup yazışması, dosya gönderme; sesli ya da görüntülü arama karşı tarafta çalar. Panel kapalıyken telefona bildirim gelir |
| 🪟 **Kendi penceresi** | Windows'ta paneli tarayıcısız açar; pencere kapalıyken de arama çalar, mesaj haber verilir |
| 🔄 **Panelden güncelleme** | Bilgisayar kartında "Güncelle": paket doğrulanarak kurulur, yeni ajan bağlanamazsa geri alınır |
| 📊 **Mesh VPN** | WireGuard tabanlı mesh (Go `meshd` + wireguard-go): NAT delme, DERP yedeği, control plane'den ACL. Windows'ta meshd ajanın içinde gelir; Linux için systemd servisli arşiv. İki PC arası saha testinde NAT arkasından doğrudan bağlandı |
| ⚡ **Tek Dosya EXE** | ~205 MB, self-contained, .NET runtime dahil |

### 🏗️ Mimari

```
┌─────────────┐     Legacy WS      ┌──────────────┐     WebRTC P2P      ┌─────────────┐
│   Panel     │ ◄────────────────► │ Control Plane │ ◄────────────────► │   Agent     │
│  (Viewer)   │   Signaling (WS)   │  (Go Server)  │    Media/Data       │  (Host)     │
└─────────────┘   /api/v1/ws       └──────────────┘                     └─────────────┘
       │                                    │                                    │
       ▼                                    ▼                                    ▼
  Browser UI                        Node Registry                        Screen Capture
  Data Channels                     JWT Auth                            Input Injection
  File/Clipboard Sync               ICE Coordination                    VP8 Encoding
```

> **Not:** Ajan sinyal için **WebSocket** (`/api/v1/ws`), panel **Socket.IO v4** (`/socket.io`) kullanır; ikisi de control plane'den aldıkları JWT ile bağlanır.

---

## 💻 Sistem Gereksinimleri

### Agent (Uzak Bilgisayar - Kontrol Edilecek)
| Bileşen | Minimum | Önerilen |
|---------|---------|----------|
| **İşletim Sistemi** | Windows 10 1809+ (x64) | Windows 11 22H2+ |
| **İşlemci** | 2 çekirdek, 2.0 GHz | 4+ çekirdek, 3.0 GHz+ |
| **RAM** | 4 GB | 8 GB+ |
| **GPU** | DirectX 11 uyumlu | DirectX 12, WDDM 2.0+ |
| **Ağ** | 5 Mbps upload | 20+ Mbps upload |
| **.NET** | **Yok** (self-contained EXE) | - |

### Panel (Kontrol Eden Bilgisayar)
| Bileşen | Minimum |
|---------|---------|
| **Tarayıcı** | Chrome 100+, Firefox 100+, Edge 100+ |
| **WebRTC** | Tarayıcıda etkin olmalı |
| **Ağ** | 10+ Mbps download |

### Control Plane (Sunucu)
| Bileşen | Minimum |
|---------|---------|
| **İşletim Sistemi** | Linux (Ubuntu 22.04+) / Windows Server 2022 |
| **Go** | 1.21+ (derleme için) |
| **Ağ** | 8080 (HTTP/WS), 50051 (gRPC), 3478 (STUN), 3478/5349 (TURN) |
| **Depolama** | 1 GB+ |

---

## 🚀 Hızlı Başlangıç (3 Adım)

### 1. PC1'de Control Plane + Panel Başlatın
```powershell
# Terminal 1: Control Plane (port 8080)
cd apps\control-plane
$env:UZEK_ADMIN_EMAIL = "admin@example.com"      # panel giriş hesabı
$env:UZEK_ADMIN_PASSWORD = "güçlü-bir-parola"
$env:UZEK_JWT_SECRET = "<en az 32 karakterlik rastgele dize>"
.\control-plane.exe

# Terminal 2: Panel (port 3001)
cd apps\panel
npm run dev
# Panel: http://100.79.207.62:3001  (Tailscale IP)
```

### 2. PC2/PC3...'ye Ajanı Kurun
```powershell
# Panelde "Cihaz Kaydı" > "Yeni anahtar": tek kullanımlık ANAHTAR (UZK-...) ve hazır komut verir.
# Ajan paketini (UzakEkran-Agent-<sürüm>-win-x64.zip) panelden indirin ("Cihaz Kaydı" > "Kurulum paketini indir"),
# sağ tıklayıp "Tümünü ayıkla" deyin ve çıkan klasörde:
.\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -KayitAnahtari ANAHTAR
```
Ajan `%ProgramFiles%\UzakEkran` altına kurulur ve oturum açılışında kendiliğinden başlar
([ayrıntı](#seçenek-a-kurulum-betiği-önerilen-günlük-kullanım)).
**Otomatik yapılır:** ECDSA P-256 anahtar üretilir → `appsettings.json` yazılır → oturum açılışında başlatan görev kurulur → Control Plane'e kayıt denenir → ajan başlar.

### 3. Panel'den Bağlanın
1. Tarayıcıda `http://100.79.207.62:3001` açın
2. Control plane'de tanımlı hesapla giriş yapın (`UZEK_ADMIN_EMAIL` / `UZEK_ADMIN_PASSWORD` ya da `config.yaml` içindeki `auth.users`)
   - Başka bir e-postayla da girmek isterseniz bu hesapla **Ayarlar → Giriş hesapları → Yeni hesap** bölümünden e-posta ve şifre ekleyin, bağlanabileceği bilgisayarları seçin ([hesaplar ve firmalar](#9-hesaplar-yetkiler-ve-firmalar)).
3. Listede PC2 (SAMETCEVIK) çıkacak
4. **"Connect"** butonuna basın → uzak masaüstü açılır

---

## 📦 Kurulum Detayları

### 1. Agent Kurulumu (Uzak Bilgisayarda)

#### Seçenek A: Kurulum betiği (önerilen, günlük kullanım)

Paket (`UzakEkran-Agent-<sürüm>-win-x64.zip`; panelde **Cihaz Kaydı → Kurulum paketini indir**, CI'da
"uzakekran-agent-win-x64" çıktısı ya da `paketle.ps1`) içinde `kur.cmd` ve `kur.ps1` gelir. Zip'i bir klasöre açın ve:

```powershell
# Yönetici izni ister (kendini yükseltir)
.\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -KayitAnahtari ANAHTAR
# ya da ortak anahtarı control plane'in .env dosyasından okuyun; zayıf işlemcide 720p:
.\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -AnahtarDosyasi \\SUNUCU\paylasim\.env -MaxVideoHeight 720
```

- Ajan `%ProgramFiles%\UzakEkran` altına kopyalanır (yalnız yöneticiler yazabilir), kimlik
  (NodeId) ve ECDSA P-256 anahtar çifti üretilir, `appsettings.json` yazılır.
- **"UzakEkran Ajan"** zamanlanmış görevi kurulur: bu kullanıcı oturum açınca ajan en yüksek
  yetkiyle (mesh için) kullanıcının masaüstünde başlar; kapanırsa yeniden açılır. Ekran
  yakalama ve pano kullanıcı oturumu ister, bu yüzden Windows servisi (session 0) yerine
  bu yol kullanılır. Uzaktan bağlanılacak bilgisayarda oturum açık olmalıdır.
- Log: `%ProgramData%\UzakEkran\Logs\ajan.log` (bir önceki açılışınki `ajan-onceki.log`, daha
  eskileri `ajan-onceki-2.log` ... `ajan-onceki-5.log`).
- Başlat menüsüne **Uzak Ekran** kısayolu eklenir: paneli [kendi penceresinde](#8-windowsta-kendi-penceresinde)
  açar. Bir kez açtıktan sonra oturum açılınca saatin yanında başlar.
- Güncelleme: panelden (aşağıda) ya da yeni paketi açıp `.\kur.cmd` (ayarlar ve kimlik korunur).
  Durdurma / başlatma / kaldırma: `.\kur.cmd -Durdur`, `-Baslat`, `-Kaldir`
  (kurulu kopya `%ProgramFiles%\UzakEkran\kur.cmd`).
- Bilgisayarda başka bir ajan çalışıyorsa betik durur (aynı anda tek ajan çalışır);
  `-DigerAjanlariDurdur` onu kapatır, ama onu başlatan görev/kısayol varsa elle kaldırın.

#### Ajanı panelden güncelleme

"Bilgisayarlar" sayfasındaki her kart ajanın sürümünü gösterir (`Ajan 1.0.N`). Daha yeni bir
sürüm yayınlanmışsa ve bilgisayar çevrim içiyse **Güncelle (1.0.M)** düğmesi çıkar. Onaydan
sonra bağlantı yarım dakika kadar kesilir, açık oturum kapanır; kart sonucu yazar.

- **Bir kez elle kurulum gerekir:** bu özellikten önceki ajan panelden güncellenemez. O
  bilgisayarda güncel paketle `.\kur.cmd` çalıştırın; kart o zamana kadar bunu yazar.
- Koşullar: ajan `kur.cmd` ile kurulu olmalı (`%ProgramFiles%\UzakEkran`, yönetici olarak
  çalışır) ve bilgisayar `github.com` ile `api.github.com` adreslerine ulaşabilmeli.
- Yeni ajan 5 dakika içinde sunucuya bağlanamazsa ya da hemen kapanırsa eski sürüm
  kendiliğinden geri konur; kartta "... eski sürüme dönüldü" yazar. Kurulum sırasında
  elektrik kesilirse bilgisayar açılınca geri alma tamamlanır.
- Güncelleme kaydı: `%ProgramFiles%\UzakEkran\guncelleme\guncelle.log` (yönetici ister).
- Yalnız bu depoda master'ın CI'ından geçmiş paket kurulur ve daha eski sürüme dönülmez.
  Bilerek eskisine dönmek için eski paketle `.\kur.cmd` çalıştırın.
- O bilgisayarda Uzak Ekran penceresi açıksa güncelleme sırasında kapanıp yeniden açılır; oradaki toplantı kesilir.
- Gözetimsiz bir bilgisayarı en son güncelleyin: önce başında olduğunuz birinde görün.
- Sunucu (control plane, panel, DERP) bununla güncellenmez.

#### Seçenek A2: Hazır EXE (elle)
```powershell
# 1. EXE'yi paketten (appsettings.json ile birlikte) bir klasöre kopyalayın
# 2. Yönetici PowerShell'de:
.\UzakEkran.Agent.exe
```
**İlk çalışmada otomatik:**
- ✅ Kayıt anahtarı sorulur ve sunucuda denenir (zorunlu; panelde **Cihaz Kaydı** > **Yeni
  anahtar** ile tek kullanımlık bir anahtar alın). Sonradan eklemek/değiştirmek için:
  `.\UzakEkran.Agent.exe register --enrollment-key ANAHTAR --save`
  ([ayrıntı](docs/KAYIT_ANAHTARI.md))
- ✅ ECDSA P-256 anahtar çifti üretilir
- ✅ `appsettings.json` oluşturulur (EXE'nin yanına)
- ✅ Control Plane URL'si: `http://100.79.207.62:8080` (varsayılan)
- ✅ Windows Defender hariç tutma eklenir (yönetici ister)
- ✅ Windows Servisi kurma teklifi verir (isteğe bağlı)
- ✅ Arka planda agent başlar

#### Seçenek B: Windows Servisi Olarak
```powershell
# Agent çalıştırıp "E" diyerek servis kurulur
# Veya manuel:
.\UzakEkran.Agent.exe install
.\UzakEkran.Agent.exe start

# Servis durdur/kaldır:
.\UzakEkran.Agent.exe stop
.\UzakEkran.Agent.exe uninstall
```

#### Seçenek C: Komut Satırı Parametreleri
```powershell
# Farklı control plane ile:
.\UzakEkran.Agent.exe --control-plane http://server:8080

# Servis modunda çalıştır (systemd/NSSM için):
.\UzakEkran.Agent.exe --service

# Explorer "Gönder" menüsünü bu kullanıcı için kur / kaldır
# (etkileşimli başlangıçta kendiliğinden kurulur; servis kullanıyorsanız elle çalıştırın):
.\UzakEkran.Agent.exe shell-install
.\UzakEkran.Agent.exe shell-uninstall
```

### 2. Control Plane Kurulumu (Sunucuda)
```bash
cd apps/control-plane
go mod tidy
go build -o control-plane .
export UZEK_ADMIN_EMAIL=admin@example.com UZEK_ADMIN_PASSWORD='güçlü-bir-parola'
export UZEK_JWT_SECRET="$(openssl rand -base64 48)"
./control-plane
# HTTP: 8080, gRPC: 50051, WS: /api/v1/ws, Socket.IO: /socket.io
# Parola özeti üretmek için (config.yaml auth.users): ./control-plane -hash-password
```

### 3. Panel Kurulumu (Web Arayüzü)
```bash
cd apps/panel
npm install
npm run dev          # Geliştirme (port 3001)
# Veya production:
npm run build
npx next start -p 3001
```

---

## ⚙️ Yapılandırma

### Agent Yapılandırması (`appsettings.json`)

```json
{
  "Agent": {
    "NodeId": "PC-MACHINENAME-abc12345",
    "ControlPlaneUrl": "http://100.79.207.62:8080",
    "PrivateKey": "BASE64_ECDSA_P256_PRIVATE_KEY",
    "PublicKey": "BASE64_ECDSA_P256_PUBLIC_KEY",
    "Capture": {
      "FrameRate": 30,
      "Quality": 80,
      "MonitorIndex": 0
    },
    "Input": {
      "EnableInjection": true,
      "HighDpiAware": true,
      "MaxQueueSize": 1000
    },
    "Network": {
      "StunServers": "stun:stun.l.google.com:19302,stun:stun1.l.google.com:19302",
      "TurnServersJson": "[]",
      "IceTransportPolicy": "all",
      "IceIncludeAllInterfaces": true,
      "IceTimeoutMs": 10000,
      "ReconnectIntervalMs": 5000,
      "MaxReconnectAttempts": 10,
      "PreferIpv6": false,
      "DerpServers": [],
      "PublicKey": ""
    },
    "Updater": {
      "Enabled": false,
      "UpdateUrl": "",
      "CheckIntervalHours": 24
    },
    "Logging": {
      "Level": "Information",
      "Directory": "C:\\ProgramData\\UzakEkran\\Logs"
    }
  }
}
```

> **Önemli:** JSON root'ta **`"Agent"`** (PascalCase) wrapper'ı olmalıdır. Wizard bunu otomatik yapar.

### Anahtar Yapılandırma Seçenekleri

| Ayar | Açıklama | Varsayılan |
|--------|----------|------------|
| `NodeId` | Benzersiz cihaz kimliği | `PC-MACHINENAME-GUID` (otomatik) |
| `ControlPlaneUrl` | Sunucu adresi (http/ws) | `http://100.79.207.62:8080` |
| `PrivateKey/PublicKey` | **ECDSA P-256** anahtar çifti (Base64) | Otomatik üretilir |
| `StunServers` | Virgülle ayrılmış STUN URL'leri | Google STUN |
| `TurnServersJson` | TURN sunucuları JSON dizisi | `[]` (yok) |
| `IceTransportPolicy` | `all`, `relay`, `nohost` | `all` |
| `IceIncludeAllInterfaces` | Görüntü bağlantısı için tüm ağ arayüzlerinin (Tailscale, ikinci Wi-Fi, Ethernet) adreslerini sun. `false`: yalnız varsayılan yoldaki arayüz | `true` |
| `FrameRate` | Video FPS (1-60) | 30 |
| `Quality` | VP8 kalite (1-100) | 80 |
| `PreferredCodec` (`Network`) | `h264`: donanım H.264 kodlayıcısı varsa onu kullan (tarayıcı istemezse VP8). `vp8`: her zaman VP8 | `h264` |
| `EnableHardwareEncoding` (`Network`) | `false`: H.264 donanım kodlayıcısını hiç deneme | `true` |
| `AllowSoftwareH264` (`Network`) | Donanım yoksa Microsoft'un yazılım H.264 kodlayıcısını kullan (zayıf işlemcide VP8'den hızlı değil, deneme amaçlı) | `false` |

### Anahtar Üretimi (Manuel Gerekirse)

```powershell
# PowerShell ile ECDSA P-256 anahtar çifti:
$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::NamedCurves.nistP256)
$privateKey = [Convert]::ToBase64String($ecdsa.ExportECPrivateKey())
$publicKey = [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())
Write-Host "Private: $privateKey"
Write-Host "Public:  $publicKey"
```

---

## 🚀 Kullanım

Panel karanlık temayla açılır. Açık ya da sistemin temasına uyan görünüm için: **Ayarlar → Görünüm → Tema**.

### 1. Bağlantı Kurma

#### Panel Üzerinden (Tarayıcı)
1. Panel URL'sini açın: `http://100.79.207.62:3000`
2. Control plane'de tanımlı e-posta/parola ile giriş yapın
3. Listede hedef bilgisayarı bulun (örn. `SAMETCEVIK`)
4. **Bağlan** düğmesine (ya da karta) basın
5. Uzak ekran aynı sayfada açılır; soldaki ✕ ile kapanır

Kartın **⋮** menüsü:
- **Dosya aktarımı**: uzak ekranı açmadan bağlanır ve **Dosya Transferleri** sayfasını o bilgisayarla açar.
- **Kaldır**: bilgisayarı siler ve aynı anahtarla yeniden kaydolmasını engeller. Geri almak için
  **Cihaz Kaydı > Engeli kaldır**.

### 2. Bağlantı Durumları

| Durum | Anlamı |
|-------|--------|
| 🟢 **Bağlı** | WebRTC P2P bağlantısı aktif, video akışı devam ediyor |
| 🟡 **Bağlanıyor** | ICE adayları değişiyor, bağlantı kuruluyor |
| 🔴 **Bağlantı Kesildi** | Bağlantı koptu, yeniden bağlanma deneniyor |
| ⚫ **Çevrimdışı** | Node control plane'de kayıtlı değil |

### 3. Kontrol Arayüzü

Bilgisayarda uzak ekranın üst çubuğunda soldan sağa:

| Düğme | İşlem |
|-------|-------|
| ✕ | Bağlantıyı kapatır |
| Hoparlör | Uzak bilgisayarın sesini açar/kapatır |
| Grafik | Bağlantı istatistiklerini gösterir/gizler (görüntünün hangi yoldan geldiği, kare hızı, kayıp) |
| Köşeler | Tarayıcıyı tam ekran yapar (çıkış: `Esc`) |
| Kırmızı nokta | Kaydı başlatır/durdurur ([Oturum Kaydı](#2c-oturum-kaydı)) |
| Kamera | Ekran görüntüsünü PNG olarak indirir; sayfa yenilenene kadar **Ekran Görüntüleri**'nde de durur |

Telefonda bunların yerine dokunmatik çubuk çıkar (aşağıda).

### 4. Klavye

Uzak ekrana tıkladıktan sonra bastığınız tuşlar uzak bilgisayara gider. İşletim sisteminin kendine
ayırdığı kısayollar (`Ctrl+Alt+Del`, `Win+L` gibi) tarayıcıya ulaşmaz, **kendi bilgisayarınızda**
çalışır. Uzak bilgisayar kilitliyse ya da yönetici izni soruyorsa **Özel bağlan**'ı kullanın.

### 5. Telefondan Kullanım

Ayrı bir uygulama yok: panel telefonun tarayıcısında (Safari, Chrome) açılır.

1. Telefon sunucuya ulaşabilmeli: aynı ağda değilse Tailscale uygulamasını kurup aynı hesapla girin
   ya da telefonu [mesh ağına ekleyin](#telefon-ve-tableti-meshe-ekleme).
2. Tarayıcıda panel adresini açın (`http://<sunucu-adresi>:3000`) ve bilgisayardaki e-posta/parola ile girin.
3. İsteğe bağlı: paylaş/menüden **Ana Ekrana Ekle**. Panel tarayıcı çubukları olmadan açılır.
   iPhone'da tam ekranın tek yolu budur. İlk açılışta yeniden giriş ister.
4. Bilgisayara dokunun. Telefonu yatay tutmak görüntüyü büyütür.

| Hareket | İmleç (varsayılan) | Dokunma | Yalnız izle |
|---------|--------------------|---------|-------------|
| Dokun | İmlecin yerine sol tık | Dokunulan yere sol tık | — (iki kez: yakınlaştır) |
| Sürükle | İmleci oynatır | Sayfayı kaydırır; yakınken görüntüyü gezdirir | Görüntüyü gezdirir |
| Basılı tut | Sağ tık | Sağ tık | — |
| Basılı tutup sürükle | Sol tuş basılı sürükler (pencere, dosya, seçim) | Aynı | Görüntüyü gezdirir |
| İki parmakla dokun | Sağ tık | Sağ tık | — |
| İki parmakla sürükle | Kaydırır | Kaydırır | Görüntüyü gezdirir |
| İki parmağı aç/kapat | Yakınlaştırır/uzaklaştırır | Aynı | Aynı |

Üstteki çubukta hareket biçimi, klavye, yakınlaştırma ve ses düğmeleri var; ok düğmesi çubuğu
gizler. Klavye açıkken alttaki sırada `Ctrl`, `Alt`, `Shift`, `Win`, `Esc`, `Tab`, oklar ve F tuşları
bulunur: `Ctrl`'ye dokunup `c` yazmak `Ctrl+C` gönderir, `Win`'e iki kez dokunmak Başlat'ı açar.

### 6. Özel Mod (karşı ekran kilitli)

Bilgisayar kartındaki **Özel bağlan**, Windows'un kendi Uzak Masaüstü'nü panelin içinde açar.
**Bağlan** düğmesi ve normal bağlantı değişmez.

| | Bağlan (normal) | Özel bağlan |
|---|---|---|
| Karşı bilgisayarın ekranı | Aynı görüntüyü gösterir | Windows kilit ekranında kalır |
| Başındaki kişi | Görür, fareyi/klavyeyi kullanır | Göremez, karışamaz |
| Windows giriş ekranındayken | Bağlanmaz | Bağlanır |
| Giriş | Panel girişi yeter | Windows kullanıcısı ve parolası da istenir |
| Görüntü | En akıcı | Uzak Ekran ajanı çalışıyorsa normalle aynı video; giriş ekranında ve izin pencerelerinde daha yavaş |
| Dosya aktarımı | Var | Yok (metin panosu ve ses var) |

**Karşı bilgisayarda bir kez:**

1. Windows **Pro** (ya da Enterprise/Education) olmalı. Windows Home bağlantı kabul etmez.
2. **Ayarlar > Sistem > Uzak Masaüstü** açık olmalı. "Ağ Düzeyinde Kimlik Doğrulaması" açık kalsın.
3. Hesabın parolası olmalı, **PIN kabul edilmez**. Microsoft hesabında kullanıcı adı e-posta adresidir.
   Parola kabul edilmezse **Ayarlar > Hesaplar > Oturum açma seçenekleri** altında "yalnızca Windows
   Hello ile oturum açmaya izin ver" ayarını kapatın, bilgisayarı kilitleyip bir kez parolayla açın.
4. Yeniden başlayıp giriş ekranında bekleyen bilgisayara Tailscale ile ulaşmak için o bilgisayarda
   yönetici olarak bir kez `tailscale set --unattended=true` çalıştırın.
5. Önerilir: Uzak Masaüstü'nü yalnız Tailscale'den gelen bağlantılara açın (yönetici PowerShell; ev
   ağından doğrudan bağlanıyorsanız o ağı da ekleyin):

   ```powershell
   Get-NetFirewallRule -Name RemoteDesktop-UserMode-In-TCP, RemoteDesktop-UserMode-In-UDP |
     Set-NetFirewallRule -RemoteAddress 100.64.0.0/10
   ```

**Oturumu bitirmek:**

**✕** bilgisayarın nasıl kalacağını sorar:

- **Kilitli bırak**: programlar açık, bilgisayar kilitli kalır. Yeniden özel bağlanınca kaldığınız yerden sürer.
- **Normal bağlantıya geç**: oturumu bilgisayarın kendi ekranına geri verir ve normal bağlantıyı açar.
  Ekran o anda **kilitsiz** açılır; başında biri varsa görür. Üstteki aynı adlı düğme de bunu yapar.
- Kilitli bıraktıktan sonra normal **Bağlan** ekranı gösteremez ve "Bilgisayarın ekranı kilitli" der: ya özel bağlanıp "Normal
  bağlantıya geç"i seçin ya da bilgisayarın başında oturum açın.

**Açılış** birkaç saniye sürer: Windows parolayı denetler ve oturumu devreder. Önce daha yavaş olan ilk
görüntü, hemen ardından akıcı video gelir. Yazılar yumuşak görünürse **Akıcı görüntü** düğmesini (telefonda
menüde) kapatın: görüntü keskinleşir, hareket yavaşlar.

`Ctrl+V` bu cihazdaki metni karşı bilgisayara yapıştırır. Karşıda kopyalanan metin üstteki pano
düğmesindedir. Tasarım ve güvenlik: [ADR-007](docs/adr/007-ozel-mod-windows-uzak-masaustu.md).

### 7. Uyuyan Bilgisayarı Uyandırma

Çevrimdışı bilgisayarın kartında **Uyandır** düğmesi çıkar. Sinyali aynı ağdaki açık bir bilgisayarın
ajanı gönderir; panelin ya da telefonun o ağda olması gerekmez. Kart hangi bilgisayarın gönderdiğini yazar,
bilgisayar açılınca düğme **Bağlan**'a döner. 3 dakikada açılmazsa kart olası nedeni söyler.

Düğmenin çıkması için bilgisayarın bu sürümdeki ajanla sunucuya bir kez bağlanmış olması gerekir (ağ adresi o
sırada kaydedilir). Aynı ağda açık başka bir bilgisayar yoksa sinyal gönderilemez.

**Uyandırılacak bilgisayarda bir kez:**

1. Bilgisayarı kapatmak yerine **uyku** ya da **hazırda beklet** kullanın. Windows 10 normal kapatmadan
   sonra ağdan uyandırmayı desteklemez ([Microsoft](https://learn.microsoft.com/en-US/troubleshoot/windows-client/setup-upgrade-and-drivers/wake-on-lan-feature));
   Windows 11'de de buna güvenmeyin.
2. Kabloyla bağlayın. Çoğu bilgisayar kablosuz ağdan uyandırılamaz.
3. BIOS/UEFI'de "Wake on LAN" (bazılarında "Power On By PCI-E") açık olmalı.
4. Ağ kartında uyandırmayı açın (yönetici PowerShell; ağ bir an kopar):

   ```powershell
   Get-NetAdapter -Physical | Enable-NetAdapterPowerManagement -WakeOnMagicPacket
   powercfg /devicequery wake_armed   # listede ağ kartının adı görünmeli
   ```

   Kart listede yoksa **Aygıt Yöneticisi > Ağ bağdaştırıcıları > kart > Güç Yönetimi** sekmesinde
   bilgisayarı uyandırmasına izin verin.

### 8. Windows'ta kendi penceresinde

Ajanı `kur.cmd` ile kurduğunuz bilgisayarda **Başlat menüsü > Uzak Ekran** paneli tarayıcı olmadan açar.

- İlk açılışta panelin adresini sorar; sunucu biliyorsa doldurulmuş gelir. Https adresini kullanın: mikrofon ve
  kamera yalnız orada çalışır. Sonra bir kez giriş yaparsınız.
- **Çarpıya basmak kapatmaz, gizler.** Program saatin yanındaki simgede sürer. Biri arayınca sağ altta küçük bir
  pencere çıkar ve zil çalar; oradan yanıtlar ya da reddedersiniz. Yeni mesaj ve başlayan toplantı da haber
  verilir, simgedeki kırmızı nokta okunmamış mesaj demektir.
- Toplantıda ya da bir bilgisayara bağlıyken çarpı pencereyi yalnız küçültür.
- Simgeye sağ tıklayınca: **Sayfayı yenile**, **Windows açılınca başlat**, **Panel adresi…** ve **Çık**. Çıkınca
  aramalar çalmaz.
- Windows'ta oturum açılmamışsa ya da bilgisayar uykudaysa arama çalmaz.

Program yönetici yetkisi kullanmaz. Tasarım: [ADR-015](docs/adr/015-masaustu-penceresi.md).

---

### 9. Hesaplar, yetkiler ve firmalar

**Ayarlar → Giriş hesapları** bölümünde her hesabın bir yetkisi vardır:

| Yetki | Bağlandığı bilgisayarlar | Yönettiği |
|---|---|---|
| **Kullanıcı** | Yalnız seçtikleriniz ya da "Hepsi" | Hiçbir şey |
| **Yalnız toplantı** | Hiçbiri | Hiçbir şey |
| **Firma yöneticisi** | Firmanın hepsi | Firmanın hesapları, bilgisayarları, kayıt anahtarları |
| **Sunucu yöneticisi** | Hepsi | Her şey, firmalar da |

- Bilgisayar seçmeden eklenen kullanıcı hiçbirini görmez.
- Eklenmiş bir hesabın adını, firmasını ve yetkisini yanındaki **Düzenle** düğmesiyle değiştirirsiniz. Firmayı yalnız
  sunucu yöneticisi değiştirir; önce **Ayarlar → Firmalar** bölümünden firmayı ekleyin. Başka firmaya geçen hesap eski
  firmasının bilgisayarlarını görmez, sunucu yöneticisiyse firma yöneticisi olur (kaydetmeden değiştirebilirsiniz).
- İzin kaldırılınca ya da hesap silinince o kişinin açık bağlantısı da kapanır. Bunun için bilgisayardaki ajan
  27 Aralık 2026'dan yeni olmalıdır; eski ajanda açık bağlantı o kişi kapatana kadar sürer, yenisi açılmaz.
- Kendi hesabınızın yalnız adını değiştirebilirsiniz. Sunucu ayarındaki (`UZEK_ADMIN_EMAIL`) hesap hep sunucu yöneticisidir,
  buradan değiştirilemez.
- 27 Aralık 2026'dan önce eklenen hesaplar bütün bilgisayarları görmeye devam eder, ama artık bilgisayar ekleyip
  silemez ve güncelleyemez. Bunları yapacak hesabı yönetici hesabıyla girip **Firma yöneticisi** ya da **Sunucu
  yöneticisi** yapın.

**Bilgisayarda açık hesap:** bilgisayar kartında, o bilgisayardaki **Uzak Ekran penceresinde** (Başlat menüsü) giriş
yapmış hesabın adı ve e-postası yazar. Panel orada tarayıcıda açıldıysa ya da ajan
bunu bilmeyen eski bir sürümse yazmaz; karttaki **Güncelle** ile yenileyin.

**Firmalar:** aynı sunucuyu birden çok firma kullanacaksa **Ayarlar → Firmalar** bölümünden ekleyin (yalnız sunucu
yöneticisi görür). Bir firmanın hesapları öbür firmanın bilgisayarlarını, hesaplarını ve sohbetlerini görmez; mesh'te
de bilgisayarları birbirine erişemez.

- Yeni bilgisayar, kayıt anahtarını üretirken seçtiğiniz firmaya girer. Sunucunun ortak anahtarıyla kaydolan
  bilgisayar ana firmanındır; ortak anahtarı başka bir firmaya vermeyin.
- Kayıtlı bir bilgisayarı kartındaki üç noktadan **Firmaya taşı** ile taşırsınız. Eski firmasındaki izinleri silinir.
- Toplantı linki firmaya bakmaz: linki verdiğiniz kişi başka firmadan da olsa hesabıyla katılır. Hesabı olmayan
  [misafir](#hesabı-olmayan-misafir) hiçbir firmanın değildir, yalnız o toplantıyı görür.

---

### 9a. İki adımlı giriş

Açarsanız girerken şifrenizden sonra telefonunuzdaki bir uygulamanın 6 haneli kodu da sorulur. Şifrenizi öğrenen biri
hesabınıza giremez.

1. Telefonunuzda bir doğrulama uygulaması olsun: Google Authenticator, Microsoft Authenticator ya da iPhone'un kendi
   **Şifreler** uygulaması.
2. Panelde **Ayarlar → Profil → İki adımlı girişi aç**'a basıp şifrenizi yazın.
3. Karekodu uygulamayla okutun. Panel zaten o telefonda açıksa **buradan açın**'a dokunun.
4. Uygulamanın gösterdiği kodu yazıp **Aç**'a basın.
5. Çıkan 10 kurtarma kodunu telefonunuzdan başka bir yere saklayın. Bir daha gösterilmez.

- Açık oturumlarınız kapanmaz; kod bir sonraki girişte sorulur. Şifrenizi başkası biliyor olabilirse şifrenizi de
  değiştirin: o, bütün oturumları kapatır.
- **Telefonunuz yanınızda değilse** kod ekranında **Telefonum yanımda değil**'e basıp kurtarma kodlarından birini
  yazın. Her biri bir kez kullanılır; azalınca **Ayarlar → Profil → Yeni kurtarma kodları** ile yenileyin.
- **Kodlar da kaybolduysa** hesabınızı yöneten kişi **Ayarlar → Giriş hesapları**'ndan kapatır. Sunucu ayarındaki
  yönetici hesabı için sunucuda bir komut gerekir ([ADR-022](docs/adr/022-iki-adimli-giris.md#telefon-kaybolursa)).
- Kod hep yanlış çıkıyorsa telefonun saatini otomatiğe alın.
- `kur.cmd -Eposta` ile bilgisayar eklerken de kod sorulur.

**Çok deneme:** aynı yerden 5 yanlış şifreden sonra 15 dakika beklenir. Bir hesaba bir günde, daha önce hiç girilmemiş
cihazlardan toplam 20 yanlış şifre denenirse o hesaba 24 saat yalnız daha önce giriş yapılmış cihazlardan girilir.

---

### 10. Üye olmak ve ID ile bağlanmak

**Üye olmak:** giriş ekranında **Üye ol**'a basın, **Kişisel** ya da **Kurumsal**'ı seçin (kurumsalda firma adı
zorunludur), bilgilerinizi yazın ve e-postanıza gelen 6 haneli kodu girin. **Üye ol** görünmüyorsa sunucuda üyelik
kapalıdır.

**Bilgisayar eklemek:** ajan paketinin klasöründe, PowerShell'de:

```powershell
.\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -Eposta siz@ornek.com
```

Panel şifrenizi sorar ve bilgisayarı hesabınıza ekler. Paket ve hazır komut panelde **Cihaz Kaydı → Yeni anahtar**
penceresinde de durur. Aynı hesaba
eklenen bilgisayarlar birbirine izin istemeden bağlanır. Başka bir hesapta kayıtlı bilgisayarı önce o hesabın
panelinden silin.

**Şifrenizi unuttuysanız:** giriş ekranında **Şifremi unuttum**'a basıp e-postanızı yazın, gelen 8 haneli kodla yeni
şifre verin. Yazı görünmüyorsa sunucuda posta ayarı yoktur; yöneticinize başvurun. **Şifreyi değiştirmek:**
**Ayarlar → Profil → Şifreyi değiştir**. İkisinde de öbür cihazlardaki oturumlar ve açık bağlantılar kapanır.

**Hesabınızı silmek:** **Ayarlar → Profil → Hesabımı sil**. Şifreniz (iki adımlı giriş açıksa kod da) sorulur; geri
alınamaz. Düğme kendi üye olanlarda ve onların firmalarına eklenen hesaplarda görünür.

- Firmanın son hesabıysanız bilgisayarlar, toplantı kayıtları ve ID ile verilen izinler de silinir.
- Firmada başka hesap varsa ve tek yönetici sizseniz önce birini firma yöneticisi yapın ya da öbür hesapları silin.
- Sohbet ve toplantılardan, karşı tarafta hesabı duran kimse kalmayanlar silinir; diğerleri karşı taraftakilerde durur.
- "Yalnız toplantı" hesabının ayarlar sayfası yoktur; onu firma yöneticisi siler.

**Sınırlar:** kendiniz üye olduysanız en çok 10 bilgisayar, 10 hesap ve 1 GB sohbet dosyası + toplantı kaydı
tutabilirsiniz (sunucuyu işleten değiştirebilir). Ne kadar kullandığınız **Ayarlar → Üyelik kullanımı**'nda yazar;
yer açmak için eski dosyalı mesajları, kayıtları ya da kullanmadığınız bilgisayarı silin.

**Başka birinin bilgisayarına bağlanmak:**

1. Karşı taraf size bilgisayarının 9 haneli ID'sini söyler (panelde bilgisayar kartında yazar).
2. **Bilgisayarlar → ID ile bağlan**'a ID'yi yazıp **İzin iste**'ye basın.
3. Karşı tarafın panelinde istek çıkar. **1 saat**, **1 gün** ya da **Süresiz** seçince ekran sizde kendiliğinden açılır.

**Siz istemeden izin vermek:** **Paylaşım → ID ile izin ver**'e karşı tarafın ID'sini yazın, kim olduğuna bakın,
bilgisayarları ve süreyi seçin. ID bir hesabın ya da bir bilgisayarın olabilir; bilgisayarın ID'sine verilen izni o
bilgisayarı kullanan hesaplar kullanır.

- ID'nizi bilen biri yalnız izin isteyebilir; siz izin vermeden hiçbir şey göremez.
- İzin verdiğiniz kişi ekranı görür, fare ve klavyeyi kullanır, dosya aktarır. Kayıtlarınızı göremez, bilgisayarı
  silemez, güncelleyemez, uyandıramaz.
- **Paylaşım → Verdiğiniz izinler → İzni kaldır** açık bağlantıyı da hemen kapatır (ajan 27 Aralık 2026'dan eskiyse
  yalnız yeni bağlantıyı engeller).
- Kurumsal hesapta izni firma yöneticisi verir.

**Üyeliği açmak (sunucuyu işleten):** `infra/docker/.env` dosyasında `UZEK_SIGNUP=true` ve kod postası için
`UZEK_SMTP_ADDR`, `UZEK_SMTP_USER`, `UZEK_SMTP_PASSWORD` (Gmail'de uygulama şifresi) ayarlayıp
`docker compose up -d control-plane` çalıştırın. Posta ayarı yoksa kod istenmez, hesaplar "e-postası doğrulanmadı"
diye işaretlenir. Üyelerin bilgisayarlarını siz de görmezsiniz. Üye başına sınırlar `UZEK_MEMBER_MAX_COMPUTERS`,
`UZEK_MEMBER_MAX_ACCOUNTS` ve `UZEK_MEMBER_MAX_STORAGE_MB` ile değişir. KVKK aydınlatma metni için
`infra/docker/metinler/aydinlatma.ornek.md` dosyasını aynı klasöre `aydinlatma.md` adıyla kopyalayıp `[DOLDURUN: …]`
yerlerini doldurun ve hukukçuya okutun; doldurulunca giriş ekranında kendiliğinden görünür. İnternete açmadan önce
[eksikler listesine](docs/adr/017-uyelik-ve-id-ile-izin.md) bakın.

---

## 🔧 Gelişmiş Özellikler

### 1. Dosya Aktarımı

**Panelden gönderme (Panel → Ajan):**
1. Kenar çubuğunda **Dosya Transferleri**'ni açın ve hedef bilgisayarı seçin
2. Dosyaları sürükleyip bırakın ya da seçin
3. İlerleme, hız ve kalan süreyi izleyin; transferi duraklatıp devam ettirebilirsiniz
4. Ajan dosyaları varsayılan olarak `İndirilenler\Uzak Ekran` klasörüne yazar (`Agent:FileTransfer:IncomingDirectory`)

**Uzak bilgisayardan alma:**
- Panelde uzak dosya gezginiyle klasörlerde gezinip dosya indirebilirsiniz: bilgisayarda çift
  tıklayın, telefonda bir kez dokunun. İndirme şimdilik yavaştır (büyük dosyalar dakikalar sürer).
- Ajan tarafında Explorer'da dosyaya sağ tıklayıp **Gönder → Uzak Ekran paneline gönder** deyin;
  panelde "Gelen Dosyalar" altında **Kabul / Reddet** çıkar. Klasörler dosya listesine açılır.

**Teknik Detaylar:**
- Protokol sürüm 2, WebRTC `file` veri kanalı, mesaj türleri `0x40-0x4B`
- Kesintide kaldığı yerden devam (`Accept(offset)`), 1 MB gönderim penceresi
- Bütünlük: **BLAKE3** özeti (ajan ve panel aynı test vektörleriyle doğrulanır)
- 64 bit boyut ve konum: 4 GB üstü dosyalar desteklenir
- Güvenlik: göreli yollar ve UNC yolları reddedilir; `AllowedRoots` ile izin verilen klasörler sınırlandırılabilir
- `AllowedRoots` tanımlıyken izinli klasördeki bir junction ya da sembolik bağlantı, yalnız yine
  izinli bir klasöre çıkıyorsa açılır ve listede görünür; dışarı çıkanlar gizlenir. OneDrive
  klasörleri normal klasör gibi davranır. "Gönder" menüsü bağlantılı klasörlerin içine girmez.

### 2. Ortak Pano

- **Biçimler**: metin, HTML, RTF ve görsel (PNG), iki yönlü (veri kanalı mesajı `0x24`, büyük içerik `0x25` parçaları)
- **Döngü önleme**: kaynak kimliği + sıra numarası ile aynı içerik geri yansımaz
- **Gizli içerik**: parola yöneticilerinin "gizli" işaretlediği kopyalar varsayılan olarak gönderilmez (`Agent:Clipboard:SyncSecrets`)
- **Dosyalar**: ajanda kopyalanan dosyalar panelde liste olarak görünür ve dosya transferiyle indirilir
- **Uzak ekrandayken**: `Ctrl+V` karşı bilgisayarın kendi panosunu yapıştırır. Bu cihazda
  kopyaladığınızı göndermek için üstteki pano düğmesine (telefonda dokunma biçimi menüsünde
  **Panomu bu bilgisayara gönder**) basın, sonra karşıda yapıştırın
- Ajan Windows servisi (session 0) olarak çalışırken kullanıcı panosuna erişemez; pano için ajanı kullanıcı oturumunda çalıştırın

### 2a. Çoklu Ekran (KVM)

Yan yana duran bilgisayarları tek fare ve klavyeyle kullanırsınız. İki bilgisayarda da ajanın bu özelliği taşıyan sürümü kurulu ve oturum açık olmalı.

**Kurma (bir kez):**
1. Panelde **Çoklu Ekran** sayfasını açın, yan yana duran bilgisayarları seçin. İkincisini seçince geçiş açılır
2. Bilgisayarları masanızda durdukları gibi sürükleyin. Durumları **Hazır** olunca sayfayı kapatabilirsiniz

**Kullanma:**
- Fareyi ekranın kenarında biraz daha itin, öbür bilgisayarda devam eder. Klavye de imlecin olduğu bilgisayarda çalışır
- Ekranın köşelerinden ve bir şey sürüklerken geçilmez
- Bir bilgisayarda kopyaladığınız yazı ve resim (`Ctrl+C`) öbüründe yapıştırılabilir (`Ctrl+V`). Büyük bir resim birkaç saniye sürer. Dosyalar geçmez; onlar için dosya transferini kullanın
- `Ctrl+Alt+Shift+M` geçişi ve ortak panoyu o bilgisayarda durdurur, imleç öbür taraftaysa geri getirir. Yeniden basınca açılır
- Öbür bilgisayar kilitlenir, kapanır ya da bağlantısı koparsa fare kendi bilgisayarına döner

**Geçmiyorsa** sayfada bilgisayarın altındaki yazıya bakın. Bilgisayarların birbirine doğrudan ulaşması gerekir (aynı ağ, Tailscale ya da mesh). Kilitli ekrana, yönetici izni (UAC) sorusuna ve Windows Uzak Masaüstü oturumuna geçilmez. Fare geçiyor ama kopyaladığınız geçmiyorsa iki bilgisayarda da ajanı güncelleyin.

Bir bilgisayarın ikinci monitörünü görmek ayrı bir şeydir: uzak ekranda üstteki monitör simgesi.

### 2b. Ses

- Uzak bilgisayarın çaldığı ses (varsayılan çıkış aygıtı, WASAPI loopback) Opus ile kodlanıp WebRTC ses izi olarak panele gelir; 48 kHz stereo, 64 kbps (`Agent:Audio`)
- Ses yalnız bir panel bağlıyken yakalanır; bilgisayar sessizken paket gönderilmez. Varsayılan çıkış aygıtı değişirse (kulaklık takılınca) yakalama yeni aygıtta sürer
- Paneldeki hoparlör düğmesi sesi kapatır/açar. Tarayıcı sesi kendiliğinden başlatmazsa görüntünün üstünde "Uzak bilgisayarın sesini açmak için tıklayın" düğmesi çıkar
- Sesi tamamen kapatmak için ajanda `Agent:Audio:Enabled` = `false`; tek kanal (daha az bant) için `Agent:Audio:Channels` = `1`
- Görüntünün sol altındaki bağlantı istatistiklerinde "ses N kbps" görünür; ses çalarken ajan logunda 10 sn'de bir `Audio 10s` satırı yazılır

### 2c. Oturum Kaydı

Uzak ekranda gördüğünüzü videoya kaydeder. Yalnız siz başlatınca çalışır.

- **Bilgisayarda**: uzak ekranın üst çubuğundaki kırmızı nokta başlatır, aynı düğme durdurur.
- **Telefonda**: çubuktaki dokunma biçimi simgesi → **Kaydı başlat (sessiz video)**.
- Sürerken görüntünün köşesinde kırmızı işaret ve süre durur.
- Bağlantı penceresini kapatmak kaydı bitirir. Bağlantı koparsa kayıt bekler (o süre videoya girmez) ve
  2 dakikada dönmezseniz biter; sayfayı yenilemek bitirmez.
- Kayıt sürerken başka ekran seçerseniz aynı videoda o ekran devam eder.

Kenar çubuğundaki **Kayıtlar** sayfası bütün bilgisayarların kayıtlarını listeler: satıra basın izleyin,
yandaki düğmelerle indirin ya da silin.

- Kayıtlar alındıkları bilgisayarda durur (`C:\ProgramData\UzakEkran\Recordings`). İzlemek için o
  bilgisayarın açık olması gerekir; saklamak istediğinizi indirin.
- Kendiliğinden silinmezler. Diskte 2 GB'tan az yer kalınca süren kayıt durur.
- Ses, tuşlar ve fare kaydedilmez; ekranda görünen her şey kaydedilir. Uzak bilgisayarın kendi ekranında
  kayıt işareti çıkmaz.
- **Özel mod**da yalnız **Akıcı görüntü** açıkken kaydedilir.
- Donanım kodlayıcısı olmayan bilgisayarın kaydı WebM olur; iPhone'da iOS 17.4 ya da yenisi ister.
- Bir bilgisayarda kaydı kapatmak için ajanda `Agent:Recording:Enabled` = `false`; başka klasör için
  `Agent:Recording:RecordingDirectory`.

Tasarım: [ADR-009](docs/adr/009-oturum-kaydi.md).

### 2d. Toplantılar

Kenar çubuğundaki **Toplantılar** sayfasından açılır.

- **Hemen başlat** toplantıyı açar. **Planla** ile ad, gün, saat, süre ve tekrar verip kimlerin göreceğini
  seçersiniz ([takvim](#takvim-ve-tekrarlayan-toplantılar)); seçtikleriniz toplantıyı kendi panellerinde
  görür; paneli açık olan, 5 dakika kala ve biri girince uyarı alır.
- **Daveti kopyala** adı, saati ve linki kopyalar; mesajla ya da e-postayla siz gönderirsiniz. Bu link panelde
  hesabı olanlar içindir; hesabı olmayanlara [misafir linki](#hesabı-olmayan-misafir) gönderin. Sık katılan ama
  bilgisayarlarınızı görmemesi gereken kişiye **Ayarlar → Giriş hesapları → Yeni hesap** bölümünde **Yalnız
  toplantı** yetkili bir hesap da açabilirsiniz.
- Girmeden önce kendi görüntünüzü görür, kamera, mikrofon ve hoparlör seçersiniz. Mikrofon çalışıyorsa
  konuşunca yeşil çubuk oynar.
- Odada: mikrofon, kamera, ekran paylaşma, el kaldırma, tepki, yazışma, katılanlar. Bir görüntünün
  köşesindeki raptiye onu büyütür.
- **Arka planı bulanıklaştır** (girmeden önce kameranın altında, odada kamera düğmesinin yanındaki yuvarlak
  diyafram simgesi) arkanızdaki odayı bulanık gösterir. Seçim o cihazda hatırlanır ve aramalarda da geçer.
  Bulanıklaştırma başlatılamazsa kameranız açılmaz, size söylenir. Eski cihazları yorabilir; iOS 17 öncesi
  iPhone'da düğme görünmez. Saç ve parmak kenarlarında kusursuz değildir.
- **Küçült** toplantıyı köşeye alır; bu sırada paneli ve uzak bilgisayarları kullanırsınız. Küçük pencere
  sürüklenir.
- **Ekran paylaş** bu cihazın ekranını, bir pencereyi, bir sekmeyi ya da [bilgisayarlarınızdan
  birini](#toplantıda-bilgisayar-paylaşmak) gösterir.
- Toplantıyı açan kişi (ve yönetici) mikrofon kapatır, kişi çıkarır, **Ayrıl** düğmesinden toplantıyı
  herkes için bitirir. Çıkarılan kişi toplantı bitene kadar giremez (misafir yeniden kapıya
  gelebilir, size sorulur).
- Yazışma toplantı bitince de Toplantılar sayfasından okunur; toplantıyı silmek yazışmasını da siler.
- iPhone ve iPad kendi ekranını paylaşamaz, paylaşılanı görür; bilgisayarlarınızdan birini paylaşabilir.

#### Hesabı olmayan misafir

1. Toplantının satırındaki **Misafir linki** düğmesine (toplantıdayken **Katılanlar** bölümüne) basıp **Misafir
   linkini aç**'ı seçin. **Misafir davetini kopyala** adı, saati ve linki kopyalar; siz gönderirsiniz.
2. Misafir linki tarayıcıda açar, adını yazar, **Katıl**'a basar. Hesap ya da program gerekmez, telefondan da olur.
3. Size **"… (misafir) toplantıya girmek istiyor"** sorusu gelir: **İçeri al** ya da **Geri çevir**.

- Misafir konuşur, görüntüsünü ve ekranını paylaşır, yazar, el kaldırır. Kayıtları, bilgisayarlarınızı,
  kişilerinizi, e-posta adreslerini ve içeri alınmadan önce yazılanları görmez; paylaştığınız bilgisayarı izler ama
  kontrol edemez.
- Adının sonunda hep **(misafir)** yazar. Adını kendisi yazdığı için kim olduğunu bilmeden içeri almayın.
- **Misafirleri ben içeri alayım** işaretini kaldırırsanız, hesabı olan biri içerideyken linki bilen herkes
  sorulmadan girer. Bir misafiri çıkarınca işaret kendiliğinden geri gelir. İşaret açıkken başka firmadan hesabı
  olanlar da toplantı koduyla giremez, misafir linkiyle gelir.
- **Linki kapat** linki kalıcı olarak geçersiz yapar; içeridekiler kalır. Yeniden açınca link değişir.
- Link kendiliğinden kapanmaz: tekrarlayan toplantıda her tarihte aynı link geçer. Toplantı bitince içeri alınan
  misafirlerin izni silinir, sonraki tarihte yeniden sorulur.
- Misafirin panel adresinize ve toplantı sunucusunun [adresine](#sunucuda-açmak) ulaşabilmesi gerekir. Panel yalnız
  Tailscale ağınızdan açılıyorsa link de yalnız o ağdaki cihazlarda çalışır.

#### Toplantıda bilgisayar paylaşmak

1. **Ekran paylaş** düğmesinin listesinden bilgisayarı seçin. Herkes ekranını görür.
2. Görüntünün üstündeki **Kontrol iste** düğmesine basan kişi için size soru gelir. İzin verirseniz fare ve
   klavyesi o bilgisayarda çalışır. Aynı anda bir kişi kontrol eder.
3. Kontrolü istediğiniz an geri alırsınız; **Paylaşımı durdur** herkes için kapatır.

- İzin verdiğiniz kişi o bilgisayarda sizin yapabildiğiniz her şeyi yapabilir: yalnız güvendiğinize verin ve
  ekranı izleyin.
- Birden çok ekran varsa hangisinin görüneceğini siz seçersiniz. Bilgisayarın sesi de toplantıda duyulur.
- Paylaşım sizin panelinizden geçer: sekmeyi kapatırsanız ya da toplantıdan çıkarsanız biter.
- Başında oturduğunuz bilgisayarı paylaşırsanız ekran kendini iç içe gösterir. **Burada gösterme** onu
  yalnız sizin ekranınızda gizler.

#### Kayıt

- Toplantıyı açan kişi (ya da yönetici) içerideyken üstteki **Kaydet** düğmesiyle başlatır, aynı düğmeyle
  durdurur. Aramada iki taraf da kaydedebilir.
- Kayıt sürerken herkes **Kaydediliyor** yazısını görür; başlayınca ve sonradan girene ayrıca haber verilir.
- Kayıtta paylaşılan ekran, o yoksa konuşanın kamerası görünür; herkesin sesi duyulur. Yazışma videoda yoktur.
- Kenar çubuğundaki **Kayıtlar** sayfasının **Toplantılar ve aramalar** bölümünden izlenir, indirilir,
  silinir. İzlerken **Bölümler** düğmesi kimin konuştuğunu ve neyin paylaşıldığını listeler; basınca oraya atlar.
- Toplantının kaydını çağrılanlar, girenler ve yöneticiler izler; açan kişi ve yönetici siler. Aramanın kaydını
  yalnız aramadakiler görür.
- Kayıtlar sunucuda durur ve kendiliğinden silinmez. Herkes çıkınca, 8 saatte ya da sunucuda 2 GB'tan az yer
  kalınca kayıt durur. iPhone'da iOS 17.4 ya da yenisi ister.

#### Takvim ve tekrarlayan toplantılar

- **Toplantılar** sayfasının üstündeki **Takvim** haftayı gösterir; bilgisayarda boş bir saate basmak o saate
  toplantı planlar, bir toplantıya basmak ayrıntısını açar.
- **Planla** formundaki **Tekrar** ile toplantı her gün, hafta ya da ay yinelenir. Link ve yazışma bütün
  tarihler için aynıdır.
- **Düzenle** adı, saati, tekrarı ve çağrılanları değiştirir. Takvimde bir güne basıp **Yalnız bu günü iptal
  et** ile o günü çıkarırsınız. Tekrarlayan toplantıyı herkes için bitirmek yalnız o günü bitirir.
- **Takvime ekle** toplantıyı telefonunuzun ya da bilgisayarınızın takvimine ekler; 10 dakika kala uyarır.
  Sonradan yaptığınız değişiklik oraya geçmez, yeniden ekleyin.
- **Telefon takvimi** bütün toplantılarınız için bir adres verir. Telefon onu arada bir kendisi okur,
  değişiklikler de geçer. Telefon sunucuya ulaşamazken (Tailscale kapalıyken) eski hali görünür. Google
  Takvim adresi kendi sunucularından okuduğu için yalnız internete açık sunucuda çalışır.
- Adresi bilen herkes toplantılarınızın adını ve saatini görür; başkasının eline geçerse **Adresi yenile**.

#### Sunucuda açmak

1. `infra/docker/.env`:

   ```bash
   COMPOSE_PROFILES=toplanti
   UZEK_LIVEKIT_SECRET=...            # openssl rand -hex 32
   UZEK_LIVEKIT_NODE_IP=100.x.y.z     # katılanların sunucuya ulaştığı IP (ör. Tailscale IP'si)
   ```

2. Panele https adresi verin; tarayıcılar kamera ve mikrofonu http'de açmaz. Tailscale ile (yönetim
   sayfasında **DNS → HTTPS Certificates → Enable HTTPS** bir kez açılır; bilgisayarın adı herkese açık
   sertifika kayıtlarında görünür), sunucuda:

   ```bash
   tailscale serve --bg http://127.0.0.1:3000
   tailscale serve --bg --set-path /socket.io http://127.0.0.1:8080/socket.io
   tailscale serve --bg --set-path /api/v1 http://127.0.0.1:8080/api/v1
   tailscale serve --bg --set-path /livekit http://127.0.0.1:8080/livekit
   tailscale serve status             # https adresini yazar
   ```

   Adres yalnız Tailscale ağınızdan açılır. Başka bir https sunucusu kullanıyorsanız aynı dört yolu
   aynı adreslere yönlendirin (WebSocket dahil).

3. O adresi `UZEK_PUBLIC_PANEL_URL=https://...` olarak `.env`'e yazın ve `docker compose up -d --build`
   çalıştırın. Güvenlik duvarında UDP 7882 ve TCP 7881 açık olmalı.

Kapatmak için `UZEK_LIVEKIT_SECRET`'ı boşaltın. Tasarım: [ADR-010](docs/adr/010-toplanti.md), kayıt
[ADR-013](docs/adr/013-toplanti-kaydi.md), takvim [ADR-014](docs/adr/014-takvim.md),
misafir linki [ADR-018](docs/adr/018-misafir-linki.md).

### 2e. Sohbet ve arama

Kenar çubuğundaki **Sohbet** sayfasından açılır; yanındaki sayı okunmamış mesajlardır.

- **Kişiler** firmanızda hesabı olan herkesi gösterir; yeşil nokta paneli açık demektir. Ada tıklayınca
  sohbet, telefon ve kamera simgesine tıklayınca arama başlar. Yeni kişi **Ayarlar → Giriş hesapları**
  bölümünden eklenir.
- Sağ üstteki kişi simgesi yeni grup kurar. Gruba sonradan eklenen kişi yalnız eklendikten sonra
  yazılanları görür.
- **Dosya göndermek:** ataç düğmesi, dosyayı sohbetin üzerine sürüklemek ya da kopyalanan ekran
  görüntüsünü yapıştırmak (Ctrl+V). Bir mesajda en çok 10 dosya; dosya başına sınır 1 GB.
- Kendi mesajınızın yanındaki simgelerle (telefonda önce mesaja dokunun) düzeltir ya da herkes için
  silersiniz.
- **Aramak:** sohbetin üstündeki telefon ya da kamera simgesi. Karşı tarafın açık olan her panelinde
  45 saniye çalar; sesli ya da görüntülü yanıtlar. Arama, toplantı odasının aynısıdır: ekran paylaşılır,
  **Küçült** ile köşeye alınır, sohbeti yanında açılır.
- **Panel kapalıyken** haber almak için cihazda [bildirimleri açın](#panel-kapalıyken-bildirim). Windows'ta
  [Uzak Ekran penceresi](#8-windowsta-kendi-penceresinde) kapalıyken de kendisi çalar.
- **Yalnız toplantı** hesapları kişi listesini görmez ve sohbet açamaz; siz onlara yazınca yanıtlar.

Aramalar için toplantıların [sunucuda açık](#sunucuda-açmak) olması ve panelin https adresinden açılması
gerekir; http adresinde yalnız dinlenir, panel aramadan önce uyarır. Yazışma ve dosya gönderme orada da
çalışır. Mesajlar ve dosyalar sunucuda, veritabanının yanında durur. Dosya sınırları `.env`'de `UZEK_CHAT_MAX_FILE_MB` ve `UZEK_CHAT_MAX_TOTAL_MB` ile değişir.

#### Panel kapalıyken bildirim

Telefonun ekranı ya da panel kapalıyken gelen arama ve mesaj, bildirim olarak düşer. Her cihazda bir kez açılır:

1. **Yalnız iPhone ve iPad'de:** paneli Safari'de https adresinden açın, Paylaş düğmesi → **Ana Ekrana Ekle**.
   Sonra ana ekrandaki UzakEkran simgesinden açıp giriş yapın; Apple bildirimi yalnız oraya verir.
2. **Sohbet** sayfasının üstündeki zil düğmesine (ya da **Ayarlar → Bildirimler**), sonra **Bu cihazda aç**'a
   dokunun ve sorulunca izin verin.
3. **Deneme gönder**'e dokunup telefonu kilitleyin; 5 saniye sonra bildirim gelmeli. Telefonu açınca panel, bildirimin
   bu cihaza ulaşıp ulaşmadığını da yazar.

- Bildirimde yalnız kimin yazdığı görünür. **Mesajın metni de görünsün** ile o cihazda metin de gösterilir.
- Arama, telefon araması gibi sürekli çalmaz: 45 saniye boyunca 15 saniyede bir bildirim sesi çıkar. Yanıtlamak
  için bildirime dokunup paneli açın. Panel yalnız Tailscale ağındaysa Tailscale açık olmalı.
- Panel bir cihazda açıkken mesaj önce orada görünür; 5 saniyede okunmazsa öbür cihazlara bildirim gider.
- Oturumu kapatınca o cihaza bildirim gelmez. Paneli arada bir açın: 7 gün açılmazsa yeniden giriş istenir.

Sunucuda ayrı bir ayar yoktur: `UZEK_PUBLIC_PANEL_URL` yazılıysa açıktır. Sunucunun internete çıkabilmesi gerekir
(Apple, Google, Mozilla ve Microsoft'un bildirim hizmetleri). İçerik şifreli gider, onlar yalnız bir bildirim
gittiğini görür. Tasarım: [ADR-020](docs/adr/020-bildirimler.md).

Tasarım: [ADR-011](docs/adr/011-sohbet.md).

### 3. Çoklu Monitör Desteği

Bağlandığınız bilgisayarda birden çok ekran varsa üst çubukta, içinde ekran numarası yazan bir ekran
düğmesi çıkar (telefonda da). Dokununca ekranların masadaki dizilişi ve listesi açılır; birini seçince
görüntü ona geçer, fare ve dokunma da o ekrana gider.

- Seçim, ajan yeniden başlayana kadar hatırlanır; sonraki bağlantı aynı ekranla açılır.
- Seçtiğiniz ekran çekilir ya da kapatılırsa görüntü ana ekrana döner, geri gelince yeniden ona geçer.
- Dik duran ekranlar da düz görünür.
- Tek ekranlı bilgisayarda ve bu özellikten eski ajanda düğme çıkmaz.

İlk bağlantıda gösterilecek ekran ajanın ayarındadır (0 = ana ekran, sonra soldan sağa 1, 2...):

```json
"Capture": {
  "MonitorIndex": 0
}
```

### 3a. Ekran kartında küçültme ve renk dönüşümü

Ajan, yakalanan ekranı ekran kartında (Direct3D 11 video işlemcisi) video boyutuna küçültüp
NV12'ye çevirir; işlemciden 1080p yerine 720p kare okunur, zayıf PC'lerde işlemci yükü düşer.
Ekran kartı ya da sürücü bunu yapamazsa ajan logunda `GPU frame conversion: unavailable` yazar
ve eski (işlemcide) yola döner. Bir sorun çıkarsa kapatmak için:

```json
"Capture": {
  "GpuConversion": false,   // eski yol: kare işlemcide küçültülür ve çevrilir
  "OutputMaxHeight": 0      // 0 = Network.MaxVideoHeight (varsayılan 720)
}
```

Ajan varsayılan olarak normalin üstü öncelikle çalışır (`Agent.AboveNormalPriority`, varsayılan
`true`): uzak PC'de başka programlar işlemciyi doldurduğunda da yakalama, kodlama ve fare önce
çalışır. Panel, bağlantı birkaç saniye koptuğunda ekranı kapatmaz, "yeniden bağlanıyor" gösterir;
tarayıcı bağlantıdan vazgeçerse (yaklaşık 30 sn) oturum kapanır.

**Fare gecikmesi.** Panelin görüntünün altındaki satırı gidiş-dönüş (ağ), tampon (tarayıcının
bekletmesi) ve çözme sürelerini gösterir. Ajan logundaki `Video 10s` satırı ajan payını verir:
`capture to send` (yakalanan karenin kodlanıp gönderilmesine kadar) ve `input to send` (panelden
gelen fare hareketinden sonra yakalanan ilk karenin gönderilmesine kadar). Uzak imlecin görüntüyle
birlikte geç gelmesi göze ağır gelirse imleci videoya çizmeyi kapatın; panelde yalnız anında hareket
eden yerel imleç kalır, tıklama aynı yere düşer:

```json
"Capture": {
  "CursorCapture": false
}
```

Ajan, tarayıcı destekliyorsa her kareyi beklemeden göstermesini ister (RTP playout-delay uzantısı,
en az 0 en çok 0). Logda `Zero playout delay: on` yazar. Hareketli görüntü bozuk ya da kesik akarsa
kapatın:

```json
"Network": {
  "ZeroPlayoutDelay": false
}
```

Telefon ve tabletten açılan panel bunu istemez (logda `Zero playout delay: not offered`): dalgalı
Wi-Fi ya da mobil hatta geç gelen kareler takılma gibi görünürdü. Tarayıcı orada kareleri hattın
dalgalanması kadar bekletip düzgün aralıkla gösterir; imleci panel kendisi çizdiği için gecikmez.

### 4. TURN Sunucusu ile NAT Traversal

Kiralık sunucuda ([docs/SUNUCU_KURULUMU.md](docs/SUNUCU_KURULUMU.md)) TURN kurulu gelir ve panel adresini
control plane'den alır; ajanda ayar gerekmez. Kendi kurulumunuzda control plane'e `UZEK_TURN_URLS`,
`UZEK_TURN_SECRET` (coturn'ün `static-auth-secret`'ı) ve isterseniz `UZEK_STUN_URLS` verin.

TURN'ü ajanın da kullanması gerekiyorsa (appsettings.json):

```json
"TurnServersJson": "[{\"urls\":\"turn:turn.example.com:3478?transport=udp\",\"username\":\"user\",\"credential\":\"pass\"},{\"urls\":\"turns:turn.example.com:5349?transport=tcp\",\"username\":\"user\",\"credential\":\"pass\"}]",
"IceTransportPolicy": "relay"
```

**ICE Politikaları:**
| Politika | Açıklama | Kullanım Alanı |
|----------|----------|----------------|
| `all` | Host + SRFLX + Relay | Genel kullanım (varsayılan) |
| `relay` | Sadece TURN relay | Sıkı NAT/Firewall arkası |
| `nohost` | Host hariç (SRFLX + Relay) | VPN/Carrier-grade NAT |

### 5. Mesh VPN

Mesh, bilgisayarlara `100.64.x.y` adresleri verir; bilgisayarlar birbirine bu adreslerle
doğrudan (NAT delerek) ya da DERP rölesi üzerinden ulaşır. Ayrıntı:
[ADR-004](docs/adr/004-mesh-vpn-wireguard-go.md), [apps/meshd/README.md](apps/meshd/README.md).

1. Control plane'de DERP doğrulama anahtarı (`UZEK_DERP_VERIFY_KEY`, en az 16 karakter)
   tanımlı olmalı. Kayıt kapalıysa ya da herkese açıksa mesh kapalıdır (meshd 10 dakikada bir
   yeniden dener; [kayıt modları](docs/KAYIT_ANAHTARI.md#kayıt-modları)).
2. **Windows:** ek kurulum yok. `paketle.ps1` ile üretilen ajan meshd.exe ve wintun.dll'i
   içinde taşır ve mesh varsayılan açıktır. Ajan servis olarak (SYSTEM) ya da yönetici
   olarak çalışmalıdır; değilse logda "Mesh VPN needs administrator rights" yazar ve mesh
   kapalı kalır. Kapatmak için `appsettings.json`'da `"Mesh": { "Enabled": false }`.
3. **Linux:** `uzakmesh-<sürüm>-linux-amd64.tar.gz` arşivini açın, `sudo ./kur.sh`,
   `/etc/uzakmesh/meshd.json`'da `control_url` ve `enrollment_key`'i (panelden alınan anahtar) yazın,
   `sudo systemctl enable --now uzakmesh`.
4. **Onay:** yeni bilgisayar panelin **Mesh Ağı** sayfasında "Onay bekleyenler" altında
   görünür (kenar çubuğunda kırmızı sayı). **Onayla**'ya basana kadar mesh adresi olur ama
   hiçbir bilgisayara erişemez, ona da kimse erişemez; `meshctl status` "ONAY BEKLİYOR"
   yazar. Onaylı bir bilgisayarı **Onayı kaldır** ile mesh'ten çıkarabilirsiniz. Daha önce
   onaylanmış bir bilgisayar başka bir anahtarla yeniden kaydolursa yeniden onay bekler ve
   panel bunu uyarıyla gösterir; bunu siz yapmadıysanız onaylamayın. Yalnız kapalı bir ağda
   onayı kapatmak için control plane'de `mesh.auto_approve: true`.

Durum: panelde **Mesh Ağı** sayfası her bilgisayar çiftinin birbirine doğrudan mı yoksa
DERP rölesi üzerinden mi bağlandığını, doğrudan yolun gecikmesini, son el sıkışmayı ve her
bilgisayarın röle bağlantısını gösterir (bilgisayarlar 15 saniyede bir bildirir). Bilgisayarın
kendisinde: `meshctl status` (Windows'ta `%ProgramFiles%\UzakEkran\mesh\meshctl.exe`),
`meshctl ping 100.64.0.2`, Prometheus için `http://127.0.0.1:41112/metrics`.

Erişim kuralları panel yöneticisinin ACL'idir (`POST /api/v1/policy`; etiketler
`PUT /api/v1/nodes/<id>/tags`); Mesh Ağı sayfası geçerli kuralları özetler. Varsayılan
kural onaylı bilgisayarların hepsini birbirine açar; kural listesi boşsa hiçbir trafiğe
izin verilmez. Windows'ta mesh bağdaştırıcısı "genel ağ" sayılır: mesh'ten gelen
bağlantılara yalnız ping ve ajanın kendisi (uzak ekran) açıktır, diğer servisler (SMB, RDP)
Windows güvenlik duvarının genel ağ kurallarına uyar. Bağdaştırıcıya gelen her şeyi açmak için
`"Mesh": { "WindowsFirewall": true }` (ACL yine uygulanır).

#### Telefon ve tableti mesh'e ekleme

Telefon, ücretsiz **WireGuard** uygulamasıyla (App Store, Google Play) sürekli açık duran bir
bilgisayarınız üzerinden mesh'e girer. iPhone'la aynı Wi-Fi'da denendi, dışarıdan henüz denenmedi. Telefonda aynı anda tek VPN
açık olabilir; WireGuard açıkken Tailscale kapanır.

1. Panelde **Cihaz Kaydı** > **Yeni anahtar** ile tek kullanımlık bir anahtar alın.
2. Sürekli açık bilgisayarda, yönetici PowerShell'de (Linux'ta `sudo meshctl ...`):

   ```powershell
   & "$env:ProgramFiles\UzakEkran\mesh\meshctl.exe" telefon ekle "Ayşe iPhone" -anahtar UZK-... -adres ev.example.com
   ```

   `-adres` evinizin internetteki adresidir (alan adı ya da IP); yazmazsanız şu anki IP kullanılır ve
   o değişince telefon bağlanamaz.
3. Telefonda WireGuard > **+** > **Karekoddan oluştur** deyip ekrandaki kodu okutun. Kod bir anahtar
   gibidir ve bir daha gösterilmez; ekran görüntüsünü saklamayın.
4. Panelde **Mesh Ağı** sayfasında telefonu onaylayın.
5. Modemde UDP 51820 portunu o bilgisayara yönlendirin (komut yerel adresini yazar). İnternet
   sağlayıcınız ortak IP (CGNAT) veriyorsa bu yol çalışmaz.
6. Uygulamada bağlantıyı açın ve tarayıcıda `http://<sunucunun mesh adresi>:3000` adresine gidin.
   Açılmıyorsa sunucunun güvenlik duvarında bu porta ve 8080'e (canlı bağlantı) izin verin.
   Uzak ekranın hangi yoldan geldiği, görüntünün altındaki istatistik satırında yazar (`yol: mesh`,
   `yerel ağ`, `Tailscale`...). Evdeyken görüntü çoğu zaman mesh'e girmeden, doğrudan gelir; yalnız
   mesh'i denemek için adresin sonuna `/?yol=mesh` ekleyin.
   Toplantı ve aramaların görüntüsü ile sesi bu adresten geçmez; sunucunun toplantı adresi başka bir ağdaysa
   o ağdan bağlanın.

Telefon **Bilgisayarlarım** listesinde görünmez, çünkü ona bağlanılmaz; **Mesh Ağı** ve **Cihaz Kaydı**
sayfalarındadır.

Kaybolan telefonu `meshctl telefon sil "Ayşe iPhone"` ile ya da **Mesh Ağı** sayfasında onayını
kaldırarak kesin. O telefonda açık kalmış panel oturumu bununla kapanmaz.
Telefonların bağlandığı bilgisayar çalınırsa panelde yalnız onu değil, üzerinden bağlanan **her
telefonu da** silin: telefonların mesh anahtarları o bilgisayarda durur.

---

## 🐛 Sorun Giderme

### Yaygın Hatalar ve Çözümleri

| Hata | Sebep | Çözüm |
|------|-------|-------|
| `WebSocket connection failed` | Sunucuya ulaşılamıyor | Control plane URL/port (8080), firewall, Tailscale IP |
| `ICE connection failed` | NAT traversal başarısız | TURN sunucusu ekleyin, `relay` modu deneyin |
| Cihaz panelde çevrim içi ama ekran gelmiyor, ~15 sn sonra kopuyor (ajan logunda `WebRTC connection state: failed`) | Panelin açıldığı PC ajana yalnız Tailscale ya da başka bir ağ üzerinden ulaşabiliyor (ör. aynı modemde ama istemci yalıtımlı ayrı Wi-Fi ağları) ve ajan yalnız varsayılan ağ arayüzünün adresini sunuyor | `IceIncludeAllInterfaces` açık olmalı (varsayılan `true`); bu ayardan önceki ajanı güncelleyin. Geçici çözüm: iki PC'yi aynı Wi-Fi'a bağlayın |
| Bağlantı birkaç denemede de kurulamıyor (panel yol bulunamazsa 5 sn sonra kendisi yeniden dener, toplam 3 kez); ajan logunda `ICE failed` ya da `The panel gave up before a path was found` | Satırın devamı nedeni gösterir: `checks from the panel: none` ise panelin paketleri bu PC'ye hiç ulaşmadı; `refused` varsa ulaştı ama reddedildi; adresler var, `answers: none` ise ajanın cevapları panele dönmüyor | İki uç aynı Tailscale ağında mı, PC'nin güvenlik duvarı ajana izin veriyor mu bakın; gerekirse TURN ekleyin |
| Cihaz panelde çevrim içi ama bağlantı "Bağlanıyor..."da kalıyor; ajan logunda isteğe dair hiçbir satır yok, daha önce `Signaling connection lost` ve `Signaling loop ended` var | Eski ajan, sunucuyla bağlantısı kopup yeniden kurulunca gelen mesajları okumayı bırakıyordu: kendini çevrim içi bildirir ama teklifleri görmez | Ajanı yeniden başlatın (`kur.cmd -Durdur`, sonra `-Baslat`) ve bu düzeltmeyi içeren sürüme güncelleyin |
| `Authentication failed` | JWT/anahtar uyuşmazlığı | Private/Public key eşleşmesini, ECDSA P-256 formatını kontrol edin |
| `Kayıt anahtarı daha önce kullanılmış` / `süresi dolmuş` | Tek kullanımlık anahtar bir bilgisayarı kaydeder ve süresi dolar | Panelde **Cihaz Kaydı** > **Yeni anahtar** |
| `Bu bilgisayar panelden silinmiş` | Panelden silinen bilgisayar engellenir | Panelde **Cihaz Kaydı** > **Engeli kaldır** |
| Özel mod: `Windows girişi reddetti` / `bağlantıyı kabul etmedi` | PIN yazıldı, parola yanlış ya da hesap yalnız Windows Hello'ya izin veriyor | Hesabın parolasını yazın; [Özel Mod](#6-özel-mod-karşı-ekran-kilitli) 3. adım |
| Özel mod: `Bilgisayara ulaşılamıyor` | Kapalı, uykuda ya da giriş ekranında Tailscale bağlı değil | [Özel Mod](#6-özel-mod-karşı-ekran-kilitli) 4. adım; adres değiştiyse pencerede elle yazın |
| **Kayıtlar**: `Kayıt için ajanının güncellenmesi gereken` | O bilgisayardaki ajan kayıttan önceki sürüm | Kartındaki **Güncelle** ya da `kur.cmd` |
| Kayıt izlenirken `Kayıt okunamadı` | Kaydın durduğu bilgisayar kapandı ya da bağlantısı koptu | Bilgisayar açılınca **Tekrar dene**; kaldığı yerden sürer |
| **Uyandır**: `Aynı ağda açık başka bir bilgisayar yok` | O ağda çalışan ajan yok ya da bilgisayarlar ayrı ağlarda (ör. farklı Wi-Fi) | Aynı ağda bir bilgisayarı açık tutun |
| **Uyandır**: sinyal gitti ama `Açılmadı` | Bilgisayar tamamen kapalı, kablosuzda ya da uyandırma ayarı kapalı | [Uyandırma](#7-uyuyan-bilgisayarı-uyandırma) adımları |
| Toplantı: `Bu adres şifreli (https) olmadığı için` | Panel http adresinden açık | Https adresini açın; yoksa [Toplantılar](#2d-toplantılar) "Sunucuda açmak" 2. adım |
| Toplantı: `Toplantı sunucusu yanıt vermiyor` | LiveKit çalışmıyor ya da sırrı control plane'inkinden farklı | `docker compose ps livekit`, `docker compose logs livekit`; ikisi de sırrı `.env`'den alır |
| Toplantıya girilemiyor: `Toplantı sunucusuna bağlanılamadı` | Katılan `UZEK_LIVEKIT_NODE_IP` adresine ulaşamıyor ya da portlar kapalı | IP'yi ve güvenlik duvarında UDP 7882 / TCP 7881'i denetleyin; katılan Tailscale'e bağlı olmalı |
| Misafir: `Bu link bir toplantı açmıyor` | Link kapatıldı, eksik kopyalandı ya da toplantı silindi | Toplantının **Misafir linki** bölümünden yenisini kopyalayıp gönderin |
| Misafir linki hiç açılmıyor | Misafirin cihazı panel adresine ulaşamıyor (ör. adres yalnız Tailscale ağında) | Panele misafirin de ulaşabildiği bir https adresi verin |
| Sohbet: `Sunucuya yeniden bağlanılıyor…` geçmiyor | Https'i dağıtan sunucu WebSocket geçirmiyor | `/api/v1` yolunu [Toplantılar](#2d-toplantılar) "Sunucuda açmak" 2. adımdaki gibi yönlendirin; o zamana kadar mesajlar en geç 15 sn'de bir gelir |
| Sohbet: `Sunucuda dosyalara ayrılan yer doldu` | Gönderilen dosyalar 20 GB'ı buldu | Eski dosyalı mesajları silin ya da `.env`'de `UZEK_CHAT_MAX_TOTAL_MB`'ı büyütün |
| Aramada ya da toplantıda ses ve görüntü yok, yazışma çalışıyor | Panel http adresinden açık; tarayıcı orada mikrofonu ve kamerayı açmaz | İki cihazda da https adresini açın (Sohbet sayfasındaki **Güvenli adresi aç**), orada giriş yapıp mikrofona izin verin |
| Toplantı kaydı: `Sunucuda kayıt için yer yok` | Sunucuda 2 GB'tan az boş yer var | Eski kayıtları **Kayıtlar** sayfasından indirip silin |
| Telefon takvimi değişiklikleri göstermiyor | Telefon sunucuya ulaşamıyor ya da henüz yeniden okumadı | Tailscale'i açın; iPhone'da Takvim → Takvimler sayfasını aşağı çekin |
| Uzak Ekran penceresi: `Panele ulaşılamıyor` | Sunucu kapalı ya da ağ (Tailscale) bağlı değil | Bağlantı gelince kendiliğinden açılır; adres değiştiyse **Panel adresi** |
| Uzak Ekran penceresi: `Bir Windows bileşeni eksik` | WebView2 kurulu değil | **İndir**, kurun, **Yeniden dene** |
| Girişte `Bu hesap için son 24 saatte çok fazla yanlış şifre denendi` | Tanınmayan cihazlardan 20 yanlış şifre denendi, belki siz değilsiniz | Daha önce giriş yaptığınız cihazdan girin ya da **Şifremi unuttum**; bkz. [İki adımlı giriş](#9a-iki-adımlı-giriş) |
| Uzak Ekran penceresi kapalıyken arama çalmıyor | Programdan çıkılmış ya da giriş yapılmamış | Saatin yanında simge var mı bakın; üzerine gelince `giriş yapılmadı` yazıyorsa açıp giriş yapın |
| Telefona bildirim gelmiyor | İzin kapalı, panel ana ekrandan açılmamış ya da sunucu bildirim hizmetine ulaşamıyor | Zil düğmesinden **Deneme gönder**: hata varsa nedenini yazar. "Ulaştı" yazıyorsa iPhone'da Ayarlar → Bildirimler → UzakEkran ve Odak modunu denetleyin; "ulaşmadı" yazıyorsa **Bu cihazda kapat** deyip yeniden açın |
| Bildirime dokununca panel açılmıyor | Telefon panel adresine ulaşamıyor | Panel yalnız Tailscale ağındaysa Tailscale'i açın |
| Arama düğmeleri yok | Sunucuda toplantılar kapalı | [Toplantılar](#2d-toplantılar) "Sunucuda açmak" |
| Normal bağlantıda `Bilgisayarın ekranı kilitli` | Windows oturumu kilitli ve ekransız | Özel bağlanıp **Normal bağlantıya geç** |
| `No video frames` | Ekran yakalama hatası | WGC/Duplication API izni, monitor index, yönetici izni |
| `Input not working` | İzin eksikliği | Yönetici olarak çalıştırın, UAC ayarları |
| Ses gelmiyor | Tarayıcı otomatik oynatmayı engelledi, ajan RDP oturumunda ya da çıkış aygıtı yok | Görüntüye bir kez tıklayın; ajan logunda `Audio: capture` satırlarına bakın; RDP yerine konsol oturumu kullanın |
| `High latency` | Ağ/encoding | Kaliteyi düşürün (60→30), bitrate azaltın |
| `appsettings.json not found` | EXE yanında config yok | `Environment.ProcessPath` fixli EXE kullanın, wizard çalıştırın |
| `Mesh VPN is off: ...` / `needs administrator rights` | Ajan yönetici değil, `ControlPlaneUrl` boş ya da paket meshd içermiyor | Ajanı servis olarak kurun; `paketle.ps1` ile üretilen paketi kullanın |
| `... belongs to ..., not to SYSTEM or Administrators` | Mesh durum klasörünü başka bir kullanıcı oluşturmuş | `%ProgramData%\UzakEkranMesh` klasörünü silip ajanı yeniden başlatın |
| `Panel 500 error` | Next.js cache/node port conflict | `rm -rf .next`, `taskkill /f /im node.exe`, port 3001 temizle |

### Log Dosyaları

```
C:\ProgramData\UzakEkran\Logs\
├── agent-2024-12-01.log      # Ana log
├── agent-webrtc-2024-12-01.log  # WebRTC debug
├── agent-filetransfer-2024-12-01.log  # Dosya transferi
└── agent-input-2024-12-01.log  # Input injection
```

Uzak Ekran penceresinin logu: `%LOCALAPPDATA%\UzakEkran\pencere.log`.

### Debug Modu

```powershell
# Detaylı log için:
.\UzakEkran.Agent.exe --log-level Debug

# Veya appsettings.json'da:
"Logging": { "Level": "Debug" }
```

### Bağlantı Testi

```powershell
# Control plane sağlık kontrolü:
curl http://100.79.207.62:8080/healthz

# WebSocket endpoint:
curl -i -N -H "Connection: Upgrade" -H "Upgrade: websocket" http://100.79.207.62:8080/api/v1/ws

# STUN test:
stunclient stun.l.google.com:19302

# TURN test:
turnutils_uclient -u user -w pass turn.example.com
```

---

## 🔐 Güvenlik

### Kimlik Doğrulama Akışı

```
1. Agent başlar → ECDSA P-256 imzası ile /register isteği
2. Control Plane → Node doğrular → JWT Access Token döndürür
3. Agent → Token ile Legacy WebSocket (/api/v1/ws) bağlanır
4. Panel → Kendi token'ı ile bağlanır
5. Signaling → Control Plane üzerinden (şifrelenmiş WS)
6. WebRTC DTLS-SRTP → Medya şifreleme (peer-to-peer)
```

### Güvenlik Önerileri

1. **Anahtarları Güvende Tutun**: Private key asla paylaşılmamalı
2. **HTTPS/WSS Kullanın**: Production'da TLS zorunlu
3. **TURN Kimlik Bilgileri**: Güçlü şifreler, düzenli rotasyon
4. **Ağ İzolasyonu**: Control plane'i DMZ'de, agent'ları iç ağda
5. **Loglama**: Hassas verileri (token, key) loglamayın
6. **Kayıt**: Yeni bilgisayarı tek kullanımlık anahtarla ekleyin; kaybolan ya da artık kullanılmayan
   bilgisayarı panelde **Cihaz Kaydı** > **Sil** ile engelleyin ([ayrıntı](docs/KAYIT_ANAHTARI.md))

### Portlar

| Port | Protokol | Hizmet | Yön |
|------|----------|--------|-----|
| 8080 | TCP/WS | Control Plane API + Legacy WS | Gelen |
| 50051 | TCP/gRPC | Control Plane gRPC | Gelen |
| 3001 | TCP/HTTP | Panel (Next.js; `npm run dev` varsayılanı 3000) | Gelen |
| 3389 | TCP | Özel mod: sunucudan uzak bilgisayara RDP | Uzak bilgisayarda gelen |
| 4822 | TCP | guacd (yalnız Docker ağı içinde; **yayınlamayın**, kimlik doğrulaması yok) | — |
| 7882 | UDP | Toplantılar: görüntü ve ses (LiveKit) | Gelen |
| 7881 | TCP | Toplantılar: UDP'nin geçmediği ağlar için | Gelen |
| 7880 | TCP | LiveKit yönetimi (yalnız Docker ağı içinde; **yayınlamayın**) | — |
| 51820 | UDP | Mesh'e WireGuard uygulamasıyla giren telefonlar (yalnız telefon eklenmişse açılır) | Telefonların bağlandığı bilgisayarda gelen |
| 3478 | UDP/TCP | STUN ve TURN | Gelen/Giden |
| 49160-49359 | UDP | Kiralık sunucuda TURN'ün görüntüyü geçirdiği portlar | Gelen/Giden |
| 80, 443 | TCP (443 UDP de) | Kiralık sunucuda https: panel, control plane ve DERP tek adreste; 8080, 3000 ve 8081 dışarıya kapalıdır | Gelen |
| 5349 | TCP/TLS | TURNS | Gelen/Giden |

---

## 📦 Dağıtım Paketi

### `UzakEkran-Agent-Deploy.zip` İçeriği

| Dosya | Boyut | Açıklama |
|-------|-------|----------|
| `UzakEkran.Agent.exe` | ~205 MB | Self-contained, single-file, x64 |
| `KULLANIM_KILAVUZU.pdf` | ~120 KB | Bu kılavuzun PDF versiyonu |

### Yeni Bilgisayara Kurulum (PC3, PC4...)

1. ZIP'i kopyalayın
2. Açın → `UzakEkran.Agent.exe` **sağ tık → Yönetici olarak çalıştır**
3. Sorulunca panelden alınan kayıt anahtarını yapıştırın (**Cihaz Kaydı** > **Yeni anahtar**);
   "KURULUM TAMAMLANDI!" gelene kadar bekleyin
4. Panel'de (`http://100.79.207.62:3001`) yeni cihaz çıkacak

---

## 📞 Destek

### Kaynaklar

- **GitHub**: https://github.com/sametcevikas-maker/uzak-ekran
- **Yol haritası ve durum**: [PROJE_YOL_HARITASI.md](PROJE_YOL_HARITASI.md)
- **Sorun Bildirimi**: https://github.com/sametcevikas-maker/uzak-ekran/issues

### Sürüm Geçmişi

| Sürüm | Tarih | Değişiklikler |
|-------|-------|---------------|
Henüz sürüm etiketi yok; geliştirme master dalında sürüyor.

| Tarih | Değişiklikler |
|-------|---------------|
| 22 Ara 2026 | Tek kullanımlık, süreli kayıt anahtarı ve panelde "Cihaz Kaydı" sayfası; panelden silinen bilgisayar engellenir; kayıtlı bilgisayar anahtarsız yeniden kaydolur |
| 12 Ara 2026 | Mesh VPN: Go `meshd` + wireguard-go, gerçek DERP, control plane mesh API'si ve ACL, Windows Wintun, meshd ajanın içinde ve varsayılan açık, `meshctl`, `/metrics`, Linux paketi; iki PC arası mesh saha testi; video VP8 geri bağlandı; panelden uçtan uca testte bulunan control plane çökmesi, panel bağlantı sızıntısı, fare/klavye ve görüntü donması düzeltildi |
| 11 Ara 2026 | Faz 3 ve 4 master'a girdi; dosya transferi BLAKE3'e geçti; ses, çoklu monitör, kayıt, WOL, yazıcı için ajan kodu; CI ve dal koruması |
| 10 Ara 2026 | Gerçek kimlik doğrulama, imzalı ajan kaydı, pano senkronu, KVM düzen editörü, dosya transferi, Mesh VPN iskeleti |
| 7 Ara 2026 | Otomatik kurulum sihirbazı ve tek dosya EXE |
| 1 Ara 2026 | İlk sürüm: WebRTC ekran paylaşımı, girdi, control plane, panel |

### Lisans

MIT lisansı planlanıyor; `LICENSE` dosyası henüz depoya eklenmedi.

---

## 📎 Ekler

### A. Örnek TURN Sunucusu Kurulumu (coturn)

Kiralık sunucu paketi bunu kendisi kurar (`infra/sunucu/docker-compose.yml`). Elle kurmak için:

```bash
# Ubuntu/Debian
apt-get install coturn

# /etc/turnserver.conf
listening-port=3478
tls-listening-port=5349
realm=yourdomain.com
use-auth-secret
static-auth-secret=YOUR_SHARED_SECRET
cert=/etc/letsencrypt/live/yourdomain.com/fullchain.pem
pkey=/etc/letsencrypt/live/yourdomain.com/privkey.pem

systemctl enable coturn
systemctl start coturn
```

### B. Systemd Servis Dosyası (Control Plane)

```ini
# /etc/systemd/system/uzek-control-plane.service
[Unit]
Description=Uzak Ekran Control Plane
After=network.target

[Service]
Type=simple
User=uzek
WorkingDirectory=/opt/uzek/control-plane
ExecStart=/opt/uzek/control-plane/control-plane
Restart=on-failure
RestartSec=5
Environment=GIN_MODE=release

[Install]
WantedBy=multi-user.target
```

### C. Nginx Reverse Proxy (Panel + WS)

```nginx
server {
    listen 443 ssl http2;
    server_name panel.yourdomain.com;

    ssl_certificate /etc/letsencrypt/live/yourdomain.com/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/yourdomain.com/privkey.pem;

    location / {
        proxy_pass http://localhost:3001;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_cache_bypass $http_upgrade;
    }

    location /api/v1/ws {
        proxy_pass http://localhost:8080;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_read_timeout 86400;
    }
}
```

---

> **Not**: Bu kılavuz Uzak Ekran v1.0 için hazırlanmıştır. En güncel sürüm için GitHub Wiki sayfasını ziyaret edin.

*Son güncelleme: Aralık 2024*