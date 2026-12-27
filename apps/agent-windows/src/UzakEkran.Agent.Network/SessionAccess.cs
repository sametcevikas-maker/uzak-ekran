using System.Text.Json;

namespace UzakEkran.Agent.Network;

/// <summary>
/// The control plane names the panel accounts that may use this computer now
/// (<c>{"users":["id"]}</c>) when one of them lost it. The picture does not run through the
/// server, so only the agent can end a session that is already up (ADR-016).
/// </summary>
public static class SessionAccess
{
    private const string PanelPrefix = "user:";

    /// <summary>
    /// Whether the peer of a session (<c>user:account:connection</c>) is no longer among them.
    /// A message this agent cannot read ends nothing.
    /// </summary>
    public static bool IsLost(string peerId, JsonElement allowed)
    {
        if (!peerId.StartsWith(PanelPrefix, StringComparison.Ordinal)
            || allowed.ValueKind != JsonValueKind.Object
            || !allowed.TryGetProperty("users", out var users)
            || users.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        var account = peerId[PanelPrefix.Length..].Split(':')[0];
        return !users.EnumerateArray().Any(user => user.ValueKind == JsonValueKind.String && user.GetString() == account);
    }
}
