# Uzak_Ekran - Mesh Remote Desktop

Kendi sunucunuzda çalışan, AnyDesk benzeri uzaktan masaüstü çözümü. Claude Code ile geliştirilmiştir.

## 🎯 Proje Vizyonu

- **Mesh VPN**: WireGuard tabanlı P2P, DERP relay fallback (Tailscale benzeri)
- **Remote Desktop**: GPU-accelerated capture, düşük gecikme, çoklu platform (Windows/macOS/Linux/Web)
- **KVM**: Tek klavye/fare ile çoklu bilgisayar kontrolü, clipboard sync (Synergy benzeri)
- **Dosya Transferi**: Sürükle-bırak, resume, progress
- **Otomatik Güncelleme**: İmzalı paketler, rollback, delta updates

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
Uzak_Ekran/
├── apps/
│   ├── agent-windows/      # C# Windows agent (.NET 8)
│   ├── agent-macos/        # Swift macOS agent
│   ├── control-plane/      # Go gRPC/REST server
│   ├── derp/               # Go DERP relay server
│   ├── panel/              # React + Next.js web panel
│   └── cli/                # Go CLI (meshctl)
├── packages/
│   ├── wireguard/          # Cross-platform WireGuard wrapper
│   ├── capture/            # Screen capture abstractions
│   ├── encode/             # Video encode (HW/SW)
│   ├── input/              # Input injection abstractions
│   ├── webrtc/             # WebRTC signaling + data channels
│   ├── synergy/            # Synergy protocol v2
│   ├── file-transfer/      # File transfer protocol
│   ├── clipboard/          # Clipboard sync engine
│   ├── crypto/             # Ed25519, Noise, age, BLAKE3
│   ├── updater/            # Delta update, rollback, signing
│   └── telemetry/          # OpenTelemetry, metrics
├── infra/
│   ├── docker/             # Dockerfiles, compose
│   ├── k8s/                # Helm charts
│   ├── terraform/          # Cloud infra
│   └── scripts/            # Build, release, test automation
└── docs/
    ├── architecture/       # ADR records
    ├── api/                # OpenAPI/gRPC specs
    └── guides/             # User/admin guides
```

## 🛠️ Teknoloji Stack

| Katman | Seçim | Gerekçe |
|--------|-------|---------|
| **Agent Core** | **Rust/C#/Swift** | Platform native, memory safety |
| **Control Plane** | **Go** | gRPC first-class, concurrency |
| **DERP Relay** | **Go** | Tailscale DERP kod tabanı uyumlu |
| **Panel/Web** | **TypeScript + React + Next.js** | Type safety, SSR, PWA, WebRTC API |
| **CLI** | **Go** | Control plane ile paylaşılan proto |
| **Build** | **Turborepo** | Monorepo management |
| **CI/CD** | **GitHub Actions + cosign/sigstore** | Keyless signing, SLSA provenance |
| **Observability** | **OpenTelemetry + Prometheus + Grafana** | Vendor-neutral |

## 🚀 Hızlı Başlangıç

### Ön Koşullar

- Go 1.23+
- Node.js 20+
- .NET 8 SDK (Windows agent için)
- Xcode 15+ (macOS agent için)
- Docker & Docker Compose
- Turborepo (`npm install -g turbo`)

### Geliştirme Ortamı

```bash
# Repository'yi klonlayın
git clone <repo-url>
cd Uzak_Ekran

# Bağımlılıkları yükleyin
npm install

# Go modüllerini indirin
cd apps/control-plane && go mod download
cd ../derp && go mod download

# Windows agent için NuGet paketlerini restore edin
cd ../agent-windows && dotnet restore

# macOS agent için Swift paketlerini resolve edin
cd ../agent-macos && swift package resolve

# Panel bağımlılıkları
cd ../panel && npm install

# Tüm servisleri başlatın (development)
docker-compose -f infra/docker/docker-compose.yml up -d

