using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Multi-monitor capture abstraction.
/// </summary>
public interface IMultiMonitorCapture : IDisposable
{
    /// <summary>
    /// Event raised when a frame is captured from any monitor.
    /// </summary>
    event Action<CapturedFrame>? FrameCaptured;

    /// <summary>
    /// Event raised when the monitor layout changes.
    /// </summary>
    event Action<MonitorLayout>? LayoutChanged;

    /// <summary>
    /// Gets the current monitor layout.
    /// </summary>
    MonitorLayout CurrentLayout { get; }

    /// <summary>
    /// Gets whether any monitor is currently being captured.
    /// </summary>
    bool IsCapturing { get; }

    /// <summary>
    /// Initializes the multi-monitor capture system.
    /// </summary>
    Task<bool> InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts capturing from specified monitors.
    /// </summary>
    Task<bool> StartAsync(IEnumerable<string>? monitorIds = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops all monitor captures.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Refreshes the monitor layout.
    /// </summary>
    Task RefreshLayoutAsync();

    /// <summary>
    /// Gets information about a specific monitor.
    /// </summary>
    MonitorInfo? GetMonitor(string monitorId);

    /// <summary>
    /// Sets the quality preset for a specific monitor.
    /// </summary>
    void SetMonitorQuality(string monitorId, string quality);
}