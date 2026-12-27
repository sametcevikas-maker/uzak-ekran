using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace UzakEkran.Agent.Desktop;

/// <summary>
/// Proves to the panel in the window which computer it is on (ADR-016). The agent signs it
/// with the computer's key and hands it out over a pipe that only this computer reaches.
/// </summary>
/// <param name="At">When it was signed, in Unix seconds. The server takes it for some minutes.</param>
public sealed record ComputerTicket(string Id, long At, string Signature)
{
    /// <summary>Whoever connects to this pipe is sent one ticket, on one line.</summary>
    public const string PipeName = "UzakEkran.Pencere";

    /// <summary>What the page gets (apps/panel/src/lib/desktop.ts), and what goes through the pipe.</summary>
    public string ToJson() => JsonSerializer.Serialize(new { type = "computer", id = Id, at = At, signature = Signature });

    /// <summary>Null if <paramref name="json"/> is something else.</summary>
    internal static ComputerTicket? Parse(string json)
    {
        try
        {
            using var message = JsonDocument.Parse(json);
            var m = message.RootElement;
            return m.GetProperty("type").GetString() == "computer" && m.GetProperty("id").GetString() is { Length: > 0 } id && m.GetProperty("signature").GetString() is { Length: > 0 } signature
                ? new ComputerTicket(id, m.GetProperty("at").GetInt64(), signature)
                : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Asks the agent of this computer. Null while none answers.</summary>
    internal static async Task<ComputerTicket?> AskAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.In, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            return await reader.ReadLineAsync(timeout.Token) is { } line ? Parse(line) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
    }
}
