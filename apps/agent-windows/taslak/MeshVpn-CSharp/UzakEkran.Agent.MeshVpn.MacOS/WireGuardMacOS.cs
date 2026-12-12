using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.MeshVpn.MacOS;

/// <summary>
/// macOS Mesh VPN implementation using NetworkExtension (PacketTunnelProvider) or wireguard-go (userspace).
/// </summary>
/// <remarks>
/// Implementation options:
/// 1. NetworkExtension + PacketTunnelProvider (kernel-mode, required for App Store / notarized distribution)
///    - Requires: com.apple.developer.networking.networkextension entitlement
///    - Requires: App Sandbox + Hardened Runtime + Notarization
///    - PacketTunnelProvider runs as separate app extension process
///    - Communication via App Groups / XPC / NWConnection
/// 2. wireguard-go + utun (userspace, developer ID / enterprise distribution)
///    - Uses utun kernel interface directly
///    - Requires: root privileges or setuid helper for utun creation
///    - Simpler for development, not App Store compatible
/// </remarks>
public sealed class WireGuardMacOS : IMeshVpnPlatform
{
    private readonly ILogger<WireGuardMacOS> _logger;
    private readonly bool _preferKernel;
    private readonly Dictionary<TunnelHandle, TunnelContext> _tunnels = new();
    private readonly object _lock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WireGuardMacOS"/> class.
    /// </summary>
    public WireGuardMacOS(ILogger<WireGuardMacOS> logger, bool preferKernel = true)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _preferKernel = preferKernel;
    }

    /// <inheritdoc />
    public bool SupportsKernelImplementation => NetworkExtensionHelper.HasEntitlement();

    /// <inheritdoc />
    public bool SupportsUserspaceImplementation => true; // wireguard-go always available

    /// <inheritdoc />
    public bool SupportsDerp => true;

    /// <inheritdoc />
    public IReadOnlyList<string> GetAvailableImplementations()
    {
        var implementations = new List<string> { "wireguard-go" };
        if (SupportsKernelImplementation)
            implementations.Insert(0, "NetworkExtension");
        return implementations;
    }

    /// <inheritdoc />
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken = default)
    {
        config.Validate().ThrowIfInvalid();

        _logger.LogInformation("Creating WireGuard tunnel on macOS: {InterfaceName}, Kernel={PreferKernel}", config.InterfaceName, _preferKernel);

        var useKernel = _preferKernel && SupportsKernelImplementation;

        TunnelHandle handle;
        if (useKernel)
        {
            handle = await CreateNetworkExtensionTunnelAsync(config, cancellationToken);
        }
        else
        {
            handle = await CreateUserspaceTunnelAsync(config, cancellationToken);
        }

        var context = new TunnelContext
        {
            Config = config,
            Handle = handle,
            Implementation = useKernel ? TunnelImplementation.KernelWireGuard : TunnelImplementation.UserspaceWireGuard,
            CreatedAt = DateTime.UtcNow
        };

        lock (_lock)
        {
            _tunnels[handle] = context;
        }

        _logger.LogInformation("WireGuard tunnel created: {Handle} ({Implementation})", handle, context.Implementation);
        return handle;
    }

    /// <inheritdoc />
    public async Task ConfigurePeerAsync(TunnelHandle handle, PeerConfig peer, CancellationToken cancellationToken = default)
    {
        peer.Validate().ThrowIfInvalid();

        _logger.LogDebug("Configuring peer on tunnel {Handle}: {PeerName} ({PublicKey})", handle, peer.Name, peer.PublicKey[..Math.Min(8, peer.PublicKey.Length)]);

        var context = GetTunnelContext(handle);

        if (context.Implementation == TunnelImplementation.KernelWireGuard)
        {
            await ConfigurePeerNetworkExtensionAsync(context, peer, cancellationToken);
        }
        else
        {
            await ConfigurePeerUserspaceAsync(context, peer, cancellationToken);
        }

        context.Peers[peer.PublicKey] = peer;
    }

    /// <inheritdoc />
    public async Task RemovePeerAsync(TunnelHandle handle, string peerPublicKey, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Removing peer from tunnel {Handle}: {PeerKey}", handle, peerPublicKey[..Math.Min(8, peerPublicKey.Length)]);

        var context = GetTunnelContext(handle);

        if (context.Implementation == TunnelImplementation.KernelWireGuard)
        {
            await RemovePeerNetworkExtensionAsync(context, peerPublicKey, cancellationToken);
        }
        else
        {
            await RemovePeerUserspaceAsync(context, peerPublicKey, cancellationToken);
        }

        context.Peers.Remove(peerPublicKey);
    }

    /// <inheritdoc />
    public async Task<TunnelStats> GetStatsAsync(TunnelHandle handle, CancellationToken cancellationToken = default)
    {
        var context = GetTunnelContext(handle);

        if (context.Implementation == TunnelImplementation.KernelWireGuard)
        {
            return await GetStatsNetworkExtensionAsync(context, cancellationToken);
        }
        else
        {
            return await GetStatsUserspaceAsync(context, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task SetRoutesAsync(TunnelHandle handle, IPAddress[] routes, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Setting routes on tunnel {Handle}: {RouteCount} routes", handle, routes.Length);

        var context = GetTunnelContext(handle);
        context.Config.AllowedIPs = Array.ConvertAll(routes, ip => ip.ToString());

        if (context.Implementation == TunnelImplementation.KernelWireGuard)
        {
            await SetRoutesNetworkExtensionAsync(context, routes, cancellationToken);
        }
        else
        {
            await SetRoutesUserspaceAsync(context, routes, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task DestroyTunnelAsync(TunnelHandle handle, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Destroying WireGuard tunnel: {Handle}", handle);

        var context = GetTunnelContext(handle);

        if (context.Implementation == TunnelImplementation.KernelWireGuard)
        {
            await DestroyNetworkExtensionTunnelAsync(context, cancellationToken);
        }
        else
        {
            await DestroyUserspaceTunnelAsync(context, cancellationToken);
        }

        lock (_lock)
        {
            _tunnels.Remove(handle);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var handle in _tunnels.Keys)
        {
            try
            {
                DestroyTunnelAsync(handle, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error destroying tunnel {Handle} during dispose", handle);
            }
        }
        _tunnels.Clear();
    }

    // ========== NetworkExtension Implementation (PacketTunnelProvider) ==========

    private async Task<TunnelHandle> CreateNetworkExtensionTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement NetworkExtension tunnel creation
        // 1. Create NEPacketTunnelProvider configuration via NETunnelProviderManager
        // 2. Set protocol configuration (WireGuard settings)
        // 3. Save to preferences and start tunnel
        // 4. Communicate with PacketTunnelProvider extension via XPC/App Groups
        //
        // Key APIs:
        // - NETunnelProviderManager.LoadAllFromPreferencesAsync()
        // - NETunnelProviderManager.CreateProviderConfiguration()
        // - NEPacketTunnelNetworkSettings (MTU, addresses, routes, DNS)
        // - NETunnelProviderManager.SaveToPreferencesAsync()
        // - NETunnelProviderManager.Connection.StartTunnel()
        //
        // PacketTunnelProvider extension (separate target):
        // - override startTunnel(options: [String: NSObject]?, completionHandler: @escaping (Error?) -> Void)
        // - override stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void)
        // - packetFlow.readPackets(completionHandler:)
        // - packetFlow.writePackets(packets:protocols:completionHandler:)
        //
        // WireGuard implementation in extension:
        // - Use wireguard-go as library (compiled for macOS) or boring (Rust)
        // - Handle handshake, encryption, packet processing in extension

        _logger.LogWarning("NetworkExtension implementation not yet implemented - using stub");

        await Task.Delay(100, cancellationToken);

        return new TunnelHandle(0x1000);
    }

    private async Task ConfigurePeerNetworkExtensionAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: Send peer configuration to PacketTunnelProvider via XPC/App Groups
        // The extension manages WireGuard peers internally
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("ConfigurePeerNetworkExtensionAsync: STUB for peer {PeerKey}", peer.PublicKey[..8]);
    }

    private async Task RemovePeerNetworkExtensionAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: Send remove peer command to extension
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("RemovePeerNetworkExtensionAsync: STUB for peer {PeerKey}", peerPublicKey[..8]);
    }

    private async Task<TunnelStats> GetStatsNetworkExtensionAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Query stats from PacketTunnelProvider via XPC
        await Task.Delay(10, cancellationToken);

        return new TunnelStats
        {
            Implementation = TunnelImplementation.KernelWireGuard,
            IsConnected = context.Peers.Count > 0,
            PeerCount = context.Peers.Count,
            Endpoint = context.Peers.Values.FirstOrDefault()?.Endpoint ?? string.Empty
        };
    }

    private async Task SetRoutesNetworkExtensionAsync(TunnelContext context, IPAddress[] routes, CancellationToken cancellationToken)
    {
        // TODO: Update NEPacketTunnelNetworkSettings with new routes
        // Requires restarting tunnel or using setTunnelNetworkSettings
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("SetRoutesNetworkExtensionAsync: STUB for {RouteCount} routes", routes.Length);
    }

    private async Task DestroyNetworkExtensionTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Stop tunnel via NETunnelProviderManager.Connection.StopTunnel()
        await Task.Delay(50, cancellationToken);
        _logger.LogDebug("DestroyNetworkExtensionTunnelAsync: STUB");
    }

    // ========== Userspace Implementation (wireguard-go) ==========

    private async Task<TunnelHandle> CreateUserspaceTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement wireguard-go process management
        // 1. Start wireguard-go binary (bundled) with appropriate arguments
        // 2. wireguard-go creates utun interface via ioctl
        // 3. Configure via wireguard-go's uAPI (netlink-like) or wg command
        // 4. Set IP addresses and routes via `ifconfig` / `route` commands
        //
        // wireguard-go usage:
        //   wireguard-go [-f/--foreground] [-log-level=debug] interface-name
        //   Then configure via: wg set interface private-key <(echo $PRIVKEY) listen-port 51820
        //   Or use wireguard-go's internal uAPI socket for programmatic control
        //
        // On macOS, wireguard-go requires:
        // - Root privileges for utun creation (or setuid helper)
        // - Or NetworkExtension entitlement even for utun (macOS 11+)

        _logger.LogWarning("Userspace WireGuard implementation not yet implemented - using stub");

        await Task.Delay(100, cancellationToken);

        return new TunnelHandle(0x2000);
    }

    private async Task ConfigurePeerUserspaceAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: Use `wg set` command or wireguard-go uAPI to configure peer
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("ConfigurePeerUserspaceAsync: STUB for peer {PeerKey}", peer.PublicKey[..8]);
    }

    private async Task RemovePeerUserspaceAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: Use `wg set` command to remove peer
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("RemovePeerUserspaceAsync: STUB for peer {PeerKey}", peerPublicKey[..8]);
    }

    private async Task<TunnelStats> GetStatsUserspaceAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Parse `wg show` output or query wireguard-go uAPI
        await Task.Delay(10, cancellationToken);

        return new TunnelStats
        {
            Implementation = TunnelImplementation.UserspaceWireGuard,
            IsConnected = context.Peers.Count > 0,
            PeerCount = context.Peers.Count,
            Endpoint = context.Peers.Values.FirstOrDefault()?.Endpoint ?? string.Empty
        };
    }

    private async Task SetRoutesUserspaceAsync(TunnelContext context, IPAddress[] routes, CancellationToken cancellationToken)
    {
        // TODO: Use `route` or `ifconfig` commands to set routes
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("SetRoutesUserspaceAsync: STUB for {RouteCount} routes", routes.Length);
    }

    private async Task DestroyUserspaceTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Kill wireguard-go process, remove utun interface
        await Task.Delay(50, cancellationToken);
        _logger.LogDebug("DestroyUserspaceTunnelAsync: STUB");
    }

    // ========== Helpers ==========

    private TunnelContext GetTunnelContext(TunnelHandle handle)
    {
        lock (_lock)
        {
            if (!_tunnels.TryGetValue(handle, out var context))
                throw new ArgumentException($"Tunnel handle not found: {handle}", nameof(handle));
            return context;
        }
    }

    private sealed class TunnelContext
    {
        public required MeshVpnConfig Config { get; init; }
        public required TunnelHandle Handle { get; init; }
        public required TunnelImplementation Implementation { get; init; }
        public required DateTime CreatedAt { get; init; }
        public Dictionary<string, PeerConfig> Peers { get; init; } = new();
        public Process? WireGuardGoProcess { get; set; }
        public string? UtunInterfaceName { get; set; }
        // NetworkExtension specific
        public string? TunnelProviderBundleId { get; set; }
    }
}

