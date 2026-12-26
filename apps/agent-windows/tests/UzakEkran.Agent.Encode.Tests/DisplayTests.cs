using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharpDX;
using SharpDX.DXGI;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>Several screens on one computer: their order, the choice of one, and turned ones.</summary>
public class DisplayTests
{
    private readonly ITestOutputHelper _output;

    public DisplayTests(ITestOutputHelper output) => _output = output;

    private static RectInt32 At(int x, int y) => new() { X = x, Y = y, Width = 1920, Height = 1080 };

    [Fact]
    public void Screens_AreListedMainFirst_ThenFromLeftToRight()
    {
        // As the graphics card numbers them; the main one is always at 0,0.
        var screens = new[] { ("right", At(1920, 0)), ("main", At(0, 0)), ("below left", At(-1920, 1080)), ("left", At(-1920, 0)) };

        var ordered = DisplaySelection.InOrder(screens, s => s.Item2);

        Assert.Equal(new[] { "main", "left", "below left", "right" }, ordered.Select(s => s.Item1));
    }

    [Theory]
    [InlineData(null, 0, 0)]              // nobody chose: the main one
    [InlineData(null, 1, 1)]              // or the one in the settings
    [InlineData(null, 7, 0)]              // which this computer may not have
    [InlineData(@"\\.\DISPLAY2", 0, 1)]
    [InlineData(@"\\.\display2", 0, 1)]
    [InlineData(@"\\.\DISPLAY1", 1, 0)]   // a choice counts more than the settings
    [InlineData(@"\\.\DISPLAY3", 0, 0)]   // unplugged: the main one
    public void TheChosenScreen_IsCaptured_OrAnotherOneWhenItIsGone(string? wanted, int configured, int expected)
    {
        Assert.Equal(expected, DisplaySelection.Choose(new[] { @"\\.\DISPLAY1", @"\\.\DISPLAY2" }, wanted, configured));
    }

    [Theory]
    // The desktop reads abc/def. Its surface is that picture before the screen's turn, which is
    // clockwise (Microsoft's DXGIDesktopDuplication sample, SetDirtyVert).
    [InlineData(DisplayRotation.None, 3, "abcdef")]
    [InlineData(DisplayRotation.Rotate90, 2, "cfbead")]
    [InlineData(DisplayRotation.Rotate180, 3, "fedcba")]
    [InlineData(DisplayRotation.Rotate270, 2, "daebfc")]
    public unsafe void ATurnedScreen_IsPutUpright(DisplayRotation rotation, int surfaceWidth, string surface)
    {
        var surfaceHeight = surface.Length / surfaceWidth;
        var stride = surfaceWidth * 4 + 12; // the graphics card pads its rows
        var source = new byte[stride * surfaceHeight];
        for (var i = 0; i < surface.Length; i++)
        {
            source.AsSpan(i / surfaceWidth * stride + i % surfaceWidth * 4, 4).Fill((byte)surface[i]);
        }

        var upright = new byte[surface.Length * 4];
        fixed (byte* pixels = source)
        {
            FrameRotation.CopyUpright(pixels, stride, surfaceWidth, surfaceHeight, upright, rotation);
        }

        Assert.Equal("abcdef", string.Concat(upright.Where((_, i) => i % 4 == 0).Select(b => (char)b)));
        Assert.Equal(string.Concat("abcdef".Select(c => new string(c, 4))), string.Concat(upright.Select(b => (char)b)));
        Assert.Equal(rotation is DisplayRotation.Rotate90 or DisplayRotation.Rotate270, FrameRotation.SwapsSides(rotation));
    }

