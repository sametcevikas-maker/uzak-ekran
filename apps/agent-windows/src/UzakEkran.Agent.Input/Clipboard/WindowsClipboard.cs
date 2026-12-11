using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>Reads, writes and watches the local clipboard.</summary>
public interface IClipboardAccess : IDisposable
{
    /// <summary>
    /// Raised on a background thread when another program changes the clipboard.
    /// Changes made by <see cref="Write"/> do not raise it.
    /// </summary>
    event Action? Changed;

    /// <summary>Starts watching the clipboard. Returns false if that is not possible.</summary>
    bool Start();

    /// <summary>Stops watching the clipboard.</summary>
    void Stop();

    /// <summary>Reads the current clipboard content, or null if it can't be opened.</summary>
    ClipboardSnapshot? Read(bool includeImages, bool includeRichText);

    /// <summary>
    /// Replaces the clipboard content. When <see cref="ClipboardSnapshot.IsSecret"/>
    /// is set, the content is marked so that clipboard history and other
    /// clipboard monitors skip it.
    /// </summary>
    bool Write(ClipboardSnapshot snapshot);
}

/// <summary>
/// Win32 clipboard access. A message-only window on its own thread receives
/// WM_CLIPBOARDUPDATE, and owns the clipboard when this class writes to it, so
/// the agent's own writes can be told apart from the user's copies.
/// </summary>
public sealed class WindowsClipboard : IClipboardAccess
{
    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;
    private const uint CF_DIBV5 = 17;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CLIPBOARDUPDATE = 0x031D;
    private const uint GMEM_MOVEABLE = 0x0002;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private readonly ILogger<WindowsClipboard> _logger;
    private readonly object _lock = new();
    private readonly WndProc _wndProc;
    private Thread? _thread;
    private IntPtr _hwnd;
    private uint _fmtHtml, _fmtRtf, _fmtPng;

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Creates the clipboard accessor; call <see cref="Start"/> to begin watching.</summary>
    public WindowsClipboard(ILogger<WindowsClipboard> logger)
    {
        _logger = logger;
        _wndProc = WindowProc; // kept in a field so the GC doesn't collect the delegate
    }

