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

namespace UzakEkran.Agent.MeshVpn.Linux;

/// <summary>
/// Linux Mesh VPN implementation using wireguard-tools (kernel) or wireguard-go (userspace).
/// </summary>
/// <remarks>
/// Implementation options:
/// 1. wireguard-tools + kernel module (standard, recommended for production)
///    - Requires: wireguard kernel module (built-in Linux 5.6+)
///    - Uses: `ip link`, `wg`, `ip route` commands via process execution
///    - Or: Netlink sockets (libnl) for programmatic control
/// 2. wireguard-go (userspace, containers/Flatpak/AppImage)
///    - Uses TUN device (/dev/net/tun)
///    - Requires: CAP_NET_ADMIN or --device=/dev/net/tun
///    - No kernel module dependency
/// </remarks>
public sealed class WireGuardLinux : IMeshVpnPlatform
{
    private readonly ILogger<WireGuardLinux> _logger;
    private readonly bool _preferKernel;
    private readonly Dictionary<TunnelHandle, TunnelContext> _tunnels = new();
    private readonly object _lock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WireGuardLinux"/> class.
    /// </summary>
    public WireGuardLinux(ILogger<WireGuardLinux> logger, bool preferKernel = true)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _preferKernel = preferKernel;
    }

    /// <inheritdoc />
    public bool SupportsKernelImplementation => KernelModuleHelper.IsWireGuardLoaded();

    /// <inheritdoc />
    public bool SupportsUserspaceImplementation => true; // wireguard-go always available

    /// <inheritdoc />
    public bool SupportsDerp => true;

    /// <inheritdoc />
    public IReadOnlyList<string> GetAvailableImplementations()
    {
        var implementations = new List<string> { "wireguard-go" };
        if (SupportsKernelImplementation)
            implementations.Insert(0, "wireguard-tools (kernel)");
        return implementations;
    }

    /// <inheritdoc />
    public async Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken = default)
    {
        config.Validate().ThrowIfInvalid();

        _logger.LogInformation("Creating WireGuard tunnel on Linux: {InterfaceName}, Kernel={PreferKernel}", config.InterfaceName, _preferKernel);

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

    // ========== Kernel Implementation (wireguard-tools) ==========

    private async Task<TunnelHandle> CreateKernelTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement kernel tunnel creation using `ip` and `wg` commands
        // 1. ip link add dev uzakekran0 type wireguard
        // 2. wg set uzakekran0 private-key <(echo $PRIVKEY) listen-port 51820
        // 3. ip address add 10.0.0.1/24 dev uzakekran0 (for each AllowedIP)
        // 4. ip link set up dev uzakekran0
        // 5. ip link set dev uzakekran0 mtu 1420
        // 6. For each route: ip route add <cidr> dev uzakekran0
        //
        // Alternative: Use Netlink sockets (libnl) for programmatic control
        // - RTM_NEWLINK with IFLA_LINKINFO/KIND=wireguard
        // - WireGuard netlink API for peer config (GENL_ID_CTRL)
        //
        // Persistence: systemd-networkd .netdev/.network files or NetworkManager

        _logger.LogWarning("Kernel WireGuard implementation (wireguard-tools) not yet implemented - using stub");

        await Task.Delay(100, cancellationToken);

        // Simulate the commands that would be run
        _logger.LogDebug("Would run: ip link add dev {Interface} type wireguard", config.InterfaceName);
        _logger.LogDebug("Would run: wg set {Interface} private-key <(echo $PRIVKEY) listen-port {Port}", config.InterfaceName, config.ListenPort);
        foreach (var cidr in config.AllowedIPs)
        {
            _logger.LogDebug("Would run: ip address add {CIDR} dev {Interface}", cidr, config.InterfaceName);
        }
        _logger.LogDebug("Would run: ip link set up dev {Interface}", config.InterfaceName);
        _logger.LogDebug("Would run: ip link set dev {Interface} mtu {MTU}", config.InterfaceName, config.Mtu);

        return new TunnelHandle(0x1000);
    }

    private async Task ConfigurePeerKernelAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: wg set <interface> peer <pubkey> allowed-ips <cidrs> [endpoint <host:port>] [persistent-keepalive <sec>] [preshared-key <psk>]
        var args = new List<string>
        {
            "set", context.Config.InterfaceName,
            "peer", peer.PublicKey,
            "allowed-ips", string.Join(",", peer.AllowedIPs)
        };

        if (!string.IsNullOrEmpty(peer.Endpoint))
            args.AddRange(["endpoint", peer.Endpoint]);

        var keepalive = peer.GetEffectiveKeepalive(context.Config.PersistentKeepaliveIntervalSeconds);
        if (keepalive > 0)
            args.AddRange(["persistent-keepalive", keepalive.ToString()]);

        if (!string.IsNullOrEmpty(peer.PresharedKey))
            args.AddRange(["preshared-key", "/dev/stdin"]); // Would pipe PSK

        _logger.LogDebug("Would run: wg {Args}", string.Join(" ", args));

        await Task.Delay(10, cancellationToken);
    }

    private async Task RemovePeerKernelAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: wg set <interface> peer <pubkey> remove
        _logger.LogDebug("Would run: wg set {Interface} peer {PeerKey} remove", context.Config.InterfaceName, peerPublicKey[..8]);
        await Task.Delay(10, cancellationToken);
    }

    private async Task<TunnelStats> GetStatsKernelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Parse `wg show <interface> dump` output
        // Format: interface\tprivate_key\tpublic_key\tlisten_port\tfwmark
        // peer\tpublic_key\tpreshared_key\tendpoint\tallowed_ips\tlatest_handshake\ttx_bytes\trx_bytes\tpersistent_keepalive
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
        // TODO: ip route add <cidr> dev <interface>
        // For replacement: ip route replace <cidr> dev <interface>
        foreach (var route in routes)
        {
            _logger.LogDebug("Would run: ip route replace {Route} dev {Interface}", route, context.Config.InterfaceName);
        }
        await Task.Delay(10, cancellationToken);
    }

    private async Task DestroyKernelTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: ip link delete dev <interface>
        _logger.LogDebug("Would run: ip link delete dev {Interface}", context.Config.InterfaceName);
        await Task.Delay(50, cancellationToken);
    }

    // ========== Userspace Implementation (wireguard-go) ==========

    private async Task<TunnelHandle> CreateUserspaceTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // TODO: Implement wireguard-go process management
        // 1. Ensure /dev/net/tun exists and is accessible
        // 2. Start wireguard-go binary: wireguard-go uzakekran0
        // 3. Configure via wireguard-go's uAPI socket (Unix domain socket)
        //    - Socket path: /var/run/wireguard-go/uzakekran0.sock or similar
        //    - Protocol: Netlink-like messages for peer/config management
        // 4. Set IP addresses: ip address add <cidr> dev uzakekran0
        // 5. Set routes: ip route add <cidr> dev uzakekran0
        // 6. Set MTU: ip link set dev uzakekran0 mtu 1420
        //
        // wireguard-go uAPI:
        // - Similar to kernel WireGuard netlink API
        // - Messages: WG_CMD_GET_DEVICE, WG_CMD_SET_DEVICE, WG_CMD_GET_PEER, WG_CMD_SET_PEER, etc.
        //
        // Container considerations:
        // - Requires --cap-add=NET_ADMIN --device=/dev/net/tun
        // - Or run wireguard-go in host network namespace

        _logger.LogWarning("Userspace WireGuard implementation (wireguard-go) not yet implemented - using stub");

        await Task.Delay(100, cancellationToken);

        // Check for /dev/net/tun
        if (!File.Exists("/dev/net/tun"))
        {
            _logger.LogWarning("/dev/net/tun not found - wireguard-go will not work without TUN device");
        }

        return new TunnelHandle(0x2000);
    }

    private async Task ConfigurePeerUserspaceAsync(TunnelContext context, PeerConfig peer, CancellationToken cancellationToken)
    {
        // TODO: Send WG_CMD_SET_PEER message to wireguard-go uAPI socket
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("ConfigurePeerUserspaceAsync: STUB for peer {PeerKey}", peer.PublicKey[..8]);
    }

    private async Task RemovePeerUserspaceAsync(TunnelContext context, string peerPublicKey, CancellationToken cancellationToken)
    {
        // TODO: Send WG_CMD_SET_PEER with remove flag to uAPI socket
        await Task.Delay(10, cancellationToken);
        _logger.LogDebug("RemovePeerUserspaceAsync: STUB for peer {PeerKey}", peerPublicKey[..8]);
    }

    private async Task<TunnelStats> GetStatsUserspaceAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Query wireguard-go uAPI socket for stats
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
        // TODO: Same as kernel - use `ip route` commands
        foreach (var route in routes)
        {
            _logger.LogDebug("Would run: ip route replace {Route} dev {Interface}", route, context.Config.InterfaceName);
        }
        await Task.Delay(10, cancellationToken);
    }

    private async Task DestroyUserspaceTunnelAsync(TunnelContext context, CancellationToken cancellationToken)
    {
        // TODO: Kill wireguard-go process, cleanup uAPI socket
        _logger.LogDebug("Would kill wireguard-go process for interface {Interface}", context.Config.InterfaceName);
        await Task.Delay(50, cancellationToken);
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
        public string? UapiSocketPath { get; set; }
    }
}

