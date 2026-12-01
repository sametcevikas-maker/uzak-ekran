# Mesh Remote Desktop - Proje Yol Haritası
## AnyDesk + Tailscale + Synergy Hibriti

---

## 🎯 Vizyon Özeti

| Bileşen | Referans | Hedef |
|---------|----------|-------|
| **Mesh VPN** | Tailscale | WireGuard tabanlı P2P, DERP relay fallback, NAT traversal otomatik |
| **Remote Desktop** | AnyDesk | GPU-accelerated capture, düşük gecikme, çoklu platform |
| **KVM (Keyboard/Video/Mouse)** | Synergy/Barrier | Tek klavye/fare ile çoklu bilgisayar kontrolü, clipboard sync |
| **Dosya Transfer** | AnyDesk + KDE Connect | Sürükle-bırak, resume, progress |
| **Otomatik Güncelleme** | Tailscale | Imzalı paketler, rollback, delta updates |

**Mimari:** **Hibrit Mesh** — Önce doğrudan P2P (WireGuard), olmazsa DERP relay üzerinden. Merkezi koordinasyon sunucusu (control plane) sadece keşif ve sinyal için, veri yolu P2P.

---

## 📐 Mimari Kararlar

### 1. Bağlantı Katmanı (Data Plane)
```
┌─────────────────────────────────────────────────────────────┐
│                    CONTROL PLANE (Sunucu)                   │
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

### 2. Protokol Seçimleri

| Katman | Teknoloji | Gerekçe |
|--------|-----------|---------|
| **VPN/Tunnel** | WireGuard (userspace: `wireguard-go` / `boringtun`) | Kernel bağımsız, cross-platform, audit edilmiş |
| **Signaling** | WebSocket + Noise protocol (Tailscale benzeri) | NAT traversal, key exchange, reconnection |
| **Desktop Stream** | **WebRTC DataChannels** (VP9/AV1 + Opus) | P2P uyumlu, hardware encode/decode, adaptive bitrate |
| **KVM Input** | WebRTC DataChannel (binary, low latency) | Aynı bağlantı üstünden, sıralı teslimat |
| **File Transfer** | WebRTC DataChannel (reliable, ordered) + QUIC fallback | Resume destekli, büyük dosyalar için |
| **Control API** | gRPC (HTTP/2) + REST (panel) | Panel-sunucu, agent-sunucu iletişimi |

### 3. Platform Bazlı Yakalama Stratejisi

| Platform | Ekran Yakalama | Input Enjeksiyonu | GPU Encode |
|----------|----------------|-------------------|------------|
| **Windows 10/11** | **WGC (Windows Graphics Capture)** + DXGI Desktop Duplication fallback | `SendInput` / `Windows.UI.Input` (virtual input) | **NVENC / QSV / AMF** via `MediaFoundation` / `D3D11` |
| **Linux (Wayland)** | **PipeWire** (ScreenCast portal) + DMA-BUF | `uinput` / `libei` (Linux Input Event) | **VA-API / NVENC** via `gstreamer` / `ffmpeg` |
| **Linux (X11)** | XFixes + XDamage + XShm | `uinput` / `XTest` | VA-API / NVENC |
| **macOS** | **ScreenCaptureKit** (macOS 12.3+) + CGDisplayStream fallback | `CGEventPost` / `IOHID` (virtual HID) | **VideoToolbox** (H.264/HEVC hw encode) |
| **Web Client** | WebRTC `getDisplayMedia()` | WebRTC DataChannel → Virtual Keyboard/Mouse | Browser WebCodecs / WebGPU |
| **Headless/Server** | **Virtual Display Driver** (Windows: `IddSampleDriver`, Linux: `dummy`/`vkms`, macOS: `VirtualDisplay`) | Same as above | Same as above |

---

## 🗓️ Aşamalı Yol Haritası

### FAZ 0: Temel Altyapı (Hafta 1-2) ✅ **BAŞLANGIÇ NOKTASI**

| Görev | Açıklama | Teslimat |
|-------|----------|----------|
| **0.1** | Monorepo kurulumu (Turborepo/Nx) | `apps/agent`, `apps/control-plane`, `apps/panel`, `packages/*` |
| **0.2** | WireGuard userspace entegrasyonu (`wireguard-go` / `boringtun`) | `packages/wireguard/` - cross-platform wrapper |
| **0.3** | DERP relay sunucusu (Go) | `apps/derp/` - Tailscale DERP kompatible |
| **0.4** | Control plane API (gRPC + REST) | Node registry, auth, ACL, key distribution |
| **0.5** | CLI araçları: `meshctl` (node yönetimi, debug) | Kurulum, login, status, diag komutları |
| **0.6** | Temel güvenlik: Ed25519 node keys, Noise_IK handshake | Mutual auth, forward secrecy |

**Bağımlılıklar:** Go 1.23+, Rust (agent core), TypeScript (panel), C#/Swift (platform agents)

---

### FAZ 1: Core Mesh VPN (Hafta 3-5) 🔗 **MESH BACKBONE**

| Görev | Açıklama | Teslimat |
|-------|----------|----------|
| **1.1** | **Agent daemon** (Rust) - system service / launchd / Windows service | Background süreç, auto-start, log rotation |
| **1.2** | **Network stack**: Virtual TUN adapter (Windows: Wintun, Linux: `tun`, macOS: `NetworkExtension`) | `mesh0` interface, IPv6 ULA (fd7a:...), route management |
| **1.3** | **P2P bağlantı yöneticisi**: ICE/STUN, NAT traversal, DERP fallback | Direct → Relay → Failed state machine |
| **1.4** | **Key rotation & session management** | Periodic rekey, seamless handover |
| **1.5** | **ACL/Tailnet policy engine** | Tag-based ACL, subnet routers, exit nodes |
| **1.6** | **Health metrics & telemetry** (OpenTelemetry) | Latency, bandwidth, packet loss, connection type |
| **1.7** | **Multi-platform build & packaging** | `.msi`, `.deb`, `.rpm`, `.pkg`, `.tar.gz` |

**Kritik Başarı Kriterleri:**
- ✅ 3 platformda (Win/Linux/macOS) agent çalışıyor
- ✅ P2P bağlantı %95+ başarılı (local LAN, same NAT, different NAT)
- ✅ DERP fallback < 2s切换
- ✅ Reconnection < 500ms after network change

---

### FAZ 2: Remote Desktop Core (Hafta 6-10) 🖥️ **EKRAN PAYLAŞIMI**

| Görev | Açıklama | Platform | Teslimat |
|-------|----------|----------|----------|
| **2.1** | **Capture Pipeline Abstraction** (Rust trait) | All | `ScreenCapture` trait + platform impl |
| **2.2** | Windows: **WGC Capture** + Dirty region tracking | Windows | `capture-wgc` crate, cursor capture |
| **2.3** | Linux: **PipeWire ScreenCast** + DMA-BUF zero-copy | Linux | `capture-pipewire` crate, portal permission flow |
| **2.4** | macOS: **ScreenCaptureKit** + IOSurface zero-copy | macOS | `capture-sck` crate, permission helper app |
| **2.5** | **Encoder Pipeline**: VP9/AV1 (hw) + H.264 fallback | All | `video-encode` crate, adaptive bitrate (ABR) |
| **2.6** | **WebRTC Integration**: `webrtc-rs` / `gstreamer-webrtc` | All | DataChannel (input, file, clipboard), MediaStream (video) |
| **2.7** | **Input Injection Abstraction** | All | `InputInject` trait + platform impl |
| **2.8** | Windows: `SendInput` + Virtual Keyboard (Türkçe char support) | Windows | High-DPI aware, IME composition |
| **2.9** | Linux: `uinput` + `libei` (Wayland) | Linux | Relative/absolute motion, scroll, touch |
| **2.10** | macOS: `CGEventPost` + VirtualHID (karabiner-element style) | macOS | Secure input, permission persistence |
| **2.11** | **Web Client Panel** (React + TypeScript) | Web | WebRTC viewer, toolbar, connection management |
| **2.12** | **Latency Optimization**: NACK/PLI, FEC, jitter buffer, congrats control | All | Sub-50ms LAN, <150ms WAN target |

**Performans Hedefleri:**
| Metrik | LAN | WAN (Same Region) | WAN (Cross-Region) |
|--------|-----|-------------------|---------------------|
| **End-to-end latency** | < 30ms | < 80ms | < 180ms |
| **Frame rate** | 60 fps | 30-60 fps | 15-30 fps |
| **Bitrate (1080p)** | 15-30 Mbps | 5-15 Mbps | 2-8 Mbps |
| **CPU usage (host)** | < 5% | < 10% | < 15% |
| **GPU encode latency** | < 5ms | < 8ms | < 12ms |

---

### FAZ 3: KVM & Clipboard Sync (Hafta 11-13) ⌨️ **TEK KLAVYE/FARE**

| Görev | Açıklama | Teslimat |
|-------|----------|----------|
| **3.1** | **Synergy Protocol v2** implementation (Rust) | `synergy-proto` crate |
| **3.2** | **Edge-based switching**: Ekran kenarına gelince geçiş | Configurable edges, corners, modifiers |
| **3.3** | **Relative mouse warp** (Seamless transition) | Smooth cursor handoff between screens |
| **3.4** | **Unified Clipboard**: Text, RTF, HTML, Images, Files | Cross-platform format negotiation |
| **3.5** | **Clipboard Loop Prevention**: Sequence numbers, origin tracking | No infinite copy-paste loops |
| **3.6** | **Secret Detection**: Password manager "concealed" formats | 1Password, Bitwarden, KeePass integration |
| **3.7** | **Panel KVM Dashboard**: Visual layout editor, grid setup | Drag-drop monitor arrangement |
| **3.8** | **Hotkey Global Toggle**: Enable/disable KVM mode | `Ctrl+Alt+Shift+M` default |

---

### FAZ 4: Dosya Transferi (Hafta 14-16) 📁 **SÜRÜKLE-BIRAK**

| Görev | Açıklama | Teslimat |
|-------|----------|----------|
| **4.1** | **File Transfer Protocol** over WebRTC DataChannel (reliable) | Chunked, resumable, checksummed |
| **4.2** | **Panel UI**: File browser (remote), drag-drop zone | Virtual list, thumbnail preview |
| **4.3** | **Windows Shell Extension**: "Send to [Computer]" context menu | `IContextMenu` COM, elevated copy |
| **4.4** | **Linux/macOS**: Finder/Nautilus integration (DBus/Extension) | Right-click "Send via Mesh" |
| **4.5** | **Progress & Speed**: Real-time throughput, ETA, pause/resume | Server-mediated for NAT traversal |
| **4.6** | **Large File Support**: >4GB, sparse files, symlinks | Chunked streaming, range requests |
| **4.7** | **Security**: Encrypted at rest (age/rage), integrity (BLAKE3) | E2E encrypted, server cannot read |

---

### FAZ 5: Gelişmiş Özellikler (Hafta 17-22) ⚡ **PROFESSIONAL GRADE**

| Özellik | Açıklama | Öncelik |
|---------|----------|---------|
| **5.1 Session Recording** | MP4/WebM kayıt, timestamped events, replay | Yüksek |
| **5.2 Wake-on-LAN** | Magic packet via local peers, subnet router | Yüksek |
| **5.3 Multi-Monitor** | Per-monitor stream, unified layout, per-monitor quality | Yüksek |
| **5.4 Audio Forwarding** | Opus low-latency, virtual audio device (VB-Cable/PipeWire) | Orta |
| **5.5 Remote Print** | Virtual printer → local PDF/print | Orta |
| **5.6 VPN Subnet Router** | LAN access via any node (Tailscale subnet router) | Yüksek |
| **5.7 Exit Node** | Route all traffic via selected node | Orta |
| **5.8 SSH/K8s Integration** | `meshctl ssh`, `meshctl kubectl` via tailnet | Orta |
| **5.9 Device Posture** | OS version, disk encryption, firewall status | Düşük |
| **5.10 Audit Log** | Tamper-proof (sigstore), SIEM export | Düşük |

---

### FAZ 6: Otomatik Güncelleme & Dağıtım (Hafta 23-25) 🔄 **SELF-UPDATING**

| Görev | Açıklama | Teslimat |
|-------|----------|----------|
| **6.1** | **Code Signing Infrastructure**: cosign/sigstore, hardware token (YubiKey) | Root CA, intermediate, timestamping |
| **6.2** | **Delta Updates**: `bsdiff` / `zstd` differential packages | 90%+ size reduction |
| **6.3** | **Update Channel**: Stable / Beta / Alpha / Canary | Gradual rollout %5 → %25 → %100 |
| **6.4** | **Rollback Engine**: Automatic on crash/health check failure | < 30s rollback |
| **6.5** | **Staged Rollout**: Per-tag, per-OS, per-region | Policy-driven |
| **6.6** | **Agent Self-Update**: Background download, verify, apply, restart | Zero-downtime for idle sessions |

---

### FAZ 7: Mobil & Web (Hafta 26-30) 📱 **MOBILE FIRST**

| Platform | Yaklaşım | Notlar |
|----------|----------|--------|
| **iOS/iPadOS** | Swift + NetworkExtension + ScreenCaptureKit (iOS 17+) | App Store guidelines: "Remote Desktop" category |
| **Android** | Kotlin + MediaProjection + VirtualDisplay API | Foreground service, notification |
| **Web (PWA)** | WebRTC + WebCodecs + WebGPU (encode/decode) | Service worker offline, installable |
| **Vision Pro** | visionOS + Persona + Virtual Display | Future exploration |

---

## 🏗️ Teknik Borçlanma & Riskler

| Risk | Etki | Olasılık | Mitigasyon |
|------|------|----------|------------|
| **Windows WGC permission UAC** | Yüksek | Orta | Signed driver, documented flow, fallback to DXGI |
| **macOS ScreenCaptureKit TCC** | Yüksek | Yüksek | Helper app, MDM profile for enterprise |
| **Wayland Portal Permissions** | Orta | Yüksek | xdg-desktop-portal-gtk/kde, remember choice |
| **WebRTC CPU encode fallback** | Orta | Orta | libvpx/rav1e software, quality scaling |
| **DERP Relay Costs** | Yüksek | Orta | Self-hosted DERP, peer-to-peer first, bandwidth limits |
| **Code Signing Certificate Cost** | Orta | Düşük | $99/yıl Apple, $200-400/yıl EV (Windows), sigstore free |
| **NAT Traversal Edge Cases** | Yüksek | Orta | Extensive test matrix, Tailscale DERP compat |
| **Mobile Background Limits** | Yüksek | Yüksek | Push notifications, VoIP push, background modes |

---

## 📦 Monorepo Yapısı (Önerilen)

```
mesh-remote-desktop/
├── apps/
│   ├── agent/                 # Rust daemon (Windows/Linux/macOS)
│   ├── control-plane/         # Go gRPC/REST server
│   ├── derp/                  # Go DERP relay server
│   ├── panel/                 # React + TypeScript (Next.js/Remix)
│   ├── cli/                   # Go/Rust CLI (meshctl)
│   ├── mobile-ios/            # Swift iOS app
│   ├── mobile-android/        # Kotlin Android app
│   └── web-client/            # PWA (shared with panel)
├── packages/
│   ├── wireguard/             # Cross-platform WireGuard wrapper
│   ├── capture/               # Screen capture abstractions + impls
│   ├── encode/                # Video encode (hw/sw) abstractions
│   ├── input/                 # Input injection abstractions
│   ├── webrtc/                # WebRTC signaling + data channels
│   ├── synergy/               # Synergy protocol v2
│   ├── file-transfer/         # File transfer protocol
│   ├── clipboard/             # Clipboard sync engine
│   ├── crypto/                # Ed25519, Noise, age, BLAKE3
│   ├── updater/               # Delta update, rollback, signing
│   ├── virtual-display/       # Headless virtual display drivers
│   └── telemetry/             # OpenTelemetry, metrics
├── infra/
│   ├── docker/                # Dockerfiles, compose
│   ├── k8s/                   # Helm charts, operators
│   ├── terraform/             # Cloud infra (DERP, control plane)
│   └── scripts/               # Build, release, test automation
├── docs/
│   ├── architecture/          # ADR records
│   ├── api/                   # OpenAPI/gRPC specs
│   └── guides/                # User/admin guides
└── .github/
    ├── workflows/             # CI/CD (build, test, sign, release)
    └── actions/               # Reusable actions
```

---

## 🛠️ Teknoloji Stack Özeti

| Katman | Seçim | Gerekçe |
|--------|-------|---------|
| **Agent Core** | **Rust** | Memory safety, zero-cost abstractions, cross-platform, WASM potential |
| **Control Plane** | **Go** | gRPC first-class, concurrency, Tailscale ekosistemi uyumu |
| **DERP Relay** | **Go** | Tailscale DERP kod tabanı uyumlu |
| **Panel/Web** | **TypeScript + React + Next.js** | Type safety, SSR, PWA, WebRTC API erişimi |
| **CLI** | **Go** | Control plane ile paylaşılan proto, single binary |
| **Mobile** | **Swift / Kotlin** | Native platform APIs (NetworkExtension, MediaProjection) |
| **Build** | **Turborepo + Nix** | Hermetic builds, remote caching, cross-compilation |
| **CI/CD** | **GitHub Actions + cosign/sigstore** | Keyless signing, SLSA provenance |
| **Observability** | **OpenTelemetry + Prometheus + Grafana** | Vendor-neutral, rich ecosystem |
| **Testing** | **cargo nextest / go test / playwright / detox** | Fast, parallel, flaky detection |

---

## 🚀 Hemen Başlanacak İlk 3 Adım (Bu Hafta)

### Adım 1: Monorepo & Agent Skeleton (2 gün)
```bash
# 1. Turborepo init
npx create-turbo@latest mesh-remote-desktop

# 2. Rust workspace for agent
cargo new --workspace apps/agent
# Cargo.toml workspace members: agent-core, capture-win, capture-linux, capture-mac, encode, input, webrtc, updater

# 3. Go module for control-plane
go mod init github.com/yourorg/mesh-remote-desktop/control-plane

# 4. Shared proto definitions (buf.build)
buf build --proto-path=proto
```

### Adım 2: WireGuard Userspace Integration (3 gün)
```rust
// packages/wireguard/src/lib.rs
// - boringtun (Rust) veya wireguard-go (Go) bindings
// - TUN device abstraction: Wintun (Win), tun (Linux), NetworkExtension (macOS)
// - Key generation, handshake, transport
// - Integration test: ping over mesh0 between 2 VMs
```

### Adım 3: Control Plane MVP (3 gün)
```go
// apps/control-plane/main.go
// - Node registry (SQLite → PostgreSQL)
// - gRPC: RegisterNode, Heartbeat, GetPeers, UpdatePolicy
// - REST: /api/nodes, /api/policy, /api/health
// - Noise_IK handshake for agent auth
// - DERP map distribution
```

---

## 📊 Başarı Metrikleri (KPIs)

| Metrik | MVP (Faz 1-2) | v1.0 (Faz 5) | v2.0 (Faz 7) |
|--------|---------------|--------------|--------------|
| **Platform Support** | Win/Linux/macOS | + Web | + iOS/Android |
| **P2P Success Rate** | > 90% | > 95% | > 98% |
| **Median Latency (LAN)** | < 50ms | < 30ms | < 20ms |
| **Median Latency (WAN)** | < 200ms | < 120ms | < 80ms |
| **Concurrent Sessions** | 10 | 1000 | 10000 |
| **Update Rollout Time** | Manual | < 1 hour | < 15 min |
| **Crash-free Sessions** | > 99% | > 99.9% | > 99.99% |
| **Binary Size (agent)** | < 50 MB | < 30 MB | < 20 MB |
| **RAM Usage (idle)** | < 100 MB | < 50 MB | < 30 MB |

---

## 💰 Maliyet Tahmini (Self-Hosted)

| Bileşen | Aylık (Küçük Takım 10-50 cihaz) | Aylık (Orta 100-500 cihaz) |
|---------|----------------------------------|----------------------------|
| **Control Plane** | $5-10 (1 vCPU, 2GB RAM) | $20-50 (managed DB + HA) |
| **DERP Relays** | $0 (Tailscale public DERP) | $50-200 (kendi DERP: 5-10 region) |
| **Object Storage** | $1-5 (updates, recordings) | $20-100 |
| **CDN** | $0 (GitHub Releases) | $10-50 |
| **Code Signing** | $0 (sigstore) / $300/yıl (EV) | $300-500/yıl |
| **TOTAL** | **~$6-15/ay** | **~$100-400/ay** |

---

## 🔗 Referans Implementasyonlar & Kütüphaneler

| Alan | Kütüphane/Proje | Lisans | Notlar |
|------|-----------------|--------|--------|
| **WireGuard Userspace** | `boringtun` (Cloudflare), `wireguard-go` (Tailscale) | BSD/MIT | Rust/Go seçeneği |
| **TUN Drivers** | `wintun` (Windows), `tun` (Linux), `NetworkExtension` (macOS) | GPL/MIT/Apache | Agent ile bundle |
| **Screen Capture** | `windows-graphics-capture` (Rust), `pipewire` (Rust), `ScreenCaptureKit` (Swift) | MIT/Apache | Platform native |
| **Video Encode** | `ffmpeg-next` / `rav1e` / `vpx` (Rust), `VideoToolbox` / `MediaFoundation` / `VA-API` | LGPL/MIT | HW encode critical |
| **WebRTC** | `webrtc-rs` (Rust), `gstreamer-webrtc` (Rust), `pion` (Go) | MIT/BSD | DataChannel + MediaStream |
| **Input Injection** | `enigo` (Rust), `uinput` (Linux), `CGEvent` (macOS) | MIT/Apache | Cross-platform abstraction |
| **Synergy Protocol** | `synergy-core` (reference), `barrier` (fork) | GPLv2 | Clean-room impl needed |
| **Delta Updates** | `bsdiff` / `zstd` / `courgette` | BSD/Apache | Binary diffing |
| **Code Signing** | `cosign` / `sigstore` / `notation` | Apache | Keyless, transparency log |

---

## 📝 Sonraki Adımlar (Sizin İçin)

1. **Bu belgeyi inceleyin** - Tercihlerinizle uyuşuyor mu?
2. **Öncelik sıralaması yapın** - Hangi özellikler "mutlaka v1'de" vs "sonra"?
3. **Takım/bütçe belirleyin** - Solo mı, takım mı? Cloud maliyeti kim karşılıyor?
4. **Monorepo'yu başlatın** - İlk commit atalım
5. **Haftalık checkpoint** - Her Pazar ilerleme review

---

*Hazırlayan: Claude (Anthropic) — Tarih: 2025-11-25*  
*Bu belge canlıdır; her aşamada güncellenecektir.*