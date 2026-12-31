namespace UzakEkran.Agent.Mesh;

/// <summary>
/// Mesh VPN settings (appsettings "Agent:Mesh"). The agent runs meshd.exe (Go,
/// wireguard-go; see docs/adr/004-mesh-vpn-wireguard-go.md) and hands it the
/// node token, so the mesh node and the agent are the same control plane node.
/// </summary>
public sealed class MeshConfig
{
    /// <summary>Starts meshd with the agent. Needs administrator rights (the Windows service runs as SYSTEM) and meshd.exe with wintun.dll, bundled into the agent or next to it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// meshd executable; a relative path is relative to the agent's folder. Empty: the
    /// copy bundled into the agent (extracted to %ProgramFiles%\UzakEkran\mesh), or, in a
    /// build without one, meshd.exe next to the agent.
    /// </summary>
    public string MeshdPath { get; set; } = "";

    /// <summary>
    /// meshd's state folder (keys, node token, config). Empty: %ProgramData%\UzakEkranMesh,
    /// directly under %ProgramData% so that no user-owned parent folder can swap it.
    /// </summary>
    public string StateDirectory { get; set; } = "";

    /// <summary>Name of the Wintun network adapter.</summary>
    public string InterfaceName { get; set; } = "UzakMesh";

    /// <summary>UDP port for WireGuard and NAT traversal (0: random).</summary>
    public int ListenPort { get; set; }

    /// <summary>meshd's local status API (loopback only).</summary>
    public string StatusAddress { get; set; } = "127.0.0.1:41112";

    /// <summary>Overrides the home DERP relay from the control plane's DERP map (empty: use the map).</summary>
    public string DerpUrl { get; set; } = "";

    /// <summary>Skips TLS verification for the DERP relay. Test setups only.</summary>
    public bool DerpInsecure { get; set; }

    /// <summary>
    /// Adds a Windows firewall rule that lets every inbound connection in on the mesh
    /// adapter (meshd applies the mesh ACL itself). Off: only ping, meshd's own UDP and the
    /// agent's (the remote screen) are let in; other services follow the firewall's rules for
    /// public networks.
    /// </summary>
    public bool WindowsFirewall { get; set; }

    /// <summary>meshd's verbose WireGuard log.</summary>
    public bool Verbose { get; set; }

    /// <summary>The state folder with the default and environment variables applied.</summary>
    public string ResolveStateDirectory() =>
        string.IsNullOrWhiteSpace(StateDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UzakEkranMesh")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(StateDirectory));

    /// <summary>The configured meshd executable's full path, or null when <see cref="MeshdPath"/> is empty.</summary>
    public string? ResolveMeshdPath()
    {
        if (string.IsNullOrWhiteSpace(MeshdPath))
        {
            return null;
        }
        var path = Environment.ExpandEnvironmentVariables(MeshdPath);
        return Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
    }
}