/// <summary>
/// Helper for checking kernel WireGuard module availability.
/// </summary>
internal static class KernelModuleHelper
{
    private static bool? _cachedResult;
    private static readonly object _cacheLock = new();

    public static bool IsWireGuardLoaded()
    {
        lock (_cacheLock)
        {
            if (_cachedResult.HasValue)
                return _cachedResult.Value;

            _cachedResult = CheckWireGuardModule();
            return _cachedResult.Value;
        }
    }

    private static bool CheckWireGuardModule()
    {
        try
        {
            // Method 1: Check /proc/modules
            if (File.Exists("/proc/modules"))
            {
                var modules = File.ReadAllText("/proc/modules");
                if (modules.Contains("wireguard"))
                    return true;
            }

            // Method 2: Check if wireguard kernel module can be loaded
            // modprobe --dry-run wireguard
            var modprobe = Process.Start(new ProcessStartInfo
            {
                FileName = "modprobe",
                Arguments = "--dry-run wireguard",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            modprobe?.WaitForExit(2000);
            if (modprobe?.ExitCode == 0)
                return true;

            // Method 3: Check kernel config (if available)
            if (File.Exists("/proc/config.gz"))
            {
                // Would need to decompress and check CONFIG_WIREGUARD
            }
            else if (File.Exists("/boot/config-" + Environment.OSVersion.Version))
            {
                var config = File.ReadAllText("/boot/config-" + Environment.OSVersion.Version);
                if (config.Contains("CONFIG_WIREGUARD=y") || config.Contains("CONFIG_WIREGUARD=m"))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetWireGuardVersion()
    {
        try
        {
            // Try to get version from `wg --version` or module info
            var wg = Process.Start(new ProcessStartInfo
            {
                FileName = "wg",
                Arguments = "--version",
                RedirectStandardOutput = true,
                UseShellExecute = false
            });
            wg?.WaitForExit(2000);
            if (wg?.ExitCode == 0)
            {
                var output = wg.StandardOutput.ReadToEnd();
                return output.Trim();
            }
        }
        catch { }
        return null;
    }
}

/// <summary>
/// Helper for executing shell commands.
/// </summary>
internal static class ShellHelper
{
    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken = default,
        IDictionary<string, string>? environment = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (environment != null)
        {
            foreach (var (key, value) in environment)
            {
                psi.Environment[key] = value;
            }
        }

        using var process = Process.Start(psi);
        if (process == null)
            return (-1, "", "Failed to start process");

        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync(cancellationToken);

        return (process.ExitCode, await stdOutTask, await stdErrTask);
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunBashAsync(
        string command,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync("bash", $"-c \"{command.Replace("\"", "\\\"")}\"", cancellationToken);
    }
}