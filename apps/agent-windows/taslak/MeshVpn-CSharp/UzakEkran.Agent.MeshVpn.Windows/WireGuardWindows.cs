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

namespace UzakEkran.Agent.MeshVpn.Windows;

/// <summary>
/// Windows Mesh VPN implementation using WireGuardNT (kernel) + WinTun or wireguard-go (userspace).
/// </summary>
/// <remarks>
/// Implementation options:
/// 1. WireGuardNT + WinTun (kernel-mode, recommended for production)
///    - Requires: WinTun driver (MIT licensed, bundled), WireGuardNT.dll (GPLv2)
///    - P/Invoke to WireGuardNT API for tunnel management
/// 2. wireguard-go + WinTun (userspace, fallback/portable)
///    - Manages wireguard-go.exe process via stdin/stdout (JSON-RPC)
///    - Bundles wintun.dll (no driver install if already present)
/// </remarks>
public sealed class WireGuardWindows : IMeshVpnPlatform
{
    private readonly ILogger<WireGuardWindows> _logger;
    private readonly bool _preferKernel;
    private readonly Dictionary<TunnelHandle, TunnelContext> _tunnels = new();
    private readonly object _lock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WireGuardWindows"/> class.
    /// </summary>
    public WireGuardWindows(ILogger<WireGuardWindows> logger, bool preferKernel = true)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _preferKernel = preferKernel;
    }

    /// <inheritdoc />
    public bool SupportsKernelImplementation => WinTunHelper.IsDriverInstalled();

    /// <inheritdoc />
    public bool SupportsUserspaceImplementation => true; // wireguard-go always available as fallback

    /// <inheritdoc />
    public bool SupportsDerp => true;

    /// <inheritdoc />
    public IReadOnlyList<string> GetAvailableImplementations()
    {
        var implementations = new List<string> { "wireguard-go" };
        if (SupportsKernelImplementation)
            implementations.Insert(0, "WireGuardNT");
        return implementations;
    }

    /// <inheritdoc />
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken = default)
    {
        config.Validate().ThrowIfInvalid();

        _logger.LogInformation("Creating WireGuard tunnel on Windows: {InterfaceName}, Kernel={PreferKernel}", config.InterfaceName, _preferKernel);

        // Determine implementation
        var useKernel = _preferKernel && SupportsKernelImplementation;

        TunnelHandle handle;
        if (useKernel)
        {
            handle = await CreateKernelTunnelAsync(config, cancellationToken);
        }
        else
        {
            handle = await CreateUserspaceTunnelAsync(config, cancellationToken);
        }

        // Store tunnel context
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
            await ConfigurePeerKernelAsync(context, peer, cancellationToken);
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
            await RemovePeerKernelAsync(context, peerPublicKey, cancellationToken);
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
            return await GetStatsKernelAsync(context, cancellationToken);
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
            await SetRoutesKernelAsync(context, routes, cancellationToken);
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
            await DestroyKernelTunnelAsync(context, cancellationToken);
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
        // Best effort cleanup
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

    // ========== Kernel Implementation (WireGuardNT + WinTun) ==========

    private async Task<TunnelHandle> CreateKernelTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement WireGuardNT P/Invoke
        // 1. WintunCreateAdapter(config.InterfaceName, "UzakEkran Tunnel", tunnelType, &adapter)
        // 2. WireGuardNT_CreateTunnel(adapter, config.PrivateKey, config.ListenPort, ...)
        // 3. Configure IP addresses: netsh interface ip add address...
        // 4. Set MTU: netsh interface ipv4 set subinterface "uzakekran0" mtu=1420

        _logger.LogWarning("Kernel WireGuard implementation not yet implemented - using stub");

        // Simulate async work
        await Task.Delay(100, cancellationToken);

        // Return a dummy handle for now
        return new TunnelHandle(0x1000);
    }

    private async Task ConfigurePeerKernelAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: WireGuardNT_SetPeer(context.Handle, peer.PublicKey, peer.PresharedKey, peer.AllowedIPs, peer.Endpoint, peer.PersistentKeepaliveSeconds)
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("ConfigurePeerKernelAsync: STUB for peer {PeerKey}", peer.PublicKey[..8]);
    }

    private async Task RemovePeerKernelAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: WireGuardNT_RemovePeer(context.Handle, peerPublicKey)
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("RemovePeerKernelAsync: STUB for peer {PeerKey}", peerPublicKey[..8]);
    }

    private async Task<TunnelStats> GetStatsKernelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: WireGuardNT_GetStats(context.Handle, out stats)
        await Task.Delay(10, cancellationToken);

        return new TunnelStats
        {
            Implementation = TunnelImplementation.KernelWireGuard,
            IsConnected = context.Peers.Count > 0,
            PeerCount = context.Peers.Count,
            Endpoint = context.Peers.Values.FirstOrDefault()?.Endpoint ?? string.Empty
        };
    }

    private async Task SetRoutesKernelAsync(TunnelContext context, IPAddress[] routes, CancellationToken cancellationToken)
    {
        // TODO: Use netsh or Windows networking APIs to set routes
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("SetRoutesKernelAsync: STUB for {RouteCount} routes", routes.Length);
    }

    private async Task DestroyKernelTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: WireGuardNT_DestroyTunnel(context.Handle), WintunCloseAdapter(context.AdapterHandle)
        await Task.Delay(50, cancellationToken);
        _logger.LogDebug("DestroyKernelTunnelAsync: STUB");
    }

    // ========== Userspace Implementation (wireguard-go) ==========

    private async Task<TunnelHandle> CreateUserspaceTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement wireguard-go process management
        // 1. Start wireguard-go.exe with JSON-RPC on stdin/stdout
        // 2. Send CreateTunnel command with config
        // 3. Create WinTun adapter via wintun.dll
        // 4. Bind wireguard-go to WinTun adapter

        _logger.LogWarning("Userspace WireGuard implementation not yet implemented - using stub");

        await Task.Delay(100, cancellationToken);

        return new TunnelHandle(0x2000);
    }

    private async Task ConfigurePeerUserspaceAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: Send SetPeer JSON-RPC command to wireguard-go process
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("ConfigurePeerUserspaceAsync: STUB for peer {PeerKey}", peer.PublicKey[..8]);
    }

    private async Task RemovePeerUserspaceAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: Send RemovePeer JSON-RPC command
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("RemovePeerUserspaceAsync: STUB for peer {PeerKey}", peerPublicKey[..8]);
    }

    private async Task<TunnelStats> GetStatsUserspaceAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Send GetStats JSON-RPC command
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
        // TODO: Send SetRoutes JSON-RPC command
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("SetRoutesUserspaceAsync: STUB for {RouteCount} routes", routes.Length);
    }

    private async Task DestroyUserspaceTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Send DestroyTunnel JSON-RPC command, kill wireguard-go process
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
        public nint WintunAdapterHandle { get; set; }
        public nint WireGuardNtTunnelHandle { get; set; }
    }
}

