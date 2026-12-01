# UzakEkran Agent - Kullanım Kılavuzu

## 📋 Genel Bakış

UzakEkran Agent, Windows bilgisayarlarınızı uzaktan yönetmenizi sağlayan bir uzak masaüstü çözümüdür. WebRTC teknolojisi kullanarak düşük gecikmeli, yüksek kaliteli uzak bağlantı sağlar.

### ✨ Özellikler
- 🖥️ **Uzak Masaüstü Görüntüleme** - 30 FPS, VP8 kodlama ile düşük gecikme
- ⌨️ **Klavye & Mouse Enjeksiyonu** - Tam interaktif kontrol
- 📁 **Dosya Transferi** - Güvenli, parçalı dosya gönderimi
- 📋 **Pano Senkronizasyonu** - Metin kopyalama/yapıştırma
- 🔐 **Güvenli Bağlantı** - JWT tabanlı kimlik doğrulama
- 🌐 **Mesh VPN Desteği** - NAT traversal (ICE/STUN)

---

## 🚀 Kurulum

### 1. Ön Koşullar
- Windows 10/11 (x64)
- Yönetici yetkileri (ilk kurulum için)
- .NET 8 Runtime (self-contained exe'de dahil)

### 2. Yapılandırma
`appsettings.json` dosyasını düzenleyin:

```json
{
  "Agent": {
    "NodeId": "benim-bilgisayarim-001",
    "ControlPlaneUrl": "http://sunucu-ip:8080",
    "PrivateKey": "base64-encoded-private-key",
    "PublicKey": "base64-encoded-public-key",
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
      "StunServers": ["stun:stun.l.google.com:19302"],
      "TurnServers": [],
      "IceCandidateTimeout": 10000
    }
  }
}
```

### 3. Windows Servisi Olarak Kurulum (Önerilen)
```cmd
# Yönetici olarak çalıştırın
UzakEkran.Agent.exe install
UzakEkran.Agent.exe start
```

### 4. Konsol Modunda Çalıştırma (Test İçin)
```cmd
UzakEkran.Agent.exe
```

---

## 🌐 Control Plane (Sunucu) Kurulumu

Agent'in çalışması için bir Control Plane sunucusu gerekir:

```bash
# Go ile derleme
cd control-plane
go build -o control-plane main.go

# Çalıştırma
./control-plane -config=config.yaml
```

### config.yaml Örneği
```yaml
Server:
  HTTPAddr: ":8080"
  GRPCAddr: ":50051"

Auth:
  JWTSecret: "your-super-secret-jwt-key-min-32-chars"
  TokenExpiryHours: 24

DERP:
  Enabled: true
  Regions: []

Telemetry:
  Enabled: false
```

---

## 💻 Kullanım

### 1. Agent Başlatma
```cmd
# Servis olarak
net start "UzakEkran Agent"

# Veya konsol modunda
UzakEkran.Agent.exe
```

### 2. Panel (İstemci) Bağlantısı
Tarayıcıda panel açın: `http://control-plane-ip:8080/test-webrtc-auto.html`

1. **"Connect to Agent"** butonuna tıklayın
2. Bağlantı kurulduğunda video akışı başlar
3. Video üzerine tıklayarak odaklanın

### 3. Kontroller

| İşlem | Yöntem |
|-------|--------|
| Mouse hareketi | Video üzerinde mouse hareket ettirin |
| Sol tık | Video üzerinde sol tık |
| Sağ tık | Video üzerinde sağ tık |
| Scroll | Mouse tekerleği |
| Klavye | Video odaklıyken yazın |
| Enter/Escape/Tab/Backspace/Delete/Ok tuşları | Doğrudan çalışır |

### 4. Dosya Transferi
1. **"Test File Transfer (test-transfer.txt)"** butonuna tıklayın
2. Dosya agent'in temp klasörüne indirilir: `C:\Users\{User}\AppData\Local\Temp\uzek_transfer_*.txt`

### 5. Pano (Clipboard) Senkronizasyonu
1. Metin kutusuna yazın (örn: "Merhaba Dünya")
2. **"Set Clipboard"** butonuna tıklayın → Agent'in panosuna kopyalanır
3. **"Get Clipboard"** butonuna tıklayın → Agent'in panosundaki metin alınır

---

## 🔧 Komut Satırı Seçenekleri

```cmd
UzakEkran.Agent.exe [komut]

Komutlar:
  install      Windows servisi olarak kur (yönetici gerekir)
  uninstall    Windows servisini kaldır (yönetici gerekir)
  start        Servisi başlat
  stop         Servisi durdur
  register     Control plane'e kaydol
  unregister   Control plane'den sil
  update       Güncelleme kontrolü
  version      Versiyon göster
  help         Yardım göster
```

---

## 📂 Dosya Yapısı

```
UzakEkran/
├── UzakEkran.Agent.exe          # Ana uygulama (91 MB, self-contained)
├── appsettings.json             # Yapılandırma
├── KULLANIM_KILAVUZU.md         # Bu dosya
└── logs/                        # Log dosyaları (otomatik oluşur)
```

---

## 🔐 Güvenlik

- **JWT Token** tabanlı kimlik doğrulama
- **Ed25519** anahtar çifti ile imzalama
- **WebRTC DTLS/SRTP** şifreleme
- **Control Plane** üzerinden yetkilendirme
- Token süresi: 24 saat (yenileme token ile otomatik yenilenir)

---

## 🐛 Sorun Giderme

### Bağlantı Kurulamıyor
1. Control Plane çalışıyor mu kontrol edin: `curl http://ip:8080/healthz`
2. Firewall: 8080 (HTTP), 50051 (gRPC), UDP portları (ICE)
2. `appsettings.json` adresleri doğru mu?
3. Logları kontrol edin: `C:\ProgramData\UzakEkran\Logs\`

### Video Gelmiyor
1. MonitorIndex doğru mu? (0 = birincil monitör)
2. GPU sürücüleri güncel mi?
3. WGC (Windows Graphics Capture) destekleniyor mu?

### Input Çalışmıyor
1. Yönetici olarak çalışıyor mu?
2. HighDpiAware: true mu?
3. UAC engelliyor olabilir

### Dosya Transferi Çalışmıyor
1. Data channel "file" açık mı? (3/3 kanallardan biri)
2. Temp klasörü yazılabilir mi?

---

## 📞 Destek

- Log dosyaları: `C:\ProgramData\UzakEkran\Logs\`
- Geçici dosyalar: `%TEMP%\uzek_transfer_*`
- Yapılandırma: `appsettings.json`

---

## 📝 Lisans

Proprietary - UzakEkran Project

---

**Versiyon:** 1.0.0  
**Build Tarihi:** 2024-12-01  
**Platform:** Windows 10/11 x64