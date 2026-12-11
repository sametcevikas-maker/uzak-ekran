using System.Buffers.Binary;
using System.IO.Compression;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Converts between the Windows device-independent bitmap (CF_DIB / CF_DIBV5)
/// and PNG, without System.Drawing or WinRT, so it runs and can be tested anywhere.
/// </summary>
/// <remarks>
/// Supported DIBs: 24- and 32-bit, BI_RGB or BI_BITFIELDS, top-down or bottom-up.
/// Supported PNGs: 8-bit greyscale, greyscale+alpha, RGB and RGBA, not interlaced;
/// this covers what browsers, the Snipping Tool and this codec itself produce.
/// Anything else returns null, and the caller falls back to the original bytes.
/// </remarks>
public static class ClipboardImageCodec
{
    /// <summary>Largest image (width × height) that is converted.</summary>
    public const long MaxPixels = 64L * 1024 * 1024;

    private const int BI_RGB = 0;
    private const int BI_BITFIELDS = 3;
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Converts a packed DIB (header, optional masks, pixels) into PNG bytes.</summary>
    public static byte[]? DibToPng(byte[] dib)
    {
        var rgba = DecodeDib(dib, out var width, out var height);
        return rgba == null ? null : EncodePng(rgba, width, height);
    }

    /// <summary>
    /// Converts PNG bytes into a packed 32-bit BI_RGB DIB. Transparent pixels are
    /// blended onto white, because programs that read CF_DIB ignore alpha.
    /// </summary>
    public static byte[]? PngToDib(byte[] png)
    {
        var rgba = DecodePng(png, out var width, out var height);
        return rgba == null ? null : EncodeDib(rgba, width, height);
    }

    /// <summary>Decodes a packed DIB into top-down RGBA pixels.</summary>
    public static byte[]? DecodeDib(byte[] dib, out int width, out int height)
    {
        width = height = 0;
        if (dib.Length < 40) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize < 40 || headerSize > dib.Length) return null;

