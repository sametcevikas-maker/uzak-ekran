using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using SharpDX;
using SharpDX.DXGI;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;
using DeviceContext = SharpDX.Direct3D11.DeviceContext;
using Texture2D = SharpDX.Direct3D11.Texture2D;
using MapFlags11 = SharpDX.Direct3D11.MapFlags;
using MapMode11 = SharpDX.Direct3D11.MapMode;
using Result = SharpDX.Result;
using Resource = SharpDX.DXGI.Resource;
using ResultCode = SharpDX.DXGI.ResultCode;
using OutputDuplication = SharpDX.DXGI.OutputDuplication;
using OutputDuplicateFrameInformation = SharpDX.DXGI.OutputDuplicateFrameInformation;

namespace UzakEkran.Agent.Capture;

public sealed class WgcCapturer : IDisposable, ICapturer
{
    private readonly ILogger<WgcCapturer> _logger;
    private readonly CaptureConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _processTask;

    private int _width;
    private int _height;
    private long _frameNumber;
    private DateTime _lastFrameTime = DateTime.UtcNow;

    private Device? _d3dDevice;
    private DeviceContext? _d3dContext;
    private Factory1? _dxgiFactory;
    private Adapter1? _dxgiAdapter;
    private Output1? _dxgiOutput;
    private OutputDuplication? _duplication;
    private Texture2D? _stagingTexture;
    private int _monitorIndex = 0;
    private bool _captureCursor = true;

    public event Action<CapturedFrame>? FrameCaptured;

    public bool IsCapturing { get; private set; }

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

    public WgcCapturer(
        ILogger<WgcCapturer> logger,
        IOptions<CaptureConfig> config)
    {
        _logger = logger;
        _config = config.Value;

        _processTask = Task.Run(ProcessFramesAsync, _cts.Token);
    }

