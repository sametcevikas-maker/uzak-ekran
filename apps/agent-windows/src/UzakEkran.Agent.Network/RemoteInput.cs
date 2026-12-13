using System;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Converts the panel's input messages to what the agent injects.
/// </summary>
public static class RemoteInput
{
    /// <summary>
    /// The panel sends the mouse position in pixels of the video it shows, which is the
    /// captured monitor at its own size. Clamps to the frame and moves the point to the
    /// monitor's place on the virtual desktop.
    /// </summary>
    public static (int X, int Y) FrameToDesktop(int x, int y, int desktopLeft, int desktopTop, int frameWidth, int frameHeight)
    {
        if (frameWidth > 0)
        {
            x = Math.Clamp(x, 0, frameWidth - 1);
        }
        if (frameHeight > 0)
        {
            y = Math.Clamp(y, 0, frameHeight - 1);
        }
        return (desktopLeft + x, desktopTop + y);
    }

    /// <summary>
    /// A position in the video the panel shows to the captured frame's pixels, when the
    /// video is the frame scaled down. Each video pixel maps to the centre of the frame
    /// pixels it covers.
    /// </summary>
    public static (int X, int Y) VideoToFrame(int x, int y, int videoWidth, int videoHeight, int frameWidth, int frameHeight)
    {
        if (videoWidth > 0 && frameWidth > 0 && videoWidth != frameWidth)
        {
            x = (int)Math.Floor((x + 0.5) * frameWidth / videoWidth);
        }
        if (videoHeight > 0 && frameHeight > 0 && videoHeight != frameHeight)
        {
            y = (int)Math.Floor((y + 0.5) * frameHeight / videoHeight);
        }
        return (x, y);
    }

    /// <summary>
    /// Browser wheel deltaY (pixels, about 100 per notch, positive scrolls down) to a
    /// Windows wheel delta (120 per notch, positive scrolls up). A small trackpad delta
    /// still scrolls a little; one message is capped at ten notches.
    /// </summary>
    public static int BrowserWheelToWindows(int deltaY)
    {
        if (deltaY == 0)
        {
            return 0;
        }
        var delta = -(int)Math.Round(deltaY * 120.0 / 100.0);
        if (delta == 0)
        {
            delta = deltaY > 0 ? -1 : 1;
        }
        return Math.Clamp(delta, -1200, 1200);
    }
}
