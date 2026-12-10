# Cross-Platform Mesh VPN Design

**Version**: 1.0  
**Status**: Design Review  
**Author**: Cross-Platform Engineer  
**Date**: 2025-12-09

---

## 1. Overview

This document describes the cross-platform Mesh VPN abstraction layer for UzakEkran, enabling secure peer-to-peer connectivity across Windows, macOS, and Linux agents. The design follows the existing abstraction patterns (`IScreenCapture`, `IInputInjection`, `IVideoEncoder`) to maintain consistency.

### 1.1 Goals

- **Platform abstraction**: Single `IMeshVpnPlatform` interface with platform-specific implementations
- **WireGuard-based**: Leverage WireGuard for cryptographic transport (ChaCha20-Poly1305, Curve25519, BLAKE2s)
- **DERP relay support**: Cross-platform DERP client for NAT traversal fallback
- **Kernel vs userspace flexibility**: Support both kernel WireGuard and userspace (wireguard-go) implementations
- **Integration**: Seamless integration with existing `AgentConfig` and DI container

### 1.2 Non-Goals

- Custom cryptographic protocol (WireGuard is the standard)
- Signaling/coordination plane (handled by control plane)
- Full mesh routing protocol (WireGuard handles peer-to-peer; DERP handles relay)

---

## 2. Platform Capabilities Matrix

| Feature | Windows | macOS | Linux |
|---------|---------|-------|-------|
| **Kernel WireGuard** | ✅ WinTun + WireGuardNT | ✅ NetworkExtension (PacketTunnel) | ✅ wireguard-kernel (5.6+) |
| **Userspace WireGuard** | ✅ wireguard-go | ✅ wireguard-go | ✅ wireguard-go |
| **DERP Client** | ✅ Native / gRPC | ✅ Native / gRPC | ✅ Native / gRPC |
| **NetworkExtension API** | N/A | ✅ PacketTunnelProvider | N/A |
| **TUN Device** | ✅ WinTun | ✅ utun (via NetworkExtension) | ✅ /dev/net/tun |
| **Auto-routing** | ✅ Interface metrics | ✅ NEOnDemandRule | ✅ ip route / systemd-networkd |
| **Firewall integration** | ✅ Windows Filtering Platform | ✅ NetworkExtension (filter) | ✅ nftables/iptables |
| **Privilege requirements** | Admin (WinTun install) | App Sandbox + NetworkExtension entitlement | root/CAP_NET_ADMIN |

### 2.1 Kernel vs Userspace Tradeoffs

| Aspect | Kernel (WireGuardNT / WireGuard-Kernel / NetworkExtension) | Userspace (wireguard-go) |
|--------|------------------------------------------------------------|--------------------------|
| **Performance** | Higher throughput, lower latency | ~10-20% overhead |
| **CPU usage** | Lower (kernel context) | Higher (user↔kernel copies) |
| **Deployment** | Driver signing (Win), entitlements (macOS), kernel module (Linux) | Single binary, no kernel deps |
| **Portability** | Platform-specific | Cross-platform (Go) |
| **Feature parity** | Full | Full (userspace implements all) |
| **Audit surface** | Kernel attack surface | User-space only |
| **Mobile/embedded** | Limited | Excellent |

**Recommendation**: Default to kernel implementation per platform; fall back to wireguard-go when kernel unavailable or for portable distribution (e.g., Flatpak, AppImage, unsigned macOS).

---

## 3. Architecture

### 3.1 Abstraction Layer

```
┌─────────────────────────────────────────────────────────────┐
│                    IMeshVpnPlatform                          │
├─────────────────────────────────────────────────────────────┤
│  CreateTunnelAsync(config)     → TunnelHandle                │
│  ConfigurePeer(handle, peer)   → void                        │
│  RemovePeer(handle, peerKey)   → void                        │
│  GetStats(handle)              → TunnelStats                 │
│  SetRoutes(handle, routes)     → void                        │
│  DestroyTunnel(handle)         → void                        │
└─────────────────────────────────────────────────────────────┘
           ▲                      ▲                      ▲
           │                      │                      │
    ┌──────┴──────┐       ┌──────┴──────┐       ┌──────┴──────┐
    │  Windows    │       │   macOS     │       │   Linux     │
    │ WireGuardNT │       │NetworkExt.  │       │ wireguard-  │
    │  / wg-go    │       │  / wg-go    │       │   tools/wg-go
    └─────────────┘       └─────────────┘       └─────────────┘
```

