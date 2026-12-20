using System;
using System.Diagnostics.CodeAnalysis;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Device = SharpDX.Direct3D11.Device;
using Texture2D = SharpDX.Direct3D11.Texture2D;
using MapFlags11 = SharpDX.Direct3D11.MapFlags;
using MapMode11 = SharpDX.Direct3D11.MapMode;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Scales a BGRA screen texture to the video size and converts it to NV12 on the GPU with the
/// D3D11 video processor, then reads the NV12 frame back.
///
/// Field numbers (Celeron J4125, Intel UHD 600, 1080p screen sent at 720p): on the CPU the
/// readback of the 8 MB BGRA frame took 12-30 ms, the box-filter scaling 15-48 ms and the
/// BGRA to NV12 conversion 4-19 ms, every frame; the NV12 frame is 1.4 MB.
///
/// Colour: BT.601 limited range, the same as the CPU converter (I420Converter) and the
/// colour attributes the H.264 encoder's output type is given.
/// </summary>
internal sealed class GpuNv12Converter : IDisposable
{
    private readonly Device _device;
    private readonly DeviceContext _context;
    private VideoDevice? _videoDevice;
    private VideoContext? _videoContext;
    private VideoProcessorEnumerator? _enumerator;
    private VideoProcessor? _processor;
    private Texture2D? _input;
    private VideoProcessorInputView? _inputView;
    private Texture2D? _output;
    private VideoProcessorOutputView? _outputView;
    private Texture2D? _staging;
    private VideoProcessorStream[]? _streams;
    private bool _disposed;

    private GpuNv12Converter(Device device, int sourceWidth, int sourceHeight, int outputWidth, int outputHeight)
    {
        _device = device;
        _context = device.ImmediateContext;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        OutputWidth = outputWidth;
        OutputHeight = outputHeight;
    }

    public int SourceWidth { get; }
    public int SourceHeight { get; }
    public int OutputWidth { get; }
    public int OutputHeight { get; }

    /// <summary>Bytes of one NV12 output frame.</summary>
    public int OutputBytes => OutputWidth * OutputHeight * 3 / 2;

    /// <summary>
    /// Sets up the video processor for <paramref name="sourceWidth"/> x <paramref name="sourceHeight"/>
    /// BGRA in and <paramref name="outputWidth"/> x <paramref name="outputHeight"/> NV12 out (both
    /// even). Null, with the reason, when the GPU or its driver cannot do it.
    /// </summary>
    public static GpuNv12Converter? TryCreate(Device device, int sourceWidth, int sourceHeight,
        int outputWidth, int outputHeight, [NotNullWhen(false)] out string? error)
    {
        if (sourceWidth < 2 || sourceHeight < 2 || outputWidth < 2 || outputHeight < 2 ||
            (outputWidth & 1) != 0 || (outputHeight & 1) != 0)
        {
            error = $"unusable sizes {sourceWidth}x{sourceHeight} -> {outputWidth}x{outputHeight}";
            return null;
        }

        var converter = new GpuNv12Converter(device, sourceWidth, sourceHeight, outputWidth, outputHeight);
        try
        {
            error = converter.Setup();
        }
        catch (SharpDXException ex)
        {
            error = $"{ex.Descriptor.ApiCode} (0x{ex.ResultCode.Code:X8}): {ex.Message}";
        }
        catch (Exception ex) when (ex is InvalidCastException or NotSupportedException or InvalidOperationException)
        {
            error = ex.Message;
        }

        if (error != null)
        {
            converter.Dispose();
            return null;
        }
        return converter;
    }

    private string? Setup()
    {
        // Fails on devices created without D3D11_CREATE_DEVICE_VIDEO_SUPPORT on some drivers,
        // and on adapters with no video processing (Basic Render Driver).
        _videoDevice = _device.QueryInterfaceOrNull<VideoDevice>();
        _videoContext = _context.QueryInterfaceOrNull<VideoContext>();
        if (_videoDevice == null || _videoContext == null)
        {
            return "the Direct3D device has no video interface (ID3D11VideoDevice)";
        }

        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational(30, 1),
            InputWidth = SourceWidth,
            InputHeight = SourceHeight,
            OutputFrameRate = new Rational(30, 1),
            OutputWidth = OutputWidth,
            OutputHeight = OutputHeight,
            Usage = VideoUsage.OptimalSpeed,
        };
        _videoDevice.CreateVideoProcessorEnumerator(ref content, out _enumerator);

        _enumerator.CheckVideoProcessorFormat(Format.B8G8R8A8_UNorm, out var bgraSupport);
        if ((bgraSupport & (int)VideoProcessorFormatSupport.Input) == 0)
        {
            return "the video processor does not take BGRA input";
        }
        _enumerator.CheckVideoProcessorFormat(Format.NV12, out var nv12Support);
        if ((nv12Support & (int)VideoProcessorFormatSupport.Output) == 0)
        {
            return "the video processor cannot write NV12";
        }

