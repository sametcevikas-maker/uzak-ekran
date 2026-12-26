using System.Text.Json;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Network;

/// <summary>What the panel shows about recording (panel: lib/recordings.ts).</summary>
public static class RecordingMessages
{
    /// <summary>
    /// <see cref="DataChannelMessageType.RecordingState"/>, on "input": JSON. Sent once to every
    /// panel, which is how it knows that this agent records, and at every change but not while
    /// only the time passes.
    /// </summary>
    public static byte[] State(RecordingState state)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            number = state.Number,
            on = state.On,
            running = state.Running,
            elapsedMs = state.ElapsedMs,
            end = state.End switch
            {
                null => null,
                RecordingEnd.Stopped => "stopped",
                RecordingEnd.NoViewer => "no_viewer",
                RecordingEnd.DiskFull => "disk_full",
                RecordingEnd.AgentClosed => "agent_closed",
                _ => "failed",
            },
            saved = state.Saved,
        });
        var message = new byte[json.Length + 1];
        message[0] = (byte)DataChannelMessageType.RecordingState;
        json.CopyTo(message, 1);
        return message;
    }
}
