using System;
using System.Collections.Generic;
using System.Linq;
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
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using CoreRectInt32 = UzakEkran.Agent.Core.Abstractions.RectInt32;
using CoreDisplayRotation = UzakEkran.Agent.Core.Abstractions.DisplayRotation;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Multi-monitor capturer that can capture from multiple displays simultaneously.
/// </summary>
public sealed class MultiMonitorCapturer : IDisposable, IMultiMonitorCapture
{
    private readonly ILogger<MultiMonitorCapturer> _logger;
    private readonly CaptureConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, MonitorCaptureSession> _sessions = new();
    private readonly object _lock = new();

    private Device? _d3dDevice;
    private DeviceContext? _d3dContext;
    private Factory1? _dxgiFactory;

    public event Action<CapturedFrame>? FrameCaptured;
    public event Action<MonitorLayout>? LayoutChanged;

    public bool IsCapturing { get; private set; }
    public MonitorLayout CurrentLayout { get; private set; } = new();

    public MultiMonitorCapturer(
        ILogger<MultiMonitorCapturer> logger,
        IOptions<CaptureConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    /// <summary>
    /// Initializes the multi-monitor capturer.
    /// </summary>
    public async Task<bool> InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Initializing multi-monitor capture...");

            _dxgiFactory = new Factory1();
            var adapters = new List<Adapter1>();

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
            }

            if (adapters.Count == 0)
            {
                _logger.LogError("No DXGI adapters found");
                return false;
            }

            // Use first adapter for device creation
            _d3dDevice = new Device(adapters[0], DeviceCreationFlags.BgraSupport);
            _d3dContext = _d3dDevice.ImmediateContext;

            // Discover monitors
            await RefreshLayoutAsync();

