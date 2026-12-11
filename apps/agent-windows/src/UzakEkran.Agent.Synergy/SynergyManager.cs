using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Main Synergy manager - coordinates KVM switching across multiple computers
/// </summary>
public sealed class SynergyManager : IDisposable, IHostedService
{
    private readonly ILogger<SynergyManager> _logger;
    private readonly SynergyConfig _config;
    private readonly IScreenLayoutManager _layoutManager;
    private readonly EdgeDetector _edgeDetector;
    private readonly SynergyProtocol _protocol;
    private readonly SynergyMessageRouter _router;
    private readonly IInputInjection _inputInjector;
    private readonly ISynergyTransport _transport;
    private readonly ICursorPositionProvider _cursor;

    private readonly CancellationTokenSource _cts = new();
    private readonly Task _cursorMonitorTask;
    private readonly Task _heartbeatTask;
    private readonly Task _synergyLoopTask;

    private readonly ConcurrentDictionary<string, SynergyPeerState> _peers = new();
    private ScreenLayout? _currentLayout;
    private string? _currentScreenId;
    private Point _lastCursorPosition;
    private DateTime _lastCursorUpdate = DateTime.UtcNow;
    private bool _isEnabled;
    private bool _disposed;
    private IntPtr _hookHandle = IntPtr.Zero;
    private int _hookThreadId = 0;

    public event Action<string, int, int>? CursorWarped;
    public event Action<string>? ScreenSwitched;
    public event Action<bool>? EnabledChanged;

    public bool IsEnabled => _isEnabled;
    public SynergyConfig Config => _config;
    public ScreenLayout? CurrentLayout => _currentLayout;
    public IReadOnlyDictionary<string, SynergyPeerState> Peers => _peers;

    public SynergyManager(
        ILogger<SynergyManager> logger,
        IOptions<SynergyConfig> config,
        IScreenLayoutManager layoutManager,
        EdgeDetector edgeDetector,
        SynergyProtocol protocol,
        IInputInjection inputInjector,
        ISynergyTransport transport,
        ICursorPositionProvider? cursor = null)
    {
        _cursor = cursor ?? new Win32CursorPositionProvider();
        _logger = logger;
        _config = config.Value;
        _layoutManager = layoutManager;
        _edgeDetector = edgeDetector;
        _protocol = protocol;
        _router = new SynergyMessageRouter();
        _inputInjector = inputInjector;
        _transport = transport;

        // Enable() installs the mouse hook, so start disabled and let StartAsync enable it.
        _isEnabled = false;
        _currentLayout = _layoutManager.GetLayout();
        _currentScreenId = _currentLayout.CurrentScreenId;

        // Update edge detector with current layout
        _edgeDetector.UpdateLayout(_currentLayout, _currentScreenId);

        // Register message handlers
        RegisterHandlers();

        // Start background tasks
        _cursorMonitorTask = Task.Run(MonitorCursorAsync, _cts.Token);
        _heartbeatTask = Task.Run(HeartbeatLoopAsync, _cts.Token);
        _synergyLoopTask = Task.Run(SynergyLoopAsync, _cts.Token);
    }

    /// <summary>
    /// Starts the Synergy manager
    /// </summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting Synergy Manager (Enabled: {Enabled})", _config.Enabled);

        // The hotkey toggles KVM mode, so it must be live while KVM mode is off too.
        RegisterGlobalHotkey();