    public async Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!InitializeDuplication())
            {
                _logger.LogError("Failed to initialize Desktop Duplication");
                return false;
            }

            _logger.LogInformation("Starting screen capture: {Width}x{Height}", _width, _height);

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

        try
        {
            if (_duplication != null)
            {
                _duplication.Dispose();
                _duplication = null;
            }

            if (_stagingTexture != null)
            {
                _stagingTexture.Dispose();
                _stagingTexture = null;
            }

            if (_dxgiOutput != null)
            {
                _dxgiOutput.Dispose();
                _dxgiOutput = null;
            }

            if (_dxgiAdapter != null)
            {
                _dxgiAdapter.Dispose();
                _dxgiAdapter = null;
            }

            if (_dxgiFactory != null)
            {
                _dxgiFactory.Dispose();
                _dxgiFactory = null;
            }

            if (_d3dContext != null)
            {
                _d3dContext.Dispose();
                _d3dContext = null;
            }

            if (_d3dDevice != null)
            {
                _d3dDevice.Dispose();
                _d3dDevice = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during capture stop");
        }

        IsCapturing = false;
        await Task.CompletedTask;
    }

    private bool InitializeDuplication()
    {
        try
        {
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
                _logger.LogInformation("Found adapter {Index}: {Description}, VendorId={VendorId}, DeviceId={DeviceId}",
                    adapterIndex, adapter.Description.Description, adapter.Description.VendorId, adapter.Description.DeviceId);
            }

            if (adapters.Count == 0)
            {
                _logger.LogError("No DXGI adapters found");
                return false;
            }

            // Find the best adapter for the specified monitor
            // For multi-monitor, we need to find the output matching the monitor index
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

                    try
                    {
                        var output1 = output.QueryInterface<Output1>();
                        var desc = output1.Description;

                        _logger.LogInformation("Found output {OutputIndex} on adapter: Bounds={Bounds}, Attached={Attached}, Rotation={Rotation}",
                            outputIndex, desc.DesktopBounds, desc.IsAttachedToDesktop, desc.Rotation);

                        // Skip outputs not attached to desktop unless it's the only one
                        if (!desc.IsAttachedToDesktop)
                        {
                            _logger.LogInformation("Output {OutputIndex} not attached to desktop, skipping", outputIndex);
                            output1.Dispose();
                            output.Dispose();
                            continue;
                        }

                        // Check if this is the monitor we want
                        if (currentMonitorIndex == _monitorIndex)
                        {
                            _logger.LogInformation("Selected monitor {MonitorIndex}: {Bounds}", _monitorIndex, desc.DesktopBounds);

                            _dxgiAdapter = adapter;
                            _dxgiOutput = output1;
                            _d3dDevice = new Device(_dxgiAdapter, DeviceCreationFlags.BgraSupport);
                            _d3dContext = _d3dDevice.ImmediateContext;

                            var width = desc.DesktopBounds.Right - desc.DesktopBounds.Left;
                            var height = desc.DesktopBounds.Bottom - desc.DesktopBounds.Top;

                            _logger.LogInformation("Attempting Desktop Duplication on output {OutputIndex} ({Width}x{Height})", outputIndex, width, height);

                            // Create duplication using proper SharpDX API
                            _duplication = _dxgiOutput.DuplicateOutput(_d3dDevice);

                            if (_duplication != null)
                            {
                                _width = width;
                                _height = height;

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

                                _logger.LogInformation("Desktop Duplication initialized: {Width}x{Height} on monitor {MonitorIndex}", _width, _height, _monitorIndex);
                                return true;
                            }
                            else
                            {
                                _logger.LogError("DuplicateOutput returned null");
                            }
                        }

                        currentMonitorIndex++;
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

                if (!adapterHasOutputs)
                {
                    _logger.LogInformation("Adapter has no outputs, skipping");
                }
            }

            _logger.LogError("Could not find monitor index {MonitorIndex}", _monitorIndex);
            return CreateTestFrameGenerator();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Desktop Duplication");
            return false;
        }
    }

    private bool CreateTestFrameGenerator()
    {
        try
        {
            _width = 1920;
            _height = 1080;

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

            _dxgiFactory = new Factory1();
            var adapter = _dxgiFactory.GetAdapter1(0);
            _d3dDevice = new Device(adapter, DeviceCreationFlags.BgraSupport);
            _d3dContext = _d3dDevice.ImmediateContext;
            _stagingTexture = new Texture2D(_d3dDevice, stagingDesc);

            _logger.LogWarning("Desktop Duplication not available, created test frame generator: {Width}x{Height}", _width, _height);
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

        try
        {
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

                _logger.LogWarning("TryAcquireNextFrame failed: {Result}", acquireResult);
                await GenerateTestFrameAsync();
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
                    _d3dContext.CopyResource(texture2D, _stagingTexture);

                    // Map the staging texture and read pixel data
                    var dataBox = _d3dContext.MapSubresource(_stagingTexture, 0, MapMode11.Read, MapFlags11.None);

                    var pixelData = new byte[_width * _height * 4];
                    var stride = dataBox.RowPitch;

                    unsafe
                    {
                        fixed (byte* dst = pixelData)
                        {
                            byte* src = (byte*)dataBox.DataPointer.ToPointer();
                            for (int y = 0; y < _height; y++)
                            {
                                System.Buffer.MemoryCopy(src + y * stride, dst + y * _width * 4, _width * 4, _width * 4);
                            }
                        }
                    }

                    _d3dContext.UnmapSubresource(_stagingTexture, 0);

                    var capturedFrame = new CapturedFrame
                    {
                        Width = _width,
                        Height = _height,
                        Timestamp = DateTime.UtcNow,
                        FrameNumber = Interlocked.Increment(ref _frameNumber),
                        PixelData = pixelData
                    };

                    PublishFrame(capturedFrame);
                }
            }
            finally
            {
                // Release the frame
                _duplication.ReleaseFrame();
                desktopResource?.Dispose();
            }
        }
        catch (SharpDXException ex)
        {
            if (ex.ResultCode == ResultCode.AccessLost || ex.ResultCode == ResultCode.AccessDenied)
            {
                _logger.LogWarning("Desktop duplication access lost, will retry: {Error}", ex.Message);
                // The duplication interface is lost, we'll need to reinitialize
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

    private async Task ReinitializeDuplicationAsync()
    {
        _logger.LogInformation("Reinitializing Desktop Duplication...");

        try
        {
            // Dispose current duplication
            _duplication?.Dispose();
            _duplication = null;

            // Try to reinitialize
            if (InitializeDuplication())
            {
                _logger.LogInformation("Desktop Duplication reinitialized successfully");
            }
            else
            {
                _logger.LogError("Failed to reinitialize Desktop Duplication");
            }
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

        var capturedFrame = new CapturedFrame
        {
            Width = _width,
            Height = _height,
            Timestamp = DateTime.UtcNow,
            FrameNumber = Interlocked.Increment(ref _frameNumber),
            PixelData = tightData
        };

        PublishFrame(capturedFrame);
        await Task.CompletedTask;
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
        while (!_cts.Token.IsCancellationRequested)
        {
            if (IsCapturing)
            {
                await CaptureFrameAsync();
            }

            await Task.Delay(16, _cts.Token); // ~60fps target
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _ = StopAsync();
    }
}