/// <summary>
/// Helper for NetworkExtension entitlement detection.
/// </summary>
internal static class NetworkExtensionHelper
{
    public static bool HasEntitlement()
    {
        // Check if the app has the NetworkExtension entitlement
        // This can be checked at runtime by attempting to create a NETunnelProviderManager
        // or by checking the embedded provisioning profile
        try
        {
            // On macOS, we can check the entitlements via codesign
            // codesign -d --entitlements :- <app>
            // For now, return false - will be implemented when building for macOS
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> CheckEntitlementAsync()
    {
        // Runtime check by attempting to load NetworkExtension framework
        return await Task.FromResult(false);
    }
}

/// <summary>
/// P/Invoke signatures for macOS system calls (utun, sysctl, etc.)
/// </summary>
internal static partial class MacOSNative
{
    // utun interface creation
    // int socket(int domain, int type, int protocol); // AF_SYSTEM=32, SOCK_DGRAM=2, SYSPROTO_CONTROL=2
    // struct ctl_info { int ctl_id; char ctl_name[96]; };
    // ioctl(fd, CTLIOCGINFO, &ctl_info); // Get com.apple.net.utun_control ID
    // struct sockaddr_ctl { u_char sc_len; u_char sc_family; u_int16_t sc_sysaddr; u_int32_t sc_id; u_int32_t sc_unit; };
    // connect(fd, (struct sockaddr*)&sockaddr_ctl, sizeof(sockaddr_ctl)); // Creates utunX

    [DllImport("libc", SetLastError = true)]
    public static extern int socket(int domain, int type, int protocol);

    [DllImport("libc", SetLastError = true)]
    public static extern int ioctl(int fd, uint request, ref CtlInfo ctlInfo);

    [DllImport("libc", SetLastError = true)]
    public static extern int connect(int fd, ref SockaddrCtl addr, int len);

    [DllImport("libc", SetLastError = true)]
    public static extern int close(int fd);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct CtlInfo
    {
        public int ctl_id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 96)]
        public string ctl_name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SockaddrCtl
    {
        public byte sc_len;
        public byte sc_family;
        public ushort sc_sysaddr;
        public uint sc_id;
        public uint sc_unit; // 0 = allocate new, >0 = specific utun unit
        public uint sc_reserved;
    }

    // Constants
    public const int AF_SYSTEM = 32;
    public const int SOCK_DGRAM = 2;
    public const int SYSPROTO_CONTROL = 2;
    public const uint CTLIOCGINFO = 0xC0644E03; // _IOWR('N', 3, struct ctl_info)
    public const string UTUN_CONTROL_NAME = "com.apple.net.utun_control";
}