        if (_config.Enabled)
        {
            Enable();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops the Synergy manager
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping Synergy Manager");
        Disable();
        UnregisterGlobalHotkey();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Enables Synergy mode
    /// </summary>
    public void Enable()
    {
        if (_isEnabled) return;

        _isEnabled = true;
        _config.Enabled = true;

        // Install global mouse hook for cursor tracking
        InstallMouseHook();

        _edgeDetector.UpdateLayout(_currentLayout!, _currentScreenId!);

        EnabledChanged?.Invoke(true);
        _logger.LogInformation("Synergy mode enabled");
    }

    /// <summary>
    /// Disables Synergy mode
    /// </summary>
    public void Disable()
    {
        if (!_isEnabled) return;

        _isEnabled = false;
        _config.Enabled = false;

        // Remove mouse hook
        UninstallMouseHook();

        EnabledChanged?.Invoke(false);
        _logger.LogInformation("Synergy mode disabled");
    }

    /// <summary>
    /// Toggles Synergy mode
    /// </summary>
    public void Toggle()
    {
        if (_isEnabled)
            Disable();
        else
            Enable();
    }

    /// <summary>
    /// Updates Synergy configuration
    /// </summary>
    public void UpdateConfig(SynergyConfig config)
    {
        _config.EdgeThreshold = config.EdgeThreshold;
        _config.WarpEnabled = config.WarpEnabled;
        _config.FocusFollowsMouse = config.FocusFollowsMouse;
        _config.DebounceMs = config.DebounceMs;

        if (config.Hotkey != null && !HotkeyEquals(config.Hotkey, _config.Hotkey))
        {
            _config.Hotkey = config.Hotkey;
            if (_hotkey?.IsRegistered == true)
            {
                _hotkey.Stop();
                _hotkey.Start(_config.Hotkey);
            }
        }

        // Apply the on/off switch instead of only storing it.
        if (config.Enabled) Enable(); else Disable();

        _logger.LogInformation("Synergy config updated: Enabled={Enabled}, Threshold={Threshold}",
            config.Enabled, config.EdgeThreshold);
    }

    private static bool HotkeyEquals(HotkeyConfig a, HotkeyConfig b) =>
        string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase) &&
        a.Modifiers.Select(m => m.ToLowerInvariant()).OrderBy(m => m)
            .SequenceEqual(b.Modifiers.Select(m => m.ToLowerInvariant()).OrderBy(m => m));

    /// <summary>
    /// Updates screen layout
    /// </summary>
    public void UpdateLayout(ScreenLayout layout)
    {
        _layoutManager.SaveLayout(layout);
        _currentLayout = layout;
        _currentScreenId = layout.CurrentScreenId;
        _edgeDetector.UpdateLayout(layout, _currentScreenId);

        // Broadcast layout to peers
        BroadcastLayoutSync();

        _logger.LogInformation("Layout updated: {Count} screens, current: {Current}",
            layout.Screens.Count, layout.CurrentScreenId);
    }

    /// <summary>
    /// Sets the current active screen
    /// </summary>
    public void SetCurrentScreen(string screenId)
    {
        _layoutManager.SetCurrentScreen(screenId);
        _currentScreenId = screenId;
        _edgeDetector.UpdateLayout(_currentLayout!, screenId);
    }

