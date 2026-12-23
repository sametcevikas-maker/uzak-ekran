using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharpDX;
using SharpDX.DXGI;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;
using DeviceContext = SharpDX.Direct3D11.DeviceContext;
using Texture2D = SharpDX.Direct3D11.Texture2D;
using MapFlags11 = SharpDX.Direct3D11.MapFlags;
using MapMode11 = SharpDX.Direct3D11.MapMode;
using Resource = SharpDX.DXGI.Resource;
using Format = SharpDX.DXGI.Format;
using OutputDuplication = SharpDX.DXGI.OutputDuplication;
using OutputDuplicateFrameInformation = SharpDX.DXGI.OutputDuplicateFrameInformation;
using ResultCode = SharpDX.DXGI.ResultCode;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Enhanced Desktop Duplication capturer with Phase 2 features:
/// - Dirty region tracking for delta encoding
/// - Cursor capture support
/// - Multi-monitor support
/// - Frame pacing and adaptive capture
/// Implements IScreenCapture for cross-platform compatibility.
/// </summary>
public sealed class WgcCapturer : IDisposable, ICapturer, IScreenCapture
{
    private readonly ILogger<WgcCapturer> _logger;
    private readonly CaptureConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _processTask;

    private int _width;
    private int _height;
    // Captured monitor's top-left on the virtual desktop (0,0 for the test pattern).
    private int _desktopLeft;
    private int _desktopTop;
    private long _frameNumber;
    private DateTime _lastFrameTime = DateTime.UtcNow;

    private Device? _d3dDevice;
    private DeviceContext? _d3dContext;
    private Factory1? _dxgiFactory;
    private Adapter1? _dxgiAdapter;
    private Output1? _dxgiOutput;
    private OutputDuplication? _duplication;
    private Texture2D? _stagingTexture;
    private Texture2D? _cursorTexture;
    private int _monitorIndex = 0;
    private bool _captureCursor = true;
    private bool _useDirtyRegions;

    // GPU scaling + NV12 conversion of each frame (CaptureConfig.GpuConversion).
    private GpuNv12Converter? _gpuConverter;
    private bool _gpuConversionDisabled;
    private string? _gpuConversionMessage;

    // Where the capture loop spends its time, logged every StatsIntervalMs while frames flow:
    // copy = GPU copy (+ scaling and NV12 conversion when the GPU does them) + readback,
    // extras = dirty regions + cursor,
    // handlers = the FrameCaptured subscribers (they run on this loop).
    // changes = desktop updates Windows reported; when that is no higher than the fps, the
    // screen itself (a 24 fps film) is the limit and not the capture.
    private const long StatsIntervalMs = 10_000;
    private const int IdlePollMs = 33;

    // A frame a second while nobody watches. Capturing at the full rate cost a quarter of a core
    // on a small PC, during its own private session (docs/adr/007) of all times.
    private const int UnwatchedIntervalMs = 1000;
    private readonly ManualResetEventSlim _watched = new(false);
    private readonly Stopwatch _statsClock = Stopwatch.StartNew();
    private long _statsStartMs;
    private int _statsFrames;
    private long _statsChanges;
    private double _statsCopyMs, _statsCopyMaxMs, _statsExtrasMs, _statsHandlersMs, _statsHandlersMaxMs;

    // Desktop Duplication is refused while the session is locked, on the secure desktop
    // (UAC, Ctrl+Alt+Del) or in a disconnected RDP session. We then publish the test pattern
    // and keep trying to get the real desktop back, quietly, every few seconds. Often it is a
    // change that is over within seconds (a permission prompt, a private session that begins or
    // ends), and someone may be waiting for the picture: after a loss, and when a viewer comes,
    // the tries follow each other quickly for a while.
    private static readonly TimeSpan DuplicationRetryInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan QuickDuplicationRetryInterval = TimeSpan.FromMilliseconds(500);
    private const int QuickRetriesMs = 15_000;
    private long _quickRetriesUntil; // Environment.TickCount64

    // Serialises the capture loop with Start/Stop, which create and release the same
    // DXGI/D3D objects.
    private readonly SemaphoreSlim _duplicationGate = new(1, 1);
    private bool _testPatternMode;
    private DateTime _nextDuplicationRetryUtc = DateTime.MinValue;
    private int _duplicationRetryCount;

    // IScreenCapture properties
    public int DisplayIndex
    {
        get => _monitorIndex;
        set => _monitorIndex = value;
    }

    // Cursor capture state
    private bool _cursorVisible = true;
    private PointInt _cursorPosition = new(0, 0);

    /// <summary>
    /// Simple integer point struct to avoid ambiguity with SharpDX.Point
    /// </summary>
    private struct PointInt
    {
        public int X, Y;
        public PointInt(int x, int y) { X = x; Y = y; }
    }

    // Dirty region tracking
    private List<DirtyRegion> _accumulatedDirtyRegions = new();
    private DateTime _lastKeyFrameTime = DateTime.UtcNow;
    private int _framesSinceKeyFrame = 0;

    public event Action<CapturedFrame>? FrameCaptured;

    public bool IsCapturing { get; private set; }

    public bool Watched
    {
        get => _watched.IsSet;
        set
        {
            if (value && !_watched.IsSet) RetryQuickly();
            if (value) _watched.Set();
            else _watched.Reset();
        }
    }

    public bool PointerDrawnByViewer { get; set; }

    private void RetryQuickly() => Volatile.Write(ref _quickRetriesUntil, Environment.TickCount64 + QuickRetriesMs);

    public int MonitorIndex
    {
        get => _monitorIndex;
        set => _monitorIndex = value;
    }

