using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// The mouse, keyboard and monitors of a Windows computer. Low-level hooks see every mouse
/// and key event before Windows acts on it and can keep it from Windows. They run on a
/// thread of their own, which must answer quickly: the whole computer's mouse waits for it.
/// </summary>
public sealed unsafe class WindowsKvmComputer : IKvmComputer, IDisposable
{
    /// <summary>
    /// Windows drops a hook that once answered too slowly and tells nobody, so they are
    /// set again this often (ms).
    /// </summary>
    private const uint RenewMs = 10_000;

    private readonly ILogger<WindowsKvmComputer> _logger;
    private readonly bool _injectedToo;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ManualResetEventSlim _started = new();
    // Fields, so that they are not collected while Windows calls them.
    private readonly HookProc _mouseProc;
    private readonly HookProc _keyboardProc;
    private readonly WndProc _windowProc = OnWindow;
    private Thread? _thread;
    private uint _threadId;
    private nint _mouseHook;
    private nint _keyboardHook;
    private nint _window;
    private volatile KvmController? _controller;
    private readonly object _startLock = new();

    /// <param name="logger">The log.</param>
    /// <param name="injectedToo">Also takes injected input for a person's: only for tests.</param>
    public WindowsKvmComputer(ILogger<WindowsKvmComputer> logger, bool injectedToo = false)
    {
        _logger = logger;
        _injectedToo = injectedToo;
        _mouseProc = OnMouse;
        _keyboardProc = OnKeyboard;
    }

    /// <inheritdoc />
    public (int X, int Y) Cursor => GetCursorPos(out var at) ? (at.X, at.Y) : (0, 0);

    /// <inheritdoc />
    public bool ButtonDown => new ushort[] { 1, 2, 4, 5, 6 }.Any(KeyDown);

