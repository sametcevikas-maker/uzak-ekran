using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Encode;
using Xunit;
using Xunit.Abstractions;
using Device = SharpDX.Direct3D11.Device;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// The capture's GPU path (D3D11 video processor: scale + BGRA to NV12) must give the
/// same picture as the CPU path (box downscale + I420Converter.BgraToNv12), or the colours
/// and the text on the remote screen change when the GPU path is on. Runs on a real GPU
/// (or WARP, which has a video processor on recent Windows); skipped where neither can.
/// </summary>
public class GpuNv12ConverterTests
{
    private readonly ITestOutputHelper _output;

    public GpuNv12ConverterTests(ITestOutputHelper output) => _output = output;

    [SkippableTheory]
    [InlineData(1920, 1080, 1280, 720)]
    [InlineData(1280, 720, 1280, 720)]
    public void MatchesTheCpuConversion(int srcW, int srcH, int outW, int outH)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Direct3D 11 is Windows only");
        using var device = CreateDevice(out var kind);
        Skip.If(device == null, "no Direct3D 11 device with video support here");

        using var converter = GpuNv12Converter.TryCreate(device!, srcW, srcH, outW, outH, out var error);
        Skip.If(converter == null, $"no video processor on {kind}: {error}");
        _output.WriteLine($"{kind}: {srcW}x{srcH} -> {outW}x{outH}");

        var bgra = Pattern(srcW, srcH);
        using var texture = Upload(device!, bgra, srcW, srcH);
        var gpu = new byte[converter!.OutputBytes];
        converter.Convert(texture, gpu);
        // Second call on the same objects: the capture loop reuses them every frame.
        converter.Convert(texture, gpu);

        var scaled = bgra;
        if (outW != srcW || outH != srcH)
        {
            scaled = new byte[outW * outH * 4];
            VideoScaling.DownscaleBgra(bgra, srcW, srcH, srcW * 4, scaled, outW, outH);
        }
        var cpu = new byte[outW * outH * 3 / 2];
        I420Converter.BgraToNv12(scaled, outW, outH, outW * 4, cpu);

        var ySize = outW * outH;
        var lumaError = MeanAbsDiff(gpu.AsSpan(0, ySize), cpu.AsSpan(0, ySize));
        var chromaError = MeanAbsDiff(gpu.AsSpan(ySize), cpu.AsSpan(ySize));
        var flatError = FlatAreaError(gpu, cpu, outW, outH);
        _output.WriteLine($"mean abs difference: luma {lumaError:0.00}, chroma {chromaError:0.00}, flat areas {flatError:0.00}");

        // Drivers filter differently (bilinear vs box), so edges differ a little; the flat
        // colour blocks show a wrong matrix or range (BT.709 or full range: 10+ levels).
        Assert.True(flatError < 3, $"colours differ in flat areas by {flatError:0.00} levels: wrong matrix or range");
        Assert.True(lumaError < 6, $"luma differs by {lumaError:0.00} levels on average");
        Assert.True(chromaError < 6, $"chroma differs by {chromaError:0.00} levels on average");
    }

    [Fact]
    public void Crosshair_IsDrawnInTheLumaPlaneOnly()
    {
        const int w = 64, h = 32;
        var nv12 = new byte[w * h * 3 / 2];
        WgcCapturer.DrawCrosshairNv12(nv12, w, h, 20, 10, 8);

        Assert.Equal(235, nv12[10 * w + 20]);
        Assert.Equal(235, nv12[10 * w + 16]);
        Assert.Equal(235, nv12[10 * w + 23]);
        Assert.Equal(235, nv12[13 * w + 20]);
        Assert.Equal(0, nv12[0]);
        Assert.All(nv12.AsSpan(w * h).ToArray(), b => Assert.Equal(0, b));

        // Off-screen positions draw nothing and do not throw.
        var empty = new byte[w * h * 3 / 2];
        WgcCapturer.DrawCrosshairNv12(empty, w, h, -1, 5, 8);
        WgcCapturer.DrawCrosshairNv12(empty, w, h, w - 2, h - 2, 8);
        Assert.All(empty.AsSpan(w * h).ToArray(), b => Assert.Equal(0, b));
    }

    private static Device? CreateDevice(out string kind)
    {
        foreach (var (type, name) in new[] { (DriverType.Hardware, "hardware GPU"), (DriverType.Warp, "WARP") })
        {
            try
            {
                kind = name;
                return new Device(type, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport);
            }
            catch (SharpDXException)
            {
            }
        }
        kind = "none";
        return null;
    }

    private static Texture2D Upload(Device device, byte[] bgra, int w, int h)
    {
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            return new Texture2D(device, new Texture2DDescription
            {
                Width = w,
                Height = h,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            }, new DataRectangle(handle.AddrOfPinnedObject(), w * 4));
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>
    /// A desktop-like picture: large flat blocks in eight colours (white, black, greys,
    /// primaries) with a fine one-pixel stripe band, like text, along the top.
    /// </summary>
    private static byte[] Pattern(int w, int h)
    {
        var colours = new (byte B, byte G, byte R)[]
        {
            (255, 255, 255), (0, 0, 0), (128, 128, 128), (40, 40, 40),
            (0, 0, 255), (0, 255, 0), (255, 0, 0), (200, 120, 30),
        };
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var c = colours[(x * 4 / w) + 4 * (y * 2 / h)];
                if (y < h / 16) c = ((x & 1) == 0) ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
                var i = (y * w + x) * 4;
                bgra[i] = c.B;
                bgra[i + 1] = c.G;
                bgra[i + 2] = c.R;
                bgra[i + 3] = 255;
            }
        }
        return bgra;
    }

    private static double MeanAbsDiff(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    /// <summary>Luma difference at the centre of each colour block, away from every edge.</summary>
    private static double FlatAreaError(byte[] gpu, byte[] cpu, int w, int h)
    {
        double total = 0;
        var count = 0;
        for (var by = 0; by < 2; by++)
        {
            for (var bx = 0; bx < 4; bx++)
            {
                var cx = bx * w / 4 + w / 8;
                var cy = by * h / 2 + h / 4;
                for (var dy = -4; dy <= 4; dy++)
                {
                    for (var dx = -4; dx <= 4; dx++)
                    {
                        var i = (cy + dy) * w + cx + dx;
                        total += Math.Abs(gpu[i] - cpu[i]);
                        count++;
                    }
                }
            }
        }
        return total / count;
    }
}
