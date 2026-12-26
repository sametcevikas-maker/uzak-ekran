namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// The size a screen is encoded at. The capturer (GPU conversion), the encoders and the
/// mapping of remote mouse positions must all agree on it.
/// </summary>
public static class VideoSize
{
    /// <summary>
    /// The video size for a captured frame: its own size, or scaled down to
    /// <paramref name="maxHeight"/> rows keeping the aspect ratio (0 = no limit). On a portrait
    /// screen the limit is for the columns: "720p" of a 1080x1920 screen is 720x1280, as many
    /// pixels as 1280x720, and not an unreadable 404x720. Both sides are even, as 4:2:0 video
    /// needs.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int maxHeight)
    {
        if (width < 2 || height < 2)
        {
            return (Math.Max(0, width & ~1), Math.Max(0, height & ~1));
        }
        if (maxHeight <= 0 || Math.Min(width, height) <= maxHeight)
        {
            return (width & ~1, height & ~1);
        }
        if (width < height)
        {
            var (longSide, shortSide) = Fit(height, width, maxHeight);
            return (shortSide, longSide);
        }

        var scaledHeight = Math.Max(2, maxHeight & ~1);
        var scaledWidth = (int)Math.Round((double)width * scaledHeight / height);
        return (Math.Max(2, scaledWidth & ~1), scaledHeight);
    }
}
