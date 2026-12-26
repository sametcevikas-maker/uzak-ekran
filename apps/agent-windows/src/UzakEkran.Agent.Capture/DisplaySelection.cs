using System;
using System.Collections.Generic;
using System.Linq;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Capture;

/// <summary>Which of a computer's screens is captured, and in which order they are listed.</summary>
internal static class DisplaySelection
{
    /// <summary>
    /// The main screen first, then from left to right (top to bottom where two start in the same
    /// column). Windows' own numbers follow the graphics card's sockets and say nothing about
    /// where a screen stands.
    /// </summary>
    public static List<T> InOrder<T>(IEnumerable<T> displays, Func<T, RectInt32> bounds) => displays
        .OrderBy(d => IsMain(bounds(d)) ? 0 : 1)
        .ThenBy(d => bounds(d).X)
        .ThenBy(d => bounds(d).Y)
        .ToList();

    /// <summary>Windows puts the main screen's top left corner at 0,0.</summary>
    public static bool IsMain(RectInt32 bounds) => bounds.X == 0 && bounds.Y == 0;

    /// <summary>
    /// The index in <paramref name="ids"/> (in the order of <see cref="InOrder"/>) to capture: the
    /// wanted screen, else the configured one, else the main one. A wanted screen can be gone, when
    /// it was unplugged or Remote Desktop has the session; another picture is better than none.
    /// </summary>
    public static int Choose(IReadOnlyList<string> ids, string? wanted, int configuredIndex)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (wanted != null && string.Equals(ids[i], wanted, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return configuredIndex >= 0 && configuredIndex < ids.Count ? configuredIndex : 0;
    }
}