            _logger.LogInformation("Multi-monitor capture initialized with {Count} monitors", CurrentLayout.Monitors.Count);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize multi-monitor capture");
            return false;
        }
    }

    /// <summary>
    /// Starts capturing from specified monitors.
    /// </summary>
    public async Task<bool> StartAsync(IEnumerable<string>? monitorIds = null, CancellationToken cancellationToken = default)
    {
        var targetMonitors = monitorIds?.ToList() ?? CurrentLayout.Monitors.Select(m => m.Id).ToList();

        foreach (var monitorId in targetMonitors)
        {
            var monitor = CurrentLayout.Monitors.FirstOrDefault(m => m.Id == monitorId);
            if (monitor == null)
            {
                _logger.LogWarning("Monitor {MonitorId} not found", monitorId);
                continue;
            }

            if (!await StartMonitorCaptureAsync(monitor))
            {
                _logger.LogError("Failed to start capture for monitor {MonitorId}", monitorId);
                return false;
            }
        }

        IsCapturing = true;
        _logger.LogInformation("Started multi-monitor capture for {Count} monitors", targetMonitors.Count);
        return true;
    }

    /// <summary>
    /// Stops all monitor captures.
    /// </summary>
    public async Task StopAsync()
    {
        _logger.LogInformation("Stopping multi-monitor capture");

        foreach (var session in _sessions.Values)
        {
            await session.StopAsync();
        }

        _sessions.Clear();
        IsCapturing = false;
    }

    /// <summary>
    /// Refreshes the monitor layout.
    /// </summary>
    public async Task RefreshLayoutAsync()
    {
        var newLayout = new MonitorLayout();
        int monitorIndex = 0;
        int virtualLeft = int.MaxValue;
        int virtualTop = int.MaxValue;
        int virtualRight = int.MinValue;
        int virtualBottom = int.MinValue;

        if (_dxgiFactory == null)
            return;

        // For simplicity, we'll use the first adapter
        // In a real implementation, we'd iterate all adapters
        try
        {
            var adapter = _dxgiFactory.GetAdapter1(0);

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

                    if (!desc.IsAttachedToDesktop)
                    {
                        output1.Dispose();
                        output.Dispose();
                        continue;
                    }

                    var monitor = new MonitorInfo
                    {
                        Id = $"monitor_{monitorIndex}",
                        Name = desc.DeviceName ?? $"Display {outputIndex}",
                        Bounds = new CoreRectInt32
                        {
                            X = desc.DesktopBounds.Left,
                            Y = desc.DesktopBounds.Top,
                            Width = desc.DesktopBounds.Right - desc.DesktopBounds.Left,
                            Height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top
                        },
                        Width = desc.DesktopBounds.Right - desc.DesktopBounds.Left,
                        Height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top,
                        DpiScale = 1.0f,
                        IsPrimary = (outputIndex == 0),
                        RefreshRate = 60.0,
                        Rotation = CoreDisplayRotation.None,
                        DeviceName = desc.DeviceName
                    };

                    newLayout.Monitors.Add(monitor);

                    virtualLeft = Math.Min(virtualLeft, monitor.Bounds.X);
                    virtualTop = Math.Min(virtualTop, monitor.Bounds.Y);
                    virtualRight = Math.Max(virtualRight, monitor.Bounds.Right);
                    virtualBottom = Math.Max(virtualBottom, monitor.Bounds.Bottom);

                    if (monitor.IsPrimary)
                        newLayout.PrimaryMonitorId = monitor.Id;

                    monitorIndex++;
                    output1.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error enumerating output {OutputIndex}", outputIndex);
                }
                finally
                {
                    output?.Dispose();
                }
            }

            adapter.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing monitor layout");
        }

        // Calculate virtual bounds
        if (newLayout.Monitors.Count > 0)
        {
            newLayout.VirtualBounds = new CoreRectInt32
            {
                X = virtualLeft == int.MaxValue ? 0 : virtualLeft,
                Y = virtualTop == int.MaxValue ? 0 : virtualTop,
                Width = virtualRight == int.MinValue ? 0 : virtualRight - virtualLeft,
                Height = virtualBottom == int.MinValue ? 0 : virtualBottom - virtualTop
            };
        }

        // Check if layout changed
        var layoutChanged = newLayout.Version != CurrentLayout.Version ||
            newLayout.Monitors.Count != CurrentLayout.Monitors.Count ||
            newLayout.Monitors.Any(m => !CurrentLayout.Monitors.Any(cm => cm.Id == m.Id && cm.Bounds.Equals(m.Bounds)));

        if (layoutChanged)
        {
            CurrentLayout = newLayout;
            LayoutChanged?.Invoke(CurrentLayout);
            _logger.LogInformation("Monitor layout changed: {Count} monitors, virtual bounds {Bounds}",
                CurrentLayout.Monitors.Count, CurrentLayout.VirtualBounds);
        }
    }

    private async Task<bool> StartMonitorCaptureAsync(MonitorInfo monitor)
    {
        try
        {
            // Find the output for this monitor
            var session = new MonitorCaptureSession(_logger, monitor, _d3dDevice!, _d3dContext!);
            var initialized = await session.InitializeAsync();

            if (!initialized)
            {
                _logger.LogError("Failed to initialize capture session for monitor {MonitorId}", monitor.Id);
                return false;
            }

            session.FrameCaptured += (frame) =>
            {
                frame.MonitorId = monitor.Id;
                FrameCaptured?.Invoke(frame);
            };

            await session.StartAsync();

            lock (_lock)
            {
                _sessions[monitor.Id] = session;
            }

            monitor.IsStreaming = true;
            _logger.LogInformation("Started capture for monitor {MonitorId} ({Width}x{Height})", monitor.Id, monitor.Width, monitor.Height);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting capture for monitor {MonitorId}", monitor.Id);
            return false;
        }
    }

    public MonitorInfo? GetMonitor(string monitorId)
    {
        return CurrentLayout.Monitors.FirstOrDefault(m => m.Id == monitorId);
    }

    public void SetMonitorQuality(string monitorId, string quality)
    {
        var monitor = CurrentLayout.Monitors.FirstOrDefault(m => m.Id == monitorId);
        if (monitor != null)
        {
            monitor.Quality = quality;
            _logger.LogInformation("Set quality for monitor {MonitorId} to {Quality}", monitorId, quality);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();

        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }
        _sessions.Clear();

        _d3dContext?.Dispose();
        _d3dDevice?.Dispose();
        _dxgiFactory?.Dispose();
    }
}

/// <summary>
/// Individual monitor capture session.
/// </summary>
internal sealed class MonitorCaptureSession : IDisposable
{
    private readonly ILogger _logger;
    private readonly MonitorInfo _monitor;
    private readonly Device _d3dDevice;
    private readonly DeviceContext _d3dContext;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();

    private OutputDuplication? _duplication;
    private Texture2D? _stagingTexture;
    private long _frameNumber;
    private DateTime _lastFrameTime = DateTime.UtcNow;

    public event Action<CapturedFrame>? FrameCaptured;

    public MonitorCaptureSession(ILogger logger, MonitorInfo monitor, Device d3dDevice, DeviceContext d3dContext)
    {
        _logger = logger;
        _monitor = monitor;
        _d3dDevice = d3dDevice;
        _d3dContext = d3dContext;
    }

