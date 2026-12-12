namespace UzakEkran.Agent.Mesh;

/// <summary>
/// Mesh VPN settings (appsettings "Agent:Mesh"). The agent runs meshd.exe (Go,
/// wireguard-go; see docs/adr/004-mesh-vpn-wireguard-go.md) and hands it the
/// node token, so the mesh node and the agent are the same control plane node.
/// </summary>
public sealed class MeshConfig
{
    /// <summary>Starts meshd with the agent. Needs meshd.exe and wintun.dll next to the agent and administrator rights (the Windows service runs as SYSTEM).</summary>
    public bool Enabled { get; set; }

    /// <summary>meshd executable; a relative path is relative to the agent's folder.</summary>
    public string MeshdPath { get; set; } = "meshd.exe";

    /// <summary>meshd's state folder (keys, node token, config). Empty: %ProgramData%\UzakEkran\mesh.</summary>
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

    /// <summary>Adds a Windows firewall rule that lets mesh traffic in on the adapter (meshd applies the mesh ACL itself).</summary>
    public bool WindowsFirewall { get; set; } = true;

    /// <summary>meshd's verbose WireGuard log.</summary>
    public bool Verbose { get; set; }

    /// <summary>The state folder with the default and environment variables applied.</summary>
    public string ResolveStateDirectory() =>
        string.IsNullOrWhiteSpace(StateDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UzakEkran", "mesh")
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(StateDirectory));

    /// <summary>The meshd executable's full path.</summary>
    public string ResolveMeshdPath()
    {
        var path = Environment.ExpandEnvironmentVariables(MeshdPath);
        return Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
    }
}