    /// <summary>
    /// Registers a remote peer
    /// </summary>
    public void RegisterPeer(string computerId, string screenId)
    {
        var peer = new SynergyPeerState
        {
            ComputerId = computerId,
            ScreenId = screenId,
            LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        _peers[computerId] = peer;
        _logger.LogInformation("Registered Synergy peer: {ComputerId} ({ScreenId})", computerId, screenId);
    }

    /// <summary>
    /// Unregisters a remote peer
    /// </summary>
    public void UnregisterPeer(string computerId)
    {
        _peers.TryRemove(computerId, out _);
        _logger.LogInformation("Unregistered Synergy peer: {ComputerId}", computerId);
    }

    /// <summary>
    /// Handles incoming Synergy message from network
    /// </summary>
    public async Task HandleMessageAsync(SynergyMessageType type, byte[] payload, string messageId)
    {
        try
        {
            await _router.RouteAsync(type, payload, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling Synergy message type {Type}", type);
        }
    }

    /// <summary>
    /// Sends cursor position to peers
    /// </summary>
    public void SendCursorPosition(int x, int y)
    {
        if (!_isEnabled || string.IsNullOrEmpty(_currentScreenId)) return;

        var data = _protocol.CreateCursorPosition(_currentScreenId, x, y);
        _transport.Send(data);
    }

    /// <summary>
    /// Sends cursor warp to target computer
    /// </summary>
    public void SendCursorWarp(string targetScreenId, int x, int y, bool relative, string sourceScreenId)
    {
        if (!_isEnabled) return;

        var data = _protocol.CreateCursorWarp(targetScreenId, x, y, true, sourceScreenId);
        _transport.Send(data);
    }

    /// <summary>
    /// Sends screen switch notification
    /// </summary>
    public void SendScreenSwitch(string fromScreenId, string toScreenId, string edge, int warpX, int warpY)
    {
        if (!_isEnabled) return;

        var data = _protocol.CreateScreenSwitch(fromScreenId, toScreenId, edge, warpX, warpY);
        _transport.Send(data);
    }

    /// <summary>
    /// Sends key event to peers (for focus follows mouse)
    /// </summary>
    public void SendKeyEvent(int keyCode, List<string> modifiers, bool down)
    {
        if (!_isEnabled || !_config.FocusFollowsMouse) return;

        var data = _protocol.CreateKeyEvent(keyCode, modifiers, down);
        _transport.Send(data);
    }

    /// <summary>
    /// Registers message handlers
    /// </summary>
    private void RegisterHandlers()
    {
        _router.On(SynergyMessageType.CursorPosition, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var cursorPos = SynergyProtocol.ParsePayload<CursorPositionPayload>(payload);
            if (cursorPos != null)
            {
                await HandleCursorPosition(cursorPos);
            }
        });

        _router.On(SynergyMessageType.CursorWarp, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var warp = SynergyProtocol.ParsePayload<CursorWarpPayload>(payload);
            if (warp != null)
            {
                await HandleCursorWarp(warp);
            }
        });

        _router.On(SynergyMessageType.ScreenSwitch, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var switchMsg = SynergyProtocol.ParsePayload<ScreenSwitchPayload>(payload);
            if (switchMsg != null)
            {
                await HandleScreenSwitch(switchMsg);
            }
        });

