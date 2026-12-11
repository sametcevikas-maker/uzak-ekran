# UzakEkran — Claude Code Proje Rehberi

## Proje Özeti
Uzun soluklu uzak masaüstü / ekran paylaşımı projesi. Windows Agent (C#/.NET 8) + Web Panel (Next.js/TypeScript) + Infra (Docker/K8s/Terraform).

### Mimari Bileşenler
```
apps/
├── agent-windows/          # Windows Agent (C#)
│   ├── src/
│   │   ├── UzakEkran.Agent/           # Ana entry point, FirstRunWizard
│   │   ├── UzakEkran.Agent.Capture/   # WGC (Windows Graphics Capture)
│   │   ├── UzakEkran.Agent.Encode/    # MediaFoundation H.264 + VP8 software
│   │   ├── UzakEkran.Agent.Input/     # Input injection (SendInput/Interception)
│   │   ├── UzakEkran.Agent.Network/   # WebRTC via SIPSorcery
│   │   ├── UzakEkran.Agent.Core/      # Shared models, config
│   │   └── UzakEkran.Agent.Updater/   # Auto-updater
│   └── tests/
├── panel/                  # Web Dashboard (Next.js 15, React 19)
│   ├── src/app/            # App Router pages
│   ├── src/components/     # WebRTC, Connection, FileTransfer, Clipboard
│   └── src/store/          # Zustand state management
└── packages/               # Shared libraries (capture, encode, crypto, webrtc, etc.)

infra/
├── docker/                 # Dockerfile, docker-compose
├── k8s/                    # Kubernetes manifests
├── terraform/              # IaC for cloud deployment
└── scripts/                # Deploy/bootstrap scripts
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
- **Encode**: MediaFoundation H.264 (HW) + libvpx VP8 (SW fallback)
- **Network**: SIPSorcery (WebRTC: ICE/DTLS/SRTP/SCTP)
- **Input**: SendInput / Interception driver
- **Config**: JSON (appsettings.json) + Command line args
- **Update**: Custom auto-updater (GitHub Releases / S3)

### Web Panel
- **Framework**: Next.js 15 (App Router) + React 19 + TypeScript
- **State**: Zustand
- **Real-time**: Socket.IO + WebRTC (browser native)
- **UI**: Tailwind CSS + Radix UI primitives
- **Components**: WebRTCProvider, ConnectionModal, FileTransferPanel, ClipboardPanel

### Infrastructure
- **Container**: Docker multi-stage (build + runtime)
- **Orchestration**: Kubernetes (Deployments, Services, Ingress, HPA)
- **IaC**: Terraform (AWS/Azure/GCP)
- **Signal Server**: WebSocket (Socket.IO) + STUN/TURN (coturn)

## 🔧 Geliştirme Komutları

```bash
# Windows Agent build
cd apps/agent-windows
dotnet build -c Release

# Web Panel dev
cd apps/panel
npm run dev

# Docker build
docker build -t uzakekran-agent -f infra/docker/Dockerfile.agent .
docker build -t uzakekran-panel -f infra/docker/Dockerfile.panel .

# Tests
dotnet test apps/agent-windows/tests/
cd apps/panel && npm test
```

## 📝 Mevcut Dosyalar (Referans)

- `PROJE_YOL_HARITASI.md` — Proje yol haritası ve milestonelar
- `KULLANIM_KILAVUZU.md` / `.pdf` — Kullanım kılavuzu
- `appsettings.json` — Agent konfigürasyonu
- `infra/docker/` — Dockerfile'lar
- `infra/k8s/` — K8s manifestoları
- `infra/terraform/` — Terraform modülleri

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
- Signal server ayrı deploy ediliyor (Socket.IO + coturn)