/// <summary>
/// Helper for WinTun driver detection.
/// </summary>
internal static class WinTunHelper
{
    private const string WintunRegistryPath = @"SYSTEM\CurrentControlSet\Services\Wintun";
    private const string WintunDriverPath = @"C:\Windows\System32\drivers\wintun.sys";

    public static bool IsDriverInstalled()
    {
        try
        {
            // Check registry
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(WintunRegistryPath);
            if (key != null)
                return true;

            // Check driver file
            if (File.Exists(WintunDriverPath))
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetDriverVersion()
    {
        try
        {
            if (File.Exists(WintunDriverPath))
            {
                var versionInfo = FileVersionInfo.GetVersionInfo(WintunDriverPath);
                return versionInfo.ProductVersion;
            }
        }
        catch { }
        return null;
    }
}

/// <summary>
/// P/Invoke signatures for WinTun (subset).
/// Full signatures would be in a separate NativeMethods class.
/// </summary>
internal static partial class WinTunNative
{
    // WinTun API (from wintun.h)
    // WINTUN_ADAPTER_HANDLE WintunCreateAdapter(LPCWSTR AdapterName, LPCWSTR TunnelType, GUID* RequestedGUID);
    // void WintunCloseAdapter(WINTUN_ADAPTER_HANDLE Adapter);
    // BOOL WintunStartSession(WINTUN_ADAPTER_HANDLE Adapter, ULONG Capacity);
    // WINTUN_SESSION_HANDLE WintunStartSession(WINTUN_ADAPTER_HANDLE Adapter, ULONG Capacity);
    // void WintunEndSession(WINTUN_SESSION_HANDLE Session);
    // PVOID WintunAllocateSendPacket(WINTUN_SESSION_HANDLE Session, ULONG PacketSize);
    // void WintunSendPacket(WINTUN_SESSION_HANDLE Session, PVOID Packet);
    // PVOID WintunReceivePacket(WINTUN_SESSION_HANDLE Session, PULONG PacketSize);
    // void WintunReleaseReceivePacket(WINTUN_SESSION_HANDLE Session, PVOID Packet);

    [DllImport("wintun.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint WintunCreateAdapter(string adapterName, string tunnelType, Guid? requestedGuid);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern void WintunCloseAdapter(nint adapter);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern nint WintunStartSession(nint adapter, uint capacity);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern void WintunEndSession(nint session);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern nint WintunAllocateSendPacket(nint session, uint packetSize);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern void WintunSendPacket(nint session, nint packet);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern nint WintunReceivePacket(nint session, out uint packetSize);

    [DllImport("wintun.dll", SetLastError = true)]
    public static extern void WintunReleaseReceivePacket(nint session, nint packet);

    [DllImport("wintun.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int WintunGetRunningDriverVersion(out uint major, out uint minor);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool LoadLibraryEx(string lpLibFileName, nint hFile, uint dwFlags);
}

/// <summary>
/// P/Invoke signatures for WireGuardNT (subset).
/// </summary>
internal static partial class WireGuardNTNative
{
    // WireGuardNT API (from wireguardnt.h)
    // typedef struct _WG_TUNNEL_CONFIG { ... } WG_TUNNEL_CONFIG;
    // typedef struct _WG_PEER_CONFIG { ... } WG_PEER_CONFIG;
    // DWORD WireGuardCreateTunnel(WG_TUNNEL_CONFIG* Config, HANDLE* TunnelHandle);
    // DWORD WireGuardSetPeer(HANDLE TunnelHandle, WG_PEER_CONFIG* PeerConfig);
    // DWORD WireGuardRemovePeer(HANDLE TunnelHandle, const UCHAR PeerPublicKey[32]);
    // DWORD WireGuardGetStatistics(HANDLE TunnelHandle, WG_TUNNEL_STATS* Stats);
    // void WireGuardCloseTunnel(HANDLE TunnelHandle);

    [StructLayout(LayoutKind.Sequential)]
    public struct WG_KEY
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WG_ENDPOINT
    {
        public ushort Family; // AF_INET=2, AF_INET6=23
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Address;
        public ushort Port;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WG_PEER_CONFIG
    {
        public WG_KEY PublicKey;
        public WG_KEY PresharedKey; // All zeros if not used
        public uint Flags;
        public WG_ENDPOINT Endpoint;
        public uint PersistentKeepaliveInterval;
        // AllowedIPs would follow as variable-length array
    }

    // These would be implemented when WireGuardNT.dll is available
    // public static extern int WireGuardCreateTunnel(ref WG_TUNNEL_CONFIG config, out nint tunnelHandle);
    // public static extern int WireGuardSetPeer(nint tunnelHandle, ref WG_PEER_CONFIG peerConfig);
    // public static extern int WireGuardRemovePeer(nint tunnelHandle, ref WG_KEY publicKey);
    // public static extern int WireGuardGetStatistics(nint tunnelHandle, out WG_TUNNEL_STATS stats);
    // public static extern void WireGuardCloseTunnel(nint tunnelHandle);
}