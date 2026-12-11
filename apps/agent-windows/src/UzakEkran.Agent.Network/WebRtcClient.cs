channel.onmessage += (RTCDataChannel dc, DataChannelPayloadProtocols protocol, byte[] data) =>
{
    if (data == null || data.length == 0) return;

    // Check if it's text (string) or binary payload
    if (protocol == DataChannelPayloadProtocols.WebRTC_String || protocol == DataChannelPayloadProtocols.WebRTC_String_Partial)
    {
        var text = System.Text.Encoding.UTF8.GetString(data);
        if (!string.IsNullOrEmpty(text))
        {
            HandleTextMessage(channel.label, text);
        }
    }
    else if (protocol == DataChannelPayloadProtocols.WebRTC_Binary || protocol == DataChannelPayloadProtocols.WebRTC_Binary_Partial)
    {
        Console.WriteLine($"[FILE TRANSFER] onmessage: label={channel.label}, protocol={protocol}, data.Length={data.Length}, firstByte={data[0]}");
        _ = HandleBinaryMessage(channel.label, data);
    }

    // Fire DataReceived event for ISynergyTransport
    DataReceived?.Invoke(_peerId, data);

    // Also write to a test file to verify this is being called - use current directory
    try
    {
        var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test_onmessage.log");
        File.AppendAllText(logPath, $"[{DateTime.Now}] onmessage: label={channel.label}, protocol={protocol}, data.Length={data.Length}\n");
    }
    catch { }
];

private void HandleTextMessage(string label, string text)
{
    try
    {
        var msg = JsonSerializer.Deserialize<SignalingMessage>(text);
        if (msg != null)
        {
            HandleSignalingMessage(msg);
        }
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to parse signaling message");
    }
}

private async Task HandleBinaryMessage(string label, byte[] data)
{
    if (data.Length < 1) return;

    // First byte is message type
    var msgType = (DataChannelMessageType)data[0];
    var payload = data.Length > 1 ? data[1..] : Array.Empty<byte>();

    _logger.LogDebug("HandleBinaryMessage: label={Label}, msgType={MsgType}, payload.Length={Length}", label, msgType, payload.Length);

    switch (label)
    {
        case "input":
            HandleInputMessage(msgType, payload);
            break;
        case "file":
            // Protocol v1 (0x40-0x4B) goes to FileTransferService; 0x10-0x14 is the
            // older single-file upload used by the test pages.
            if (_fileTransfer != null && _fileTransfer.HandleMessage(data)) break;
            HandleFileMessage(msgType, payload);
            break;
        case "clipboard":
            await HandleClipboardMessage(msgType, payload);
            break;
        case "synergy":
            HandleSynergyMessage(data);
            break;
        case "meshvpn":
            HandleMeshVpnMessage(data);
            break;
        default:
            _logger.LogWarning("Unknown channel label: {Label}, msgType={MsgType}", label, msgType);
            break;
    }
}

