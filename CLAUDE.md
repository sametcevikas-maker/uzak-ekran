# UzakEkran — Claude Code Proje Rehberi

## Proje Özeti
Uzun soluklu uzak masaüstü / ekran paylaşımı projesi. Windows Agent (C#/.NET 8) + Control Plane (Go) + Web Panel (Next.js/TypeScript) + Infra (Docker).

Güncel faz durumu, bilinen sorunlar ve kalan süre tahminleri: `PROJE_YOL_HARITASI.md` ("Güncel Durum" bölümü). Bir faz görevi bittiğinde o tabloyu ve README'deki "Geliştirme Aşamaları" listesini güncelle.

### Mimari Bileşenler
```
apps/
├── agent-windows/          # Windows Agent (C#, .NET 8)
│   ├── src/
│   │   ├── UzakEkran.Agent/           # Ana entry point, FirstRunWizard, SendTo (Explorer "Gönder")
│   │   ├── UzakEkran.Agent.Capture/   # WGC (Windows Graphics Capture), çoklu monitör, WASAPI ses
│   │   ├── UzakEkran.Agent.Encode/    # VP8 (libvpx) + H.264 (MediaFoundation MFT, donanım önce), Opus ses, ABR
│   │   ├── UzakEkran.Agent.Input/     # SendInput + Clipboard/ (pano senkronu)
│   │   ├── UzakEkran.Agent.Network/   # WebRTC (SIPSorcery), ControlPlaneAuthClient
│   │   ├── UzakEkran.Agent.Synergy/   # Fare ve klavye öbür PC'ye geçer (ADR-021): KvmController karar verir, WindowsKvmComputer kancalar; bağlantı Network/KvmLinks'te
│   │   ├── UzakEkran.Agent.FileTransfer/ # Dosya transferi protokol v2, BLAKE3
│   │   ├── UzakEkran.Agent.Mesh/      # meshd.exe'yi başlatır, düğüm token'ını verir (MeshdSupervisor); meshd.exe+wintun.dll gömülü (bundle/, paketle.ps1); eski C# mesh kodu taslak/'ta
│   │   ├── UzakEkran.Agent.Recording/ # Oturum kaydı: gönderilen H.264/VP8 akışını MP4/WebM'e yazar (ADR-009)
│   │   ├── UzakEkran.Agent.WakeOnLan/ # Ağ bilgisi (LocalNetworks), magic packet; isteği control plane internal/wake yollar
│   │   ├── UzakEkran.Agent.Desktop/   # Panelin penceresi (`UzakEkran.Agent.exe panel`): WebView2, saat yanı simgesi, arama zili; yönetici değil (ADR-015)
│   │   ├── UzakEkran.Agent.Print/     # Uzak yazıcı (iskelet)
│   │   ├── UzakEkran.Agent.Core/      # Shared models, config, abstractions
│   │   └── UzakEkran.Agent.Updater/   # Auto-updater
│   ├── tests/              # Desktop, Encode, FileTransfer, Input, Mesh, Synergy (xUnit)
│   └── taslak/             # Kenara alınmış taslak kod (derlenmez)
├── agent-macos/            # Swift iskeleti
├── control-plane/          # Go: REST (Gin) + gRPC + Socket.IO + /api/v1/ws, JWT; internal/desktop: özel mod (guacd ile RDP, ADR-007); internal/recordings: kayıtları ajandan okuyup oynatıcıya verir; internal/meetings: toplantılar (ADR-010): izin, yazışma, LiveKit sinyalinin aktarılması; internal/recorder: toplantı kaydı (ADR-013), odaya gizli girer, VP8'i olduğu gibi, sesi karıştırıp WebM'e yazar; internal/calendar: tekrar kuralları ve iCalendar (ADR-014); internal/links: süreli imzalı dosya adresi; internal/companies + internal/access: firmalar ve kimin hangi bilgisayarı kullanıp yöneteceği (ADR-016); internal/sharing: 9 haneli ID'ler, hesaplar arası istek ve izin (ADR-017); internal/mailer: SMTP; internal/quota: kendi üye olanların bilgisayar, hesap ve dosya sınırı; internal/ice: panele STUN/TURN adresi ve süreli kimlik; internal/chat: sohbet, dosya, arama (ADR-011), kendi WebSocket'i `/api/v1/chat/live`; internal/push: kapalı panele Web Push (ADR-020); internal/kvm: hangi bilgisayar hangisinin yanında, ajanları buluşturma (ADR-021)
├── derp/                   # Go DERP relay + STUN (paketler: key, stun, derpproto, derpclient, derpserver)
├── meshd/                  # Go mesh VPN servisi: wireguard-go + magicbind (NAT delme, DERP yedeği); meshctl, /metrics; phones/: WireGuard uygulamasıyla bağlanan telefonlar (ADR-012); packaging/ (systemd); ADR-004
└── panel/                  # Web Dashboard (Next.js 14, React 18)
    ├── src/app/            # App Router pages
    ├── public/sw.js        # Bildirimleri gösterir (ADR-020); `fetch` dinlemez, eklemeyin: eski panel önbellekte kalır
    ├── src/components/     # WebRTCProvider, ConnectionModal, FileTransferPanel, ClipboardPanel, KvmView/KvmDesk (Çoklu Ekran), PrivateDesktop/PrivateScreen (özel mod), meeting/ (toplantı ve arama penceresi: livekit-client yalnız burada), chat/ (sohbet, gelen arama)
    ├── src/lib/            # clipboard/, filetransfer/ (BLAKE3) protokolleri; desk.ts (Çoklu Ekran geometrisi)
    └── src/store/          # Zustand state management; sohbet ayrı store'da (chat.ts, saklanmaz)

infra/
├── docker/                 # docker-compose + Prometheus/Grafana/Loki ayarları
└── sunucu/                 # Kiralık sunucu paketi (ADR-019): sunucu.sh (kur, durum, telefon, yedekle, guncelle…), Caddy, coturn; docker/'yi extends eder; tasi.ps1 eski sunucudan veri alır
                            # (k8s/ ve terraform/ planlandı, henüz yok)
```

## 🤖 Mevcut Ajanlar (`.claude/agents/`)

| Ajan | Model | Kullanım Alanı |
|------|-------|----------------|
| `@architecture-lead` | opus | Protokol seçimi (WebRTC vs QUIC), topoloji (SFU/P2P), ADR yazımı |
| `@video-codec-engineer` | sonnet | H.264/HEVC/VP9/AV1, NVENC/QSV/AMF/VideoToolbox, ABR, low-latency tuning |
| `@input-latency-engineer` | sonnet | Input capture/injection (Win/macOS/Linux/Web), local echo, prediction |
| `@network-protocol-engineer` | opus | WebRTC internals (ICE/DTLS/SRTP/SCTP), QUIC/KCP, GCC/BBR, FEC/NACK |
| `@security-engineer` | opus | E2E encryption (MLS/Double Ratchet), OIDC/SAML, device trust, zero-trust |
| `@cross-platform-engineer` | sonnet | Win/macOS/Linux/Web platform specifics, virtual display, sandboxing, notarization |
| `@performance-engineer` | sonnet | Glass-to-glass latency, profiling (perf/ETW/Instruments), regression detection |
| `@qa-automation-engineer` | sonnet | E2E test matrix, network simulation (netem), device lab, soak tests |
| `@docs-onboarding-engineer` | haiku | ADR, OpenAPI/gRPC, runbooks, troubleshooting, devcontainer |

## 🎯 Kullanım Kuralları

1. **Mimari değişiklik** → önce `@architecture-lead` ile ADR yaz
2. **Codec / encoding / HW accel** → `@video-codec-engineer`
3. **Input / latency hiding** → `@input-latency-engineer`
4. **WebRTC / signaling / congestion control** → `@network-protocol-engineer`
5. **Güvenlik etkili değişiklik** → `@security-engineer` threat model
6. **Platform-specific kod (WGC, MediaFoundation, SharpDX)** → `@cross-platform-engineer` review
7. **Performans / profiling / regression** → `@performance-engineer`
8. **Release / test matrix / CI** → `@qa-automation-engineer`
9. **Dokümantasyon / API spec / onboarding** → `@docs-onboarding-engineer`

## 📦 Teknoloji Yığını

### Windows Agent
- **Capture**: Windows.Graphics.Capture (WGC) + SharpDX/Direct3D11
- **Encode**: VP8 (libvpx, SIPSorceryMedia.Encoders'ın `vpxmd.dll`'i üzerinden kendi ayarlarımızla) çalışıyor; MediaFoundation H.264 MFT (donanım: QSV/NVENC/AMF; ajan açılışta dener, olmazsa ya da tarayıcı istemezse VP8). `MediaFoundation/` ham COM vtable çağrıları (SharpDX'in ProcessOutput'u MFT'nin ayırdığı örneği döndürmüyor)
- **Network**: SIPSorcery (WebRTC: ICE/DTLS/SRTP/SCTP)
- **Input**: SendInput / Interception driver
- **Config**: JSON (appsettings.json) + Command line args
- **Update**: Custom auto-updater (GitHub Releases / S3)

### Web Panel
- **Framework**: Next.js 14 (App Router) + React 18 + TypeScript
- **State**: Zustand
- **Real-time**: Socket.IO + WebRTC (browser native)
- **UI**: Tailwind CSS + Radix UI primitives
- **Components**: WebRTCProvider, ConnectionModal, FileTransferPanel, ClipboardPanel

### Infrastructure
- **Container**: Docker multi-stage (build + runtime)
- **Orchestration**: Kubernetes (planlandı, henüz yok)
- **IaC**: Terraform (planlandı, henüz yok)
- **Signal Server**: Control plane içinde Socket.IO (panel) + WebSocket `/api/v1/ws` (ajan); STUN/TURN coturn (kiralık sunucu paketinde)
- **CI**: GitHub Actions; master korumalı, PR + 4 zorunlu kontrol (Windows Agent Tests, Web Panel Tests, Build Verification, Docker Build Test)

## 🔧 Geliştirme Komutları

```bash
# Windows Agent build
cd apps/agent-windows
dotnet build -c Release

# Web Panel dev
cd apps/panel
npm run dev

# Docker build (sunucu tarafı imajları)
docker build -t uzakekran-control-plane apps/control-plane
docker build -t uzakekran-derp apps/derp
docker build -t uzakekran-panel -f apps/panel/Dockerfile .   # depo kökünden: kilit dosyası orada

# Tests
dotnet test apps/agent-windows/UzakEkran.Agent.sln
npm ci --legacy-peer-deps            # depo kökünde
cd apps/panel && npm test && npm run test:filetransfer && npm run test:clipboard
cd apps/control-plane && go test ./...
cd apps/derp && go test ./... && cd ../meshd && go test ./...
apps/meshd/scripts/e2e-control.sh   # control plane + DERP + iki meshd uçtan uca (sudo varsa Linux TUN adımı da)
# Windows, yönetici PowerShell: apps\meshd\scripts\e2e-windows.ps1  (Wintun)

# Paketleme
apps/meshd/scripts/paketle.sh <sürüm>      # Linux/macOS tar.gz (meshd, meshctl, systemd servisi)
# Windows: apps\agent-windows\paketle.ps1 -Surum <sürüm>  (tek dosya ajan, meshd + wintun gömülü)
```

## 📝 Mevcut Dosyalar (Referans)

- `PROJE_YOL_HARITASI.md` — Proje yol haritası, faz durumları, bilinen sorunlar
- `KULLANIM_KILAVUZU.md` — Kullanım kılavuzu
- `appsettings.example.json` — Agent konfigürasyon örneği (asıl dosya: `apps/agent-windows/src/UzakEkran.Agent/appsettings.json`)
- `infra/docker/docker-compose.yml` — Servisler; Dockerfile'lar `apps/*/Dockerfile`
- `docs/` — Mesh VPN güvenlik/platform notları, ADR'ler

## 🚀 Tipik İş Akışları

### Yeni Codec Desteği Ekleme
```
@video-codec-engineer "AV1 NVENC config for Blackwell GPUs"
→ @cross-platform-engineer "Windows MediaFoundation AV1 encoder integration"
→ @performance-engineer "AV1 vs H.265 encoding latency benchmark"
→ @qa-automation-engineer "AV1 decode test matrix (Chrome/Firefox/Safari)"
```

### WebRTC Bağlantı Sorunu Debug
```
@network-protocol-engineer "ICE candidate gathering timeout on corporate firewall"
→ @security-engineer "TURN relay with mutual TLS for enterprise"
→ @architecture-lead "SFU vs P2P fallback strategy ADR"
```

### Input Lag Azaltma
```
@input-latency-engineer "Local echo cursor implementation for 60fps"
→ @performance-engineer "Input-to-photon pipeline profiling with ETW"
→ @cross-platform-engineer "Interception driver vs SendInput comparison"
```

### Release Hazırlığı
```
@qa-automation-engineer "Full network condition matrix (3G/4G/WiFi/Ethernet/Satellite)"
→ @security-engineer "Pen-test scope for v1.2 release"
→ @docs-onboarding-engineer "Release notes + migration guide v1.1→v1.2"
→ @architecture-lead "Capacity planning for 10k concurrent sessions"
```

## 📌 Notlar

- Proje **Windows-first** (WGC, MediaFoundation, SharpDX bağımlılığı)
- WebRTC stack: **SIPSorcery** (C# implementation)
- Cross-platform genişletme planında: macOS (ScreenCaptureKit), Linux (PipeWire/DRM), Web (WebRTC)
- Panel'de **WebRTCProvider** browser-native WebRTC kullanıyor
- Özel mod Windows Uzak Masaüstü'dür: guacd'nin kimlik doğrulaması yok, portunu yayınlama; 1.6.0'a yükseltme (ADR-007)
- Toplantı görüntüsünü LiveKit dağıtır (compose profili `toplanti`): 7880 portunu yayınlama; toplantı, takvim ve sohbet veritabanları ayrı dosyada (`meetings.db`, `calendar.db`, `guests.db`, `push.db`, `chat.db` + `chat-files/`), kayıtlar `meeting-recordings/` klasöründe: önceki sürüme dönülebilsin. "Yalnız toplantı" hesabı `KindMeeting` token'ı alır; yeni yollara `RequireKind(KindUser)` koy, onu yalnız toplantı yollarına ekle
- Hesabı olmayan toplantı misafirinin izni token değildir ve yalnız `/api/v1/guests/…` altında geçer (ADR-018): misafire yeni bir şey açılacaksa yol oraya eklenir. Misafir odaya LiveKit verisi gönderemez; LiveKit üst verisine e-posta gibi kişisel bilgi yazma, odadaki herkes okur
- Her bilgisayar ve hesap bir firmanındır (ADR-016). Bilgisayarla ilgili yeni yol ya da ajan iletisi `access.Guard`'a sormalı: `/nodes/:id…` yolunu `use` ya da `manage` grubuna koy, listeyi `Visible` ile süz, sinyali `relay` ile geçir. İzin her istekte okunur, token'a yazma. Sunucu yöneticisine açılan bilgisayar yolu da `use` grubundan geçer: üyenin bilgisayarına o da dokunamaz. Firmaya ait saklanan şey (kayıt gibi) firmayı kendi içinde taşır, sahibinin bugünkü firmasına bakma
- Üye olan herkes kendi firmasının yöneticisidir (ADR-017, `UZEK_SIGNUP`, varsayılan kapalı). Sunucuda yer tutan yeni bir özellik `quota.Quota`'ya sormalı. ID ile verilen izin yalnız bağlanmak içindir: bağlantı `MayConnect`'e, geri kalan her şey `MayUse`'a sorar. "Sunucu yöneticisi her şeyi görür" varsayma: üyelerin bilgisayarlarını görmez
- Giriş `internal/auth/signin.go`'da (ADR-022): oturumu yalnız `welcome` verir, ikinci adımı olan hesaba önce `askCode` sorar. Oturum açan yeni bir yol eklersen ikisini kullan; `User.second` doluysa şifre yetmez. Yeni şifre ya da kod sorusu `limit.Limiter.Take` ile bakmadan önce sayılır. İki adım `settings`'in `two_factor` satırında, hesap satırlarına yazma: önceki sürüm onu siler
- Panelde control plane'e doğrudan bağlanan kod adresi `lib/controlPlane.ts`'ten alır (https sayfasında kendi adresi)
- Bilgisayardan bilgisayara sinyal kapalıdır; tek istisna `kvm-signal`, o da yalnız aynı masadaki açık bilgisayarlar arasında (`internal/kvm`). Fare ve klavye olayları sunucudan geçmez; onlar için SIPSorcery veri kanalı kullanma (13-25 ms geciktirir), `KvmLinks` RTP izinden yollar; pano aynı bağlantının veri kanalından gider (ADR-021)
- Sinyal sunucusu control plane içinde (panel Socket.IO, ajan `/api/v1/ws`); STUN/TURN adreslerini panel `GET /api/v1/ice-servers`'tan alır
- Kiralık sunucuda (`infra/sunucu`) yeni bir servis portu yayınlarsan `127.0.0.1:` ile yayınla: Docker'ın portu ufw'yi aşar. İstek gövdesi 1 MB ile sınırlı (`internal/limit`), büyük yükleme yolunu main.go'daki istisnaya ekle. Dışarıya açılacak control plane yolu Caddyfile'a yazılır. Ayar dosyası eklersen `sunucu.sh`'deki `UZEK_CONFIG_HASH`'e de ekle