        width = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4));
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8));
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        var compression = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16));
        var colorsUsed = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(32));
        var topDown = rawHeight < 0;
        height = Math.Abs(rawHeight);

        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) return null;
        if (bitCount != 24 && bitCount != 32) return null;
        if (compression != BI_RGB && compression != BI_BITFIELDS) return null;
        if (compression == BI_BITFIELDS && bitCount != 32) return null;

        uint rMask = 0x00FF0000, gMask = 0x0000FF00, bMask = 0x000000FF, aMask = 0;
        var offset = headerSize;
        if (compression == BI_BITFIELDS)
        {
            // V4/V5 headers hold the masks; a 40-byte header is followed by them.
            if (headerSize >= 52)
            {
                rMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(40));
                gMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(44));
                bMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(48));
                if (headerSize >= 56) aMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(52));
            }
            else
            {
                if (dib.Length < offset + 12) return null;
                rMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(offset));
                gMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(offset + 4));
                bMask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(offset + 8));
                offset += 12;
            }
        }
        else if (bitCount == 32)
        {
            aMask = 0xFF000000;
        }
        if (colorsUsed > 0 && colorsUsed < 1 << 16) offset += colorsUsed * 4;

        var stride = ((width * bitCount + 31) / 32) * 4;
        if ((long)offset + (long)stride * height > dib.Length) return null;

        var rgba = new byte[(long)width * height * 4];
        var anyAlpha = false;
        for (var y = 0; y < height; y++)
        {
            var srcRow = offset + (topDown ? y : height - 1 - y) * stride;
            var dst = y * width * 4;
            for (var x = 0; x < width; x++, dst += 4)
            {
                if (bitCount == 24)
                {
                    var p = srcRow + x * 3;
                    rgba[dst] = dib[p + 2];
                    rgba[dst + 1] = dib[p + 1];
                    rgba[dst + 2] = dib[p];
                    rgba[dst + 3] = 255;
                }
                else
                {
                    var v = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(srcRow + x * 4));
                    rgba[dst] = Extract(v, rMask);
                    rgba[dst + 1] = Extract(v, gMask);
                    rgba[dst + 2] = Extract(v, bMask);
                    var a = aMask == 0 ? (byte)255 : Extract(v, aMask);
                    rgba[dst + 3] = a;
                    if (a != 0) anyAlpha = true;
                }
            }
        }

        // Most 32-bit DIBs leave the fourth byte at zero; that means opaque, not invisible.
        if (bitCount == 32 && !anyAlpha)
        {
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        }
        return rgba;
    }

    /// <summary>Encodes top-down RGBA pixels as a bottom-up 32-bit BI_RGB packed DIB.</summary>
    public static byte[] EncodeDib(byte[] rgba, int width, int height)
    {
        var stride = width * 4;
        var dib = new byte[40 + stride * height];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(16), BI_RGB);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20), stride * height);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(24), 3780); // 96 DPI
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(28), 3780);

        for (var y = 0; y < height; y++)
        {
            var dst = 40 + (height - 1 - y) * stride;
            var src = y * stride;
            for (var x = 0; x < width; x++, src += 4, dst += 4)
            {
                int a = rgba[src + 3];
                // Blend onto white.
                dib[dst] = (byte)((rgba[src + 2] * a + 255 * (255 - a) + 127) / 255);
                dib[dst + 1] = (byte)((rgba[src + 1] * a + 255 * (255 - a) + 127) / 255);
                dib[dst + 2] = (byte)((rgba[src] * a + 255 * (255 - a) + 127) / 255);
                dib[dst + 3] = 255;
            }
        }
        return dib;
    }

    /// <summary>Encodes top-down RGBA pixels as an 8-bit RGBA PNG.</summary>
    public static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write(PngSignature);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        WriteChunk(output, "IHDR", ihdr);

        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
            {
                var stride = width * 4;
                for (var y = 0; y < height; y++)
                {
                    z.WriteByte(0); // filter: none
                    z.Write(rgba, y * stride, stride);
                }
            }
            WriteChunk(output, "IDAT", raw.ToArray());
        }
        WriteChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    /// <summary>Decodes a PNG into top-down RGBA pixels, or null if unsupported.</summary>
    public static byte[]? DecodePng(byte[] png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(PngSignature)) return null;

        int bitDepth = 0, colorType = -1, interlace = 0;
        using var idat = new MemoryStream();
        var pos = 8;
        while (pos + 8 <= png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            if (length < 0 || pos + 12L + length > png.Length) return null;
            var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png.AsSpan(pos + 8, length);
            switch (type)
            {
                case "IHDR":
                    if (length < 13) return null;
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    bitDepth = data[8];
                    colorType = data[9];
                    interlace = data[12];
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
            }
            pos += 12 + length;
            if (type == "IEND") break;
        }

        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) return null;
        if (bitDepth != 8 || interlace != 0) return null;
        var channels = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0) return null;

        var stride = width * channels;
        var raw = new byte[(long)(stride + 1) * height];
        try
        {
            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            var read = 0;
            while (read < raw.Length)
            {
                var n = z.Read(raw, read, raw.Length - read);
                if (n == 0) return null;
                read += n;
            }
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var prev = new byte[stride];
        var cur = new byte[stride];
        var rgba = new byte[(long)width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            var filter = raw[rowStart];
            Array.Copy(raw, rowStart + 1, cur, 0, stride);
            if (!Unfilter(filter, cur, prev, channels)) return null;

            var dst = y * width * 4;
            for (var x = 0; x < width; x++, dst += 4)
            {
                var s = x * channels;
                switch (channels)
                {
                    case 1:
                        rgba[dst] = rgba[dst + 1] = rgba[dst + 2] = cur[s];
                        rgba[dst + 3] = 255;
                        break;
                    case 2:
                        rgba[dst] = rgba[dst + 1] = rgba[dst + 2] = cur[s];
                        rgba[dst + 3] = cur[s + 1];
                        break;
                    case 3:
                        rgba[dst] = cur[s];
                        rgba[dst + 1] = cur[s + 1];
                        rgba[dst + 2] = cur[s + 2];
                        rgba[dst + 3] = 255;
                        break;
                    default:
                        rgba[dst] = cur[s];
                        rgba[dst + 1] = cur[s + 1];
                        rgba[dst + 2] = cur[s + 2];
                        rgba[dst + 3] = cur[s + 3];
                        break;
                }
            }
            (prev, cur) = (cur, prev);
        }
        return rgba;
    }

    private static bool Unfilter(byte filter, byte[] cur, byte[] prev, int bpp)
    {
        switch (filter)
        {
            case 0:
                return true;
            case 1:
                for (var i = bpp; i < cur.Length; i++) cur[i] += cur[i - bpp];
                return true;
            case 2:
                for (var i = 0; i < cur.Length; i++) cur[i] += prev[i];
                return true;
            case 3:
                for (var i = 0; i < cur.Length; i++)
                {
                    var left = i >= bpp ? cur[i - bpp] : 0;
                    cur[i] += (byte)((left + prev[i]) / 2);
                }
                return true;
            case 4:
                for (var i = 0; i < cur.Length; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0;
                    int b = prev[i];
                    int c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c;
                    int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    cur[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                return true;
            default:
                return false;
        }
    }

    private static byte Extract(uint value, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var bits = System.Numerics.BitOperations.PopCount(mask);
        var v = (value & mask) >> shift;
        if (bits >= 8) return (byte)(v >> (bits - 8));
        var max = (1u << bits) - 1;
        return (byte)(v * 255 / max);
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, data.Length);
        output.Write(buf);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buf, crc);
        output.Write(buf);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        public static uint Update(uint crc, byte[] data)
        {
            foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
