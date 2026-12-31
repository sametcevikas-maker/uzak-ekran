using System.Text.Json;
using System.Text.Json.Nodes;

namespace UzakEkran.Agent.Mesh;

/// <summary>Writes meshd's JSON configuration (apps/meshd/internal/config).</summary>
public static class MeshdConfigFile
{
    /// <summary>
    /// Builds the configuration: meshd gets its addresses, peers and ACL from the
    /// control plane and reads the node token from <paramref name="tokenFile"/>.
    /// meshd rejects unknown keys, so only keys it knows are written. <paramref name="agentPath"/>
    /// is the program whose UDP the Windows firewall lets in on the mesh adapter.
    /// </summary>
    public static string Build(MeshConfig config, string controlPlaneUrl, string stateDirectory, string tokenFile, string? hostname = null, string? agentPath = null)
    {
        var json = new JsonObject
        {
            ["state_dir"] = stateDirectory,
            ["control_url"] = controlPlaneUrl.TrimEnd('/'),
            ["token_file"] = tokenFile,
            ["tun"] = config.InterfaceName,
            ["windows_firewall"] = config.WindowsFirewall,
            ["status_addr"] = config.StatusAddress,
            ["listen_port"] = config.ListenPort,
        };
        if (!string.IsNullOrWhiteSpace(hostname))
        {
            json["hostname"] = hostname;
        }
        if (!string.IsNullOrWhiteSpace(agentPath))
        {
            json["windows_firewall_app"] = agentPath;
        }
        if (!string.IsNullOrWhiteSpace(config.DerpUrl))
        {
            json["derp_url"] = config.DerpUrl;
        }
        if (config.DerpInsecure)
        {
            json["derp_insecure"] = true;
        }
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