        _router.On(SynergyMessageType.KeyEvent, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var keyEvent = SynergyProtocol.ParsePayload<KeyEventPayload>(payload);
            if (keyEvent != null && _config.FocusFollowsMouse)
            {
                await HandleKeyEvent(keyEvent);
            }
        });

        _router.On(SynergyMessageType.LayoutSync, async (payload, msgId) =>
        {
            var layoutMsg = SynergyProtocol.ParsePayload<LayoutSyncPayload>(payload);
            if (layoutMsg?.Layout != null)
            {
                ApplyRemoteLayout(layoutMsg.Layout);
            }
        });

        _router.On(SynergyMessageType.ConfigUpdate, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var configMsg = SynergyProtocol.ParsePayload<ConfigUpdatePayload>(payload);
            if (configMsg?.Config != null)
            {
                UpdateConfig(configMsg.Config);
            }
        });

        _router.On(SynergyMessageType.Heartbeat, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var hb = SynergyProtocol.ParsePayload<HeartbeatPayload>(payload);
            if (hb != null)
            {
                HandleHeartbeat(hb);
            }
        });
    }

    /// <summary>
    /// Handles incoming cursor position from peer
    /// </summary>
    private Task HandleCursorPosition(CursorPositionPayload cursorPos)
    {
        // Peers are keyed by computer id; the message names the screen.
        foreach (var peer in _peers.Values.Where(p => p.ScreenId == cursorPos.ScreenId))
        {
            peer.CursorPosition = new Point(cursorPos.X, cursorPos.Y);
            peer.LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Handles cursor warp from peer
    /// </summary>
    private async Task HandleCursorWarp(CursorWarpPayload warp)
    {
        if (warp.TargetScreenId == _currentScreenId)
        {
            // Warp local cursor
            _inputInjector.InjectMouseMove(warp.X, warp.Y, true);
            CursorWarped?.Invoke(warp.SourceScreenId, warp.X, warp.Y);
            _lastCursorPosition = new Point(warp.X, warp.Y);
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// Handles screen switch from peer
    /// </summary>
    private async Task HandleScreenSwitch(ScreenSwitchPayload switchMsg)
    {
        if (switchMsg.FromScreenId == _currentScreenId)
        {
            // We're switching away from this screen
            _currentScreenId = switchMsg.ToScreenId;
            if (_currentLayout != null) _currentLayout.CurrentScreenId = _currentScreenId;
            _edgeDetector.UpdateLayout(_currentLayout!, _currentScreenId);

            // Warp cursor to target position
            _inputInjector.InjectMouseMove(switchMsg.WarpPosition.X, switchMsg.WarpPosition.Y, true);
            _lastCursorPosition = new Point(switchMsg.WarpPosition.X, switchMsg.WarpPosition.Y);

            ScreenSwitched?.Invoke(_currentScreenId);
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// Handles key event from peer (focus follows mouse)
    /// </summary>
    private async Task HandleKeyEvent(KeyEventPayload keyEvent)
    {
        if (keyEvent.Down)
        {
            // Scan code 0: the injector maps it from the virtual key. Modifier keys
            // arrive as their own key events.
            _inputInjector.InjectKeyDown((ushort)keyEvent.KeyCode, 0, false);
        }
        else
        {
            _inputInjector.InjectKeyUp((ushort)keyEvent.KeyCode, 0, false);
        }
        await Task.CompletedTask;
    }

    private void HandleHeartbeat(HeartbeatPayload heartbeat)
    {
        if (_peers.TryGetValue(heartbeat.ClientId, out var peer))
        {
            // Local clock: stale-peer cleanup compares against local time, and the
            // sender's clock may be skewed.
            peer.LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    /// <summary>
    /// Monitors local cursor position for edge detection
    /// </summary>
    private async Task MonitorCursorAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                if (_isEnabled && _config.WarpEnabled)
                {
                    // Get current cursor position
                    if (!_cursor.TryGetPosition(out var cursorPos))
                    {
                        await Task.Delay(100, _cts.Token);
                        continue;
                    }

                    // Check if cursor moved significantly
                    if (Math.Abs(cursorPos.X - _lastCursorPosition.X) > 1 ||
                        Math.Abs(cursorPos.Y - _lastCursorPosition.Y) > 1)
                    {
                        _lastCursorPosition = cursorPos;
                        _lastCursorUpdate = DateTime.UtcNow;

                        // Check for edge crossing
                        var edgeResult = _edgeDetector.CheckEdge(cursorPos.X, cursorPos.Y);
                        if (edgeResult?.AtEdge == true && edgeResult.TargetScreenId != null)
                        {
                            await HandleEdgeCrossing(edgeResult);
                        }
                        else
                        {
                            // Send cursor position to peers
                            SendCursorPosition(cursorPos.X, cursorPos.Y);
                        }
                    }
                }

                await Task.Delay(16, _cts.Token); // ~60fps polling
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in cursor monitor");
                await Task.Delay(100, _cts.Token);
            }
        }
    }

    /// <summary>
    /// Handles edge crossing - initiates screen switch
    /// </summary>
    private async Task HandleEdgeCrossing(EdgeDetectionResult edgeResult)
    {
        if (edgeResult.TargetScreenId == null || edgeResult.TargetPosition == null)
            return;

        var fromScreenId = _currentScreenId ?? string.Empty;
        var toScreenId = edgeResult.TargetScreenId;
        var edge = edgeResult.Edge ?? "right";

        _logger.LogInformation("Edge crossing detected: {From} -> {To} via {Edge}",
            fromScreenId, toScreenId, edge);

        // Notify local screen switch
        _currentScreenId = toScreenId;
        if (_currentLayout != null) _currentLayout.CurrentScreenId = toScreenId;
        _edgeDetector.UpdateLayout(_currentLayout!, toScreenId);

        // Warp local cursor
        _inputInjector.InjectMouseMove(edgeResult.TargetPosition.X, edgeResult.TargetPosition.Y, true);
        _lastCursorPosition = new Point(edgeResult.TargetPosition.X, edgeResult.TargetPosition.Y);

        // Notify peers
        SendScreenSwitch(fromScreenId, toScreenId, edge,
            edgeResult.TargetPosition.X, edgeResult.TargetPosition.Y);

        // Send cursor warp to target computer
        SendCursorWarp(toScreenId, edgeResult.TargetPosition.X, edgeResult.TargetPosition.Y, true, fromScreenId);

        ScreenSwitched?.Invoke(toScreenId);
    }

    /// <summary>
    /// Periodic heartbeat to maintain peer connections
    /// </summary>
    private async Task HeartbeatLoopAsync()
    {
        var clientId = Environment.MachineName;

        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(5000, _cts.Token); // 5 second interval

                if (_isEnabled)
                {
                    var data = _protocol.CreateHeartbeat(clientId);
                    _transport.Send(data);

                    // Clean up stale peers
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var stalePeers = _peers
                        .Where(p => now - p.Value.LastSeen > 15000) // 15 second timeout
                        .Select(p => p.Key)
                        .ToList();

                    foreach (var peerId in stalePeers)
                    {
                        _peers.TryRemove(peerId, out _);
                        _logger.LogInformation("Removed stale Synergy peer: {PeerId}", peerId);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in heartbeat loop");
            }
        }
    }

    /// <summary>
    /// Main Synergy loop for config updates and layout sync
    /// </summary>
    private async Task SynergyLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(10000, _cts.Token); // 10 second interval

                if (_isEnabled)
                {
                    // Periodically sync layout with peers
                    BroadcastLayoutSync();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in Synergy loop");
            }
        }
    }

    /// <summary>
    /// Takes a layout sent by the panel or a peer: older versions are ignored,
    /// newer ones are saved so they survive a restart. This machine keeps its own
    /// current screen when the new layout still contains it.
    /// </summary>
    private void ApplyRemoteLayout(ScreenLayout layout)
    {
        if (_currentLayout != null && layout.Version < _currentLayout.Version)
        {
            _logger.LogDebug("Ignoring Synergy layout v{Incoming}; have v{Current}",
                layout.Version, _currentLayout.Version);
            return;
        }

        if (layout.Screens.Any(s => s.Id == _currentScreenId))
        {
            layout.CurrentScreenId = _currentScreenId;
        }
        else if (!string.IsNullOrEmpty(layout.CurrentScreenId))
        {
            _currentScreenId = layout.CurrentScreenId;
        }

        _layoutManager.SaveLayout(layout);
        _currentLayout = _layoutManager.GetLayout();
        _edgeDetector.UpdateLayout(_currentLayout, _currentScreenId);
        _logger.LogInformation("Synergy layout received: v{Version}, {Count} screens",
            _currentLayout.Version, _currentLayout.Screens.Count);
    }

    /// <summary>
    /// Broadcasts current layout to all peers
    /// </summary>
    private void BroadcastLayoutSync()
    {
        if (_currentLayout != null)
        {
            var data = _protocol.CreateLayoutSync(_currentLayout);
            _transport.Send(data);
        }
    }

    /// <summary>
    /// Installs global mouse hook for cursor tracking
    /// </summary>
    private void InstallMouseHook()
    {
        // For now, we use polling instead of a low-level hook
        // A full implementation would use SetWindowsHookEx with WH_MOUSE_LL
        _logger.LogDebug("Mouse tracking enabled via polling (hook not installed)");
    }

    /// <summary>
    /// Uninstalls global mouse hook
    /// </summary>
    private void UninstallMouseHook()
    {
        // Cleanup hook if installed
        if (_hookHandle != IntPtr.Zero)
        {
            // UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Registers the global toggle hotkey (Ctrl+Alt+Shift+M by default).
    /// It stays registered while the manager runs, so it can turn KVM mode on as well as off.
    /// </summary>
    private void RegisterGlobalHotkey()
    {
        _hotkey ??= new GlobalHotkey(_logger, () =>
        {
            _logger.LogDebug("Global hotkey pressed, toggling Synergy mode");
            Toggle();
        });
        _hotkey.Start(_config.Hotkey);
    }

    /// <summary>
    /// Unregisters the global hotkey
    /// </summary>
    private void UnregisterGlobalHotkey()
    {
        _hotkey?.Stop();
    }

    private GlobalHotkey? _hotkey;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();

        try
        {
            Task.WhenAll(_cursorMonitorTask, _heartbeatTask, _synergyLoopTask)
                .Wait(TimeSpan.FromSeconds(5));
        }
        catch { }

        UninstallMouseHook();
        _hotkey?.Dispose();
        _router.Clear();
        _cts.Dispose();
    }
}