private void HandleInputMessage(DataChannelMessageType msgType, byte[] payload)
{
    if (_inputInjector == null) return;

    switch (msgType)
    {
        case DataChannelMessageType.MouseMove:
            if (payload.Length >= 8)
            {
                int x = BitConverter.ToInt32(payload, 0);
                int y = BitConverter.ToInt32(payload, 4);
                _inputInjector.InjectMouseMove(x, y);
            }
            break;
        case DataChannelMessageType.MouseDown:
            if (payload.Length >= 1)
            {
                var button = (CoreMouseButton)payload[0];
                _inputInjector.InjectMouseDown(button);
            }
            break;
        case DataChannelMessageType.MouseUp:
            if (payload.Length >= 1)
            {
                var button = (CoreMouseButton)payload[0];
                _inputInjector.InjectMouseUp(button);
            }
            break;
        case DataChannelMessageType.MouseWheel:
            if (payload.Length >= 4)
            {
                int delta = BitConverter.ToInt32(payload, 0);
                _inputInjector.InjectMouseWheel(delta);
            }
            break;
        case DataChannelMessageType.KeyDown:
            if (payload.Length >= 2)
            {
                ushort vk = BitConverter.ToUInt16(payload, 0);
                ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                bool extended = payload.Length >= 5 && payload[4] != 0;
                _inputInjector.InjectKeyDown(vk, scanCode, extended);
            }
            break;
        case DataChannelMessageType.KeyUp:
            if (payload.Length >= 2)
            {
                ushort vk = BitConverter.ToUInt16(payload, 0);
                ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                bool extended = payload.Length >= 5 && payload[4] != 0;
                _inputInjector.InjectKeyUp(vk, scanCode, extended);
            }
            break;
        case DataChannelMessageType.TextInput:
            var text = System.Text.Encoding.UTF8.GetString(payload);
            _inputInjector.InjectText(text);
            break;
    }

private void HandleFileMessage(DataChannelMessageType msgType, byte[] payload)
{
    // File transfer protocol:
    // Type 0x10: FileStart (filename, filesize)
    // Type 0x11: FileChunk (offset, data)
    // Type 0x12: FileEnd (checksum)
    // Type 0x13: FileRequest (request file)
    // Type 0x14: FileAck (acknowledge)
    // Type 0x15: FileRequest (request file)
    // Type 0x16: FileAck (acknowledge)

    _logger.LogDebug("File message received: {Type}, {Length} bytes", msgType, payload.Length);

    try
    {
        switch (msgType)
        {
            case DataChannelMessageType.FileStart:
                HandleFileStart(payload);
                break;
            case DataChannelMessageType.FileChunk:
                HandleFileChunk(payload);
                break;
            case DataChannelMessageType.FileEnd:
                HandleFileEnd(payload);
                break;
            case DataChannelMessageType.FileRequest:
                HandleFileRequest(payload);
                break;
            case DataChannelMessageType.FileAck:
                // Handle ack if needed
                break;
            default:
                _logger.LogWarning("Unknown file message type: {Type}", msgType);
                break;
        }
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Error handling file message: {Type}", msgType);
    }
}

private void HandleFileStart(byte[] payload)
{
    _logger.LogInformation("HandleFileStart called, payload length: {Length}", payload.Length);

    if (payload.Length < 10)
    {
        _logger.LogWarning("HandleFileStart: payload too short ({Length} bytes)", payload.Length);
        return; // min: nameLen(2) + name(1+) + size(8)
    }

    var nameLen = BitConverter.ToUInt16(payload, 0);
    _logger.LogInformation("HandleFileStart: nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);

    if (payload.Length < 2 + nameLen + 8)
    {
        _logger.LogWarning("HandleFileStart: payload too short for nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);
        return;
    }

    var fileName = System.Text.Encoding.UTF8.GetString(payload, 2, nameLen);
    var fileSize = BitConverter.ToInt64(payload, 2 + nameLen);

    _logger.LogInformation("File transfer started: {FileName} ({FileSize} bytes)", fileName, fileSize);

    // Create temp file path - sanitize filename
    var safeFileName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
    var tempPath = Path.Combine(Path.GetTempPath(), "uzek_transfer_" + Guid.NewGuid().ToString("N") + "_" + safeFileName);

    _logger.LogInformation("Creating temp file at: {TempPath}", tempPath);

    FileStream fileStream = null;
    try
    {
        fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write);
        _logger.LogInformation("FileStream created successfully");
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to create FileStream at {TempPath}", tempPath);
        return;
    }

    var state = new FileTransferState
    {
        FileName = fileName,
        FileSize = fileSize,
        TempPath = tempPath,
        ReceivedBytes = 0,
        FileStream = fileStream
    };

    _fileTransfers.TryAdd(state.TempPath, state);

    _logger.LogInformation("File transfer state created and stored, key={Key}", state.TempPath);

    // Send ACK
    SendFileAck();
}

private void HandleFileChunk(byte[] payload)
{
    if (payload.Length < 8)
    {
        return; // offset(8)
    }

    var offset = BitConverter.ToInt64(payload, 0);
    var data = payload.Skip(8).ToArray();

    // Find the transfer state by finding the one with matching offset
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == offset && s.FileStream != null);
    if (state == null)
    {
        _logger.LogWarning("HandleFileChunk: No state found for offset {Offset}", offset);
        return;
    }

    state.FileStream.Write(data, 0, data.Length);
    state.FileStream.Flush(); // Ensure data is written to disk
    state.ReceivedBytes += data.Length;

    _logger.LogDebug("File chunk received: {Received}/{Total} bytes", state.ReceivedBytes, state.FileSize);

    // Send ACK
    SendFileAck();
}

private void HandleFileEnd(byte[] payload)
{
    // Find the transfer that's complete (ReceivedBytes == FileSize)
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == s.FileSize && s.FileStream != null);
    if (state == null)
    {
        _logger.LogWarning("HandleFileEnd: No completed transfer found");
        return;
    }

    state.FileStream?.Flush();
    state.FileStream?.Dispose();
    state.FileStream = null;

    _logger.LogInformation("File transfer completed: {FileName} saved to {Path}", state.FileName, state.TempPath);

    // Older single-file uploads carry no usable checksum; move them next to verified
    // uploads so the user finds them in one place.
    var finalPath = state.TempPath;
    if (_fileTransfer != null)
    {
        try
        {
            Directory.CreateDirectory(_fileTransfer.IncomingDirectory);
            finalPath = PathPolicy.UniquePath(_fileTransfer.IncomingDirectory, PathPolicy.SafeFileName(state.FileName));
            File.Move(state.TempPath, finalPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not move {TempPath} to the incoming folder", state.TempPath);
            finalPath = state.TempPath;
        }
    }
    _logger.LogInformation("Legacy upload saved to {Path}", finalPath);

    _fileTransfers.TryRemove(state.TempPath, out _);

    // Send ACK
    SendFileAck();
}

private void HandleFileRequest(byte[] payload)
{
    var path = System.Text.Encoding.UTF8.GetString(payload);
    _logger.LogInformation("File request received: {Path}", path);

    // TODO: Implement file request - read file and send back
    // For now, just log
}

private void SendFileAck()
{
    var ack = new byte[] { (byte)DataChannelMessageType.FileAck };
    if (_dataChannels.TryGetValue("file", out var channel))
    {
        try
        {
            channel.send(ack);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send file ACK");
        }
    }
}

private async Task HandleClipboardMessage(DataChannelMessageType msgType, byte[] payload)
{
    // Clipboard sync (see ClipboardSyncProtocol):
    //   0x24 ClipboardSync  - origin, sequence, secret flag, text/HTML/RTF/PNG
    //   0x25 ClipboardChunk - slice of a large ClipboardSync payload
    //   0x20 ClipboardText  - legacy plain text from older panels
    //   0x23 ClipboardRequest - peer asks for the current clipboard
    _logger.LogDebug("Clipboard message received: {Type}, {Length} bytes", msgType, payload.Length);

    if (_clipboardSync == null)
    {
        _logger.LogDebug("Clipboard sync not available, ignoring clipboard message");
        return;
    }

    try
    {
        if (!_clipboardSync.HandleMessage((byte)msgType, payload))
        {
            _logger.LogDebug("Clipboard sync handler returned false");
        }
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to handle clipboard message: {Type}", msgType);
    }

    switch (msgType)
    {
        case DataChannelMessageType.ClipboardText:
            var text = System.Text.Encoding.UTF8.GetString(payload);
            await _inputInjector.SetClipboardTextAsync(text);
            _logger.LogInformation("Clipboard text set: {Length} chars", text.Length);
            break;

        case DataChannelMessageType.ClipboardRequest:
            var clipboardText = await _inputInjector.GetClipboardTextAsync();
            if (!string.IsNullOrEmpty(clipboardText))
            {
                var response = System.Text.Encoding.UTF8.GetBytes(clipboardText);
                SendClipboardData("clipboard", DataChannelMessageType.ClipboardText, response);
                _logger.LogInformation("Clipboard text sent: {Length} chars", clipboardText.Length);
            }
            else
            {
                _logger.LogDebug("Clipboard is empty");
            }
            break;

        case DataChannelMessageType.ClipboardImage:
            // TODO: Implement image clipboard
            _logger.LogWarning("ClipboardImage not yet implemented");
            break;

        case DataChannelMessageType.ClipboardFiles:
            // TODO: Implement file list clipboard
            _logger.LogWarning("ClipboardFiles not yet implemented");
            break;

        default:
            _logger.LogDebug("Unsupported clipboard message type {Type}", msgType);
    }

    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to handle clipboard message: {Type}", msgType);
    }
}