        _videoDevice.CreateVideoProcessor(_enumerator, 0, out _processor);

        // The captured frame is copied into this texture: the desktop duplication surface
        // belongs to DXGI and is handed back right after the copy.
        _input = new Texture2D(_device, new Texture2DDescription
        {
            Width = SourceWidth,
            Height = SourceHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.None,
        });
        _videoDevice.CreateVideoProcessorInputView(_input, _enumerator, new VideoProcessorInputViewDescription
        {
            FourCC = 0,
            Dimension = VpivDimension.Texture2D,
            Texture2D = new Texture2DVpiv { MipSlice = 0, ArraySlice = 0 },
        }, out _inputView);

        _output = new Texture2D(_device, new Texture2DDescription
        {
            Width = OutputWidth,
            Height = OutputHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.None,
        });
        _videoDevice.CreateVideoProcessorOutputView(_output, _enumerator, new VideoProcessorOutputViewDescription
        {
            Dimension = VpovDimension.Texture2D,
            Texture2D = new Texture2DVpov { MipSlice = 0 },
        }, out _outputView);

        _staging = new Texture2D(_device, new Texture2DDescription
        {
            Width = OutputWidth,
            Height = OutputHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.Read,
            OptionFlags = ResourceOptionFlags.None,
        });

        // Full-range RGB in, BT.601 studio-range YCbCr out; no driver "enhancements".
        var inputColor = new VideoProcessorColorSpace { Usage = false, RgbRange = false };
        var outputColor = new VideoProcessorColorSpace { Usage = false, YCbCrMatrix = false, NominalRange = 1 };
        _videoContext.VideoProcessorSetStreamFrameFormat(_processor, 0, VideoFrameFormat.Progressive);
        _videoContext.VideoProcessorSetStreamColorSpace(_processor, 0, inputColor);
        _videoContext.VideoProcessorSetOutputColorSpace(_processor, outputColor);
        _videoContext.VideoProcessorSetStreamAutoProcessingMode(_processor, 0, false);
        var source = new RawRectangle(0, 0, SourceWidth, SourceHeight);
        var target = new RawRectangle(0, 0, OutputWidth, OutputHeight);
        _videoContext.VideoProcessorSetStreamSourceRect(_processor, 0, true, source);
        _videoContext.VideoProcessorSetStreamDestRect(_processor, 0, true, target);
        _videoContext.VideoProcessorSetOutputTargetRect(_processor, true, target);

        _streams = new[]
        {
            new VideoProcessorStream { Enable = true, OutputIndex = 0, InputFrameOrField = 0, PInputSurface = _inputView },
        };
        return null;
    }

    /// <summary>
    /// Converts <paramref name="source"/> (a BGRA texture of the source size on the same device)
    /// into <paramref name="nv12"/>, tightly packed: luma rows of OutputWidth bytes, then the
    /// interleaved U/V rows.
    /// </summary>
    public unsafe void Convert(Texture2D source, Span<byte> nv12)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (nv12.Length < OutputBytes)
        {
            throw new ArgumentException($"NV12 buffer needs {OutputBytes} bytes, got {nv12.Length}", nameof(nv12));
        }

        _context.CopyResource(source, _input);
        _videoContext!.VideoProcessorBlt(_processor, _outputView, 0, 1, _streams);
        _context.CopyResource(_output, _staging);

        var box = _context.MapSubresource(_staging, 0, MapMode11.Read, MapFlags11.None);
        try
        {
            var src = (byte*)box.DataPointer;
            var pitch = box.RowPitch;
            // The chroma plane of a mapped NV12 texture follows the luma plane at
            // RowPitch * Height.
            var uvPlane = src + (long)pitch * OutputHeight;
            fixed (byte* dst = nv12)
            {
                for (var y = 0; y < OutputHeight; y++)
                {
                    System.Buffer.MemoryCopy(src + (long)y * pitch, dst + (long)y * OutputWidth, OutputWidth, OutputWidth);
                }
                var dstUv = dst + (long)OutputWidth * OutputHeight;
                for (var y = 0; y < OutputHeight / 2; y++)
                {
                    System.Buffer.MemoryCopy(uvPlane + (long)y * pitch, dstUv + (long)y * OutputWidth, OutputWidth, OutputWidth);
                }
            }
        }
        finally
        {
            _context.UnmapSubresource(_staging, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _outputView?.Dispose();
        _output?.Dispose();
        _inputView?.Dispose();
        _input?.Dispose();
        _staging?.Dispose();
        _processor?.Dispose();
        _enumerator?.Dispose();
        _videoContext?.Dispose();
        _videoDevice?.Dispose();
    }
}