### 3.2 DERP Relay Client

```
┌─────────────────────────────────────────────────────────────┐
│                    IDerpClient                               │
├─────────────────────────────────────────────────────────────┤
│  ConnectAsync(servers, key)    → DerpConnection             │
│  SendPacket(conn, peer, data)  → void                        │
│  ReceiveAsync(conn)            → DerpPacket                 │
│  Disconnect(conn)              → void                        │
└─────────────────────────────────────────────────────────────┘
           ▲
           │
    ┌──────┴──────┐
    │  derper     │  (Go/Rust shared lib via P/Invoke or gRPC)
    │  (Tailscale)│
    └─────────────┘
```

### 3.3 Integration with Existing Abstractions

The `IMeshVpnPlatform` follows the same pattern as `IScreenCapture`/`IInputInjection`/`IVideoEncoder`:

- Defined in `UzakEkran.Agent.Core.Abstractions`
- Platform implementations in separate projects (`UzakEkran.Agent.MeshVpn.Windows`, etc.)
- Registered via DI in `Program.cs` based on `RuntimeInformation.IsOSPlatform()`
- Configuration via `AgentConfig.MeshVpn` section

---

## 4. Interface Definitions

### 4.1 Core Types

```csharp
namespace UzakEkran.Agent.Core.Models;

public class MeshVpnConfig
{
    public string PrivateKey { get; set; } = "";           // Base64 Ed25519/X25519
    public string PublicKey { get; set; } = "";
    public ushort ListenPort { get; set; } = 51820;        // UDP port
    public string InterfaceName { get; set; } = "uzakekran0";
    public IPAddress[] AllowedIPs { get; set; } = [];      // CIDR routes
    public bool EnableDerp { get; set; } = true;
    public string[] DerpServers { get; set; } = [];        // DERP relay URLs
    public string DerpClientId { get; set; } = "";         // Unique client ID
    public bool PreferKernel { get; set; } = true;         // Kernel vs userspace
    public int Mtu { get; set; } = 1420;                   // WireGuard MTU
    public bool PersistentKeepalive { get; set; } = true;  // 25s default
}

public class PeerConfig
{
    public string PublicKey { get; set; } = "";            // Base64 X25519
    public string PresharedKey { get; set; } = "";         // Optional PSK
    public IPAddress[] AllowedIPs { get; set; } = [];      // Peer's allowed IPs
    public string Endpoint { get; set; } = "";             // "host:port" or empty for DERP
    public bool UseDerp { get; set; } = false;             // Force DERP for this peer
    public int PersistentKeepaliveSeconds { get; set; } = 25;
}

public class TunnelStats
{
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
    public long PacketsSent { get; set; }
    public long PacketsReceived { get; set; }
    public DateTime LastHandshake { get; set; }
    public TimeSpan? EstimatedRtt { get; set; }
    public bool IsConnected { get; set; }
    public string Endpoint { get; set; } = "";
    public TunnelImplementation Implementation { get; set; }
}

public enum TunnelImplementation
{
    Unknown = 0,
    KernelWireGuard = 1,    // WireGuardNT, wireguard-linux, NetworkExtension
    UserspaceWireGuard = 2, // wireguard-go
    DerpRelay = 3           // DERP-only (no direct WireGuard)
}
```

### 4.2 Platform Interface

```csharp
namespace UzakEkran.Agent.Core.Abstractions;

public interface IMeshVpnPlatform : IDisposable
{
    Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken ct = default);
    Task ConfigurePeerAsync(TunnelHandle handle, PeerConfig peer, CancellationToken ct = default);
    Task RemovePeerAsync(TunnelHandle handle, string peerPublicKey, CancellationToken ct = default);
    Task<TunnelStats> GetStatsAsync(TunnelHandle handle, CancellationToken ct = default);
    Task SetRoutesAsync(TunnelHandle handle, IPAddress[] routes, CancellationToken ct = default);
    Task DestroyTunnelAsync(TunnelHandle handle, CancellationToken ct = default);
    
    // Platform capability queries
    bool SupportsKernelImplementation { get; }
    bool SupportsUserspaceImplementation { get; }
    bool SupportsDerp { get; }
    IReadOnlyList<string> GetAvailableImplementations();
}

public readonly struct TunnelHandle : IEquatable<TunnelHandle>
{
    public readonly nint Value;
    public TunnelHandle(nint value) => Value = value;
    public bool Equals(TunnelHandle other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is TunnelHandle h && Equals(h);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(TunnelHandle a, TunnelHandle b) => a.Equals(b);
    public static bool operator !=(TunnelHandle a, TunnelHandle b) => !a.Equals(b);
    public override string ToString() => $"TunnelHandle({Value:X})";
}
```