    /// <inheritdoc />
    public bool KeyDown(ushort virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <inheritdoc />
    public void Listen(KvmController? controller)
    {
        lock (_startLock)
        {
            if (controller == _controller) return;
            _controller = controller;
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "KVM hooks", Priority = ThreadPriority.Highest };
                _thread.Start();
                _started.Wait();
            }
        }
        OnHookThread(Renew);
    }

    /// <inheritdoc />
    public (bool Usable, ScreenMap Screens) Look()
    {
        var before = SetThreadDpiAwarenessContext(PerMonitorAware);
        try
        {
            var screens = new List<ScreenRect>();
            EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
            {
                var info = new MONITORINFO { Size = sizeof(MONITORINFO) };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var r = info.Monitor;
                    screens.Add(new ScreenRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.Flags & 1) != 0));
                }
                return true;
            }, 0);
            return (DesktopTakesInput(), new ScreenMap(screens));
        }
        finally
        {
            SetThreadDpiAwarenessContext(before);
        }
    }

    /// <inheritdoc />
    public void HideCursor() => OnHookThread(() =>
    {
        // A window of one pixel under the cursor that shows none. Windows keeps other
        // programs from hiding it everywhere.
        var (x, y) = (GetSystemMetrics(0) / 2, GetSystemMetrics(1) / 2);
        SetWindowPos(_window, HwndTopmost, x, y, 1, 1, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        SetCursorPos(x, y);
    });

    /// <inheritdoc />
    public void ShowCursor(int x, int y) => OnHookThread(() =>
    {
        ShowWindow(_window, 0);
        SetCursorPos(x, y);
    });

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_startLock)
        {
            _controller = null;
            if (_thread == null) return;
            PostThreadMessage(_threadId, WM_QUIT, 0, 0);
            _thread.Join(2000);
            _thread = null;
        }
    }

    /// <summary>The sign-in screen and the administrator prompt are desktops of their own.</summary>
    private static bool DesktopTakesInput()
    {
        var desktop = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (desktop == 0) return false;
        try
        {
            var name = stackalloc char[64];
            return GetUserObjectInformation(desktop, UOI_NAME, name, 64 * sizeof(char), out _)
                && new string(name).Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    /// <summary>At once when this is the hooks' thread, else as soon as it gets to it.</summary>
    private void OnHookThread(Action action)
    {
        if (GetCurrentThreadId() == _threadId)
        {
            action();
            return;
        }
        _work.Enqueue(action);
        PostThreadMessage(_threadId, WM_APP, 0, 0);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        SetThreadDpiAwarenessContext(PerMonitorAware);
        PeekMessage(out _, 0, 0, 0, 0); // makes the queue that the others post to
        var windowClass = new WNDCLASSEX
        {
            Size = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_windowProc),
            Instance = GetModuleHandle(null),
            ClassName = "UzakEkranNoCursor",
        };
        RegisterClassEx(ref windowClass);
        _window = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, windowClass.ClassName, null, WS_POPUP, 0, 0, 1, 1, 0, 0, windowClass.Instance, 0);
        if (_window == 0) _logger.LogWarning("The cursor stays visible while it is on another computer: {Error}", new Win32Exception().Message);
        SetTimer(0, 0, RenewMs, 0);
        _started.Set();

        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            if (message.Message == WM_TIMER && message.Window == 0) Renew();
            else if (message.Message == WM_APP)
            {
                while (_work.TryDequeue(out var action)) action();
            }
            else DispatchMessage(ref message);
        }
        _controller = null;
        Renew();
        DestroyWindow(_window);
    }

    /// <summary>Sets the hooks (again), or removes them when nobody listens.</summary>
    private void Renew()
    {
        var (mouse, keyboard) = (_mouseHook, _keyboardHook);
        (_mouseHook, _keyboardHook) = (0, 0);
        if (_controller != null)
        {
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
            _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, GetModuleHandle(null), 0);
            if (_mouseHook == 0 || _keyboardHook == 0) _logger.LogWarning("The mouse cannot leave this computer: {Error}", new Win32Exception().Message);
        }
        if (mouse != 0) UnhookWindowsHookEx(mouse);
        if (keyboard != 0) UnhookWindowsHookEx(keyboard);
    }

    private static nint OnWindow(nint window, uint message, nint wParam, nint lParam)
    {
        if (message != WM_SETCURSOR) return DefWindowProc(window, message, wParam, lParam);
        SetCursor(0);
        return 1;
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code == 0 && _controller is { } controller)
        {
            var e = *(MSLLHOOKSTRUCT*)data;
            // A touch screen and a pen move the cursor too, but not from where it was.
            var touch = (e.ExtraInfo & 0xFFFFFF00) == 0xFF515700;
            if (!touch && (_injectedToo || (e.Flags & LLMHF_INJECTED) == 0) && Handled(() => Mouse(controller, (int)message, e))) return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool Mouse(KvmController controller, int message, in MSLLHOOKSTRUCT e)
    {
        var data = (short)(e.MouseData >> 16);
        var x = data == 1 ? MouseButton.XButton1 : MouseButton.XButton2;
        return message switch
        {
            0x0200 => controller.Moved(e.Point.X, e.Point.Y),
            0x0201 => controller.Button(MouseButton.Left, true),
            0x0202 => controller.Button(MouseButton.Left, false),
            0x0204 => controller.Button(MouseButton.Right, true),
            0x0205 => controller.Button(MouseButton.Right, false),
            0x0207 => controller.Button(MouseButton.Middle, true),
            0x0208 => controller.Button(MouseButton.Middle, false),
            0x020B => controller.Button(x, true),
            0x020C => controller.Button(x, false),
            0x020A => controller.Wheel(data, horizontal: false),
            0x020E => controller.Wheel(data, horizontal: true),
            _ => false,
        };
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0 && _controller is { } controller)
        {
            var e = *(KBDLLHOOKSTRUCT*)data;
            if ((_injectedToo || (e.Flags & LLKHF_INJECTED) == 0) &&
                Handled(() => controller.Key((ushort)e.VirtualKey, (ushort)e.ScanCode, (e.Flags & LLKHF_EXTENDED) != 0, (e.Flags & LLKHF_UP) == 0))) return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    // An exception must not reach Windows: it would end the agent.
    private bool Handled(Func<bool> handle)
    {
        try
        {
            return handle();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mouse and keyboard crossing");
            return false;
        }
    }

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const uint LLMHF_INJECTED = 1, LLKHF_EXTENDED = 1, LLKHF_INJECTED = 0x10, LLKHF_UP = 0x80;
    private const uint WM_QUIT = 0x0012, WM_SETCURSOR = 0x0020, WM_TIMER = 0x0113, WM_APP = 0x8000;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    private const uint DESKTOP_READOBJECTS = 1;
    private const int UOI_NAME = 2;
    private static readonly nint HwndTopmost = -1;
    private static readonly nint PerMonitorAware = -4;

    private delegate nint HookProc(int code, nint message, nint data);
    private delegate nint WndProc(nint window, uint message, nint wParam, nint lParam);
    private delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int Size; public RECT Monitor; public RECT Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public POINT Point; public uint MouseData; public uint Flags; public uint Time; public nuint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint VirtualKey; public uint ScanCode; public uint Flags; public uint Time; public nuint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint Window; public uint Message; public nint WParam; public nint LParam; public uint Time; public POINT Point; public uint Private; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint Size;
        public uint Style;
        public nint WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref MSG message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint window, nint id, uint elapse, nint proc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, void* info, int length, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