    /// <inheritdoc />
    public bool Start()
    {
        lock (_lock)
        {
            if (_thread != null) return _hwnd != IntPtr.Zero;
            if (!OperatingSystem.IsWindows()) return false;

            _fmtHtml = RegisterClipboardFormat("HTML Format");
            _fmtRtf = RegisterClipboardFormat("Rich Text Format");
            _fmtPng = RegisterClipboardFormat("PNG");

            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "UzakEkranClipboard" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            if (_hwnd == IntPtr.Zero)
            {
                _thread = null;
                return false;
            }
            return true;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_lock)
        {
            if (_thread == null) return;
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            _hwnd = IntPtr.Zero;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    private void Run(ManualResetEventSlim ready)
    {
        var className = "UzakEkranClipboard_" + Environment.ProcessId;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = className
        };
        RegisterClassEx(ref wc);

        var hwnd = CreateWindowEx(0, className, string.Empty, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero || !AddClipboardFormatListener(hwnd))
        {
            _logger.LogError("Clipboard listener could not start (Win32 error {Error})", Marshal.GetLastWin32Error());
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
            ready.Set();
            return;
        }

        _hwnd = hwnd;
        ready.Set();
        _logger.LogInformation("Clipboard listener started");

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnregisterClass(className, wc.hInstance);
        _logger.LogInformation("Clipboard listener stopped");
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_CLIPBOARDUPDATE:
                // Our own writes make our window the clipboard owner.
                if (GetClipboardOwner() != hwnd)
                {
                    try { Changed?.Invoke(); }
                    catch (Exception ex) { _logger.LogError(ex, "Clipboard change handler failed"); }
                }
                return IntPtr.Zero;
            case WM_CLOSE:
                RemoveClipboardFormatListener(hwnd);
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <inheritdoc />
    public ClipboardSnapshot? Read(bool includeImages, bool includeRichText)
    {
        if (!TryOpen(IntPtr.Zero)) return null;
        try
        {
            var snapshot = new ClipboardSnapshot();
            var names = new List<string>();
            var ids = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            uint fmt = 0;
            var buffer = new StringBuilder(256);
            while ((fmt = EnumClipboardFormats(fmt)) != 0)
            {
                if (fmt < 0xC000) continue;
                buffer.Clear();
                if (GetClipboardFormatName(fmt, buffer, buffer.Capacity) > 0)
                {
                    var name = buffer.ToString();
                    names.Add(name);
                    ids[name] = fmt;
                }
            }
            snapshot.IsSecret = ClipboardSecretDetector.IsSecret(names, n => ids.TryGetValue(n, out var id) ? ReadBytes(id) : null);

            var text = ReadBytes(CF_UNICODETEXT);
            if (text != null)
            {
                var s = Encoding.Unicode.GetString(text);
                var nul = s.IndexOf('\0');
                if (nul >= 0) s = s[..nul];
                if (s.Length > 0) snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Text, Encoding.UTF8.GetBytes(s)));
            }

            if (includeRichText)
            {
                var html = ReadBytes(_fmtHtml);
                var fragment = html == null ? null : CfHtml.ToFragment(html);
                if (!string.IsNullOrEmpty(fragment))
                    snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Html, Encoding.UTF8.GetBytes(fragment)));

                var rtf = ReadBytes(_fmtRtf);
                if (rtf != null)
                {
                    var end = Array.IndexOf(rtf, (byte)0);
                    if (end != 0) snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Rtf, end > 0 ? rtf[..end] : rtf));
                }
            }

            var drop = ReadBytes(CF_HDROP);
            if (drop != null)
            {
                var paths = DropFiles.Parse(drop);
                if (paths.Count > 0)
                    snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.FileList, Encoding.UTF8.GetBytes(DropFiles.ToUriList(paths))));
            }

            if (includeImages)
            {
                var png = ReadBytes(_fmtPng);
                if (png == null)
                {
                    var dib = ReadBytes(CF_DIBV5) ?? ReadBytes(CF_DIB);
                    if (dib != null) png = ClipboardImageCodec.DibToPng(dib);
                }
                if (png != null) snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Png, png));
            }
            return snapshot;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <inheritdoc />
    public bool Write(ClipboardSnapshot snapshot)
    {
        if (snapshot.IsEmpty) return false;
        // Opening with our window makes it the owner after EmptyClipboard, which is how
        // WindowProc recognizes the resulting change notification as our own.
        if (!TryOpen(_hwnd)) return false;
        try
        {
            if (!EmptyClipboard()) return false;
            var ok = false;

            var text = ClipboardSyncProtocol.GetText(snapshot, ClipboardMime.Text);
            if (text != null) ok |= Set(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"));

            var html = ClipboardSyncProtocol.GetText(snapshot, ClipboardMime.Html);
            if (html != null) ok |= Set(_fmtHtml, [.. CfHtml.FromFragment(html), 0]);

            var rtf = snapshot.Get(ClipboardMime.Rtf);
            if (rtf != null) ok |= Set(_fmtRtf, [.. rtf.Data, 0]);

            var png = snapshot.Get(ClipboardMime.Png);
            if (png != null)
            {
                ok |= Set(_fmtPng, png.Data);
                var dib = ClipboardImageCodec.PngToDib(png.Data);
                if (dib != null) ok |= Set(CF_DIB, dib);
            }

            if (snapshot.IsSecret && ok)
            {
                var zero = new byte[4];
                Set(RegisterClipboardFormat(ClipboardSecretDetector.ExcludeFromMonitor), zero);
                Set(RegisterClipboardFormat(ClipboardSecretDetector.CanIncludeInHistory), zero);
                Set(RegisterClipboardFormat(ClipboardSecretDetector.CanUploadToCloud), zero);
            }
            return ok;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static bool TryOpen(IntPtr owner)
    {
        // Another program may hold the clipboard briefly right after a change.
        for (var i = 0; i < 10; i++)
        {
            if (OpenClipboard(owner)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    private bool Set(uint format, byte[] data)
    {
        if (format == 0) return false;
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)Math.Max(1, data.Length));
        if (h == IntPtr.Zero) return false;
        var p = GlobalLock(h);
        if (p == IntPtr.Zero)
        {
            GlobalFree(h);
            return false;
        }
        Marshal.Copy(data, 0, p, data.Length);
        GlobalUnlock(h);
        if (SetClipboardData(format, h) == IntPtr.Zero)
        {
            _logger.LogWarning("SetClipboardData failed for format {Format} (Win32 error {Error})", format, Marshal.GetLastWin32Error());
            GlobalFree(h);
            return false;
        }
        // The clipboard owns the memory now; it must not be freed here.
        return true;
    }

    private static byte[]? ReadBytes(uint format)
    {
        if (format == 0 || !IsClipboardFormatAvailable(format)) return null;
        var h = GetClipboardData(format);
        if (h == IntPtr.Zero) return null;
        var size = (long)GlobalSize(h);
        if (size <= 0 || size > int.MaxValue) return null;
        var p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(p, bytes, 0, (int)size);
            return bytes;
        }
        finally
        {
            GlobalUnlock(h);
        }
    }

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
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

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMessage msg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMessage msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref NativeMessage msg);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClipboardFormatName(uint format, StringBuilder name, int maxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr hMem);
}
