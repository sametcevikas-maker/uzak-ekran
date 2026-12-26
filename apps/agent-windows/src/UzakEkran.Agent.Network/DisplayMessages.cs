using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Network;

/// <summary>
/// The two messages on the "input" channel with which a panel offers a computer's screens to
/// choose from (panel: lib/displays.ts). An agent or panel without them ignores the other's.
/// </summary>
public static class DisplayMessages
{
    /// <summary>
    /// Agent to panel, <see cref="DataChannelMessageType.DisplayList"/>: JSON with the screens in the order
    /// to show them, their place on the desktop in pixels, and the id of the one in the picture.
    /// </summary>
    public static byte[] List(IReadOnlyList<DisplayInfo> displays, string? shown)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            shown = shown ?? string.Empty,
            displays = displays.Select(d => new
            {
                id = d.Id,
                name = d.Name ?? string.Empty,
                x = d.Bounds.X,
                y = d.Bounds.Y,
                width = d.Bounds.Width,
                height = d.Bounds.Height,
                primary = d.IsPrimary,
                builtIn = d.IsBuiltIn,
            }),
        });
        var message = new byte[json.Length + 1];
        message[0] = (byte)DataChannelMessageType.DisplayList;
        json.CopyTo(message, 1);
        return message;
    }

    /// <summary>
    /// Panel to agent, <see cref="DataChannelMessageType.SelectDisplay"/>: the id, in UTF-8. Returns the
    /// screen it names, or null when there is none (any more).
    /// </summary>
    public static DisplayInfo? Selected(byte[] payload, IReadOnlyList<DisplayInfo> displays)
    {
        var id = Encoding.UTF8.GetString(payload);
        foreach (var display in displays)
        {
            if (string.Equals(display.Id, id, StringComparison.OrdinalIgnoreCase)) return display;
        }
        return null;
    }
}
