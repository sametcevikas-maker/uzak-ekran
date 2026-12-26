using System;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Turns the picture of a rotated screen upright. Desktop Duplication hands it over as the panel is
/// wired: a 1080x1920 portrait screen arrives as 1920x1080, lying on its side.
/// </summary>
internal static class FrameRotation
{
    // Rows of one side are columns of the other; in small blocks both stay in the cache.
    private const int Block = 32;

    /// <summary>Whether the upright picture has the surface's width and height swapped.</summary>
    public static bool SwapsSides(DisplayRotation rotation) =>
        rotation is DisplayRotation.Rotate90 or DisplayRotation.Rotate270;

    /// <summary>
    /// Copies a 32-bit surface of <paramref name="width"/> x <paramref name="height"/> pixels to
    /// <paramref name="target"/>, upright and without padding. <paramref name="rotation"/> is the
    /// screen's setting in Windows: the surface is turned by it, clockwise.
    /// </summary>
    public static unsafe void CopyUpright(byte* source, int stride, int width, int height, byte[] target, DisplayRotation rotation)
    {
        if (target.Length < (long)width * height * 4)
        {
            throw new ArgumentException("The target is too small for the frame.", nameof(target));
        }

        fixed (byte* targetBytes = target)
        {
            var pixels = (uint*)targetBytes;
            if (rotation == DisplayRotation.None)
            {
                for (var y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(source + (long)y * stride, pixels + (long)y * width, width * 4L, width * 4L);
                }
                return;
            }

            // Where the surface's first pixel lands, and how far one step right and one step down
            // on the surface move in the target.
            var targetWidth = SwapsSides(rotation) ? height : width;
            var (start, right, down) = rotation switch
            {
                DisplayRotation.Rotate90 => ((long)targetWidth - 1, (long)targetWidth, -1L),
                DisplayRotation.Rotate180 => ((long)width * height - 1, -1L, -(long)targetWidth),
                DisplayRotation.Rotate270 => ((long)targetWidth * (width - 1), -(long)targetWidth, 1L),
                _ => throw new ArgumentOutOfRangeException(nameof(rotation), rotation, null),
            };

            for (var top = 0; top < height; top += Block)
            {
                var bottom = Math.Min(top + Block, height);
                for (var left = 0; left < width; left += Block)
                {
                    var end = Math.Min(left + Block, width);
                    for (var y = top; y < bottom; y++)
                    {
                        var from = (uint*)(source + (long)y * stride);
                        var to = start + y * down + left * right;
                        for (var x = left; x < end; x++, to += right)
                        {
                            pixels[to] = from[x];
                        }
                    }
                }
            }
        }
    }
}