---

## 5. Platform Implementations

### 5.1 Windows: `WireGuardWindows.cs`

**Options**:
1. **WireGuardNT + WinTun** (Recommended for production)
   - WireGuardNT: Kernel-mode WireGuard implementation for Windows
   - WinTun: High-performance TUN driver (signed, used by WireGuard Windows app)
   - Requires: Admin for driver install, EV code signing for distribution

2. **wireguard-go + wintun** (Fallback / portable)
   - Pure Go userspace implementation
   - Bundled wintun.dll (no driver install needed if already present)
   - Single binary distribution

**Implementation approach**:
```csharp
// UzakEkran.Agent.MeshVpn.Windows/WireGuardWindows.cs
public sealed class WireGuardWindows : IMeshVpnPlatform
{
    private readonly ILogger<WireGuardWindows> _logger;
    private readonly bool _useKernel;
    
    public bool SupportsKernelImplementation => WinTunHelper.IsDriverInstalled();
    public bool SupportsUserspaceImplementation => true;
    public bool SupportsDerp => true;
    
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken ct)
    {
        if (_useKernel && SupportsKernelImplementation)
            return await CreateKernelTunnelAsync(config, ct);
        return await CreateUserspaceTunnelAsync(config, ct);
    }
    
    // P/Invoke to WireGuardNT.dll or wireguard-go via stdin/stdout IPC
}
```

**Dependencies**:
- `WireGuardNT.dll` (kernel) or `wireguard-go.exe` (userspace)
- `wintun.dll` (bundled, MIT licensed)
- P/Invoke signatures for `WireGuardNT` API or process management for `wireguard-go`

### 5.2 macOS: `WireGuardMacOS.cs`

**Options**:
1. **NetworkExtension + PacketTunnelProvider** (App Store / signed distribution)
   - Requires: `com.apple.developer.networking.networkextension` entitlement
   - Requires: App Sandbox + Hardened Runtime + Notarization
   - PacketTunnelProvider runs as separate app extension process
   - Communication via `NWTCPConnection` / `NWUDPSession` or `xpc`

2. **wireguard-go + utun** (Developer ID / non-App Store)
   - Uses `utun` kernel interface directly (requires root or `NET_ADMIN` equivalent)
   - On macOS: `sudo` or `setuid` helper, or `networkextension` entitlement still needed for utun creation
   - Simpler for development/enterprise distribution

**Implementation approach**:
```csharp
// UzakEkran.Agent.MeshVpn.MacOS/WireGuardMacOS.cs
public sealed class WireGuardMacOS : IMeshVpnPlatform
{
    public bool SupportsKernelImplementation => NetworkExtensionHelper.HasEntitlement();
    public bool SupportsUserspaceImplementation => true; // wireguard-go
    public bool SupportsDerp => true;
    
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken ct)
    {
        if (SupportsKernelImplementation && config.PreferKernel)
            return await CreateNetworkExtensionTunnelAsync(config, ct);
        return await CreateUserspaceTunnelAsync(config, ct);
    }
}
```

**Key considerations**:
- NetworkExtension requires separate `PacketTunnelProvider` app extension target
- IPC between main app and extension via `app groups` or `XPC`
- wireguard-go on macOS needs `utun` access (typically via `sudo` or helper tool)
- Notarization: Both main app and extension must be notarized together

### 5.3 Linux: `WireGuardLinux.cs`

**Options**:
1. **wireguard-tools (wg, ip)** + kernel module (Standard)
   - Requires: `wireguard` kernel module (built-in 5.6+)
   - Uses `wg` CLI for key generation/config, `ip link` for interface management
   - Standard on all modern distros