    [Theory]
    [InlineData(DisplayRotation.Rotate90)]
    [InlineData(DisplayRotation.Rotate180)]
    [InlineData(DisplayRotation.Rotate270)]
    public unsafe void EveryPixelOfALargeTurnedScreen_LandsWhereItBelongs(DisplayRotation rotation)
    {
        const int width = 131, height = 77; // not a multiple of the block it copies at a time
        var source = new int[width * height];
        for (var i = 0; i < source.Length; i++) source[i] = i;

        var bytes = new byte[source.Length * 4];
        fixed (int* pixels = source)
        {
            FrameRotation.CopyUpright((byte*)pixels, width * 4, width, height, bytes, rotation);
        }

        var upright = MemoryMarshal.Cast<byte, int>(bytes).ToArray();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = rotation switch
                {
                    DisplayRotation.Rotate90 => x * height + (height - 1 - y),
                    DisplayRotation.Rotate180 => (height - 1 - y) * width + (width - 1 - x),
                    _ => (width - 1 - x) * height + y,
                };
                Assert.Equal(source[y * width + x], upright[index]);
            }
        }
    }

    [Fact]
    public void WindowsStructures_HaveTheSizesWindowsExpects()
    {
        // wingdi.h; Windows refuses the request, or writes past its end, with any other.
        Assert.Equal(72, Unsafe.SizeOf<WindowsDisplays.DISPLAYCONFIG_PATH_INFO>());
        Assert.Equal(84, Unsafe.SizeOf<WindowsDisplays.DISPLAYCONFIG_SOURCE_DEVICE_NAME>());
        Assert.Equal(420, Unsafe.SizeOf<WindowsDisplays.DISPLAYCONFIG_TARGET_DEVICE_NAME>());
    }

    /// <summary>The panel's list comes from user32 and the capture's from DXGI: the ids must match.</summary>
    [SkippableFact]
    public void ThisComputersScreens_HaveTheSameIdsInBothPlaces()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        var displays = new WindowsDisplays().List();
        foreach (var d in displays)
        {
            _output.WriteLine($"{d.Id} '{d.Name}' {d.Width}x{d.Height} at {d.Bounds.X},{d.Bounds.Y}, main {d.IsPrimary}, built in {d.IsBuiltIn}");
        }
        var outputs = new List<string>();
        using (var factory = new Factory1())
        {
            foreach (var adapter in factory.Adapters1)
            {
                using (adapter)
                {
                    foreach (var output in adapter.Outputs)
                    {
                        using (output)
                        {
                            if (output.Description.IsAttachedToDesktop) outputs.Add(output.Description.DeviceName);
                        }
                    }
                }
            }
        }
        _output.WriteLine($"DXGI: {string.Join(", ", outputs)}");
        Skip.If(outputs.Count == 0, "no screen here");

        Assert.Equal(outputs.Order(), displays.Select(d => d.Id).Order());
        Assert.True(displays[0].IsPrimary);
        Assert.Single(displays, d => d.IsPrimary);
    }

    [SkippableFact]
    public async Task ThisComputersScreen_IsCapturedAndCanBeChosen()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        using var capturer = new WgcCapturer(new OutputLogger(_output), Options.Create(new CaptureConfig())) { Watched = true };
        var frames = System.Threading.Channels.Channel.CreateUnbounded<CapturedFrame>();
        capturer.FrameCaptured += frame => frames.Writer.TryWrite(frame);

        async Task<CapturedFrame?> NextAsync(Func<CapturedFrame, bool> wanted)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                while (true)
                {
                    var frame = await frames.Reader.ReadAsync(timeout.Token);
                    if (wanted(frame)) return frame;
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        Assert.True(await capturer.StartAsync(CancellationToken.None));
        var first = await NextAsync(f => !f.IsPlaceholder);
        Skip.If(first == null, "Windows does not let the screen be captured here");
        var displays = capturer.AvailableDisplays;
        Assert.Equal(displays[0].Id, first!.MonitorId);
        Assert.Equal((displays[0].Width, displays[0].Height), (first.DesktopWidth, first.DesktopHeight));

        // Each one in turn, and back; one that is not there gives the main one.
        foreach (var id in displays.Select(d => d.Id).Reverse().Append(@"\\.\DISPLAY99"))
        {
            var shown = displays.Any(d => d.Id == id) ? id : displays[0].Id;
            var before = first.FrameNumber;
            capturer.SelectDisplay(id);
            var frame = await NextAsync(f => f.FrameNumber > before && f.MonitorId == shown);
            Assert.NotNull(frame);
            first = frame!;
        }
        await capturer.StopAsync();
    }

    private sealed class OutputLogger(ITestOutputHelper output) : ILogger<WgcCapturer>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try
            {
                output.WriteLine($"{logLevel}: {formatter(state, exception)} {exception?.Message}");
            }
            catch (InvalidOperationException)
            {
                // The capture loop may log after the test ended.
            }
        }
    }
}