private void HandleSynergyMessage(byte[] data)
{
    if (_synergyManager == null)
    {
        _logger.LogDebug("Synergy manager not available, ignoring synergy message");
        return;
    }

    try
    {
        // Parse the synergy protocol message
        // Format: version(1) + type(1) + payloadLength(4) + messageId(36) + payload
        if (data.Length < 42)
        {
            _logger.LogWarning("Synergy message too short: {Length} bytes", data.Length);
            return;
        }

        var version = data[0];
        if (version != 2) // PROTOCOL_VERSION
        {
            _logger.LogWarning("Unsupported Synergy protocol version: {Version}", version);
            return;
        }

        var type = (SynergyMessageType)data[1];

        // Read payload length (big-endian)
        var payloadLength = (data[2] << 24) | (data[3] << 16) | (data[4] << 8) | data[5];

        if (data.Length < 42 + payloadLength)
        {
            _logger.LogWarning("Synergy message payload truncated: expected {Expected}, got {Actual}",
                42 + payloadLength, data.Length);
            return;
        }

        // Read message ID (36 bytes)
        var msgIdBytes = new byte[36];
        Array.Copy(data, 6, msgIdBytes, 0, 36);
        var messageId = System.Text.Encoding.UTF8.GetString(msgIdBytes, 0, 36).TrimEnd('\0');

        // Read payload
        var payloadBytes = new byte[payloadLength];
        Array.Copy(data, 42, payloadBytes, 0, payloadLength);

        _logger.LogDebug("Received Synergy message: Type={Type}, MessageId={MessageId}, PayloadLength={Length}",
            type, messageId, payloadLength);

        // Route to SynergyManager
        _ = _synergyManager.HandleMessageAsync(type, payloadBytes, messageId);
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to handle Synergy message");
    }
}