2. **wireguard-go** (Container/Flatpak/AppImage)
   - Userspace, no kernel module needed
   - Uses TUN device (`/dev/net/tun`)
   - Requires `CAP_NET_ADMIN` or `--device /dev/net/tun` in containers

**Implementation approach**:
```csharp
// UzakEkran.Agent.MeshVpn.Linux/WireGuardLinux.cs
public sealed class WireGuardLinux : IMeshVpnPlatform
{
    public bool SupportsKernelImplementation => KernelModuleHelper.IsWireGuardLoaded();
    public bool SupportsUserspaceImplementation => true;
    public bool SupportsDerp => true;
    
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken ct)
    {
        if (config.PreferKernel && SupportsKernelImplementation)
            return await CreateKernelTunnelAsync(config, ct);
        return await CreateUserspaceTunnelAsync(config, ct);
    }
    
    private async Task<TunnelHandle> CreateKernelTunnelAsync(MeshVpnConfig config, CancellationToken ct)
    {
        // 1. ip link add dev uzakekran0 type wireguard
        // 2. wg set uzakekran0 private-key <(echo $PRIVKEY) listen-port 51820
        // 3. wg set uzakekran0 peer $PUBKEY allowed-ips 10.0.0.0/8 endpoint host:port
        // 4. ip addr add 10.0.0.1/24 dev uzakekran0
        // 5. ip link set up dev uzakekran0
    }
}
```

**Container considerations**:
- `--cap-add=NET_ADMIN --device=/dev/net/tun`
- For Kubernetes: `securityContext.capabilities.add: ["NET_ADMIN"]` + `hostNetwork: true` or CNI plugin
- systemd-networkd / NetworkManager integration for persistent routes

---

## 6. DERP Relay Client Design

### 6.1 Architecture Options

| Approach | Pros | Cons |
|----------|------|------|
| **Go shared library (cgo)** | Native performance, single binary | CGO complexity, cross-compilation |
| **Rust (boring, derp) + cdylib** | No CGO, better memory safety | Rust toolchain needed |
| **gRPC to sidecar process** | Language agnostic, isolate crashes | IPC overhead, process management |
| **Embedded wireguard-go DERP client** | Reuses existing wireguard-go | Go runtime in process |

### 6.2 Recommended: Go Shared Library via P/Invoke

```go
// pkg/derp/client.go - compiled as cdylib (.so/.dylib/.dll)
package derp

// #cgo CFLAGS: -I.
// #include "derp_client.h"
import "C"
import "tailscale.com/client/derp"

//export DerpConnect
func DerpConnect(servers *C.char, clientKey *C.char) C.DerpHandle { ... }

//export DerpSendPacket
func DerpSendPacket(handle C.DerpHandle, peerKey *C.char, data *C.uchar, len C.int) C.int { ... }

//export DerpReceive
func DerpReceive(handle C.DerpHandle, buf *C.uchar, maxLen C.int) C.int { ... }

//export DerpDisconnect
func DerpDisconnect(handle C.DerpHandle) { ... }
```

```csharp
// UzakEkran.Agent.Core.Abstractions/IDerpClient.cs
public interface IDerpClient : IDisposable
{
    Task<DerpConnection> ConnectAsync(string[] servers, string clientPrivateKey, CancellationToken ct);
    Task SendPacketAsync(DerpConnection conn, string peerPublicKey, ReadOnlyMemory<byte> data, CancellationToken ct);
    ValueTask<DerpPacket> ReceiveAsync(DerpConnection conn, CancellationToken ct);
    Task DisconnectAsync(DerpConnection conn, CancellationToken ct);
}
```

### 6.3 DERP Deployment Options

| Option | Description | Use Case |
|--------|-------------|----------|
| **Self-hosted derper** | Run `derper` (Tailscale) on own infrastructure | Full control, enterprise |
| **Tailscale DERP** | Use Tailscale's public DERP network | Quick start, limited quota |
| **Headscale DERP** | Headscale (open-source control plane) includes DERP | Self-hosted control plane |
| **Custom relay** | Implement minimal STUN/TURN + relay | Minimal dependencies |

**Recommendation**: Self-hosted `derper` for production; Tailscale DERP for development.

---

## 7. NAT Traversal Differences Per Platform

