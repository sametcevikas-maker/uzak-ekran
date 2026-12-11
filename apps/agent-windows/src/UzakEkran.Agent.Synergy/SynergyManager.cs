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
        ISynergyTransport transport)
    {
        _logger = logger;
        _config = config.Value;
        _layoutManager = layoutManager;
        _edgeDetector = edgeDetector;
        _protocol = protocol;
        _router = new SynergyMessageRouter();
        _inputInjector = inputInjector;
        _transport = transport;

        _isEnabled = _config.Enabled;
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
        _logger.LogInformation("Starting Synergy Manager (Enabled: {Enabled})", _isEnabled);

        if (_isEnabled)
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

        // Register global hotkey
        RegisterGlobalHotkey();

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

        // Unregister global hotkey
        UnregisterGlobalHotkey();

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
        _config.Enabled = config.Enabled;
        _config.EdgeThreshold = config.EdgeThreshold;
        _config.WarpEnabled = config.WarpEnabled;
        _config.FocusFollowsMouse = config.FocusFollowsMouse;
        _config.DebounceMs = config.DebounceMs;

        if (config.Hotkey != null)
        {
            _config.Hotkey = config.Hotkey;
        }

        _logger.LogInformation("Synergy config updated: Enabled={Enabled}, Threshold={Threshold}",
            config.Enabled, config.EdgeThreshold);
    }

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
            var cursorPos = JsonSerializer.Deserialize<CursorPositionPayload>(payload);
            if (cursorPos != null)
            {
                await HandleCursorPosition(cursorPos);
            }
        });

        _router.On(SynergyMessageType.CursorWarp, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var warp = JsonSerializer.Deserialize<CursorWarpPayload>(payload);
            if (warp != null)
            {
                await HandleCursorWarp(warp);
            }
        });

        _router.On(SynergyMessageType.ScreenSwitch, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var switchMsg = JsonSerializer.Deserialize<ScreenSwitchPayload>(payload);
            if (switchMsg != null)
            {
                await HandleScreenSwitch(switchMsg);
            }
        });

        _router.On(SynergyMessageType.KeyEvent, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var keyEvent = JsonSerializer.Deserialize<KeyEventPayload>(payload);
            if (keyEvent != null && _config.FocusFollowsMouse)
            {
                await HandleKeyEvent(keyEvent);
            }
        });

        _router.On(SynergyMessageType.LayoutSync, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var layoutMsg = JsonSerializer.Deserialize<LayoutSyncPayload>(payload);
            if (layoutMsg?.Layout != null)
            {
                _currentLayout = layoutMsg.Layout;
                _edgeDetector.UpdateLayout(_currentLayout, _currentScreenId);
            }
        });

        _router.On(SynergyMessageType.ConfigUpdate, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var configMsg = JsonSerializer.Deserialize<ConfigUpdatePayload>(payload);
            if (configMsg?.Config != null)
            {
                UpdateConfig(configMsg.Config);
            }
        });

        _router.On(SynergyMessageType.Heartbeat, async (payload, msgId) =>
        {
            var json = System.Text.Encoding.UTF8.GetString(payload);
            var hb = JsonSerializer.Deserialize<HeartbeatPayload>(payload);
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
        if (_peers.TryGetValue(cursorPos.ScreenId, out var peer))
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
            _inputInjector.InjectKeyDown((ushort)keyEvent.KeyCode, (ushort)keyEvent.Modifiers.Count, false);
        }
        else
        {
            _inputInjector.InjectKeyUp((ushort)keyEvent.KeyCode, (ushort)keyEvent.Modifiers.Count, false);
        }
        await Task.CompletedTask;
    }

    private void HandleHeartbeat(HeartbeatPayload heartbeat)
    {
        if (_peers.TryGetValue(heartbeat.ClientId, out var peer))
        {
            peer.LastSeen = heartbeat.Timestamp;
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
                    var cursorPos = GetCursorPosition();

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
    /// Registers the global hotkey (Ctrl+Alt+Shift+M by default)
    /// </summary>
    private void RegisterGlobalHotkey()
    {
        if (_hotkeyRegistered) return;

        try
        {
            // Create a hidden message-only window to receive hotkey messages
            _hotkeyWindow = CreateWindowEx(
                0,
                "STATIC",
                "UzakEkranSynergyHotkey",
                0,
                0, 0, 0, 0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

            if (_hotkeyWindow == IntPtr.Zero)
            {
                _logger.LogError("Failed to create hotkey window");
                return;
            }

            // Parse hotkey modifiers
            uint modifiers = 0;
            foreach (var mod in _config.Hotkey.Modifiers)
            {
                modifiers |= mod.ToLowerInvariant() switch
                {
                    "ctrl" => MOD_CONTROL,
                    "alt" => MOD_ALT,
                    "shift" => MOD_SHIFT,
                    "meta" or "win" => MOD_WIN,
                    _ => 0
                };
            }

            // Parse hotkey key
            uint vk = ParseKey(_config.Hotkey.Key);
            if (vk == 0)
            {
                _logger.LogError("Invalid hotkey key: {Key}", _config.Hotkey.Key);
                DestroyWindow(_hotkeyWindow);
                _hotkeyWindow = IntPtr.Zero;
                return;
            }

            // Register the hotkey
            if (!RegisterHotKey(_hotkeyWindow, HOTKEY_ID, modifiers, vk))
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogError("Failed to register hotkey (Ctrl+Alt+Shift+M). Error: {Error}", error);
                DestroyWindow(_hotkeyWindow);
                _hotkeyWindow = IntPtr.Zero;
                return;
            }

            _hotkeyRegistered = true;

            // Start message pump thread
            _hotkeyThread = new Thread(HotkeyMessageLoop)
            {
                IsBackground = true,
                Name = "SynergyHotkeyLoop"
            };
            _hotkeyThread.Start();

            _logger.LogInformation("Global hotkey registered: {Modifiers}+{Key}",
                string.Join("+", _config.Hotkey.Modifiers), _config.Hotkey.Key);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error registering global hotkey");
            UnregisterGlobalHotkey();
        }
    }

    /// <summary>
    /// Unregisters the global hotkey
    /// </summary>
    private void UnregisterGlobalHotkey()
    {
        if (!_hotkeyRegistered) return;

        try
        {
            if (_hotkeyWindow != IntPtr.Zero)
            {
                UnregisterHotKey(_hotkeyWindow, HOTKEY_ID);
                DestroyWindow(_hotkeyWindow);
                _hotkeyWindow = IntPtr.Zero;
            }

            _hotkeyRegistered = false;

            // The message loop will exit when the window is destroyed
            if (_hotkeyThread != null && _hotkeyThread.IsAlive)
            {
                _hotkeyThread.Join(TimeSpan.FromSeconds(2));
            }
            _hotkeyThread = null;

            _logger.LogInformation("Global hotkey unregistered");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error unregistering global hotkey");
        }
    }

    /// <summary>
    /// Message loop for hotkey window
    /// </summary>
    private void HotkeyMessageLoop()
    {
        MSG msg;
        while (GetMessage(out msg, _hotkeyWindow, 0, 0) > 0)
        {
            if (msg.message == WM_HOTKEY && msg.wParam == (IntPtr)HOTKEY_ID)
            {
                // Hotkey pressed - toggle Synergy mode
                _logger.LogDebug("Global hotkey pressed, toggling Synergy mode");
                try
                {
                    Toggle();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error toggling Synergy mode from hotkey");
                }
            }

            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    /// <summary>
    /// Parses a key string to virtual key code
    /// </summary>
    private static uint ParseKey(string key)
    {
        return key.ToUpperInvariant() switch
        {
            "A" => 0x41, "B" => 0x42, "C" => 0x43, "D" => 0x44, "E" => 0x45, "F" => 0x46,
            "G" => 0x47, "H" => 0x48, "I" => 0x49, "J" => 0x4A, "K" => 0x4B, "L" => 0x4C,
            "M" => 0x4D, "N" => 0x4E, "O" => 0x4F, "P" => 0x50, "Q" => 0x51, "R" => 0x52,
            "S" => 0x53, "T" => 0x54, "U" => 0x55, "V" => 0x56, "W" => 0x57, "X" => 0x58,
            "Y" => 0x59, "Z" => 0x5A,
            "0" => 0x30, "1" => 0x31, "2" => 0x32, "3" => 0x33, "4" => 0x34,
            "5" => 0x35, "6" => 0x36, "7" => 0x37, "8" => 0x38, "9" => 0x39,
            "F1" => 0x70, "F2" => 0x71, "F3" => 0x72, "F4" => 0x73, "F5" => 0x74,
            "F6" => 0x75, "F7" => 0x76, "F8" => 0x77, "F9" => 0x78, "F10" => 0x79,
            "F11" => 0x7A, "F12" => 0x7B,
            "ESCAPE" or "ESC" => 0x1B,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" => 0x0D,
            _ => 0
        };
    }

    /// <summary>
    /// Gets current cursor position
    /// </summary>
    private Point GetCursorPosition()
    {
        // Use Windows API to get cursor position
        GetCursorPos(out var point);
        return new Point(point.X, point.Y);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool TranslateMessage([In] ref MSG lpMsg);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage([In] ref MSG lpMsg);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Point pt;
    }

    private const uint WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID = 0x9E5F; // Unique ID for our hotkey
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;

    private IntPtr _hotkeyWindow = IntPtr.Zero;
    private Thread? _hotkeyThread;
    private bool _hotkeyRegistered = false;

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
        UnregisterGlobalHotkey();
        _router.Clear();
        _cts.Dispose();
    }
}