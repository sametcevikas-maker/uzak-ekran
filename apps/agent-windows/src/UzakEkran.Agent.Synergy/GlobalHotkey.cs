using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Synergy.Models;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// System-wide hotkey that runs on its own message-loop thread.
/// </summary>
/// <remarks>
/// Win32 posts WM_HOTKEY to the queue of the thread that called RegisterHotKey,
/// so registration, the message loop and unregistration all happen on one
/// dedicated thread. Stopping posts WM_QUIT to that thread.
/// </remarks>
public sealed class GlobalHotkey : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_QUIT = 0x0012;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int HotkeyId = 0x9E5F;

    private readonly ILogger _logger;
    private readonly Action _onPressed;
    private readonly object _lock = new();
    private Thread? _thread;
    private uint _threadId;

    /// <summary>Creates a hotkey that calls <paramref name="onPressed"/> when pressed.</summary>
    public GlobalHotkey(ILogger logger, Action onPressed)
    {
        _logger = logger;
        _onPressed = onPressed;
    }

    /// <summary>True while the hotkey is registered with Windows.</summary>
    public bool IsRegistered { get; private set; }

    /// <summary>
    /// Registers the hotkey. Returns false when the key is invalid, another
    /// program already owns the combination, or the OS is not Windows.
    /// </summary>
    public bool Start(HotkeyConfig config)
    {
        lock (_lock)
        {
            if (_thread != null) return IsRegistered;
            if (!OperatingSystem.IsWindows()) return false;

            if (!TryParse(config, out var modifiers, out var vk))
            {
                _logger.LogError("Invalid hotkey: {Modifiers}+{Key}", string.Join("+", config.Modifiers), config.Key);
                return false;
            }

            using var ready = new ManualResetEventSlim(false);
            var registered = false;
            _thread = new Thread(() => Run(modifiers, vk, config, ready, ok => registered = ok))
            {
                IsBackground = true,
                Name = "UzakEkranHotkey"
            };
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));

            IsRegistered = registered;
            if (!registered)
            {
                _thread.Join(TimeSpan.FromSeconds(1));
                _thread = null;
            }
            return registered;
        }
    }

    /// <summary>Unregisters the hotkey and stops its thread.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_thread == null) return;
            if (_threadId != 0)
            {
                PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            _thread.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            _threadId = 0;
            IsRegistered = false;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void Run(uint modifiers, uint vk, HotkeyConfig config, ManualResetEventSlim ready, Action<bool> report)
    {
        _threadId = GetCurrentThreadId();

        // hWnd = NULL: WM_HOTKEY goes to this thread's message queue.
        if (!RegisterHotKey(IntPtr.Zero, HotkeyId, modifiers | MOD_NOREPEAT, vk))
        {
            var error = Marshal.GetLastWin32Error();
            _logger.LogError("Failed to register hotkey {Modifiers}+{Key} (Win32 error {Error}); another program may own it",
                string.Join("+", config.Modifiers), config.Key, error);
            report(false);
            ready.Set();
            return;
        }

        report(true);
        ready.Set();
        _logger.LogInformation("Global hotkey registered: {Modifiers}+{Key}", string.Join("+", config.Modifiers), config.Key);

        try
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_HOTKEY && msg.wParam == (IntPtr)HotkeyId)
                {
                    try
                    {
                        _onPressed();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Hotkey handler failed");
                    }
                }
            }
        }
        finally
        {
            UnregisterHotKey(IntPtr.Zero, HotkeyId);
            _logger.LogInformation("Global hotkey unregistered");
        }
    }

    /// <summary>Converts a hotkey config into Win32 modifier flags and a virtual-key code.</summary>
    public static bool TryParse(HotkeyConfig config, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        foreach (var mod in config.Modifiers)
        {
            modifiers |= mod.ToLowerInvariant() switch
            {
                "ctrl" or "control" => MOD_CONTROL,
                "alt" => MOD_ALT,
                "shift" => MOD_SHIFT,
                "meta" or "win" => MOD_WIN,
                _ => 0
            };
        }

        vk = ParseKey(config.Key);
        return vk != 0 && modifiers != 0;
    }

    private static uint ParseKey(string key)
    {
        var k = key.Trim().ToUpperInvariant();
        if (k.Length == 1 && ((k[0] >= 'A' && k[0] <= 'Z') || (k[0] >= '0' && k[0] <= '9')))
        {
            return k[0];
        }
        if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k[1..], out var f) && f >= 1 && f <= 24)
        {
            return (uint)(0x70 + f - 1);
        }
        return k switch
        {
            "ESCAPE" or "ESC" => 0x1B,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" => 0x0D,
            "SCROLLLOCK" => 0x91,
            "PAUSE" => 0x13,
            _ => 0
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMessage lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
