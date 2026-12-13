using System;
using System.Threading.Tasks;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Encoding below the screen's own size. A 1080p screen costs a low-end CPU (Celeron
/// J4125) 25-35 ms a frame in VP8, with peaks of several hundred ms that show as stutter;
/// 720p needs less than half of that.
/// </summary>
public static class VideoScaling
{
    /// <summary>
    /// The video size for a captured frame: its own size, or scaled down to
    /// <paramref name="maxHeight"/> rows keeping the aspect ratio (0 = no limit). Both sides
    /// are even, as I420 needs.
    /// </summary>
    public static (int Width, int Height) Fit(int width, int height, int maxHeight)
    {
        if (width < 2 || height < 2)
        {
            return (Math.Max(0, width & ~1), Math.Max(0, height & ~1));
        }
        if (maxHeight <= 0 || height <= maxHeight)
        {
            return (width & ~1, height & ~1);
        }

        var scaledHeight = Math.Max(2, maxHeight & ~1);
        var scaledWidth = (int)Math.Round((double)width * scaledHeight / height);
        return (Math.Max(2, scaledWidth & ~1), scaledHeight);
    }

    /// <summary>
    /// Scales BGRA pixels down by averaging the source pixels that fall on each target
    /// pixel (a box filter), which keeps thin text lines visible where point sampling
    /// would drop them.
    /// </summary>
    public static unsafe void DownscaleBgra(
        ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourceStride,
        Span<byte> target, int targetWidth, int targetHeight)
    {
        if (targetWidth <= 0 || targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (targetWidth > sourceWidth || targetHeight > sourceHeight)
        {
            throw new ArgumentException("Only scaling down is supported.");
        }
        if (sourceStride < sourceWidth * 4) throw new ArgumentOutOfRangeException(nameof(sourceStride));
        if (source.Length < (long)sourceStride * (sourceHeight - 1) + sourceWidth * 4)
        {
            throw new ArgumentException("Source buffer is too small.", nameof(source));
        }
        if (target.Length < (long)targetWidth * targetHeight * 4)
        {
            throw new ArgumentException("Target buffer is too small.", nameof(target));
        }

        // Source columns of each target column: [xStart[x], xStart[x + 1]).
        var xStart = new int[targetWidth + 1];
        for (var x = 0; x <= targetWidth; x++)
        {
            xStart[x] = (int)((long)x * sourceWidth / targetWidth);
        }

        fixed (byte* src = source)
        fixed (byte* dst = target)
        {
            var srcPtr = (IntPtr)src;
            var dstPtr = (IntPtr)dst;
            void Row(int y)
            {
                var s = (byte*)srcPtr;
                var d = (byte*)dstPtr + (long)y * targetWidth * 4;
                var y0 = (int)((long)y * sourceHeight / targetHeight);
                var y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * sourceHeight / targetHeight));
                for (var x = 0; x < targetWidth; x++)
                {
                    int x0 = xStart[x], x1 = Math.Max(x0 + 1, xStart[x + 1]);
                    int b = 0, g = 0, r = 0, a = 0;
                    for (var sy = y0; sy < y1; sy++)
                    {
                        var p = s + (long)sy * sourceStride + x0 * 4;
                        for (var sx = x0; sx < x1; sx++, p += 4)
                        {
                            b += p[0];
                            g += p[1];
                            r += p[2];
                            a += p[3];
                        }
                    }
                    var count = (x1 - x0) * (y1 - y0);
                    var half = count / 2;
                    d[0] = (byte)((b + half) / count);
                    d[1] = (byte)((g + half) / count);
                    d[2] = (byte)((r + half) / count);
                    d[3] = (byte)((a + half) / count);
                    d += 4;
                }
            }

            if ((long)targetWidth * targetHeight >= 640 * 360 && Environment.ProcessorCount > 1)
            {
                Parallel.For(0, targetHeight, Row);
            }
            else
            {
                for (var y = 0; y < targetHeight; y++) Row(y);
            }
        }
    }
}