    public async Task<bool> InitializeAsync()
    {
        try
        {
            // Find output for this monitor
            // In a real implementation, we'd match by device name or bounds
            // For now, use a simplified approach
            var factory = new Factory1();
            var adapter = factory.GetAdapter1(0);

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

                    if (desc.IsAttachedToDesktop &&
                        desc.DesktopBounds.Left == _monitor.Bounds.X &&
                        desc.DesktopBounds.Top == _monitor.Bounds.Top &&
                        desc.DesktopBounds.Right == _monitor.Bounds.Right &&
                        desc.DesktopBounds.Bottom == _monitor.Bounds.Bottom)
                    {
                        _duplication = output1.DuplicateOutput(_d3dDevice);
                        if (_duplication != null)
                        {
                            var stagingDesc = new Texture2DDescription
                            {
                                Width = _monitor.Width,
                                Height = _monitor.Height,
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
                            _logger.LogInformation("Initialized capture for monitor {MonitorId} ({Width}x{Height})", _monitor.Id, _monitor.Width, _monitor.Height);
                            return true;
                        }
                    }

                    output1.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error checking output {OutputIndex}", outputIndex);
                }
                finally
                {
                    output?.Dispose();
                }
            }

            adapter.Dispose();
            factory.Dispose();

            _logger.LogWarning("Could not find output for monitor {MonitorId}, using fallback", _monitor.Id);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize monitor capture session");
            return false;
        }
    }

    public async Task StartAsync()
    {
        _ = Task.Run(CaptureLoopAsync, _cts.Token);
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        await Task.CompletedTask;
    }

    private async Task CaptureLoopAsync()
    {
        var frameInterval = 1000.0 / 60.0; // 60 FPS default

        while (!_cts.Token.IsCancellationRequested)
        {
            var frameStart = DateTime.UtcNow;

            try
            {
                await CaptureFrameAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error capturing frame for monitor {MonitorId}", _monitor.Id);
            }

            var elapsed = (DateTime.UtcNow - frameStart).TotalMilliseconds;
            var delay = Math.Max(1, (int)(frameInterval - elapsed));

            try
            {
                await Task.Delay(delay, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task CaptureFrameAsync()
    {
        if (_duplication == null || _stagingTexture == null || _d3dContext == null)
            return;

        try
        {
            var acquireResult = _duplication.TryAcquireNextFrame(1000, out OutputDuplicateFrameInformation frameInfo, out Resource? desktopResource);

            if (acquireResult.Failure)
            {
                var code = (int)acquireResult.Code;
                if (code == (int)ResultCode.WaitTimeout || code == 1)
                    return; // Timeout

                _logger.LogWarning("TryAcquireNextFrame failed: {Result}", acquireResult);
                return;
            }

            if (desktopResource == null)
            {
                _duplication.ReleaseFrame();
                return;
            }

            try
            {
                using (var texture2D = desktopResource.QueryInterface<Texture2D>())
                {
                    _d3dContext.CopyResource(texture2D, _stagingTexture!);

                    var dataBox = _d3dContext.MapSubresource(_stagingTexture!, 0, MapMode11.Read, MapFlags11.None);

                    var pixelData = new byte[_monitor.Width * _monitor.Height * 4];
                    var stride = dataBox.RowPitch;

                    unsafe
                    {
                        fixed (byte* dst = pixelData)
                        {
                            byte* src = (byte*)dataBox.DataPointer.ToPointer();
                            for (int y = 0; y < _monitor.Height; y++)
                            {
                                System.Buffer.MemoryCopy(src + y * stride, dst + y * _monitor.Width * 4, _monitor.Width * 4, _monitor.Width * 4);
                            }
                        }
                    }

                    _d3dContext.UnmapSubresource(_stagingTexture!, 0);

                    var capturedFrame = new CapturedFrame
                    {
                        Width = _monitor.Width,
                        Height = _monitor.Height,
                        Timestamp = DateTime.UtcNow,
                        FrameNumber = Interlocked.Increment(ref _frameNumber),
                        PixelData = pixelData,
                        MonitorId = _monitor.Id
                    };

                    FrameCaptured?.Invoke(capturedFrame);
                }
            }
            finally
            {
                _duplication.ReleaseFrame();
                desktopResource?.Dispose();
            }
        }
        catch (SharpDXException ex)
        {
            if (ex.ResultCode == ResultCode.AccessLost || ex.ResultCode == ResultCode.AccessDenied)
            {
                _logger.LogWarning("Desktop duplication access lost for monitor {MonitorId}", _monitor.Id);
            }
            else
            {
                _logger.LogError(ex, "SharpDX error capturing frame");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error capturing frame for monitor {MonitorId}", _monitor.Id);
        }

        await Task.CompletedTask;
    }

    public void Dispose()
    {
        _cts.Cancel();

        _duplication?.Dispose();
        _stagingTexture?.Dispose();
    }
}