| Platform | NAT Traversal Mechanism | Notes |
|----------|------------------------|-------|
| **Windows** | WinTun + WireGuardNT handles UDP hole punching; Windows Firewall rules auto-managed | UPnP/NAT-PMP via `NATUPNPLib` optional |
| **macOS** | NetworkExtension handles UDP; `NEOnDemandRule` for on-demand | App Sandbox restricts raw sockets; use NWConnection |
| **Linux** | Kernel WireGuard + `iptables`/`nftables` MASQUERADE; `systemd-resolved` for DNS | `ip route` metric management for multi-homed |

**Common pattern**: All platforms use WireGuard's built-in roaming (handshake initiation from either side) + DERP fallback when direct UDP fails.

---

## 8. Configuration Integration

### 8.1 AgentConfig Extension

```csharp
// UzakEkran.Agent.Core.Models/AgentConfig.cs (addition)
public class AgentConfig
{
    // ... existing fields ...
    
    /// <summary>
    /// Mesh VPN configuration.
    /// </summary>
    public MeshVpnConfig MeshVpn { get; set; } = new();
}
```

### 8.2 appsettings.json Example

```json
{
  "MeshVpn": {
    "PrivateKey": "BASE64_PRIVATE_KEY",
    "PublicKey": "BASE64_PUBLIC_KEY",
    "ListenPort": 51820,
    "InterfaceName": "uzakekran0",
    "AllowedIPs": ["10.0.0.0/8", "fd7a:115c:a1e0::/48"],
    "EnableDerp": true,
    "DerpServers": [
      "https://derp1.example.com",
      "https://derp2.example.com"
    ],
    "DerpClientId": "agent-001",
    "PreferKernel": true,
    "Mtu": 1420,
    "PersistentKeepalive": true
  }
}
```

---

## 9. Security Considerations

1. **Key management**: Private keys stored encrypted (DPAPI on Windows, Keychain on macOS, libsecret/keyring on Linux)
2. **Least privilege**: 
   - Windows: WinTun driver requires admin once; runtime runs as standard user
   - macOS: NetworkExtension runs in separate low-privilege process
   - Linux: Drop privileges after TUN creation (`setuid`/`capabilities`)
3. **Post-quantum**: WireGuard v2 (noise_postquantum) - track standardization
4. **Audit**: Prefer kernel implementations (smaller TCB in userspace); wireguard-go is well-audited

---

## 10. Implementation Roadmap

| Phase | Deliverable | Platforms |
|-------|-------------|-----------|
| **1** | Interface + models + design doc | All (this PR) |
| **2** | Windows: WireGuardNT + WinTun kernel impl | Windows |
| **3** | Linux: wireguard-tools kernel impl | Linux |
| **4** | macOS: NetworkExtension kernel impl | macOS |
| **5** | wireguard-go userspace fallback (all) | All |
| **6** | DERP client (Go cdylib + C# bindings) | All |
| **7** | Integration tests + CI matrix | All |
| **8** | Documentation + deployment guides | All |

---

## 11. Open Questions

1. **WireGuardNT licensing**: WireGuardNT is GPLv2 - confirm compatibility with UzakEkran license
2. **WinTun redistribution**: WinTun is MIT - can bundle directly
3. **macOS NetworkExtension entitlement**: Requires Apple approval; timeline?
4. **DERP library choice**: boring (Rust) vs derper (Go) - evaluate binary size & maintenance
4. **Mobile platforms**: Future iOS/Android - NetworkExtension (iOS), VpnService (Android)
5. **Control plane integration**: How does agent discover peer endpoints? (DHT, control plane, DNS)

---

## 12. References

- [WireGuard Protocol](https://www.wireguard.com/protocol/)
- [WireGuardNT](https://github.com/wireguard/wireguard-windows/tree/master/tunnel/winipcfg)
- [WinTun](https://www.wintun.net/)
- [NetworkExtension PacketTunnelProvider](https://developer.apple.com/documentation/networkextension/packettunnelprovider)
- [wireguard-go](https://git.zx2c4.com/wireguard-go/)
- [Tailscale DERP](https://github.com/tailscale/tailscale/tree/main/derp)
- [boring (Rust WireGuard)](https://github.com/cloudflare/boring)
- [Headscale](https://github.com/juanfont/headscale)

---

*End of Document*