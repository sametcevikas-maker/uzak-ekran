using System;
using System.Threading.Tasks;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Converts captured BGRA pixels (byte order B, G, R, A as Desktop Duplication delivers them)
/// to planar I420 (YUV 4:2:0) using BT.601 limited range, which is what VP8 decoders in
/// browsers assume. Chroma is the average of each 2x2 block.
/// </summary>
public static class I420Converter
{
    /// <summary>Frames at least this large are converted on several threads.</summary>
    private const int ParallelThresholdPixels = 1280 * 720;

    /// <summary>
    /// Returns the size in bytes of an I420 buffer for the given dimensions.
    /// </summary>
    public static int GetI420Size(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;
        return checked(width * height + 2 * chromaWidth * chromaHeight);
    }

    /// <summary>
    /// Converts a BGRA image to I420.
    /// </summary>
    /// <param name="bgra">Source pixels, <paramref name="height"/> rows of <paramref name="strideBytes"/> bytes.</param>
    /// <param name="width">Image width in pixels.</param>
    /// <param name="height">Image height in pixels.</param>
    /// <param name="strideBytes">Bytes per source row (at least width * 4).</param>
    /// <param name="i420">Destination: Y plane, then U plane, then V plane, all tightly packed.</param>
    public static unsafe void BgraToI420(ReadOnlySpan<byte> bgra, int width, int height, int strideBytes, Span<byte> i420)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (strideBytes < width * 4) throw new ArgumentOutOfRangeException(nameof(strideBytes), "Stride is smaller than one row of BGRA pixels.");

        var requiredSource = (long)strideBytes * (height - 1) + (long)width * 4;
        if (bgra.Length < requiredSource) throw new ArgumentException("Source buffer is too small for the given dimensions.", nameof(bgra));

        var requiredDestination = GetI420Size(width, height);
        if (i420.Length < requiredDestination) throw new ArgumentException("Destination buffer is too small for I420.", nameof(i420));

        var chromaWidth = (width + 1) / 2;
        var chromaHeight = (height + 1) / 2;