# Veya tek tek çalıştırın:
# Control Plane: cd apps/control-plane && go run main.go -config config.yaml
# DERP: cd apps/derp && go run main.go -config config.yaml
# Panel: cd apps/panel && npm run dev
# Windows Agent: cd apps/agent-windows/src/UzakEkran.Agent && dotnet run
```

### Yapılandırma

1. `apps/control-plane/config.yaml` - Control plane ayarları
2. `apps/derp/config.yaml` - DERP relay ayarları
3. `apps/panel/.env.local` - Panel environment variables

## 📋 Geliştirme Aşamaları

### ✅ Faz 0: Temel Altyapı (Mevcut)
- [x] Monorepo kurulumu (Turborepo)
- [x] Control Plane skeleton (Go + gRPC/REST)
- [x] DERP Relay skeleton (Go)
- [x] Windows Agent skeleton (C# .NET 8)
- [x] macOS Agent skeleton (Swift)
- [x] Web Panel skeleton (Next.js + React + Tailwind)
- [x] Docker Compose orchestration

### 🔄 Faz 1: Core Mesh VPN (Hafta 3-5)
- [ ] WireGuard userspace entegrasyonu (boringtun/wireguard-go)
- [ ] Virtual TUN adapter (Wintun/tun/NetworkExtension)
- [ ] P2P bağlantı yöneticisi (ICE/STUN, NAT traversal)
- [ ] Key rotation & session management
- [ ] ACL/Tailnet policy engine
- [ ] Multi-platform build & packaging

### 🖥️ Faz 2: Remote Desktop Core (Hafta 6-10)
- [ ] Capture Pipeline Abstraction
- [ ] Windows: WGC Capture + Dirty region tracking
- [ ] macOS: ScreenCaptureKit + IOSurface zero-copy
- [ ] Encoder Pipeline: VP9/AV1 (HW) + H.264 fallback
- [ ] WebRTC Integration (SIPSorcery/webrtc-rs)
- [ ] Input Injection (SendInput/CGEventPost/uinput)
- [ ] Web Client Panel (WebRTC viewer)
- [ ] Latency Optimization (NACK/PLI, FEC, jitter buffer)

### ⌨️ Faz 3: KVM & Clipboard Sync (Hafta 11-13)
- [ ] Synergy Protocol v2 implementation
- [ ] Edge-based switching
- [ ] Relative mouse warp
- [x] Unified Clipboard: Text, RTF, HTML, Images (Files → Faz 4 dosya transferiyle)
- [x] Clipboard Loop Prevention (origin + sıra numarası + yankı bastırma)
- [x] Secret Detection (Windows'un "ExcludeClipboardContentFromMonitorProcessing" / "CanIncludeInClipboardHistory" işaretleri; varsayılan olarak gönderilmez)
- [x] Panel: sürükle-bırak ekran düzeni editörü (komşuluk yerleşimden hesaplanır, bağlı ajanlara gönderilir; ajan düzeni kaydeder)

### 📁 Faz 4: Dosya Transferi (Hafta 14-16)
- [ ] File Transfer Protocol over WebRTC DataChannel
- [ ] Panel UI: File browser, drag-drop
- [ ] Windows Shell Extension
- [ ] Large File Support (>4GB)
- [ ] E2E Encryption (age/rage)

### ⚡ Faz 5: Gelişmiş Özellikler (Hafta 17-22)
- [ ] Session Recording (MP4/WebM)
- [ ] Wake-on-LAN
- [ ] Multi-Monitor support
- [ ] Audio Forwarding (Opus)
- [ ] VPN Subnet Router / Exit Node
- [ ] SSH/K8s Integration

### 🔄 Faz 6: Otomatik Güncelleme (Hafta 23-25)
- [ ] Code Signing Infrastructure (cosign/sigstore)
- [ ] Delta Updates (bsdiff/zstd)
- [ ] Update Channels (Stable/Beta/Alpha/Canary)
- [ ] Rollback Engine
- [ ] Agent Self-Update

### 📱 Faz 7: Mobil & Web (Hafta 26-30)
- [ ] iOS/iPadOS app (Swift + NetworkExtension)
- [ ] Android app (Kotlin + MediaProjection)
- [ ] Web PWA (WebRTC + WebCodecs + WebGPU)

## 🐳 Docker ile Dağıtım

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
# Tüm projeleri build et
turbo run build

# Development modunda çalıştır
turbo run dev

# Lint
turbo run lint

# Test
turbo run test

# Format
npm run format

# Type check (panel)
cd apps/panel && npm run type-check
```

## 📚 Dokümantasyon

- [Proje Yol Haritası](PROJE_YOL_HARITASI.md) - Detaylı teknik roadmap
- [Mimari Kararları](docs/architecture/) - ADR kayıtları
- [API Specs](docs/api/) - OpenAPI/gRPC tanımları
- [Kullanım Kılavuzları](docs/guides/) - Kullanıcı ve admin rehberleri

## 🤝 Katkıda Bulunma

1. Fork yapın
2. Feature branch oluşturun (`git checkout -b feature/amazing-feature`)
3. Değişikliklerinizi commit edin (`git commit -m 'Add amazing feature'`)
4. Branch'inizi push edin (`git push origin feature/amazing-feature`)
5. Pull Request açın

## ⚖️ Lisans

Bu proje MIT lisansı altında lisanslanmıştır. Detaylar için [LICENSE](LICENSE) dosyasına bakın.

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