# Uzak_Ekran - Mesh Remote Desktop

[![CI Pipeline](https://github.com/sametcevikas-maker/uzak-ekran/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/sametcevikas-maker/uzak-ekran/actions/workflows/ci.yml)

Kendi sunucunuzda çalışan, AnyDesk benzeri uzaktan masaüstü çözümü. Claude Code ile geliştirilmiştir.

## 📍 Güncel Durum (19 Aralık 2026)

Proje 1 Aralık 2026'da başladı; 19 günde 34 PR birleşti. Ayrıntılı durum, gerçekleşen
tarihler ve kalan süre tahminleri için:
**[Proje Yol Haritası](PROJE_YOL_HARITASI.md#-güncel-durum-19-aralık-2026)**.

| Faz | İlk plan | Gerçekleşen | Durum | Kalan (tahmin) |
|-----|----------|-------------|-------|----------------|
| 0 Temel altyapı | Hafta 1-2 | 1-10 Ara 2026 | 🟡 Büyük ölçüde tamam | ~1 hafta |
| 1 Core Mesh VPN | Hafta 3-5 | 10-12 Ara 2026 | 🟡 Windows ve Linux'ta uçtan uca ve paketli; iki PC arası NAT saha testi geçti; yeni düğüme yönetici onayı ve tek kullanımlık kayıt anahtarı var | 1-2 gün (+ Mac'te deneme) |
| 2 Remote Desktop Core | Hafta 6-10 | 1-7 Ara 2026 (+12-19 Ara düzeltmeler) | 🟡 Windows, H.264 donanım ve VP8 + ses + fare/klavye panelden uçtan uca çalışıyor (evin dışından Tailscale ile de); ABR sahada denenmedi | 2-3 gün |
| 3 KVM & Pano | Hafta 11-13 | 10-11 Ara 2026 (28 Ara: fare geçişi yeniden yazıldı) | 🟡 Pano ve PC'ler arası fare geçişi çalışıyor (geçiş iki gerçek PC'de denendi); panonun geçişi gerçek PC'lerde denenmedi | ~1 hafta |
| 4 Dosya Transferi | Hafta 14-16 | 10-11 Ara 2026 | ✅ Çekirdek tamam | ~1 hafta |
| 5 Gelişmiş Özellikler | Hafta 17-22 | 11 Ara 2026 (ajan kodu; 13 Ara ses bağlandı) | 🟡 Kısmi (ses sahada doğrulandı) | 3-5 hafta |
| 6 Otomatik Güncelleme | Hafta 23-25 | 26 Ara 2026 (panelden güncelleme) | 🟡 Panelden güncelleme ve geri alma var, sahada denenmedi | ~1 hafta |
| 7 Mobil & Web | Hafta 26-30 | — | ⬜ Başlanmadı | 6+ hafta |

✅ tamam · 🟡 kısmi · 🧱 iskelet/taslak · ⬜ başlanmadı. Windows için v1.0'a (Faz 0-5)
kalan iş yaklaşık **10-14 hafta** olarak tahmin ediliyor.

> ℹ️ **Mesh VPN (Faz 1):** 12 Aralık'ta iki gerçek PC arasında saha testi yapıldı: aynı
> LAN'da doğrudan yol ~5,6 ms, ev ağı ile telefon hotspot'u arasında NAT delinerek ~115 ms;
> UDP kapanınca 1,4-1,6 sn'de DERP'e geçiyor, açılınca 1 sn'de doğrudan yola dönüyor.
> Ayrıntı: [Mesh saha testi](#mesh-vpn-saha-testi-12-aralık-2026).
>
> ℹ️ **Video:** ajan görüntüyü libvpx ile VP8 olarak kodluyor (12 Aralık'ta geri
> bağlandı) ve panelden uçtan uca denendi; testte çıkan çökme, bağlantı sızıntısı,
> fare/klavye ve donma hataları düzeltildi (PR #17, #19, #20, #21). Uzak PC'nin sesi de
> panele geliyor (PR #29). Ajan 13-19 Aralık'ta Tailscale üzerinden 3 PC'lik düzene geçirildi;
> evin dışından bağlanmayı engelleyen dört hata giderildi (PR #28, #32, #34). Alıcının RTCP
> kayıp raporlarıyla çalışan bit hızı denetimi PR #36'da bağlandı. PR #38 Media Foundation
> H.264 donanım kodlayıcısını ekledi (donanım yoksa ya da tarayıcı istemezse VP8); gerçek
> Intel donanımında 28-30 fps veriyor. Ayrıntı: [Bilinen sorunlar](PROJE_YOL_HARITASI.md#bilinen-sorunlar).

## 🎯 Proje Vizyonu

- **Mesh VPN**: WireGuard tabanlı P2P, DERP relay fallback (Tailscale benzeri)
- **Remote Desktop**: GPU-accelerated capture, düşük gecikme, çoklu platform (Windows/macOS/Linux/Web)
- **KVM**: Tek klavye/fare ile çoklu bilgisayar kontrolü (Synergy benzeri), clipboard sync
- **Dosya Transferi**: Sürükle-bırak, resume, progress
- **Otomatik Güncelleme**: Panelden güncelleme, doğrulanan paketler, geri alma; ileride delta güncelleme

## 🏗️ Mimari

```
┌─────────────────────────────────────────────────────────────┐
│                    CONTROL PLANE (Go)                       │
│  • Node registry & discovery    • DERP relay coordination   │
│  • Auth/ACL (tailnet policy)    • Metrics/health            │
│  • Key distribution             • Update server             │
└─────────────────────────────────────────────────────────────┘
                              ▲
              ┌───────────────┼───────────────┐
              ▼               ▼               ▼
          ┌─────────┐     ┌─────────┐     ┌─────────┐
          │ Node A  │◄───►│ Node B  │◄───►│ Node C  │
          │ (Win)   │P2P  │ (Linux) │P2P  │ (macOS) │
          └─────────┘     └─────────┘     └─────────┘
              ▲               ▲               ▲
              │               │               │
              ▼               ▼               ▼
        ┌─────────────────────────────────────────────┐
        │              DERP RELAY (Fallback)          │
        │  Global anycast: fra, sin, nyc, syd, ...    │
        └─────────────────────────────────────────────┘
```

## 📦 Monorepo Yapısı

```
uzak-ekran/
├── apps/
│   ├── agent-windows/      # C# Windows ajanı (.NET 8) — asıl ajan
│   │   ├── src/            # Capture, Encode, Input, Network, Synergy, FileTransfer,
│   │   │                   # Mesh (meshd.exe'yi başlatır), Recording, WakeOnLan, Print, Updater, Core, Agent
│   │   ├── tests/          # Encode, FileTransfer, Input, Mesh, Synergy testleri (xUnit)
│   │   └── taslak/         # Kenara alınmış taslak kod (derlenmez)
│   ├── agent-macos/        # Swift macOS ajanı (iskelet)
│   ├── control-plane/      # Go REST + gRPC + Socket.IO sinyal sunucusu
│   ├── derp/               # Go DERP relay + STUN (anahtar doğrulamalı WebSocket röle)
│   ├── meshd/              # Go mesh VPN servisi (wireguard-go + NAT delme + DERP yedeği)
│   ├── panel/              # Next.js 14 + React 18 web paneli
│   └── deploy/, deploy-single/  # Dağıtım örnek ayarları
├── infra/
│   └── docker/             # docker-compose + Prometheus/Grafana/Loki ayarları
├── docs/                   # Mesh VPN güvenlik/platform notları, ADR'ler
└── .github/workflows/      # CI: ajan, panel, Go, Docker + ağ simülasyonu
```

Yol haritasında planlanan mobil uygulamalar, diğer paylaşımlı
paketler (`packages/wireguard`, `capture`, `encode`, `crypto` ...) ile `infra/k8s` ve
`infra/terraform` henüz yok.

## 🛠️ Teknoloji Stack

| Katman | Seçim | Gerekçe |
|--------|-------|---------|
| **Windows Agent** | **C# / .NET 8**: WGC + SharpDX yakalama, SIPSorcery WebRTC, SendInput | Windows API'lerine doğrudan erişim |
| **macOS Agent** | **Swift** (iskelet) | ScreenCaptureKit, CGEvent |
| **Control Plane** | **Go**: Gin REST, gRPC, Socket.IO, JWT | gRPC first-class, concurrency |
| **DERP Relay** | **Go** | Tailscale DERP benzeri relay |
| **Panel/Web** | **Next.js 14 + React 18 + TypeScript + Zustand + Tailwind** | Type safety, tarayıcı WebRTC API |
| **Mesh VPN** | **Go** `meshd` + resmi wireguard-go, Wintun (Windows) / tun (Linux) | Denetlenmiş WireGuard; NAT delme + DERP yedeği ([ADR-004](docs/adr/004-mesh-vpn-wireguard-go.md)) |
| **CLI** | **Go** `meshctl` (`status`, `ping`, `metrics`; login/yönetim henüz yok) | meshd'nin yerel API'si üzerinden |
| **Build** | **npm workspaces + Turborepo**, `dotnet`, `go` | Monorepo yönetimi |
| **CI/CD** | **GitHub Actions** (imzalama henüz yok) | Her PR'da derleme + test |
| **Observability** | **OpenTelemetry + Prometheus** (control plane), Grafana/Loki (compose) | Vendor-neutral |

## 🚀 Hızlı Başlangıç

### Ön Koşullar

- Node.js 22+ (panel testleri `--experimental-transform-types` kullanıyor)
- Go 1.26+ (`apps/control-plane/go.mod`)
- .NET 8 SDK (Windows ajanı; WinForms ve WGC nedeniyle Windows'ta derlenir)
- Docker & Docker Compose (isteğe bağlı)

### Geliştirme Ortamı

```bash
# Depoyu klonlayın
git clone https://github.com/sametcevikas-maker/uzak-ekran.git
cd uzak-ekran

# JS bağımlılıkları (npm workspaces, kilit dosyası depo kökünde)
npm ci --legacy-peer-deps

# Control plane (HTTP 8080, gRPC 50051)
cd apps/control-plane
export UZEK_ADMIN_EMAIL=admin@example.com      # panel giriş hesabı
export UZEK_ADMIN_PASSWORD='güçlü-bir-parola'
export UZEK_JWT_SECRET="$(openssl rand -base64 48)"
go run . -config config.yaml

# Panel (ayrı terminal, http://localhost:3000)
cd apps/panel && npm run dev

# DERP relay (isteğe bağlı)
cd apps/derp && go run . -config config.yaml

# Windows ajanı (Windows'ta)
cd apps/agent-windows && dotnet build -c Release
dotnet run --project src/UzakEkran.Agent
```

Hazır ajan EXE'si ilk çalıştırmada bir sihirbazla anahtar üretir, `appsettings.json`
oluşturur ve control plane'e kaydolur. Ayrıntılar: [Kullanım Kılavuzu](KULLANIM_KILAVUZU.md).

### Yapılandırma

1. `apps/control-plane/config.yaml` - Control plane ayarları (kullanıcılar, JWT, kayıt anahtarı)
2. `apps/derp/config.yaml` - DERP relay ayarları
3. `apps/agent-windows/src/UzakEkran.Agent/appsettings.json` - Ajan ayarları (örnek: `appsettings.example.json`)
4. Panel ortam değişkenleri: `NEXT_PUBLIC_CONTROL_PLANE_URL`, `NEXT_PUBLIC_SOCKET_URL` (varsayılan `http://localhost:8080`)

Önemli ortam değişkenleri: `UZEK_ADMIN_EMAIL`, `UZEK_ADMIN_PASSWORD`, `UZEK_JWT_SECRET`,
`UZEK_ENROLLMENT_KEY`, `UZEK_REQUIRE_NODE_SIGNATURE`, `UZEK_CONTROL_PLANE_URL` (ajan).

Başka giriş hesabı panelden eklenir: yönetici hesabıyla **Ayarlar → Giriş hesapları**
(kalıcı depolama gerekir). Eklenen hesap yalnız ona verilen bilgisayarları görür; adı, firması,
yetkisi ve bilgisayarları sonradan değiştirilebilir. Aynı sunucuyu kullanan firmalar **Ayarlar → Firmalar**
bölümünden eklenir ve birbirini görmez ([ADR-016](docs/adr/016-firma-ayrimi.md)).

`UZEK_SIGNUP=true` ile isteyen giriş ekranından kendi hesabını açar; `UZEK_SMTP_*` ayarlıysa e-postasına gelen
kodla. Aynı posta ayarı "Şifremi unuttum"u da açar. Kendi üye olanların bilgisayar, hesap ve dosya alanı sınırlıdır
(`UZEK_MEMBER_MAX_*`). KVKK aydınlatma metninin taslağı `infra/docker/metinler/` klasöründedir. Ayrı hesaplar birbirinin bilgisayarına 9 haneli ID ile izin alarak bağlanır
([ADR-017](docs/adr/017-uyelik-ve-id-ile-izin.md)).

Yeni bilgisayar kayıt anahtarı ister: panelde "Cihaz Kaydı" sayfasında üretilen tek kullanımlık
anahtar (`UZK-...`) ya da tanımlıysa sunucunun ortak anahtarı (`UZEK_ENROLLMENT_KEY`). Kayıtlı
bilgisayar imzasıyla tanınır, anahtar gerekmez. Ayrıntı, kayıt modları ve yükseltme:
[docs/KAYIT_ANAHTARI.md](docs/KAYIT_ANAHTARI.md).

## 📋 Geliştirme Aşamaları

Ayrıntılı görev tablosu ve kalan süre tahminleri [PROJE_YOL_HARITASI.md](PROJE_YOL_HARITASI.md) içinde.

### 🟡 Faz 0: Temel Altyapı (plan: Hafta 1-2 · gerçek: 1-10 Ara 2026)
- [x] Monorepo kurulumu (npm workspaces + Turborepo)
- [x] Control Plane (Go REST + gRPC)
- [x] Gerçek kimlik doğrulama: panel girişi, JWT, imzalı ajan kaydı, kayıt anahtarı
- [x] DERP Relay (Go, anahtar doğrulamalı WebSocket relay + STUN; 12 Ara'da yeniden yazıldı)
- [x] Windows Agent (C# .NET 8, ilk çalıştırma sihirbazı, tek dosya EXE)
- [x] macOS Agent iskeleti (Swift)
- [x] Web Panel (Next.js + React + Tailwind)
- [x] Docker Compose + CI (4 zorunlu kontrol, dal koruması)
- [x] `meshctl` CLI: `status`, `ping`, `metrics` (`apps/meshd/cmd/meshctl`; login/yönetim komutları yok)
- [x] Kalıcı depolama: node kaydı, kayıt anahtarları, panel etiketleri ve panelden kaydedilen politika SQLite'ta ([ADR-005](docs/adr/005-control-plane-kalici-depolama.md)); mesh durumu ayrı JSON dosyasında

### 🟡 Faz 1: Core Mesh VPN (plan: Hafta 3-5 · gerçek: 10-12 Ara 2026)
Karar: [ADR-004](docs/adr/004-mesh-vpn-wireguard-go.md), Go `meshd` + resmi wireguard-go.
- [x] WireGuard tüneli (`apps/meshd`, wireguard-go; userspace/netstack modu)
- [x] Virtual TUN adapter: Windows Wintun ve Linux tun, yalnız eş rotaları (macOS utun kodu denenmedi)
- [x] Windows ajanı meshd.exe'yi başlatıyor ve düğüm token'ını veriyor; meshd.exe + wintun.dll ajanın içinde, mesh varsayılan açık (ajan yönetici olarak çalışıyorsa)
- [x] P2P bağlantı yöneticisi: STUN + imzalı ping ile NAT delme, DERP yedeği, yol değişiminde oturum kopmaz (doğrudan → DERP geçişi CI testinde 1,2 sn, saha testinde 1,4-1,6 sn)
- [x] Control plane bağlantısı: kayıt, çakışmasız adres havuzu, eş listesi (uzun yoklama), DERP istemci doğrulaması
- [x] Key rotation & session management (düğüm anahtarı 90 gün, meshd kendisi döndürür)
- [x] ACL: etiket/düğüm/CIDR kuralları, meshd'de durum takipli paket filtresi (subnet router ve exit node yok)
- [x] Sağlık ölçümleri: meshd Prometheus `/metrics` (yol, gecikme, bayt, DERP/control durumu)
- [x] Paketleme: Windows tek dosya ajan zip'i (`apps/agent-windows/paketle.ps1`), Linux/macOS tar.gz + systemd servisi (`apps/meshd/scripts/paketle.sh`); msi/deb/rpm ve imzalama yok
- [x] İki gerçek PC arası NAT arkasından saha testi (12 Ara, PR #18; sonuçlar aşağıda)
- [x] Yeni düğüme yönetici onayı (panelde "Mesh Ağı" sayfası), boş ACL = reddet
- [x] Tek kullanımlık, süreli kayıt anahtarı; panelden silinen bilgisayarı engelleme ([ADR-006](docs/adr/006-tek-kullanimlik-kayit-anahtari.md), 22 Ara)
- [x] Docker/WSL sanal bağdaştırıcı adreslerini aday dışı bırakma (`exclude_interfaces`); DERP STUN portunu ayarlanabilir yapma (`UZEK_DERP_STUN`) (14 Ara)
- [x] Hız ölçümü (`meshctl hiz <mesh adresi>`), Windows'un küçük UDP tamponunu büyütme (26 Ara; sahada ölçülmedi)
- [x] Ağ değişince DERP bağlantısını hemen yenileme: laboratuvarda kesinti 40 sn'den 1 sn'nin altına indi (26 Ara; sahada denenmedi)
- [x] Telefon ve tablet: resmi WireGuard uygulaması, bir PC'nin meshd'si üzerinden (`meshctl telefon ekle`, [ADR-012](docs/adr/012-telefon-gecidi.md); 27 Ara iPhone'la aynı Wi-Fi'da denendi; dışarıdan denenmedi)
- [ ] macOS cihazda deneme

#### Mesh VPN saha testi (12 Aralık 2026)

Paketli Windows ajanı (meshd gömülü) iki gerçek PC'de, ayrı bir test control plane'ine ve
DERP'e bağlandı. Mesh adresine 200 ms'de bir ping atıldı; karşı PC'de meshd'nin UDP'si
güvenlik duvarıyla kapatılıp açıldı. Betikler ve yöntem:
[apps/meshd/scripts/saha/BENIOKU.md](apps/meshd/scripts/saha/BENIOKU.md).

| Düzen | Doğal yol | UDP kapalı → DERP | UDP açıldı → doğrudan |
|-------|-----------|-------------------|-----------------------|
| Aynı ev LAN'ı | doğrudan, yerel IPv6, ~5,6 ms, %0 kayıp (LAN kapalıyken dış IPv4 üzerinden ~8 ms) | 1,4 sn | 1,0 sn |
| Ev LAN'ı ↔ telefon hotspot'u (farklı NAT) | doğrudan, NAT delindi, ~115 ms | 1,6 sn | 1,0 sn |

- Testte bulunup düzeltilenler (PR #18): Tailscale'in IPv6 aralığı aday adres sayılıyordu
  (mesh yolu Tailscale tüneline biniyordu); ağ arayüzü değişim olayları çalışan yolu
  sıfırlıyordu (4 dakikada 9 yol değişimi).
- Hotspot düzeninde görülen ~%24 "ping kaybı" gerçek değildi: Windows'un ping'i 1 sn'nin altındaki
  zaman aşımını 500 ms'lik tiklerle sayıyor (ayrıntı saha betiğinin belgesinde).
- Açık kalanlar: Wi-Fi'dan hotspot'a geçişteki ~6 sn kesintinin düzeltmesi ve hız sahada ölçülmedi.

### 🟡 Faz 2: Remote Desktop Core (plan: Hafta 6-10 · gerçek: 1-7 Ara 2026)
- [x] Capture Pipeline Abstraction
- [x] Windows: WGC Capture + dirty region tracking
- [ ] macOS: ScreenCaptureKit (Swift iskeleti var)
- [x] Encoder Pipeline: VP8 (libvpx, yazılım)
- [x] Kayıp tabanlı ABR: alıcının RTCP raporları bit hızı denetleyicisine bağlı (PR #36; sahada denenmedi)
- [x] Encoder Pipeline: H.264 donanım (MediaFoundation; sahada 28-30 fps)
- [x] WebRTC Integration (SIPSorcery + tarayıcı WebRTC, DataChannel'lar; kaybolan paketi yeniden isteme (NACK), PLI/FIR ile anahtar kare isteği)
- [x] Input Injection: Windows SendInput (Unicode dahil; panelden mutlak fare konumu, sağ/orta tık, özel tuşlar)
- [x] Web Client Panel (giriş, bilgisayar listesi, bağlantı penceresi)
- [x] Panelden diğer PC'ye uçtan uca görüntü ve girdi testi (12 Ara; düzeltmeler PR #17, #19, #20)
- [x] Panel sayfası yenilenince yeniden bağlanma (PR #21)
- [x] 3 PC'de günlük kullanım: kurulum betiği (`kur.cmd`), Tailscale üzerinden bağlantı düzeltmeleri (PR #28, #32, #34)
- [x] Panel telefonda: dokunma hareketleri, ekran klavyesi, küçük ekran düzeni, ana ekrana ekleme (22 Ara; taklit telefonla test edildi, gerçek telefonda denenmedi)
- [ ] Latency Optimization (ABR var; gecikme ölçümü, FEC yok)

### 🟡 Faz 3: KVM & Clipboard Sync (plan: Hafta 11-13 · gerçek: 10-11 Ara 2026, KVM 28 Ara)
- [x] Fare ve klavye ekran kenarından öbür bilgisayara geçer: ajanlar doğrudan konuşur (ADR-021; 28 Ara iki gerçek PC'de denendi)
- [x] Bir bilgisayarda kopyalanan yazı ve resim öbüründe yapıştırılır (ADR-021; üç ajanla konteynerde denendi, gerçek PC'lerde denenmedi)
- [x] Unified Clipboard: Text, RTF, HTML, Images (dosyalar Faz 4 dosya transferiyle)
- [x] Clipboard Loop Prevention (origin + sıra numarası + yankı bastırma)
- [x] Secret Detection (Windows'un "ExcludeClipboardContentFromMonitorProcessing" / "CanIncludeInClipboardHistory" işaretleri; varsayılan olarak gönderilmez)
- [x] Panel: "Çoklu Ekran" sayfası, bilgisayarları masadaki gibi dizme
- [x] Global kısayol (`Ctrl+Alt+Shift+M`)

### ✅ Faz 4: Dosya Transferi (plan: Hafta 14-16 · gerçek: 10-11 Ara 2026)
- [x] File Transfer Protocol v2 over WebRTC DataChannel (devam ettirilebilir, BLAKE3 doğrulamalı)
- [x] Panel UI: uzak dosya gezgini, sürükle-bırak, ilerleme/hız/kalan süre, duraklat/devam
- [x] Windows Explorer "Gönder" menüsü + sağ tık (`send-to`, `shell-install`)
- [x] Büyük dosya (>4 GB, 64 bit konum)
- [ ] Linux/macOS dosya yöneticisi entegrasyonu
- [ ] Sparse dosya ve symlink desteği
- [ ] Dinlenme halinde şifreleme (age/rage)

### 🟡 Faz 5: Gelişmiş Özellikler (plan: Hafta 17-22 · gerçek: 11 Ara 2026, ajan kodu)
- [x] Oturum kaydı: panelden başlatılır ve durdurulur, **Kayıtlar** sayfasında izlenir ([ADR-009](docs/adr/009-oturum-kaydi.md); sessiz video; gerçek PC'de denenmedi)
- [x] Wake-on-LAN (panelde "Uyandır"; sinyali aynı ağdaki açık ajan gönderir; gerçek uyuyan PC'de denenmedi)
- [x] Multi-Monitor (panelde ve telefonda ekran seçimi, fare seçilen ekrana gider; gerçek iki ekranlı PC'de denenmedi)
- [x] Audio Forwarding (WASAPI + Opus WebRTC ses izi olarak panele bağlandı, 13 Ara; gerçek PC'de Tailscale üzerinden doğrulandı, 19 Ara)
- [ ] Remote Print (servis iskeleti)
- [ ] VPN Subnet Router / Exit Node
- [ ] SSH/K8s Integration
- [x] E-postayla üyelik (kişisel, kurumsal) ve hesaplar arasında ID ile bağlanma izni ([ADR-017](docs/adr/017-uyelik-ve-id-ile-izin.md), 27 Ara; varsayılan kapalı, gerçek bilgisayarda denenmedi)
- [x] Üyelik eksikleri: şifremi unuttum, şifre değiştirme, üye başına sınır, KVKK aydınlatma metni taslağı (ADR-017, 28 Ara)
- [x] Üyenin kendi hesabını silmesi, günlüklerin süre dolunca silinmesi, kurulum paketini panelden indirme (ADR-017, 1 Oca 2027; gerçek bilgisayarda denenmedi)
- [x] Üyelik, firma, ID ile izin ve misafir linkinin yetki sınaması, bulunan eksiklerin düzeltilmesi (28 Ara; konteynerde)
- [x] Kiralık sunucu paketi: tek komutla https, panel, DERP, TURN, toplantı ve telefon geçidi; eski sunucudan veri taşıma ([ADR-019](docs/adr/019-kiralik-sunucu.md), [kurulum](docs/SUNUCU_KURULUMU.md), 27 Ara; gerçek sunucuda denenmedi)
- [x] İki adımlı giriş (doğrulama uygulaması, kurtarma kodları) ve çok adresten yapılan şifre denemelerine sınır ([ADR-022](docs/adr/022-iki-adimli-giris.md), 31 Ara; gerçek telefonda denenmedi)
- [x] Firmalar ve hesap başına bilgisayar izni: sunucu yöneticisi, firma yöneticisi, kullanıcı, yalnız toplantı ([ADR-016](docs/adr/016-firma-ayrimi.md), 27 Ara; gerçek bilgisayarda denenmedi)
- [ ] Device Posture / Audit Log (yalnızca modeller)
- [x] Özel mod: karşı ekran kilitliyken yalnız panelden görülen Windows oturumu, giriş ekranındaki bilgisayara da bağlanır; Windows Uzak Masaüstü + guacd ([ADR-007](docs/adr/007-ozel-mod-windows-uzak-masaustu.md), 23 Ara; gerçek Windows'ta çalıştı, Windows Home'da yok)

### 🟡 Faz 5b: Toplantılar (plana 26 Ara 2026'da eklendi)
- [x] Panelde görüntülü ve sesli toplantı, ekran paylaşımı, yazışma, el kaldırma, planlama; LiveKit ile ([ADR-010](docs/adr/010-toplanti.md), 26 Ara; gerçek cihazlarda görüntü ve ses çalıştı)
- [x] Bilgisayarları görmeyen "yalnız toplantı" hesabı
- [x] Toplantıda bilgisayar paylaşma ve kontrolünü verme (27 Ara; gerçek bilgisayarla denenmedi)
- [x] Toplantı ve arama kaydı, Kayıtlar sayfasında izleme ([ADR-013](docs/adr/013-toplanti-kaydi.md), 27 Ara; gerçek cihazda denenmedi)
- [x] Haftalık takvim, tekrarlayan toplantılar, telefon takvimine bağlanma ([ADR-014](docs/adr/014-takvim.md), 27 Ara; gerçek telefonda denenmedi)
- [x] Kalıcı sohbet, kişiler, birebir ve grup araması, dosya gönderme ([ADR-011](docs/adr/011-sohbet.md), 26 Ara; gerçek cihazda denenmedi)
- [x] Windows'ta kendi penceresi: tarayıcı gerekmez, pencere kapalıyken de arama çalar ve mesaj haber verilir ([ADR-015](docs/adr/015-masaustu-penceresi.md), 27 Ara; gerçek bilgisayarda denenmedi)
- [x] Hesabı olmayan misafir linkle, tarayıcıdan katılır; yöneten içeri alır ([ADR-018](docs/adr/018-misafir-linki.md), 28 Ara; gerçek cihazda denenmedi)
- [x] Panel kapalıyken telefonda ve tarayıcıda arama ve mesaj bildirimi ([ADR-020](docs/adr/020-bildirimler.md), 28 Ara; iPhone'da ilk sürüm görünmedi, düzeltmesi henüz gerçek telefonda denenmedi)

### 🟡 Faz 6: Otomatik Güncelleme (plan: Hafta 23-25)
- [ ] Code Signing Infrastructure (cosign/sigstore)
- [ ] Delta Updates (bsdiff/zstd)
- [ ] Update Channels (Stable/Beta/Alpha/Canary)
- [x] Güncelleme sonrası sağlık denetimi ve geri alma (sahada denenmedi)
- [x] Panelden ajan güncelleme: GitHub release'i master CI koşusuna karşı doğrulanır ([ADR-008](docs/adr/008-ajan-kendini-gunceller.md); sahada denenmedi)

### ⬜ Faz 7: Mobil & Web (plan: Hafta 26-30)
- [ ] iOS/iPadOS app (Swift + NetworkExtension)
- [ ] Android app (Kotlin + MediaProjection)
- [ ] Web PWA (WebRTC + WebCodecs + WebGPU); panel telefon tarayıcısında kullanılabiliyor (Faz 2)

## 🐳 Docker ile Dağıtım

İnternete açık bir sunucu için: [docs/SUNUCU_KURULUMU.md](docs/SUNUCU_KURULUMU.md). Aşağıdakiler yerel kurulumdur.

```bash
# Production build
docker-compose -f infra/docker/docker-compose.yml build

# Başlat
docker-compose -f infra/docker/docker-compose.yml up -d

# Logları izle
docker-compose -f infra/docker/docker-compose.yml logs -f

# Durdur
docker-compose -f infra/docker/docker-compose.yml down
```

Servisler:
- **Panel**: http://localhost:3000
- **Control Plane API**: http://localhost:8080
- **Control Plane gRPC**: localhost:50051
- **DERP**: http://localhost:8081
- **Prometheus**: http://localhost:9090
- **Grafana**: http://localhost:3001 (admin/admin)

## 🔧 Geliştirme Komutları

```bash
# Windows ajanı: derleme + testler (Windows)
dotnet build apps/agent-windows/UzakEkran.Agent.sln -c Release
dotnet test apps/agent-windows/UzakEkran.Agent.sln -c Release

# Panel
cd apps/panel
npm run type-check
npm run lint
npm test                      # Jest
npm run test:filetransfer     # node --test (dosya transferi protokolü)
npm run test:clipboard        # node --test (pano protokolü)
npm run build

# Go servisleri
cd apps/control-plane && go build ./... && go test ./...
cd apps/derp && go build ./... && go test ./...
cd apps/meshd && go test ./...   # iki/üç düğümlü mesh testleri (netstack, yönetici izni gerekmez)
apps/meshd/scripts/e2e-control.sh  # control plane + DERP + iki meshd, gerçek ikili dosyalarla (sudo varsa Linux TUN adımı da)
# Windows, yönetici PowerShell: apps\meshd\scripts\e2e-windows.ps1  (Wintun)

# Paketler
apps/meshd/scripts/paketle.sh 1.0.0       # meshd + meshctl, Linux/macOS tar.gz (apps/meshd/dist)
# Windows PowerShell: apps\agent-windows\paketle.ps1 -Surum 1.0.0  (tek dosya ajan, meshd gömülü; Go gerekir)
```

### Testler ve CI

Her PR'da GitHub Actions şunları çalıştırır; dördü master için zorunlu kontroldür:

| Kontrol | İçerik | Son durum (master `2ef0cbf`) |
|---------|--------|------------------------------|
| Windows Agent Tests | Ajan derlemesi + xUnit (dosya transferi 76, girdi/pano 72, Synergy 119, video 31, mesh 17, genel 19) | ✅ 334 test |
| Web Panel Tests | tsc, ESLint, Jest (120) + node testleri (36) | ✅ 156 test |
| Build Verification | `next build`, Go derleme + `go test` (control plane, DERP, meshd), meshd paketi, Linux mesh uçtan uca testi | ✅ |
| Docker Build Test | control-plane, derp, panel imajları + panel duman testi | ✅ |

Zorunlu olmayan işler: Mesh Windows E2E (Wintun), Agent Package (Windows; meshd gömülü
ajan zip'i artifact olarak), Two-Agent Integration Tests. Son master çalışmasında hepsi yeşil.
meshd'nin ara sıra düşen `TestNodeRotatesExpiredKeyAndAppliesMap` testindeki bekleme yarışı
düzeltildi (`d422944`, PR #27); 13 Aralık'tan beri master'daki 10 CI çalışmasında düşmedi
([Bilinen sorunlar](PROJE_YOL_HARITASI.md#bilinen-sorunlar) 6).

master korumalıdır: doğrudan push ve force-push kapalı, değişiklikler PR ile girer.

## 📚 Dokümantasyon

- [Proje Yol Haritası](PROJE_YOL_HARITASI.md) - Faz durumları, süreler, bilinen sorunlar
- [Kullanım Kılavuzu](KULLANIM_KILAVUZU.md) - Kurulum ve kullanım
- [ADR-004: Mesh VPN veri düzlemi, Go `meshd` + wireguard-go](docs/adr/004-mesh-vpn-wireguard-go.md) · [meshd](apps/meshd/README.md) · [Mesh saha testi](apps/meshd/scripts/saha/BENIOKU.md)
- [ADR-007: Özel mod, Windows Uzak Masaüstü üzerinden](docs/adr/007-ozel-mod-windows-uzak-masaustu.md)
- [ADR-009: Oturum kaydı izleyiciye giden akıştan yazılır](docs/adr/009-oturum-kaydi.md)
- [ADR-012: Telefon ve tabletler mesh'e WireGuard uygulamasıyla bağlanır](docs/adr/012-telefon-gecidi.md)
- [ADR-013: Toplantı kaydını control plane, odaya giren gizli bir dinleyiciyle alır](docs/adr/013-toplanti-kaydi.md)
- [ADR-014: Takvim ve tekrarlayan toplantılar](docs/adr/014-takvim.md)
- [ADR-015: Windows'ta panelin kendi penceresi](docs/adr/015-masaustu-penceresi.md)
- [ADR-016: Firmalar birbirini görmez, hesap yalnız izin verilen bilgisayara bağlanır](docs/adr/016-firma-ayrimi.md)
- [ADR-017: E-postayla üyelik, hesaplar arasında ID ile izin](docs/adr/017-uyelik-ve-id-ile-izin.md)
- [ADR-018: Hesabı olmayan misafir toplantıya linkle girer, yöneten içeri alır](docs/adr/018-misafir-linki.md)
- [ADR 003: Mesh VPN ilk tasarımı](docs/adr/003-mesh-vpn-design.md) (veri düzlemi kararlarının yerini ADR-004 aldı)
- [Mesh VPN güvenliği](docs/SECURITY_MESH_VPN.md) · [Çapraz platform Mesh VPN](docs/CROSS_PLATFORM_MESH_VPN.md)
- [Donanım kodlayıcı test rehberi](HARDWARE_TEST_GUIDE.md)
- [Sızan anahtarın yenilenmesi](GUVENLIK_ANAHTAR_YENILEME.md)
- [Tailscale analizi](tailscale-analysis.md)
- gRPC tanımı: [`apps/control-plane/proto/control.proto`](apps/control-plane/proto/control.proto)

## 🤝 Katkıda Bulunma

1. master'dan bir dal açın (`git checkout -b pc/konu` ya da `claude/konu`)
2. Değişikliklerinizi commit edin
3. Dalı push edin ve Pull Request açın
4. Dört zorunlu kontrol (Windows Agent Tests, Web Panel Tests, Build Verification, Docker Build Test) yeşil olunca birleştirin

master'a doğrudan push ve force-push kapalıdır.

## ⚖️ Lisans

Proje MIT lisansıyla yayımlanacak şekilde planlandı; `LICENSE` dosyası henüz depoya eklenmedi.

## 🙏 Teşekkürler

- [Tailscale](https://tailscale.com/) - DERP relay ve WireGuard implementasyonu için
- [Synergy](https://symless.com/synergy) - KVM protokol referansı için
- [AnyDesk](https://anydesk.com/) - Uzak masaüstü referans implementasyonu için
- [Şafak Tozar](https://github.com/safaktozar) - Orijinal rehber için

## 📞 İletişim

- GitHub Issues: Bug raporları ve feature requestler için
- Discussions: Genel tartışmalar ve sorular için

---

**Not**: Bu proje öğrenme ve kişisel kullanım amaçlı geliştirilmiştir. Ticari kullanım için güvenlik denetimleri ve lisans uyumluluğu kontrol edilmelidir.