using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace UzakEkran.Agent.Desktop;

/// <summary>The panel in Microsoft Edge WebView2, the browser that Windows brings and updates.</summary>
internal sealed class WebPanelView : IPanelView
{
    /// <summary>What the panel may use without asking: this window exists for nothing else.</summary>
    private static readonly CoreWebView2PermissionKind[] Granted =
    [
        CoreWebView2PermissionKind.Microphone,
        CoreWebView2PermissionKind.Camera,
        CoreWebView2PermissionKind.Notifications,
        CoreWebView2PermissionKind.ClipboardRead,
        CoreWebView2PermissionKind.Autoplay,
        CoreWebView2PermissionKind.MultipleAutomaticDownloads,
    ];

    /// <summary>
    /// The panel's server is in the local network. Browsers before version 159 do not know these
    /// kinds and stop when they are stored, so they are granted only when a browser asks.
    /// </summary>
    private static readonly CoreWebView2PermissionKind[] GrantedWhenAsked =
        [.. Granted, CoreWebView2PermissionKind.LocalNetwork, CoreWebView2PermissionKind.LoopbackNetwork];

    private readonly WebView2 _web;
    private readonly DesktopLog _log;
    private readonly string _dataFolder;
    private Uri _panel = new("about:blank");

    public WebPanelView(string dataFolder, Color background, DesktopLog log)
    {
        _dataFolder = dataFolder;
        _log = log;
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = background };
    }

    public Control Control => _web;

    public event Action<string>? Message;
    public event Action<PanelNotification>? Notified;
    public event Action? Leaving;
    public event Action? Loaded;
    public event Action<string>? Failed;
    public event Action<ViewEnd>? Ended;
    public event Action<bool>? FullScreenChanged;

    public async Task OpenAsync(Uri panel)
    {
        if (_web.CoreWebView2 is null) await StartAsync();
        _panel = panel;
        foreach (var kind in Granted)
            await _web.CoreWebView2!.Profile.SetPermissionStateAsync(kind, panel.GetLeftPart(UriPartial.Authority), CoreWebView2PermissionState.Allow);
        _web.CoreWebView2!.Navigate(panel.AbsoluteUri);
    }

    private async Task StartAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, _dataFolder, new CoreWebView2EnvironmentOptions { Language = "tr" });
            environment.NewBrowserVersionAvailable += (_, _) => Ended?.Invoke(ViewEnd.Outdated);
            await _web.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException e)
        {
            throw new BrowserMissingException(e);
        }
        var core = _web.CoreWebView2;
        _log.Write($"Tarayıcı: WebView2 {core.Environment.BrowserVersionString}");

        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        // Ctrl+F, F5 or Ctrl+P belong to the remote computer, not to a browser.
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;

        core.NavigationStarting += (_, e) =>
        {
            // Without https, files come from another port of the same server.
            if (PanelAddress.OriginOf(e.Uri)?.Host == _panel.Host) return;
            e.Cancel = true;
            OpenOutside(e.Uri);
        };
        // A download begins like a page, but the page that is there stays: only this event tells them apart.
        ulong shown = 0;
        core.ContentLoading += (_, e) =>
        {
            shown = e.NavigationId;
            Leaving?.Invoke();
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId != shown) return;
            if (e.IsSuccess && e.HttpStatusCode < 500) Loaded?.Invoke();
            else Failed?.Invoke(Reason(e));
        };
        core.NewWindowRequested += (_, e) =>
        {
            // The panel opens an empty window first and gives it a file's address later.
            if (e.Uri is "" or "about:blank" || PanelAddress.IsAt(_panel, e.Uri)) return;
            e.Handled = true;
            if (e.IsUserInitiated) OpenOutside(e.Uri);
        };
        core.PermissionRequested += (_, e) =>
        {
            if (!PanelAddress.IsAt(_panel, e.Uri)) e.State = CoreWebView2PermissionState.Deny;
            else if (GrantedWhenAsked.Contains(e.PermissionKind)) e.State = CoreWebView2PermissionState.Allow;
        };
        core.WebMessageReceived += (_, e) =>
        {
            if (PanelAddress.IsAt(_panel, e.Source)) Message?.Invoke(e.WebMessageAsJson);
        };
        core.NotificationReceived += (_, e) =>
        {
            e.Handled = true;
            if (!PanelAddress.IsAt(_panel, e.SenderOrigin)) return;
            var notification = e.Notification;
            notification.ReportShown();
            Notified?.Invoke(new PanelNotification(notification.Title, notification.Body, notification.ReportClicked));
        };
        core.ContainsFullScreenElementChanged += (_, _) => FullScreenChanged?.Invoke(core.ContainsFullScreenElement);
        core.ProcessFailed += (_, e) =>
        {
            _log.Write($"Tarayıcı süreci durdu: {e.ProcessFailedKind}, {e.Reason}");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited) Ended?.Invoke(ViewEnd.Crashed);
            else if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
        };
    }

    public void Reload() => _web.CoreWebView2?.Reload();

    public void Post(string json) => _web.CoreWebView2?.PostWebMessageAsJson(json);

    /// <summary>Opens an address in the person's own browser; nothing but web pages.</summary>
    private void OpenOutside(string address)
    {
        if (PanelAddress.OriginOf(address) is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            _log.Write($"Adres tarayıcıda açılamadı: {e.Message}");
        }
    }

    private static string Reason(CoreWebView2NavigationCompletedEventArgs e) => e.WebErrorStatus switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "Adres bulunamadı. İnternet ya da Tailscale bağlantısını kontrol edin.",
        CoreWebView2WebErrorStatus.Disconnected => "Bu bilgisayarın ağ bağlantısı yok.",
        CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.ServerUnreachable or CoreWebView2WebErrorStatus.Timeout => "Sunucu yanıt vermiyor. Sunucu bilgisayarın ve ağ bağlantısının açık olduğunu kontrol edin.",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.CertificateIsInvalid
            or CoreWebView2WebErrorStatus.CertificateRevoked => "Sunucunun güvenlik sertifikası geçersiz.",
        _ when e.HttpStatusCode >= 500 => $"Sunucu şu an çalışmıyor (hata {e.HttpStatusCode}).",
        _ => $"Panel açılamadı ({e.WebErrorStatus}).",
    };

    public void Dispose() => _web.Dispose();
}
