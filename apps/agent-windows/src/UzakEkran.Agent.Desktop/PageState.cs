using System.Text.Json;

namespace UzakEkran.Agent.Desktop;

/// <summary>Somebody calls. <paramref name="Id"/> stays the same for as long as it rings.</summary>
/// <param name="Listen">The page can only listen: it is not encrypted, so it gets no microphone.</param>
internal sealed record IncomingCall(string Id, string Name, string Detail, bool Listen);

/// <summary>What the page says about itself (apps/panel/src/lib/desktop.ts).</summary>
/// <param name="Busy">A meeting or a remote computer is open: do not reload, do not hide.</param>
internal sealed record PageState(bool SignedIn, int Unread, bool Busy, bool Dark, IncomingCall? Call)
{
    public static readonly PageState None = new(false, 0, false, true, null);

    /// <summary>Null if <paramref name="json"/> is something else.</summary>
    public static PageState? Parse(string json)
    {
        try
        {
            using var message = JsonDocument.Parse(json);
            var m = message.RootElement;
            if (m.GetProperty("type").GetString() != "state") return null;
            IncomingCall? call = null;
            if (m.TryGetProperty("call", out var c) && c.ValueKind == JsonValueKind.Object)
                call = new IncomingCall(Text(c, "id"), Text(c, "name"), Text(c, "detail"), c.GetProperty("listen").GetBoolean());
            return new PageState(m.GetProperty("signedIn").GetBoolean(), Math.Max(0, m.GetProperty("unread").GetInt32()), m.GetProperty("busy").GetBoolean(), m.GetProperty("dark").GetBoolean(), call);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string Text(JsonElement of, string name)
    {
        var text = of.GetProperty(name).GetString() ?? "";
        return text.Length > 200 ? text[..200] : text;
    }

    public static string Answer(string call, bool video) => JsonSerializer.Serialize(new { type = "answer", call, video });

    public static string Refuse(string call) => JsonSerializer.Serialize(new { type = "refuse", call });
}
