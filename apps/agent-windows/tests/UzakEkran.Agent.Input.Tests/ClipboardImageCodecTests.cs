using System.Buffers.Binary;
using System.IO.Compression;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class ClipboardImageCodecTests
{
    private static byte[] Pattern(int w, int h, bool alpha)
    {
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            rgba[i] = (byte)(x * 37);
            rgba[i + 1] = (byte)(y * 53);
            rgba[i + 2] = (byte)(x ^ y);
            rgba[i + 3] = alpha ? (byte)(x * 255 / Math.Max(1, w - 1)) : (byte)255;
        }
        return rgba;
    }

    [Fact]
    public void Png_RoundTrip_PreservesPixels()
    {
        var rgba = Pattern(13, 7, alpha: true);
        var png = ClipboardImageCodec.EncodePng(rgba, 13, 7);
        var decoded = ClipboardImageCodec.DecodePng(png, out var w, out var h);
        Assert.Equal(13, w);
        Assert.Equal(7, h);
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void Dib_32bit_BottomUp_ToPng_KeepsOrientationAndOpaque()
    {
        var rgba = Pattern(5, 4, alpha: false);
        var dib = ClipboardImageCodec.EncodeDib(rgba, 5, 4);
        // Simulate a typical CF_DIB: alpha byte left at zero.
        for (var i = 40 + 3; i < dib.Length; i += 4) dib[i] = 0;

        var png = ClipboardImageCodec.DibToPng(dib)!;
        var back = ClipboardImageCodec.DecodePng(png, out var w, out var h);
        Assert.Equal((5, 4), (w, h));
        Assert.Equal(rgba, back);
    }

    [Fact]
    public void Dib_24bit_TopDown_IsDecoded()
    {
        int w = 3, h = 2, stride = 12; // 9 bytes per row padded to 12
        var dib = new byte[40 + stride * h];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), w);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), -h); // top-down
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 24);
        // First pixel of row 0: B=1 G=2 R=3; first pixel of row 1: B=4 G=5 R=6.
        dib[40] = 1; dib[41] = 2; dib[42] = 3;
        dib[40 + stride] = 4; dib[41 + stride] = 5; dib[42 + stride] = 6;

        var rgba = ClipboardImageCodec.DecodeDib(dib, out var dw, out var dh)!;
        Assert.Equal((3, 2), (dw, dh));
        Assert.Equal(new byte[] { 3, 2, 1, 255 }, rgba[..4]);
        Assert.Equal(new byte[] { 6, 5, 4, 255 }, rgba[(w * 4)..(w * 4 + 4)]);
    }

    [Fact]
    public void Dib_Bitfields_WithV5AlphaMask()
    {
        int w = 2, h = 1;
        var dib = new byte[124 + 8];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 124);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), w);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), h);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(16), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(40), 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(44), 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(48), 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(52), 0xFF000000);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(124), 0x80112233);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(128), 0x00445566);

        var rgba = ClipboardImageCodec.DecodeDib(dib, out _, out _)!;
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x80, 0x44, 0x55, 0x66, 0x00 }, rgba);
    }

    [Fact]
    public void PngToDib_BlendsTransparencyOntoWhite()
    {
        var rgba = new byte[] { 0, 0, 0, 0, 255, 0, 0, 255 };
        var dib = ClipboardImageCodec.PngToDib(ClipboardImageCodec.EncodePng(rgba, 2, 1))!;
        Assert.Equal(new byte[] { 255, 255, 255, 255, 0, 0, 255, 255 }, dib[40..]);
    }

    [Fact]
    public void DecodePng_HandlesAllFilterTypes_RgbInput()
    {
        // Build an RGB PNG whose rows use filters 0..4, and compare to the expected pixels.
        int w = 4, h = 5, bpp = 3;
        var pixels = new byte[w * h * bpp];
        new Random(3).NextBytes(pixels);
        var raw = new MemoryStream();
        var prev = new byte[w * bpp];
        for (var y = 0; y < h; y++)
        {
            var row = pixels.AsSpan(y * w * bpp, w * bpp).ToArray();
            var filter = (byte)y;
            raw.WriteByte(filter);
            for (var i = 0; i < row.Length; i++)
            {
                int a = i >= bpp ? row[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                int pred = filter switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    _ => Paeth(a, b, c)
                };
                raw.WriteByte((byte)(row[i] - pred));
            }
            prev = row;
        }
        var png = BuildPng(w, h, colorType: 2, raw.ToArray());

        var rgba = ClipboardImageCodec.DecodePng(png, out _, out _)!;
        for (var p = 0; p < w * h; p++)
        {
            Assert.Equal(pixels[p * 3], rgba[p * 4]);
            Assert.Equal(pixels[p * 3 + 1], rgba[p * 4 + 1]);
            Assert.Equal(pixels[p * 3 + 2], rgba[p * 4 + 2]);
            Assert.Equal(255, rgba[p * 4 + 3]);
        }
    }

    [Fact]
    public void UnsupportedInputs_ReturnNull()
    {
        Assert.Null(ClipboardImageCodec.DibToPng(new byte[10]));
        Assert.Null(ClipboardImageCodec.PngToDib(new byte[] { 1, 2, 3 }));
        var interlaced = BuildPng(1, 1, 6, new byte[] { 0, 1, 2, 3, 4 }, interlace: 1);
        Assert.Null(ClipboardImageCodec.DecodePng(interlaced, out _, out _));
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static byte[] BuildPng(int w, int h, byte colorType, byte[] filteredRows, byte interlace = 0)
    {
        // Reuse the codec's own encoder for the container by swapping in our IDAT.
        var reference = ClipboardImageCodec.EncodePng(new byte[w * h * 4], w, h);
        var ms = new MemoryStream();
        ms.Write(reference, 0, 8);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = colorType; ihdr[12] = interlace;
        Chunk(ms, "IHDR", ihdr);
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(filteredRows);
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        s.Write(System.Text.Encoding.ASCII.GetBytes(type));
        s.Write(data);
        s.Write(new byte[4]); // CRC is not verified by the decoder
    }
}