private void HandleMeshVpnMessage(byte[] data)
{
    try
    {
        var json = System.Text.Encoding.UTF8.GetString(data);
        var msg = System.Text.Json.JsonSerializer.Deserialize<MeshVpnControlMessage>(json);
        if (msg != null)
        {
            _logger.LogDebug("Received MeshVpn control message: {Type} from {FromNodeId}", msg.Type, msg.FromNodeId);
            // Forward to MeshVpnManager via event or callback
            // This would be handled by the MeshVpnManager which subscribes to this
            MeshVpnMessageReceived?.Invoke(msg);
        }
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to handle MeshVpn message");
    }
}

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

public Task StopAsync(CancellationToken cancellationToken)
{
    _logger.LogInformation("Stopping Synergy Manager");
    Disable();
    UnregisterGlobalHotkey();
    return Task.CompletedTask;
}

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

public void Toggle()
{
    if (_isEnabled)
        Disable();
    else
        Enable();
}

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
    }
}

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

private async Task HandleCursorWarp(CursorWarpPayload warp)
{
    if (warp.TargetScreenId == _currentScreenId)
    {
        // Warp local cursor
        _inputInjector.InjectMouseMove(warp.X, warp.Y, true);
        _lastCursorPosition = new Point(warp.X, warp.Y);
        _lastCursorUpdate = DateTime.UtcNow;
    }
    await Task.CompletedTask;
}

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

private void BroadcastLayoutSync()
{
    if (_currentLayout != null)
    {
        var data = _protocol.CreateLayoutSync(_currentLayout);
        _transport.Send(data);
    }
}

private void InstallMouseHook()
{
    // For now, we use polling instead of a low-level hook
    // A full implementation would use SetWindowsHookEx with WH_MOUSE_LL
    _logger.LogDebug("Mouse tracking enabled via polling (hook not installed)");
}

private void UninstallMouseHook()
{
    // Cleanup hook if installed
    if (_hookHandle != IntPtr.Zero)
    {
        // UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
    }
}

private void RegisterGlobalHotkey()
{
    _hotkey ??= new GlobalHotkey(_logger, () =>
    {
        _logger.LogDebug("Global hotkey pressed, toggling Synergy mode");
        Toggle();
    });
    _hotkey.Start(_config.Hotkey);
}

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