        fixed (byte* src = bgra)
        fixed (byte* dst = i420)
        {
            var job = new Job
            {
                Src = src,
                Y = dst,
                U = dst + width * height,
                V = dst + width * height + chromaWidth * chromaHeight,
                Width = width,
                Height = height,
                Stride = strideBytes,
                ChromaWidth = chromaWidth,
                ChromaRowBytes = chromaWidth,
                ChromaStep = 1,
            };

            Run(job, chromaHeight);
        }
    }

    /// <summary>
    /// Converts a BGRA image to NV12 (Y plane, then interleaved U/V rows), the input format of
    /// the Media Foundation H.264 encoders. Width and height must be even.
    /// </summary>
    /// <param name="bgra">Source pixels, <paramref name="height"/> rows of <paramref name="strideBytes"/> bytes.</param>
    /// <param name="width">Image width in pixels (even).</param>
    /// <param name="height">Image height in pixels (even).</param>
    /// <param name="strideBytes">Bytes per source row (at least width * 4).</param>
    /// <param name="nv12">Destination, at least <see cref="GetI420Size"/> bytes, rows tightly packed.</param>
    public static unsafe void BgraToNv12(ReadOnlySpan<byte> bgra, int width, int height, int strideBytes, Span<byte> nv12)
    {
        if (width <= 0 || (width & 1) != 0) throw new ArgumentOutOfRangeException(nameof(width), "NV12 needs an even width.");
        if (height <= 0 || (height & 1) != 0) throw new ArgumentOutOfRangeException(nameof(height), "NV12 needs an even height.");
        if (strideBytes < width * 4) throw new ArgumentOutOfRangeException(nameof(strideBytes), "Stride is smaller than one row of BGRA pixels.");

        var requiredSource = (long)strideBytes * (height - 1) + (long)width * 4;
        if (bgra.Length < requiredSource) throw new ArgumentException("Source buffer is too small for the given dimensions.", nameof(bgra));
        if (nv12.Length < GetI420Size(width, height)) throw new ArgumentException("Destination buffer is too small for NV12.", nameof(nv12));

        fixed (byte* src = bgra)
        fixed (byte* dst = nv12)
        {
            var job = new Job
            {
                Src = src,
                Y = dst,
                U = dst + width * height,
                V = dst + width * height + 1,
                Width = width,
                Height = height,
                Stride = strideBytes,
                ChromaWidth = width / 2,
                ChromaRowBytes = width,
                ChromaStep = 2,
            };
            Run(job, height / 2);
        }
    }

    private static void Run(Job job, int chromaHeight)
    {
        if ((long)job.Width * job.Height >= ParallelThresholdPixels && Environment.ProcessorCount > 1)
        {
            var bands = Math.Min(Environment.ProcessorCount, 8);
            var rowsPerBand = (chromaHeight + bands - 1) / bands;
            Parallel.For(0, bands, band =>
            {
                var first = band * rowsPerBand;
                var last = Math.Min(chromaHeight, first + rowsPerBand);
                job.ConvertChromaRows(first, last);
            });
        }
        else
        {
            job.ConvertChromaRows(0, chromaHeight);
        }
    }

    /// <summary>Pointers into pinned buffers; only used while the buffers are fixed.</summary>
    private unsafe struct Job
    {
        public byte* Src;
        public byte* Y;
        public byte* U;
        public byte* V;
        public int Width;
        public int Height;
        public int Stride;
        public int ChromaWidth;
        /// <summary>Bytes from one chroma row to the next in the U (and V) output.</summary>
        public int ChromaRowBytes;
        /// <summary>1 for planar U and V (I420), 2 for interleaved UV (NV12).</summary>
        public int ChromaStep;

        public readonly void ConvertChromaRows(int firstChromaRow, int endChromaRow)
        {
            for (var cy = firstChromaRow; cy < endChromaRow; cy++)
            {
                var y0 = cy * 2;
                var hasSecondRow = y0 + 1 < Height;
                var row0 = Src + (long)y0 * Stride;
                var row1 = hasSecondRow ? row0 + Stride : row0;
                var yOut0 = Y + (long)y0 * Width;
                var yOut1 = yOut0 + Width;
                var uOut = U + (long)cy * ChromaRowBytes;
                var vOut = V + (long)cy * ChromaRowBytes;

                for (var cx = 0; cx < ChromaWidth; cx++)
                {
                    var x0 = cx * 2;
                    var hasSecondColumn = x0 + 1 < Width;

                    var p00 = row0 + x0 * 4;
                    var p01 = hasSecondColumn ? p00 + 4 : p00;
                    var p10 = row1 + x0 * 4;
                    var p11 = hasSecondColumn ? p10 + 4 : p10;

                    int b00 = p00[0], g00 = p00[1], r00 = p00[2];
                    int b01 = p01[0], g01 = p01[1], r01 = p01[2];
                    int b10 = p10[0], g10 = p10[1], r10 = p10[2];
                    int b11 = p11[0], g11 = p11[1], r11 = p11[2];

                    yOut0[x0] = Luma(r00, g00, b00);
                    if (hasSecondColumn) yOut0[x0 + 1] = Luma(r01, g01, b01);
                    if (hasSecondRow)
                    {
                        yOut1[x0] = Luma(r10, g10, b10);
                        if (hasSecondColumn) yOut1[x0 + 1] = Luma(r11, g11, b11);
                    }

                    var r = (r00 + r01 + r10 + r11 + 2) >> 2;
                    var g = (g00 + g01 + g10 + g11 + 2) >> 2;
                    var b = (b00 + b01 + b10 + b11 + 2) >> 2;

                    uOut[cx * ChromaStep] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                    vOut[cx * ChromaStep] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
                }
            }
        }

        private static byte Luma(int r, int g, int b) => (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
    }

    /// <summary>
    /// Splits NV12 (luma plane, then interleaved U/V) into planar I420 of the same size
    /// (even width and height). Both are tightly packed.
    /// </summary>
    public static void Nv12ToI420(ReadOnlySpan<byte> nv12, int width, int height, Span<byte> i420)
    {
        if (width < 2 || height < 2 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentException($"NV12 needs even dimensions, got {width}x{height}");
        }
        var lumaSize = width * height;
        var chromaSize = lumaSize / 4;
        if (nv12.Length < lumaSize + 2 * chromaSize) throw new ArgumentException("NV12 buffer is too small.", nameof(nv12));
        if (i420.Length < lumaSize + 2 * chromaSize) throw new ArgumentException("I420 buffer is too small.", nameof(i420));

        nv12[..lumaSize].CopyTo(i420);
        var uv = nv12.Slice(lumaSize, 2 * chromaSize);
        var u = i420.Slice(lumaSize, chromaSize);
        var v = i420.Slice(lumaSize + chromaSize, chromaSize);
        for (var i = 0; i < chromaSize; i++)
        {
            u[i] = uv[2 * i];
            v[i] = uv[2 * i + 1];
        }
    }
}
