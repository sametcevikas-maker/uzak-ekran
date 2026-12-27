using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace UzakEkran.Agent.Desktop;

/// <summary>
/// The program for as long as it runs: the icon beside the clock, the window (seen or not)
/// and the call that rings. Closing the window hides it; the page goes on, so calls and
/// messages arrive.
/// </summary>
internal sealed class DesktopContext : ApplicationContext
{
    private static readonly int[] RetrySeconds = [3, 5, 10, 20, 30, 60];
    /// <summary>A page that lost its server may go on ringing: nobody lets it ring this long.</summary>
    private const int RingMs = 90_000;
    /// <summary>A new version of the page is taken after the window has been closed this long.</summary>
    private static readonly TimeSpan Unused = TimeSpan.FromMinutes(10);

    private readonly DesktopSettings _settings;
    private readonly DesktopLog _log;
    private readonly PanelFinder _finder;
    private readonly Func<Color, IPanelView> _browser;
    private readonly Func<Task<ComputerTicket?>> _ticket;
    private readonly Icon _icon = Look.AppIcon();
    private readonly NotifyIcon _tray;
    private readonly PanelWindow _window;
    private readonly CallWindow _callWindow;
    private readonly Ringtone _ringtone = new();
    private readonly Timer _retry = new();
    private readonly Timer _ringEnd = new() { Interval = RingMs };
    private readonly Timer _signedOut = new() { Interval = 60_000 };
    private readonly Timer _housekeeping = new() { Interval = 15 * 60_000 };
    private readonly Timer _identify = new();

    private IPanelView? _view;
    private PageState _state = PageState.None;
    private string? _ringing;
    /// <summary>A call that has rung long enough, or was answered here: it stays silent.</summary>
    private string? _settled;
    private Action? _balloonClicked;
    private int _failures;
    private bool _outdated;
    private bool _asking;
    private string? _pageVersion;
    private DateTime _hiddenSince = DateTime.UtcNow;

    public DesktopContext(DesktopSettings settings, DesktopLog log, PanelFinder finder, Func<Color, IPanelView> browser, Func<Task<ComputerTicket?>> ticket, bool background)
    {
        _settings = settings;
        _log = log;
        _finder = finder;
        _browser = browser;
        _ticket = ticket;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Aç", null, (_, _) => ShowWindow()).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add("Sayfayı yenile", null, (_, _) => Load());
        menu.Items.Add(new ToolStripSeparator());
        var start = new ToolStripMenuItem("Windows açılınca başlat") { CheckOnClick = true, Checked = settings.StartWithWindows };
        start.CheckedChanged += (_, _) => { settings.StartWithWindows = start.Checked; settings.Save(); };
        menu.Items.Add(start);
        menu.Items.Add("Panel adresi…", null, (_, _) => ChangeAddress());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çık", null, (_, _) => Quit());
        _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => { ShowWindow(); _balloonClicked?.Invoke(); _balloonClicked = null; };

        _window = new PanelWindow(_icon);
        _window.Dress(Look.Of(settings.Dark));
        _window.Restore(settings);
        _window.FormClosing += Closing;
        _window.Activated += FocusChanged;
        _window.Deactivate += FocusChanged;
        _ = _window.Handle; // the browser needs a window, seen or not

        _callWindow = new CallWindow(_icon);
        _callWindow.Refused += () => Settle(PageState.Refuse);
        _callWindow.Answered += video =>
        {
            Settle(call => PageState.Answer(call, video));
            ShowWindow();
        };

        _retry.Tick += (_, _) => Load();
        _ringEnd.Tick += (_, _) => Settle(null);
        _signedOut.Tick += (_, _) => RemindToSignIn();
        _housekeeping.Tick += async (_, _) => await RefreshAsync();
        _housekeeping.Start();
        _identify.Tick += async (_, _) => await IdentifyAsync();
        SystemEvents.SessionEnding += SessionEnds;

        var wasOpen = settings is { Running: true, Open: true };
        settings.Running = true;
        settings.Save();
        ShowState();
        Load();
        if (!background || wasOpen) ShowWindow();
    }

    internal PanelWindow Window => _window;
    internal CallWindow CallWindow => _callWindow;
    internal NotifyIcon Tray => _tray;
    internal bool Rings => _ringing is not null;
    internal string LastTold { get; private set; } = "";

    // ---- the window

    public void ShowWindow()
    {
        _window.BringUp();
        _hiddenSince = DateTime.MaxValue;
        if (_settings.Open) return;
        _settings.Open = true;
        _settings.Save();
    }

