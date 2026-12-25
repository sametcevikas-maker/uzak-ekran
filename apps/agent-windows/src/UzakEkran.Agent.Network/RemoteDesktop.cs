using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace UzakEkran.Agent.Network;

/// <summary>
/// What the control plane needs to open this computer in the panel's private mode, which is
/// Windows Remote Desktop (docs/adr/007). Sent on every signaling connection. It is only
/// read here: the agent never turns Remote Desktop on.
/// </summary>
public sealed record RemoteDesktopInfo(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("addresses")] IReadOnlyList<string> Addresses)
{
    /// <summary>Values of <see cref="State"/>; the control plane knows the same ones.</summary>
    public const string On = "on";
    public const string Off = "off";
    public const string Unsupported = "unsupported";
    public const int DefaultPort = 3389;

    private const string ServerKey = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";

    [JsonPropertyName("type")]
    public string Type => "desktop-info";

    /// <summary>Reads this computer's settings and addresses.</summary>
    public static RemoteDesktopInfo Read()
    {
        var edition = Value(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string;
        var deny = Value(PolicyKey, "fDenyTSConnections") as int? ?? Value(ServerKey, "fDenyTSConnections") as int?;
        var port = Value(ServerKey + @"\WinStations\RDP-Tcp", "PortNumber") as int? ?? DefaultPort;
        return new RemoteDesktopInfo(StateOf(edition, deny), port, PickAddresses(LocalAddresses()));
    }

    /// <summary>Windows Home ("Core" editions) can connect to other computers but not be connected to.</summary>
    public static string StateOf(string? editionId, int? denyConnections)
    {
        if (editionId != null && editionId.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
        {
            return Unsupported;
        }
        return denyConnections == 0 ? On : Off;
    }

    /// <summary>An IPv4 address of this computer; <paramref name="Routed"/>: its network has a gateway.</summary>
    public readonly record struct LocalAddress(IPAddress Address, bool Routed);

    /// <summary>
    /// The addresses other computers may reach this one at, the best first: Tailscale's, which
    /// work from anywhere, then those of networks that lead somewhere. Networks without a
    /// gateway are virtual ones that exist only inside this computer (Hyper-V, WSL, Docker).
    /// </summary>
    public static IReadOnlyList<string> PickAddresses(IEnumerable<LocalAddress> addresses) =>
        addresses
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Where(a => a.Routed || IsTailscale(a.Address))
            .OrderBy(a => IsTailscale(a.Address) ? 0 : 1)
            .Select(a => a.Address.ToString())
            .Distinct()
            .ToList();

    /// <summary>100.64.0.0/10</summary>
    private static bool IsTailscale(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 100 && (b[1] & 0xC0) == 64;
    }

    private static List<LocalAddress> LocalAddresses()
    {
        var found = new List<LocalAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }
            var properties = nic.GetIPProperties();
            var routed = properties.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            found.AddRange(properties.UnicastAddresses.Select(u => new LocalAddress(u.Address, routed)));
        }
        return found;
    }

    private static object? Value(string key, string name)
    {
        using var opened = Registry.LocalMachine.OpenSubKey(key);
        return opened?.GetValue(name);
    }
}

/// <summary>The agent's answer to <c>desktop-release</c>.</summary>
public sealed record DesktopReleaseResult(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string? Error = null)
{
    [JsonPropertyName("type")]
    public string Type => "desktop-release-result";
}

/// <summary>
/// Gives this Windows session back from Remote Desktop to the computer's own screen, so that
/// the normal mode has a screen to capture again. The screen is then unlocked: the control
/// plane asks for this only for the panel user whose private session is open.
/// </summary>
public static class ConsoleReturn
{
    private const int WtsConnectState = 8;
    private const int WtsClientProtocolType = 16;
    private const int StateActive = 0;
    private const int ProtocolConsole = 0;
    private const int ProtocolRdp = 2;

    /// <summary>Below the control plane's own limit of 8 seconds, so that it hears the reason.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(7);

    /// <summary>
    /// Why this session cannot be given back, or null when it can. Only one that Remote Desktop
    /// is showing right now: moving a locked or disconnected session to the screen would unlock
    /// the computer for whoever sits at it.
    /// </summary>
    public static string? Refusal(int? connectState, int? protocol)
    {
        if (connectState is null || protocol is null)
        {
            return "cannot read the state of the Windows session";
        }
        return connectState == StateActive && protocol == ProtocolRdp
            ? null
            : "the agent's Windows session is not open in Remote Desktop";
    }

    /// <summary>Whether the computer's own screen shows the session.</summary>
    public static bool OnConsole(int? connectState, int? protocol) =>
        connectState == StateActive && protocol == ProtocolConsole;

    private static readonly Lazy<int> Session = new(() => Process.GetCurrentProcess().SessionId);

    private static (int? ConnectState, int? Protocol) Now() =>
        (Query(Session.Value, WtsConnectState, 4), Query(Session.Value, WtsClientProtocolType, 2));

    private static string? RefusalNow()
    {
        var (state, protocol) = Now();
        return Refusal(state, protocol);
    }

    private static bool OnConsoleNow()
    {
        var (state, protocol) = Now();
        return OnConsole(state, protocol);
    }

    /// <summary>Whether Remote Desktop shows the session this agent runs in, so its own screen is locked.</summary>
    public static bool InRemoteDesktop()
    {
        try
        {
            return RefusalNow() is null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Moves the session this agent runs in to the computer's own screen.</summary>
    public static async Task<DesktopReleaseResult> RunAsync()
    {
        try
        {
            var refusal = RefusalNow();
            if (refusal != null)
            {
                return new DesktopReleaseResult(false, refusal);
            }

            // Windows' own tool; needs the administrator rights the agent runs with.
            using var tscon = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "tscon.exe"),
                ArgumentList = { Session.Value.ToString(), "/dest:console" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            }) ?? throw new InvalidOperationException("tscon did not start");
            var error = tscon.StandardError.ReadToEndAsync();
            if (await ReturnedAsync(tscon.WaitForExitAsync(), OnConsoleNow, Limit))
            {
                return new DesktopReleaseResult(true);
            }
            if (!tscon.HasExited)
            {
                return new DesktopReleaseResult(false, $"tscon did not finish within {Limit.TotalSeconds:0} seconds");
            }
            return tscon.ExitCode == 0
                ? new DesktopReleaseResult(true)
                : new DesktopReleaseResult(false, $"tscon failed ({tscon.ExitCode}): {(await error).Trim()}");
        }
        catch (Exception ex)
        {
            return new DesktopReleaseResult(false, ex.Message);
        }
    }

    /// <summary>
    /// Waits until the session is on the computer's screen, tscon has exited or the limit has
    /// passed; true when the session is there. tscon alone does not tell: it can go on running
    /// for seconds after the screen is back.
    /// </summary>
    public static async Task<bool> ReturnedAsync(Task exited, Func<bool> onConsole, TimeSpan limit)
    {
        var waited = Stopwatch.StartNew();
        while (!onConsole())
        {
            if (exited.IsCompleted || waited.Elapsed >= limit)
            {
                return false;
            }
            await Task.WhenAny(exited, Task.Delay(100));
        }
        return true;
    }

    /// <summary>Reads a number of 2 or 4 bytes about a session; null when Windows does not tell.</summary>
    private static int? Query(int session, int infoClass, int size)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, session, infoClass, out var buffer, out var bytes))
        {
            return null;
        }
        try
        {
            return bytes < size ? null : size == 2 ? Marshal.ReadInt16(buffer) : Marshal.ReadInt32(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
