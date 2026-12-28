using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Input;

/// <summary>
/// Windows input injection using SendInput API.
/// Supports mouse, keyboard, and touch input with high DPI awareness.
/// </summary>
public sealed class InputInjector : IDisposable, IInputInjection
{
    private readonly ILogger<InputInjector> _logger;
    private readonly InputConfig _config;
    private readonly ConcurrentQueue<InputEvent> _inputQueue = new();
    private readonly SemaphoreSlim _queueSemaphore = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _processTask;

    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="InputInjector"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="config">The input configuration.</param>
    public InputInjector(
        ILogger<InputInjector> logger,
        IOptions<InputConfig> config)
    {
        _logger = logger;
        _config = config.Value;

        if (_config.HighDpiAware)
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
            SetProcessDpiAwarenessContext(-4);
        }

        _processTask = Task.Run(ProcessInputQueueAsync, _cts.Token);
        _logger.LogInformation("Input injector initialized (HighDPI: {HighDpi})", _config.HighDpiAware);
    }

    /// <summary>
    /// Injects a mouse move event.
    /// </summary>
    /// <param name="x">X: a desktop pixel when absolute (virtual desktop, primary monitor at 0,0), else a delta.</param>
    /// <param name="y">Y: a desktop pixel when absolute, else a delta.</param>
    /// <param name="absolute">Whether coordinates are an absolute desktop position.</param>
    public void InjectMouseMove(int x, int y, bool absolute = true)
    {
        if (!_config.EnableInjection) return;

        var flags = MOUSEEVENTF_MOVE;
        if (absolute)
        {
            // SendInput's absolute coordinates are 0..65535 across the screen, not pixels.
            (x, y) = InputMapping.NormalizeAbsolute(x, y,
                GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
            flags |= MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        }

        var input = new INPUT
        {
            Type = INPUT_MOUSE,
            Data = new INPUT_UNION
            {
                Mouse = new MOUSEINPUT
                {
                    X = x,
                    Y = y,
                    MouseData = 0,
                    Flags = flags,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Injects a mouse button down event.
    /// </summary>
    /// <param name="button">The mouse button.</param>
    public void InjectMouseDown(MouseButton button)
    {
        if (!_config.EnableInjection) return;

        var flags = GetMouseDownFlags(button);

        if (flags == 0) return;

        var input = new INPUT
        {
            Type = INPUT_MOUSE,
            Data = new INPUT_UNION
            {
                Mouse = new MOUSEINPUT
                {
                    X = 0,
                    Y = 0,
                    MouseData = InputMapping.XButtonData(button),
                    Flags = flags | MOUSEEVENTF_ABSOLUTE,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Injects a mouse button up event.
    /// </summary>
    /// <param name="button">The mouse button.</param>
    public void InjectMouseUp(MouseButton button)
    {
        if (!_config.EnableInjection) return;

        var flags = GetMouseUpFlags(button);

        if (flags == 0) return;

        var input = new INPUT
        {
            Type = INPUT_MOUSE,
            Data = new INPUT_UNION
            {
                Mouse = new MOUSEINPUT
                {
                    X = 0,
                    Y = 0,
                    MouseData = InputMapping.XButtonData(button),
                    Flags = flags | MOUSEEVENTF_ABSOLUTE,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Injects a mouse wheel event.
    /// </summary>
    /// <param name="delta">Wheel delta.</param>
    /// <param name="horizontal">Whether it is the horizontal wheel (positive = right).</param>
    public void InjectMouseWheel(int delta, bool horizontal = false)
    {
        if (!_config.EnableInjection) return;

        var input = new INPUT
        {
            Type = INPUT_MOUSE,
            Data = new INPUT_UNION
            {
                Mouse = new MOUSEINPUT
                {
                    X = 0,
                    Y = 0,
                    MouseData = (uint)delta,
                    Flags = (horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL) | MOUSEEVENTF_ABSOLUTE,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Injects a key down event.
    /// </summary>
    /// <param name="virtualKey">Virtual key code.</param>
    /// <param name="scanCode">Scan code.</param>
    /// <param name="extended">Whether the key is extended.</param>
    public void InjectKeyDown(ushort virtualKey, ushort scanCode = 0, bool extended = false)
    {
        if (!_config.EnableInjection) return;

        var flags = InputMapping.IsKeyOnly(virtualKey) ? 0 : KEYEVENTF_SCANCODE;
        if (extended || InputMapping.IsExtendedKey(virtualKey)) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            Type = INPUT_KEYBOARD,
            Data = new INPUT_UNION
            {
                Keyboard = new KEYBDINPUT
                {
                    VirtualKey = virtualKey,
                    ScanCode = scanCode != 0 ? scanCode : MapVirtualKey(virtualKey, MAPVK_VK_TO_VSC),
                    Flags = flags,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Injects a key up event.
    /// </summary>
    /// <param name="virtualKey">Virtual key code.</param>
    /// <param name="scanCode">Scan code.</param>
    /// <param name="extended">Whether the key is extended.</param>
    public void InjectKeyUp(ushort virtualKey, ushort scanCode = 0, bool extended = false)
    {
        if (!_config.EnableInjection) return;

        var flags = KEYEVENTF_KEYUP | (InputMapping.IsKeyOnly(virtualKey) ? 0 : KEYEVENTF_SCANCODE);
        if (extended || InputMapping.IsExtendedKey(virtualKey)) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            Type = INPUT_KEYBOARD,
            Data = new INPUT_UNION
            {
                Keyboard = new KEYBDINPUT
                {
                    VirtualKey = virtualKey,
                    ScanCode = scanCode != 0 ? scanCode : MapVirtualKey(virtualKey, MAPVK_VK_TO_VSC),
                    Flags = flags,
                    Time = 0,
                    ExtraInfo = IntPtr.Zero
                }
            }
        };

        QueueInput(input);
    }

    /// <summary>
    /// Releases the Shift, Ctrl, Alt and Windows keys that Windows still counts as held.
    /// An injected key-down without its key-up (a panel that lost focus, an agent that
    /// stopped mid-press) stays down until a key-up comes, even across agent restarts, and
    /// turns every later key into a shortcut. Returns how many keys were released.
    /// </summary>
    public int ReleaseStuckModifiers()
    {
        if (!_config.EnableInjection) return 0;

        var released = 0;
        foreach (var (virtualKey, scanCode, extended) in InputMapping.Modifiers)
        {
            if ((GetAsyncKeyState(virtualKey) & 0x8000) != 0)
            {
                InjectKeyUp(virtualKey, scanCode, extended);
                released++;
            }
        }
        return released;
    }

    /// <summary>
    /// Injects text using Unicode input.
    /// </summary>
    /// <param name="text">Text to inject.</param>
    public void InjectText(string text)
    {
        if (!_config.EnableInjection || string.IsNullOrEmpty(text)) return;

        // Use Unicode input for proper Turkish character support
        foreach (char c in text)
        {
            var input = new INPUT
            {
                Type = INPUT_KEYBOARD,
                Data = new INPUT_UNION
                {
                    Keyboard = new KEYBDINPUT
                    {
                        VirtualKey = 0,
                        ScanCode = (ushort)c,
                        Flags = KEYEVENTF_UNICODE,
                        Time = 0,
                        ExtraInfo = IntPtr.Zero
                    }
                }
            };
            QueueInput(input);

            // Key up
            input.Data.Keyboard.Flags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
            QueueInput(input);
        }
    }

    /// <summary>
    /// Injects a key press (down and up).
    /// </summary>
    /// <param name="virtualKey">Virtual key code.</param>
    /// <param name="scanCode">Scan code.</param>
    /// <param name="extended">Whether the key is extended.</param>
    /// <param name="delayMs">Delay between down and up in milliseconds.</param>
    public void InjectKeyPress(ushort virtualKey, ushort scanCode = 0, bool extended = false, int delayMs = 50)
    {
        InjectKeyDown(virtualKey, scanCode, extended);
        Thread.Sleep(delayMs);
        InjectKeyUp(virtualKey, scanCode, extended);
    }

    /// <summary>
    /// Injects a hotkey combination.
    /// </summary>
    /// <param name="modifiers">Modifier keys.</param>
    /// <param name="key">Main key.</param>
    public void InjectHotkey(ushort[] modifiers, ushort key)
    {
        if (!_config.EnableInjection) return;

        // Press modifiers
        foreach (var mod in modifiers)
        {
            InjectKeyDown(mod);
        }

        // Press key
        InjectKeyDown(key);
        Thread.Sleep(20);
        InjectKeyUp(key);

        // Release modifiers in reverse order
        for (int i = modifiers.Length - 1; i >= 0; i--)
        {
            InjectKeyUp(modifiers[i]);
        }
    }

    /// <summary>
    /// Sets the clipboard text on the remote machine.
    /// </summary>
    /// <param name="text">Text to set on clipboard.</param>
    public void SetClipboardText(string text)
    {
        if (!_config.EnableInjection || string.IsNullOrEmpty(text)) return;

        try
        {
            // Open clipboard
            if (!OpenClipboard(IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogWarning("Failed to open clipboard: {Error}", error);
                return;
            }

            try
            {
                // Empty clipboard
                EmptyClipboard();

                // Allocate global memory for text
                var bytes = System.Text.Encoding.Unicode.GetBytes(text + '\0');
                var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (uint)bytes.Length);
                if (hGlobal == IntPtr.Zero)
                {
                    _logger.LogWarning("Failed to allocate global memory for clipboard");
                    return;
                }

                try
                {
                    // Lock and copy data
                    var ptr = GlobalLock(hGlobal);
                    if (ptr != IntPtr.Zero)
                    {
                        Marshal.Copy(bytes, 0, ptr, bytes.Length);
                        GlobalUnlock(hGlobal);

                        // Set clipboard data (CF_UNICODETEXT = 13)
                        if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                        {
                            var error = Marshal.GetLastWin32Error();
                            _logger.LogWarning("Failed to set clipboard data: {Error}", error);
                        }
                        else
                        {
                            _logger.LogInformation("Clipboard text set successfully ({Length} chars)", text.Length);
                        }
                    }
                }
                finally
                {
                    GlobalFree(hGlobal);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set clipboard text");
        }
    }

    /// <summary>
    /// Gets the clipboard text from the remote machine.
    /// </summary>
    public string GetClipboardText()
    {
        if (!_config.EnableInjection) return string.Empty;

        try
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                return string.Empty;
            }

            try
            {
                var hGlobal = GetClipboardData(CF_UNICODETEXT);
                if (hGlobal == IntPtr.Zero)
                {
                    return string.Empty;
                }

                var ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero)
                {
                    return string.Empty;
                }

                try
                {
                    // Read the Unicode string
                    var length = 0;
                    while (Marshal.ReadInt16(ptr, length * 2) != 0)
                    {
                        length++;
                    }
                    var bytes = new byte[length * 2];
                    Marshal.Copy(ptr, bytes, 0, bytes.Length);
                    return System.Text.Encoding.Unicode.GetString(bytes, 0, bytes.Length - 2); // Remove null terminator
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get clipboard text");
            return string.Empty;
        }
    }

    /// <summary>
    /// Injects a key down event (IInputInjection compatible signature).
    /// </summary>
    public void InjectKeyDown(int keyCode, int scanCode = 0, bool extended = false)
    {
        InjectKeyDown((ushort)keyCode, (ushort)scanCode, extended);
    }

    /// <summary>
    /// Injects a key up event (IInputInjection compatible signature).
    /// </summary>
    public void InjectKeyUp(int keyCode, int scanCode = 0, bool extended = false)
    {
        InjectKeyUp((ushort)keyCode, (ushort)scanCode, extended);
    }

    /// <summary>
    /// Sets the clipboard text asynchronously.
    /// </summary>
    public Task SetClipboardTextAsync(string text)
    {
        SetClipboardText(text);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Gets the clipboard text asynchronously.
    /// </summary>
    public Task<string> GetClipboardTextAsync()
    {
        return Task.FromResult(GetClipboardText());
    }

    /// <summary>
    /// Sets the clipboard image asynchronously.
    /// </summary>
    public Task SetClipboardImageAsync(byte[] imageData)
    {
        // TODO: Implement clipboard image support
        _logger.LogWarning("SetClipboardImageAsync not yet implemented");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Gets the clipboard image asynchronously.
    /// </summary>
    public Task<byte[]?> GetClipboardImageAsync()
    {
        // TODO: Implement clipboard image support
        _logger.LogWarning("GetClipboardImageAsync not yet implemented");
        return Task.FromResult<byte[]?>(null);
    }

    /// <summary>
    /// Gets input injection statistics.
    /// </summary>
    public InputStatistics GetStatistics()
    {
        return new InputStatistics
        {
            MouseEventsInjected = 0,
            KeyboardEventsInjected = 0,
            ClipboardOperations = 0,
            AverageInjectionLatencyUs = 0,
            FailedInjections = 0
        };
    }

    /// <summary>
    /// Injects a key press (down and up) with IInputInjection compatible signature.
    /// </summary>
    public void InjectKeyPress(int keyCode, int scanCode = 0, bool extended = false, int delayMs = 50)
    {
        InjectKeyPress((ushort)keyCode, (ushort)scanCode, extended, delayMs);
    }

    /// <summary>
    /// Injects a hotkey combination with IInputInjection compatible signature.
    /// </summary>
    public void InjectHotkey(int[] modifiers, int key)
    {
        InjectHotkey(Array.ConvertAll(modifiers, m => (ushort)m), (ushort)key);
    }

    private uint GetMouseDownFlags(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTDOWN,
            MouseButton.Right => MOUSEEVENTF_RIGHTDOWN,
            MouseButton.Middle => MOUSEEVENTF_MIDDLEDOWN,
            MouseButton.XButton1 or MouseButton.XButton2 => MOUSEEVENTF_XDOWN,
            _ => 0
        };
    }

    private uint GetMouseUpFlags(MouseButton button)
    {
        return button switch
        {
            MouseButton.Left => MOUSEEVENTF_LEFTUP,
            MouseButton.Right => MOUSEEVENTF_RIGHTUP,
            MouseButton.Middle => MOUSEEVENTF_MIDDLEUP,
            MouseButton.XButton1 or MouseButton.XButton2 => MOUSEEVENTF_XUP,
            _ => 0
        };
    }

    private void QueueInput(INPUT input)
    {
        if (_inputQueue.Count >= _config.MaxQueueSize)
        {
            _logger.LogWarning("Input queue full, dropping input");
            return;
        }

        _inputQueue.Enqueue(new InputEvent { Input = input, Timestamp = DateTime.UtcNow });
        _queueSemaphore.Release();
    }

    private async Task ProcessInputQueueAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            await _queueSemaphore.WaitAsync(_cts.Token);

            if (_inputQueue.TryDequeue(out var inputEvent))
            {
                try
                {
                    var inputs = new[] { inputEvent.Input };
                    var result = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
                    if (result == 0)
                    {
                        var error = Marshal.GetLastWin32Error();
                        _logger.LogWarning("SendInput failed with error: {Error}", error);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing input");
                }
            }
        }
    }

    /// <summary>
    /// Disposes the input injector.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();
        _queueSemaphore.Release(); // Unblock the queue
        _processTask.Wait(TimeSpan.FromSeconds(2));

        _queueSemaphore.Dispose();
        _cts.Dispose();
    }

    // P/Invoke declarations
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint INPUT_HARDWARE = 2;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    private const uint MAPVK_VK_TO_VSC = 0;

    // Clipboard constants
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(int value);

    // Clipboard P/Invoke
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, uint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public INPUT_UNION Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint Msg;
        public ushort ParamL;
        public ushort ParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort MapVirtualKey(uint uCode, uint uMapType);

    private class InputEvent
    {
        public INPUT Input { get; set; }
        public DateTime Timestamp { get; set; }
    }
}