    private void Closing(object? sender, FormClosingEventArgs e)
    {
        _window.Remember(_settings);
        if (e.CloseReason != CloseReason.UserClosing)
        {
            _settings.Save();
            return;
        }
        e.Cancel = true;
        if (_state.Busy)
        {
            _window.WindowState = FormWindowState.Minimized;
            Tell("Bağlantı sürüyor", "Toplantı ya da uzak ekran açık olduğu için pencere yalnız küçültüldü.", ShowWindow);
            return;
        }
        _window.Hide();
        _hiddenSince = DateTime.UtcNow;
        if (!_settings.TrayExplained) Tell("Uzak Ekran çalışmayı sürdürüyor", "Aramalar çalar, mesajlar haber verilir. Kapatmak için saatin yanındaki simgeye sağ tıklayıp Çık'ı seçin.", null);
        _settings.TrayExplained = true;
        _settings.Open = false;
        _settings.Save();
    }

    private void Quit()
    {
        if (_state.Busy && MessageBox.Show(_window, "Toplantı ya da uzak ekran açık. Yine de çıkılsın mı?", "Uzak Ekran", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _window.Remember(_settings);
        Stopped();
        ExitThread();
    }

    private void SessionEnds(object sender, SessionEndingEventArgs e) => Stopped();

    /// <summary>Notes that the program was not cut off, so that the next start is a quiet one.</summary>
    private void Stopped()
    {
        _settings.Running = _settings.Open = false;
        _settings.Save();
    }

    private void ChangeAddress()
    {
        if (_asking) return;
        _asking = true;
        using var ask = new AddressWindow(_icon, _finder, _settings.PanelUrl, Look.Of(_settings.Dark));
        var answered = ask.ShowDialog() == DialogResult.OK;
        _asking = false;
        if (!answered) return;
        _settings.PanelUrl = ask.Panel!.AbsoluteUri;
        _settings.Save();
        Load();
        ShowWindow();
    }

    // ---- the page

    /// <summary>Opens the panel from the start, in a new browser if there is none.</summary>
    private async void Load()
    {
        _retry.Stop();
        Said(null);
        _window.ShowMessage("Uzak Ekran açılıyor…", "");
        if (_outdated || _view is null)
        {
            _outdated = false;
            _view?.Dispose();
            _view = NewView();
        }
        var view = _view;
        var panel = new Uri(_settings.PanelUrl);
        try
        {
            await view.OpenAsync(panel);
        }
        catch (BrowserMissingException)
        {
            _log.Write("WebView2 yok");
            _window.ShowMessage("Bir Windows bileşeni eksik", "Panel, Microsoft Edge WebView2 ile gösterilir. Kurduktan sonra yeniden deneyin.",
                ("İndir", () => OpenAddress("https://go.microsoft.com/fwlink/p/?LinkId=2124703")), ("Yeniden dene", Load));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException or UnauthorizedAccessException)
        {
            if (view != _view) return; // another load has replaced it
            _log.Write($"Tarayıcı başlamadı: {e}");
            _view = null;
            view.Dispose();
            Retry("Tarayıcı bileşeni başlatılamadı.");
        }
    }

    private IPanelView NewView()
    {
        var view = _browser(Look.Of(_settings.Dark).Back);
        // Whatever a replaced browser still says is about a page that is gone.
        void On(Action act) { if (view == _view) act(); }
        view.Message += json => On(() => { if (PageState.Parse(json) is { } state) Said(state); });
        view.Notified += n => On(() => Tell(n.Title, n.Body, n.Clicked));
        view.Leaving += () => On(() => Said(null));
        view.Loaded += () => On(Arrived);
        view.Failed += reason => On(() => Retry(reason));
        view.FullScreenChanged += on => On(() => _window.SetFullScreen(on));
        view.Ended += end => On(() =>
        {
            _outdated = true;
            if (end == ViewEnd.Crashed) Retry("Tarayıcı bileşeni durdu.");
        });
        _window.SetPage(view.Control);
        return view;
    }

    private async void Arrived()
    {
        _failures = 0;
        _window.ShowPage();
        _pageVersion = await _finder.VersionAsync(new Uri(_settings.PanelUrl));
    }

    private void Retry(string reason)
    {
        Said(null);
        _window.SetFullScreen(false);
        var seconds = RetrySeconds[Math.Min(_failures++, RetrySeconds.Length - 1)];
        _log.Write($"{reason} {seconds} sn sonra yeniden denenecek.");
        _window.ShowMessage("Panele ulaşılamıyor", $"{reason}\nKendiliğinden yeniden denenir.", ("Şimdi dene", Load), ("Panel adresi", ChangeAddress));
        _retry.Interval = seconds * 1000;
        _retry.Start();
    }

    /// <summary>
    /// This window may stay open for weeks. While nobody uses it, it takes the panel's new
    /// version, or the browser's.
    /// </summary>
    private async Task RefreshAsync()
    {
        bool MayReload() => !_window.Visible && DateTime.UtcNow - _hiddenSince > Unused && !_state.Busy && _state.Call is null && !_retry.Enabled;
        if (!MayReload()) return;
        var now = await _finder.VersionAsync(new Uri(_settings.PanelUrl));
        if (!MayReload() || !_outdated && (now is null || _pageVersion is null || now == _pageVersion)) return;
        _log.Write(_outdated ? "Tarayıcının yeni sürümüne geçiliyor" : "Panelin yeni sürümü yükleniyor");
        Load();
    }

    /// <summary>The page has said how things are; null when it is gone.</summary>
    private void Said(PageState? page)
    {
        var before = _state;
        var state = _state = page ?? PageState.None;
        if (page is not null && page.Dark != _settings.Dark)
        {
            _settings.Dark = page.Dark;
            _settings.Save();
            _window.Dress(Look.Of(page.Dark));
        }
        // A page that has just loaded may only be reading who it belongs to.
        if (page is { SignedIn: false }) _signedOut.Start();
        else _signedOut.Stop();
        if (!state.SignedIn) _identify.Stop();
        else if (!before.SignedIn) _ = IdentifyAsync();
        if (before.Unread != state.Unread || before.SignedIn != state.SignedIn) ShowState();
        Ring(state.Call);
    }

    /// <summary>
    /// Tells the page which computer this is, so that others see who is signed in here. Again
    /// from time to time: the server may not have been reached, or somebody else have used it since.
    /// </summary>
    private async Task IdentifyAsync()
    {
        _identify.Stop();
        var ticket = await _ticket();
        if (!_state.SignedIn) return;
        if (ticket is not null) _view?.Post(ticket.ToJson());
        // With Windows this program may start before the agent does.
        _identify.Interval = ticket is null ? 60_000 : 15 * 60_000;
        _identify.Start();
    }

    /// <summary>Nobody could call unnoticed: without an account nothing rings.</summary>
    internal void RemindToSignIn()
    {
        _signedOut.Stop();
        if (!_window.Visible) Tell("Giriş yapılmadı", "Aramaların çalması ve mesajların haber verilmesi için Uzak Ekran'a giriş yapın.", ShowWindow);
    }

    private void ShowState()
    {
        var old = _tray.Icon;
        _tray.Icon = Look.TrayIcon(_icon, _state.Unread > 0);
        old?.Dispose();
        _tray.Text = "Uzak Ekran" + (!_state.SignedIn ? ": giriş yapılmadı" : _state.Unread > 0 ? $": {_state.Unread} okunmamış mesaj" : "");
        _window.Text = _state.Unread > 0 ? $"({_state.Unread}) Uzak Ekran" : "Uzak Ekran";
    }

    /// <summary>A notification beside the clock.</summary>
    private void Tell(string title, string body, Action? clicked)
    {
        _balloonClicked = clicked;
        LastTold = title;
        // Windows takes neither an empty text nor a long one.
        _tray.ShowBalloonTip(10_000, Short(title, 60), body.Length == 0 ? " " : Short(body, 250), ToolTipIcon.None);
    }

    private static string Short(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private void OpenAddress(string address)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            _log.Write($"Adres açılamadı: {e.Message}");
        }
    }

    // ---- calls

    private void Ring(IncomingCall? call)
    {
        if (call?.Id == _settled) call = null;
        else if (call is not null) _settled = null;
        if (call?.Id == _ringing) return;
        _ringing = call?.Id;
        _ringEnd.Stop();
        if (call is null)
        {
            _ringtone.Stop();
        }
        else
        {
            _log.Write("Arama çalıyor");
            _ringtone.Start();
            _ringEnd.Start();
        }
        ShowCall();
    }

    private void FocusChanged(object? sender, EventArgs e) => ShowCall();

    /// <summary>The small window, unless the page itself is in front and shows the call.</summary>
    private void ShowCall()
    {
        if (_ringing is null || _state.Call is not { } call || _window.InFront) _callWindow.Hide();
        else if (!_callWindow.Visible) _callWindow.ShowCall(call);
    }

    /// <summary>Stops ringing here, and tells the page what was decided.</summary>
    private void Settle(Func<string, string>? message)
    {
        if (_ringing is not { } call) return;
        _settled = call;
        Ring(null);
        if (message is not null) _view?.Post(message(call));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnding -= SessionEnds;
            // A window that goes loses the focus too, when there is no small window any more.
            _window.Activated -= FocusChanged;
            _window.Deactivate -= FocusChanged;
            _retry.Dispose();
            _ringEnd.Dispose();
            _signedOut.Dispose();
            _housekeeping.Dispose();
            _state = PageState.None;
            _identify.Dispose();
            _ringtone.Stop();
            _ringtone.Dispose();
            _tray.Visible = false;
            _tray.Icon?.Dispose();
            _tray.Dispose();
            _view?.Dispose();
            _callWindow.Dispose();
            _window.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