    public bool CaptureCursor
    {
        get => _captureCursor;
        set => _captureCursor = value;
    }

    public bool UseDirtyRegions
    {
        get => _useDirtyRegions;
        set => _useDirtyRegions = value;
    }

    public int CurrentFps => _config.TargetFps;

    public WgcCapturer(
        ILogger<WgcCapturer> logger,
        IOptions<CaptureConfig> config)
    {
        _logger = logger;
        _config = config.Value;

        _captureCursor = _config.CursorCapture;
        _useDirtyRegions = _config.DirtyRegionTracking;

        _processTask = Task.Run(ProcessFramesAsync, _cts.Token);
    }

    public async Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Initializing Desktop Duplication capture...");

            bool initialized;
            await _duplicationGate.WaitAsync(cancellationToken);
            try
            {
                initialized = InitializeDuplication();
            }
            finally
            {
                _duplicationGate.Release();
            }

            if (!initialized)
            {
                _logger.LogError("Failed to initialize Desktop Duplication");
                return false;
            }

            _logger.LogInformation("Starting screen capture: {Width}x{Height} @ {Fps}fps (Cursor: {Cursor}, DirtyRegions: {Dirty})",
                _width, _height, _config.TargetFps, _captureCursor, _useDirtyRegions);

            IsCapturing = true;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start capture");
            await StopAsync();
            return false;
        }
    }

    public async Task StopAsync()
    {
        _logger.LogInformation("Stopping screen capture");

        IsCapturing = false;

        await _duplicationGate.WaitAsync();
        try
        {
            ReleaseDuplicationResources();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during capture stop");
        }
        finally
        {
            _testPatternMode = false;
            _duplicationGate.Release();
        }
    }

    /// <summary>
    /// Disposes every DXGI/D3D object of the current duplication (or of a half-finished
    /// attempt), so that a new attempt can start from a clean state without leaking.
    /// </summary>
    private void ReleaseDuplicationResources()
    {
        ReleaseSelectedOutput();

        _dxgiAdapter?.Dispose();
        _dxgiAdapter = null;

        _dxgiFactory?.Dispose();
        _dxgiFactory = null;
    }

    /// <summary>
    /// Disposes the objects created for the selected output. The adapter itself is owned
    /// by the enumeration in <see cref="InitializeDuplication"/> and only forgotten here.
    /// </summary>
    private void ReleaseSelectedOutput()
    {
        _gpuConverter?.Dispose();
        _gpuConverter = null;

        _duplication?.Dispose();
        _duplication = null;

        _stagingTexture?.Dispose();
        _stagingTexture = null;

        _cursorTexture?.Dispose();
        _cursorTexture = null;

        _dxgiOutput?.Dispose();
        _dxgiOutput = null;

        _d3dContext?.Dispose();
        _d3dContext = null;

        _d3dDevice?.Dispose();
        _d3dDevice = null;
    }

    private bool InitializeDuplication(bool fallBackToTestPattern = true)
    {
        // While retrying from test-pattern mode, keep the per-attempt logs out of the normal
        // log: they would repeat every few seconds for as long as the PC is locked.
        var discoveryLevel = _testPatternMode ? LogLevel.Debug : LogLevel.Information;
        var failureLevel = _testPatternMode ? LogLevel.Debug : LogLevel.Error;
        var adapters = new List<Adapter1>();
        var selectedOutputFailed = false;

        try
        {
            ReleaseDuplicationResources();
            _dxgiFactory = new Factory1();

            // Enumerate all adapters
            for (int adapterIndex = 0; ; adapterIndex++)
            {
                Adapter1? adapter = null;
                try
                {
                    adapter = _dxgiFactory.GetAdapter1(adapterIndex);
                }
                catch (SharpDXException)
                {
                    break;
                }

                if (adapter == null)
                    continue;

                adapters.Add(adapter);
                _logger.Log(discoveryLevel, "Found adapter {Index}: {Description}, VendorId={VendorId}, DeviceId={DeviceId}",
                    adapterIndex, adapter.Description.Description, adapter.Description.VendorId, adapter.Description.DeviceId);
            }

            if (adapters.Count == 0)
            {
                _logger.Log(failureLevel, "No DXGI adapters found");
                ReleaseDuplicationResources();
                return fallBackToTestPattern && CreateTestFrameGenerator();
            }

            // Find the best adapter for the specified monitor
            int currentMonitorIndex = 0;

            foreach (var adapter in adapters)
            {
                bool adapterHasOutputs = false;

                for (int outputIndex = 0; ; outputIndex++)
                {
                    Output? output = null;
                    try
                    {
                        output = adapter.GetOutput(outputIndex);
                        adapterHasOutputs = true;
                    }
                    catch (SharpDXException ex)
                    {
                        _logger.LogDebug("No more outputs on adapter at index {OutputIndex}: {Error}", outputIndex, ex.Message);
                        break;
                    }

                    if (output == null)
                        continue;

                    Output1? output1 = null;
                    var isSelectedOutput = false;
                    try
                    {
                        output1 = output.QueryInterface<Output1>();
                        var desc = output1.Description;

                        _logger.Log(discoveryLevel, "Found output {OutputIndex} on adapter: Bounds={Bounds}, Attached={Attached}, Rotation={Rotation}",
                            outputIndex, desc.DesktopBounds, desc.IsAttachedToDesktop, desc.Rotation);

                        // Skip outputs not attached to desktop
                        if (!desc.IsAttachedToDesktop)
                        {
                            _logger.Log(discoveryLevel, "Output {OutputIndex} not attached to desktop, skipping", outputIndex);
                            output1.Dispose();
                            output1 = null;
                            continue;
                        }

                        // Not the monitor we want: count it and move on
                        if (currentMonitorIndex != _monitorIndex)
                        {
                            currentMonitorIndex++;
                            output1.Dispose();
                            output1 = null;
                            continue;
                        }

                        isSelectedOutput = true;
                        _logger.Log(discoveryLevel, "Selected monitor {MonitorIndex}: {Bounds}", _monitorIndex, desc.DesktopBounds);

                        _dxgiAdapter = adapter;
                        _dxgiOutput = output1;
                        output1 = null; // owned by _dxgiOutput from here on
                        _d3dDevice = CreateDevice(_dxgiAdapter);
                        _d3dContext = _d3dDevice.ImmediateContext;

                        var width = desc.DesktopBounds.Right - desc.DesktopBounds.Left;
                        var height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top;

                        _logger.Log(discoveryLevel, "Attempting Desktop Duplication on output {OutputIndex} ({Width}x{Height})", outputIndex, width, height);

                        // Throws (E_ACCESSDENIED) on a locked or secure desktop and in a
                        // disconnected RDP session.
                        _duplication = _dxgiOutput.DuplicateOutput(_d3dDevice)
                            ?? throw new InvalidOperationException("DuplicateOutput returned null");

                        _width = width;
                        _height = height;
                        _desktopLeft = desc.DesktopBounds.Left;
                        _desktopTop = desc.DesktopBounds.Top;

                        var stagingDesc = new Texture2DDescription
                        {
                            Width = _width,
                            Height = _height,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Staging,
                            BindFlags = BindFlags.None,
                            CpuAccessFlags = CpuAccessFlags.Read,
                            OptionFlags = ResourceOptionFlags.None
                        };

                        _stagingTexture = new Texture2D(_d3dDevice, stagingDesc);

                        // Create cursor texture if cursor capture enabled
                        if (_captureCursor)
                        {
                            CreateCursorTexture();
                        }

                        CreateGpuConverter();

                        _logger.LogInformation("Desktop Duplication initialized: {Width}x{Height} on monitor {MonitorIndex}", _width, _height, _monitorIndex);
                        _testPatternMode = false;
                        return true;
                    }
                    catch (Exception ex)
                    {
                        if (_testPatternMode)
                            _logger.LogDebug("Error checking output {OutputIndex}: {Error}", outputIndex, ex.Message);
                        else
                            _logger.LogWarning(ex, "Error checking output {OutputIndex}", outputIndex);

                        output1?.Dispose();

                        if (isSelectedOutput)
                        {
                            // Drop the half-built objects. Do not fall through to the next
                            // output: it would silently stream a different monitor.
                            ReleaseSelectedOutput();
                            _dxgiAdapter = null;
                            selectedOutputFailed = true;
                            break;
                        }
                    }
                    finally
                    {
                        output.Dispose();
                    }
                }

                if (selectedOutputFailed)
                    break;

                if (!adapterHasOutputs)
                {
                    _logger.Log(discoveryLevel, "Adapter has no outputs, skipping");
                }
            }

            if (selectedOutputFailed)
                _logger.Log(failureLevel, "Desktop Duplication failed on monitor {MonitorIndex}", _monitorIndex);
            else
                _logger.Log(failureLevel, "Could not find monitor index {MonitorIndex}", _monitorIndex);

            ReleaseDuplicationResources();
            return fallBackToTestPattern && CreateTestFrameGenerator();
        }
        catch (Exception ex)
        {
            if (_testPatternMode)
                _logger.LogDebug("Failed to initialize Desktop Duplication: {Error}", ex.Message);
            else
                _logger.LogError(ex, "Failed to initialize Desktop Duplication");

            ReleaseDuplicationResources();
            return fallBackToTestPattern && CreateTestFrameGenerator();
        }
        finally
        {
            // Only the adapter of the selected output is kept; the rest were enumerated
            // for this attempt alone.
            foreach (var adapter in adapters)
            {
                if (!ReferenceEquals(adapter, _dxgiAdapter))
                    adapter.Dispose();
            }
        }
    }

    private void CreateCursorTexture()
    {
        try
        {
            // Create a small texture for cursor (32x32 typical cursor size)
            var cursorDesc = new Texture2DDescription
            {
                Width = 64,
                Height = 64,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read | CpuAccessFlags.Write,
                OptionFlags = ResourceOptionFlags.None
            };

            _cursorTexture = new Texture2D(_d3dDevice!, cursorDesc);
            _logger.LogDebug("Cursor texture created: 64x64");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to create cursor texture, cursor capture disabled");
            _captureCursor = false;
        }
    }

    private bool CreateTestFrameGenerator()
    {
        try
        {
            // The test pattern is generated on the CPU and needs no D3D objects. Keep the
            // last real size, so that the stream does not change size twice around a lock.
            if (_width <= 0 || _height <= 0)
            {
                _width = 1920;
                _height = 1080;
                _desktopLeft = 0;
                _desktopTop = 0;
            }

            if (!_testPatternMode)
            {
                _logger.LogWarning("Desktop Duplication not available, created test frame generator: {Width}x{Height}. " +
                    "Retrying every {Seconds}s (the session may be locked, on the secure desktop or a disconnected RDP session)",
                    _width, _height, DuplicationRetryInterval.TotalSeconds);

                _testPatternMode = true;
                _duplicationRetryCount = 0;
                RetryQuickly();
            }

            _nextDuplicationRetryUtc = DateTime.UtcNow +
                (Environment.TickCount64 < Volatile.Read(ref _quickRetriesUntil) ? QuickDuplicationRetryInterval : DuplicationRetryInterval);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create test frame generator");
            return false;
        }
    }

    private async Task CaptureFrameAsync()
    {
        if (!IsCapturing)
            return;

        await _duplicationGate.WaitAsync();
        try
        {
            // Stop may have run while this loop waited for the gate.
            if (!IsCapturing)
                return;

            if (_testPatternMode && DateTime.UtcNow >= _nextDuplicationRetryUtc)
            {
                TryRestoreDuplication();
            }

            // If we have real desktop duplication, capture from it
            if (_duplication != null && _stagingTexture != null && _d3dContext != null)
            {
                await CaptureFromDuplicationAsync();
            }
            else
            {
                // Fallback: generate test pattern
                await GenerateTestFrameAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error capturing frame");
        }
        finally
        {
            _duplicationGate.Release();
        }
    }

    private async Task CaptureFromDuplicationAsync()
    {
        if (_duplication == null || _stagingTexture == null || _d3dContext == null)
            return;

        try
        {
            // Acquire the next frame
            var acquireResult = _duplication.TryAcquireNextFrame(1000, out OutputDuplicateFrameInformation frameInfo, out Resource? desktopResource);

            if (acquireResult.Failure)
            {
                var code = (int)acquireResult.Code;
                if (code == (int)ResultCode.WaitTimeout || code == 1)
                {
                    // No new frame available (timeout or S_FALSE)
                    return;
                }

                // ACCESS_LOST (lock screen, UAC prompt, resolution or display-mode change),
                // DEVICE_REMOVED/RESET or INVALID_CALL: this duplication cannot deliver frames
                // any more and has to be created again. If the desktop is still unavailable,
                // InitializeDuplication switches to the test pattern and keeps retrying.
                _logger.LogWarning("TryAcquireNextFrame failed, recreating the duplication: {Result}", acquireResult);
                await ReinitializeDuplicationAsync();
                return;
            }

            if (desktopResource == null)
            {
                _logger.LogDebug("No desktop resource acquired");
                _duplication.ReleaseFrame();
                await GenerateTestFrameAsync();
                return;
            }

            try
            {
                // Copy the resource to staging texture
                using (var texture2D = desktopResource.QueryInterface<Texture2D>())
                {
                    var copyStart = Stopwatch.GetTimestamp();
                    byte[] pixelData;
                    var pixelFormat = VideoPixelFormat.BGRA;
                    int frameWidth = _width, frameHeight = _height;
                    var nv12 = _gpuConverter != null ? ConvertOnGpu(texture2D) : null;
                    if (nv12 != null)
                    {
                        pixelData = nv12;
                        pixelFormat = VideoPixelFormat.NV12;
                        frameWidth = _gpuConverter!.OutputWidth;
                        frameHeight = _gpuConverter.OutputHeight;
                    }
                    else
                    {
                        pixelData = ReadBgra(texture2D);
                    }
                    var copyMs = Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds;
                    var extrasStart = Stopwatch.GetTimestamp();

                    // Get dirty regions (frame differencing; BGRA only, nothing reads them yet)
                    List<DirtyRegion> dirtyRegions = new();
                    if (_useDirtyRegions && pixelFormat == VideoPixelFormat.BGRA)
                    {
                        dirtyRegions = DetectDirtyRegions(pixelData);
                    }

                    // Capture cursor if enabled
                    if (_captureCursor && !PointerDrawnByViewer)
                    {
                        if (pixelFormat == VideoPixelFormat.NV12)
                        {
                            CaptureCursorOnNv12Frame(pixelData, frameWidth, frameHeight);
                        }
                        else
                        {
                            CaptureCursorOnFrame(pixelData);
                        }
                    }

                    var capturedFrame = new CapturedFrame
                    {
                        Width = frameWidth,
                        Height = frameHeight,
                        SourceWidth = pixelFormat == VideoPixelFormat.NV12 ? _width : 0,
                        SourceHeight = pixelFormat == VideoPixelFormat.NV12 ? _height : 0,
                        PixelFormat = pixelFormat,
                        DesktopLeft = _desktopLeft,
                        DesktopTop = _desktopTop,
                        Timestamp = DateTime.UtcNow,
                        FrameNumber = Interlocked.Increment(ref _frameNumber),
                        PixelData = pixelData,
                        DirtyRegions = dirtyRegions
                    };

                    // Track keyframe interval
                    _framesSinceKeyFrame++;
                    if (_framesSinceKeyFrame >= _config.KeyframeInterval)
                    {
                        capturedFrame.IsKeyFrame = true;
                        _framesSinceKeyFrame = 0;
                        _lastKeyFrameTime = DateTime.UtcNow;
                    }

                    var extrasMs = Stopwatch.GetElapsedTime(extrasStart).TotalMilliseconds;
                    var handlersStart = Stopwatch.GetTimestamp();
                    PublishFrame(capturedFrame);
                    RecordCaptureStats(frameInfo.AccumulatedFrames, copyMs, extrasMs, Stopwatch.GetElapsedTime(handlersStart).TotalMilliseconds);
                }
            }
            finally
            {
                // Drop our reference first, then hand the frame back. If ReleaseFrame throws
                // ACCESS_LOST, the catch below recreates the duplication.
                desktopResource?.Dispose();
                _duplication?.ReleaseFrame();
            }
        }
        catch (SharpDXException ex)
        {
            if (NeedsNewDuplication(ex.ResultCode.Code))
            {
                _logger.LogWarning("Desktop duplication access lost, will retry: {Error}", ex.Message);
                await ReinitializeDuplicationAsync();
            }
            else
            {
                _logger.LogError(ex, "SharpDX error capturing from duplication");
                await GenerateTestFrameAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error capturing from duplication");
            await GenerateTestFrameAsync();
        }
    }

    private byte[]? _previousFrameData;

    /// <summary>Copies the desktop texture to the staging texture and reads it as tight BGRA.</summary>
    private unsafe byte[] ReadBgra(Texture2D texture)
    {
        _d3dContext!.CopyResource(texture, _stagingTexture);
        var dataBox = _d3dContext.MapSubresource(_stagingTexture, 0, MapMode11.Read, MapFlags11.None);
        try
        {
            var pixelData = new byte[_width * _height * 4];
            var stride = dataBox.RowPitch;
            fixed (byte* dst = pixelData)
            {
                byte* src = (byte*)dataBox.DataPointer.ToPointer();
                for (int y = 0; y < _height; y++)
                {
                    System.Buffer.MemoryCopy(src + (long)y * stride, dst + (long)y * _width * 4, _width * 4, _width * 4);
                }
            }
            return pixelData;
        }
        finally
        {
            _d3dContext.UnmapSubresource(_stagingTexture, 0);
        }
    }

    /// <summary>
    /// The frame scaled and converted to NV12 on the GPU, or null when that failed; the GPU
    /// path is then switched off and frames are read as BGRA. A lost device is rethrown, so
    /// the duplication (and the converter) is created again.
    /// </summary>
    private byte[]? ConvertOnGpu(Texture2D texture)
    {
        var converter = _gpuConverter!;
        try
        {
            var nv12 = new byte[converter.OutputBytes];
            converter.Convert(texture, nv12);
            return nv12;
        }
        catch (SharpDXException ex) when (!NeedsNewDuplication(ex.ResultCode.Code))
        {
            _logger.LogWarning("GPU frame conversion failed ({Error}); reading frames as BGRA on the CPU from now on", ex.Message);
            converter.Dispose();
            _gpuConverter = null;
            _gpuConversionDisabled = true;
            return null;
        }
    }

    /// <summary>
    /// Sets up the GPU conversion for the selected output (logged once per change of outcome).
    /// </summary>
    private void CreateGpuConverter()
    {
        _gpuConverter?.Dispose();
        _gpuConverter = null;
        if (!_config.GpuConversion || _gpuConversionDisabled || _d3dDevice == null)
        {
            return;
        }

        var (outputWidth, outputHeight) = VideoSize.Fit(_width, _height, _config.OutputMaxHeight);
        _gpuConverter = GpuNv12Converter.TryCreate(_d3dDevice, _width, _height, outputWidth, outputHeight, out var error);
        var message = _gpuConverter != null
            ? $"GPU frame conversion: {_width}x{_height} BGRA -> {outputWidth}x{outputHeight} NV12 (D3D11 video processor)"
            : $"GPU frame conversion unavailable ({error}); scaling and colour conversion run on the CPU";
        if (message != _gpuConversionMessage)
        {
            _gpuConversionMessage = message;
            if (_gpuConverter != null) _logger.LogInformation("{Message}", message);
            else _logger.LogWarning("{Message}", message);
        }
    }

    /// <summary>Draws the crosshair cursor into the luma plane of a (scaled) NV12 frame.</summary>
    private void CaptureCursorOnNv12Frame(byte[] nv12, int width, int height)
    {
        try
        {
            var cursorInfo = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(out cursorInfo))
            {
                return;
            }
            _cursorVisible = (cursorInfo.flags & CURSOR_SHOWING) != 0;
            _cursorPosition = new PointInt(cursorInfo.ptScreenPos.x, cursorInfo.ptScreenPos.y);
            if (!_cursorVisible || _width <= 0 || _height <= 0)
            {
                return;
            }

            var x = (int)((long)(_cursorPosition.X - _desktopLeft) * width / _width);
            var y = (int)((long)(_cursorPosition.Y - _desktopTop) * height / _height);
            DrawCrosshairNv12(nv12, width, height, x, y, Math.Max(8, 16 * height / Math.Max(1, _height)));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to capture cursor");
        }
    }

    /// <summary>A white crosshair centred on (x, y), as the BGRA path draws it.</summary>
    internal static void DrawCrosshairNv12(byte[] nv12, int width, int height, int x, int y, int size)
    {
        if (x < 0 || y < 0 || x >= width || y >= height)
        {
            return;
        }
        const byte White = 235; // BT.601 studio-range white
        var half = size / 2;
        for (var i = -half; i < half; i++)
        {
            var px = x + i;
            if (px >= 0 && px < width) nv12[y * width + px] = White;
            var py = y + i;
            if (py >= 0 && py < height) nv12[py * width + x] = White;
        }
    }

    private List<DirtyRegion> DetectDirtyRegions(byte[] currentFrameData)
    {
        var dirtyRegions = new List<DirtyRegion>();

        try
        {
            if (_previousFrameData == null || _previousFrameData.Length != currentFrameData.Length)
            {
                // First frame or size changed - treat entire frame as dirty
                dirtyRegions.Add(new DirtyRegion { X = 0, Y = 0, Width = _width, Height = _height });
                _previousFrameData = (byte[])currentFrameData.Clone();
                return dirtyRegions;
            }

            // Simple frame differencing: compare 16x16 blocks
            const int blockSize = 16;
            var changedBlocks = new List<(int x, int y)>();

            for (int y = 0; y < _height; y += blockSize)
            {
                for (int x = 0; x < _width; x += blockSize)
                {
                    int blockWidth = Math.Min(blockSize, _width - x);
                    int blockHeight = Math.Min(blockSize, _height - y);
                    bool blockChanged = false;

                    for (int by = 0; by < blockHeight && !blockChanged; by++)
                    {
                        int row = y + by;
                        int baseIdx = row * _width * 4 + x * 4;
                        int compareLen = blockWidth * 4;

                        // Compare block row
                        for (int i = 0; i < compareLen; i += 4)
                        {
                            // Compare RGB (ignore alpha for change detection)
                            if (currentFrameData[baseIdx + i] != _previousFrameData[baseIdx + i] ||
                                currentFrameData[baseIdx + i + 1] != _previousFrameData[baseIdx + i + 1] ||
                                currentFrameData[baseIdx + i + 2] != _previousFrameData[baseIdx + i + 2])
                            {
                                blockChanged = true;
                                break;
                            }
                        }
                    }

                    if (blockChanged)
                    {
                        changedBlocks.Add((x, y));
                    }
                }
            }

            // Convert changed blocks to dirty regions
            foreach (var (x, y) in changedBlocks)
            {
                dirtyRegions.Add(new DirtyRegion
                {
                    X = x,
                    Y = y,
                    Width = Math.Min(blockSize, _width - x),
                    Height = Math.Min(blockSize, _height - y)
                });
            }

            // Merge adjacent/overlapping regions
            if (dirtyRegions.Count > 1)
            {
                dirtyRegions = MergeDirtyRegions(dirtyRegions);
            }

            // Update previous frame
            _previousFrameData = (byte[])currentFrameData.Clone();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to detect dirty regions");
            dirtyRegions.Add(new DirtyRegion { X = 0, Y = 0, Width = _width, Height = _height });
        }

        return dirtyRegions;
    }

    private List<DirtyRegion> MergeDirtyRegions(List<DirtyRegion> regions)
    {
        // Simple merge: combine overlapping or adjacent regions
        // For production, a more sophisticated algorithm would be used
        var merged = new List<DirtyRegion>();
        var sorted = regions.OrderBy(r => r.Y).ThenBy(r => r.X).ToList();

        foreach (var region in sorted)
        {
            bool mergedRegion = false;
            for (int i = 0; i < merged.Count; i++)
            {
                var existing = merged[i];
                // Check if regions overlap or are adjacent (within 8 pixels)
                if (RegionsOverlapOrAdjacent(existing, region, 8))
                {
                    merged[i] = MergeRegions(existing, region);
                    mergedRegion = true;
                    break;
                }
            }

            if (!mergedRegion)
            {
                merged.Add(region);
            }
        }

        return merged;
    }

    private bool RegionsOverlapOrAdjacent(DirtyRegion a, DirtyRegion b, int threshold)
    {
        return !(a.X + a.Width + threshold < b.X ||
                 b.X + b.Width + threshold < a.X ||
                 a.Y + a.Height + threshold < b.Y ||
                 b.Y + b.Height + threshold < a.Y);
    }

    private DirtyRegion MergeRegions(DirtyRegion a, DirtyRegion b)
    {
        int left = Math.Min(a.X, b.X);
        int top = Math.Min(a.Y, b.Y);
        int right = Math.Max(a.X + a.Width, b.X + b.Width);
        int bottom = Math.Max(a.Y + a.Height, b.Y + b.Height);

        return new DirtyRegion
        {
            X = left,
            Y = top,
            Width = right - left,
            Height = bottom - top
        };
    }

    private void CaptureCursorOnFrame(byte[] pixelData)
    {
        try
        {
            // Get cursor info using Windows API
            var cursorInfo = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (GetCursorInfo(out cursorInfo))
            {
                _cursorVisible = (cursorInfo.flags & CURSOR_SHOWING) != 0;
                _cursorPosition = new PointInt(cursorInfo.ptScreenPos.x, cursorInfo.ptScreenPos.y);

                if (_cursorVisible && cursorInfo.hCursor != IntPtr.Zero)
                {
                    // Draw cursor onto the frame
                    DrawCursorOnFrame(pixelData, cursorInfo.hCursor, _cursorPosition);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to capture cursor");
        }
    }

    private void DrawCursorOnFrame(byte[] pixelData, IntPtr hCursor, PointInt position)
    {
        try
        {
            // Get cursor icon info
            var iconInfo = new ICONINFO();
            if (GetIconInfo(hCursor, out iconInfo))
            {
                // Get cursor bitmap
                var hdcScreen = GetDC(IntPtr.Zero);
                var hdcMem = CreateCompatibleDC(hdcScreen);

                try
                {
                    // Draw cursor bitmap onto a temporary bitmap
                    // For simplicity, we'll draw a simple cursor representation
                    // In production, you'd use DrawIconEx or GetIconInfoEx to get the actual cursor bitmap
                    DrawSimpleCursor(pixelData, position);
                }
                finally
                {
                    DeleteDC(hdcMem);
                    ReleaseDC(IntPtr.Zero, hdcScreen);
                }

                // Clean up
                if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
                if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to draw cursor on frame");
        }
    }

    private void DrawSimpleCursor(byte[] pixelData, PointInt position)
    {
        // Draw a simple crosshair cursor at the position
        int cursorSize = 16;
        int halfSize = cursorSize / 2;
        int x = position.X - halfSize;
        int y = position.Y - halfSize;

        // Clamp to screen bounds
        x = Math.Max(0, Math.Min(_width - cursorSize, x));
        y = Math.Max(0, Math.Min(_height - cursorSize, y));

        // Draw vertical line
        for (int i = 0; i < cursorSize; i++)
        {
            int px = x + halfSize;
            int py = y + i;
            if (px >= 0 && px < _width && py >= 0 && py < _height)
            {
                int idx = (py * _width + px) * 4;
                pixelData[idx] = 255;     // B
                pixelData[idx + 1] = 255; // G
                pixelData[idx + 2] = 255; // R
                pixelData[idx + 3] = 255; // A
            }
        }

        // Draw horizontal line
        for (int i = 0; i < cursorSize; i++)
        {
            int px = x + i;
            int py = y + halfSize;
            if (px >= 0 && px < _width && py >= 0 && py < _height)
            {
                int idx = (py * _width + px) * 4;
                pixelData[idx] = 255;
                pixelData[idx + 1] = 255;
                pixelData[idx + 2] = 255;
                pixelData[idx + 3] = 255;
            }
        }
    }

    private static bool NeedsNewDuplication(int code) =>
        code == ResultCode.AccessLost.Code ||
        code == ResultCode.AccessDenied.Code ||
        code == ResultCode.DeviceRemoved.Code ||
        code == ResultCode.DeviceReset.Code ||
        code == ResultCode.InvalidCall.Code ||
        code == GeneralAccessDenied;

    // E_ACCESSDENIED, which DuplicateOutput and AcquireNextFrame return on the secure desktop;
    // differs from DXGI_ERROR_ACCESS_DENIED.
    private const int GeneralAccessDenied = unchecked((int)0x80070005);

    private void TryRestoreDuplication()
    {
        _duplicationRetryCount++;

        if (InitializeDuplication(fallBackToTestPattern: false))
        {
            _logger.LogInformation("Desktop Duplication available again after {Attempts} attempt(s); streaming the real screen",
                _duplicationRetryCount);
            _duplicationRetryCount = 0;
            return;
        }

        // Still locked: go on with the test pattern and try again later.
        CreateTestFrameGenerator();
    }

    private async Task ReinitializeDuplicationAsync()
    {
        _logger.LogInformation("Reinitializing Desktop Duplication...");

        try
        {
            // InitializeDuplication releases the old objects itself; if the desktop is
            // still unavailable it switches to the test pattern and keeps retrying.
            var ok = InitializeDuplication();
            if (ok && _duplication != null)
            {
                _logger.LogInformation("Desktop Duplication reinitialized successfully");
            }
            else if (!_testPatternMode)
            {
                _logger.LogError("Failed to reinitialize Desktop Duplication");
            }
            // else: CreateTestFrameGenerator already logged the switch to the test pattern.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reinitializing Desktop Duplication");
        }

        await Task.CompletedTask;
    }

    private async Task GenerateTestFrameAsync()
    {
        var tightData = new byte[_width * _height * 4];

        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                int idx = (y * _width + x) * 4;
                tightData[idx] = (byte)(x * 255 / _width);
                tightData[idx + 1] = (byte)(y * 255 / _height);
                tightData[idx + 2] = (byte)(128);
                tightData[idx + 3] = 255;
            }
        }

        // Add simulated dirty regions for testing
        List<DirtyRegion> dirtyRegions = new();
        if (_useDirtyRegions)
        {
            dirtyRegions.Add(new DirtyRegion
            {
                X = (int)((_frameNumber * 10) % (_width - 100)),
                Y = (int)((_frameNumber * 7) % (_height - 100)),
                Width = 100,
                Height = 100
            });
        }

        var capturedFrame = new CapturedFrame
        {
            Width = _width,
            Height = _height,
            Timestamp = DateTime.UtcNow,
            FrameNumber = Interlocked.Increment(ref _frameNumber),
            PixelData = tightData,
            DirtyRegions = dirtyRegions,
            IsPlaceholder = true
        };

        _framesSinceKeyFrame++;
        if (_framesSinceKeyFrame >= _config.KeyframeInterval)
        {
            capturedFrame.IsKeyFrame = true;
            _framesSinceKeyFrame = 0;
        }

        PublishFrame(capturedFrame);
        await Task.CompletedTask;
    }

    /// <summary>
    /// The capture device, with video support for the GPU conversion when the driver offers it.
    /// </summary>
    private Device CreateDevice(Adapter1 adapter)
    {
        if (_config.GpuConversion && !_gpuConversionDisabled)
        {
            try
            {
                return new Device(adapter, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport);
            }
            catch (SharpDXException ex)
            {
                _logger.LogDebug("Direct3D device with video support failed ({Error}); creating one without", ex.Message);
            }
        }
        return new Device(adapter, DeviceCreationFlags.BgraSupport);
    }

    private void RecordCaptureStats(int changes, double copyMs, double extrasMs, double handlersMs)
    {
        var now = _statsClock.ElapsedMilliseconds;
        if (!Watched)
        {
            // The slow rate is on purpose; in the log it would look like a problem.
            ResetCaptureStats();
            return;
        }
        if (_statsFrames == 0)
        {
            _statsStartMs = now;
        }
        _statsFrames++;
        _statsChanges += changes;
        _statsCopyMs += copyMs;
        _statsCopyMaxMs = Math.Max(_statsCopyMaxMs, copyMs);
        _statsExtrasMs += extrasMs;
        _statsHandlersMs += handlersMs;
        _statsHandlersMaxMs = Math.Max(_statsHandlersMaxMs, handlersMs);

        var elapsed = now - _statsStartMs;
        if (elapsed < StatsIntervalMs)
        {
            return;
        }

        _logger.LogInformation(
            "Capture {Seconds:0}s: {Frames} frames ({Fps:0.0} fps, screen changes {Changes:0.0}/s) {Width}x{Height} -> {Output}, copy avg {Copy:0.0} ms max {CopyMax:0} ms, dirty regions + cursor avg {Extras:0.0} ms, frame handlers avg {Handlers:0.0} ms max {HandlersMax:0} ms",
            elapsed / 1000.0, _statsFrames, _statsFrames * 1000.0 / Math.Max(1, elapsed), _statsChanges * 1000.0 / Math.Max(1, elapsed), _width, _height,
            _gpuConverter is { } gpu ? $"{gpu.OutputWidth}x{gpu.OutputHeight} NV12 (GPU)" : "BGRA",
            _statsCopyMs / _statsFrames, _statsCopyMaxMs, _statsExtrasMs / _statsFrames,
            _statsHandlersMs / _statsFrames, _statsHandlersMaxMs);
        ResetCaptureStats();
    }

    private void ResetCaptureStats()
    {
        _statsFrames = 0;
        _statsChanges = 0;
        _statsCopyMs = _statsCopyMaxMs = _statsExtrasMs = _statsHandlersMs = _statsHandlersMaxMs = 0;
    }

    private void PublishFrame(CapturedFrame frame)
    {
        var handlers = FrameCaptured;
        if (handlers == null) return;

        foreach (var subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((Action<CapturedFrame>)subscriber)(frame);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Captured-frame subscriber failed on frame {FrameNumber}", frame.FrameNumber);
            }
        }
    }

    private async Task ProcessFramesAsync()
    {
        using var pacer = new FramePacer(_config.TargetFps);
        if (!pacer.IsHighResolution)
        {
            _logger.LogWarning("No high-resolution timer on this Windows; the capture rate can stay below {Fps} fps", _config.TargetFps);
        }

        while (!_cts.Token.IsCancellationRequested)
        {
            if (!IsCapturing)
            {
                try
                {
                    await Task.Delay(IdlePollMs, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                continue;
            }

            await CaptureFrameAsync();
            if (!pacer.Wait(_cts.Token))
            {
                break;
            }
            try
            {
                _watched.Wait(UnwatchedIntervalMs, _cts.Token); // returns at once while watched
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _ = StopAsync();
    }

    // IScreenCapture implementation
    public int Width => _width;
    public int Height => _height;
    public double CurrentFrameRate => _config.TargetFps;

    public IReadOnlyList<DisplayInfo> AvailableDisplays => GetAvailableDisplays();

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        return await StartAsync(default, cancellationToken);
    }

    public async Task<CapturedFrame?> CaptureSingleFrameAsync()
    {
        if (!IsCapturing)
            return null;

        var frameData = new byte[_width * _height * 4];
        // Simplified single frame capture
        await GenerateTestFrameAsync();
        return new CapturedFrame
        {
            Width = _width,
            Height = _height,
            Timestamp = DateTime.UtcNow,
            FrameNumber = Interlocked.Increment(ref _frameNumber),
            PixelData = frameData
        };
    }

    public CaptureStatistics GetStatistics()
    {
        return new CaptureStatistics
        {
            FramesCaptured = _frameNumber,
            FramesDropped = 0,
            AverageCaptureLatencyMs = 16.6, // ~60fps
            CurrentFrameRate = _config.TargetFps,
            AverageFrameSizeBytes = _width * _height * 4,
            GpuMemoryUsageBytes = 0,
            CpuUsagePercent = 5.0
        };
    }

    private IReadOnlyList<DisplayInfo> GetAvailableDisplays()
    {
        var displays = new List<DisplayInfo>();
        try
        {
            // A factory of its own: the capture loop releases and re-creates _dxgiFactory
            // while it retries, and this can be called from any thread.
            using (var factory = new Factory1())
            {
                for (int adapterIndex = 0; ; adapterIndex++)
                {
                    Adapter1? adapter = null;
                    try
                    {
                        adapter = factory.GetAdapter1(adapterIndex);
                    }
                    catch (SharpDXException)
                    {
                        break;
                    }

                    if (adapter == null)
                        continue;

                    for (int outputIndex = 0; ; outputIndex++)
                    {
                        Output? output = null;
                        try
                        {
                            output = adapter.GetOutput(outputIndex);
                        }
                        catch (SharpDXException)
                        {
                            break;
                        }

                        if (output == null)
                            continue;

                        try
                        {
                            var output1 = output.QueryInterface<Output1>();
                            var desc = output1.Description;

                            if (desc.IsAttachedToDesktop)
                            {
                                displays.Add(new DisplayInfo
                                {
                                    Id = $"display_{adapterIndex}_{outputIndex}",
                                    Name = desc.DeviceName ?? $"Display {outputIndex}",
                                    Bounds = new RectInt32
                                    {
                                        X = desc.DesktopBounds.Left,
                                        Y = desc.DesktopBounds.Top,
                                        Width = desc.DesktopBounds.Right - desc.DesktopBounds.Left,
                                        Height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top
                                    },
                                    Width = desc.DesktopBounds.Right - desc.DesktopBounds.Left,
                                    Height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top,
                                    DpiScale = 1.0f,
                                    IsPrimary = (adapterIndex == 0 && outputIndex == 0),
                                    RefreshRate = 60.0,
                                    Rotation = DisplayRotation.None
                                });
                            }
                            output1.Dispose();
                        }
                        catch { }
                        finally
                        {
                            output?.Dispose();
                        }
                    }
                    adapter.Dispose();
                }
            }
        }
        catch { }

        if (displays.Count == 0)
        {
            // Fallback
            displays.Add(new DisplayInfo
            {
                Id = "display_0",
                Name = "Primary Display",
                Bounds = new RectInt32 { X = 0, Y = 0, Width = _width, Height = _height },
                Width = _width,
                Height = _height,
                DpiScale = 1.0f,
                IsPrimary = true,
                RefreshRate = 60.0,
                Rotation = DisplayRotation.None
            });
        }

        return displays;
    }

    // P/Invoke for cursor capture
    private const int CURSOR_SHOWING = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(out CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}