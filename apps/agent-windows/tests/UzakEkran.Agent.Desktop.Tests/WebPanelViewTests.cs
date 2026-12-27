using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Desktop.Tests;

/// <summary>Needs the WebView2 runtime. Where it has to be (CI), its absence fails the test.</summary>
public sealed class WebViewFactAttribute : FactAttribute
{
    public WebViewFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("UZEK_EXPECT_WEBVIEW2") != "1" && !Available()) Skip = "WebView2 is not installed";
    }

    private static bool Available()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }
}

/// <summary>The window with its real browser, and a page that talks like the panel.</summary>
public sealed class WebPanelViewTests : IDisposable
{
    private const string Page = """
        <!doctype html><meta charset="utf-8"><title>panel</title><script>
        const post = (path, body) => fetch(path, { method: 'POST', body: JSON.stringify(body) });
        const say = (call) => chrome.webview.postMessage({ type: 'state', signedIn: true, unread: 0, busy: false, dark: true, call });
        chrome.webview.addEventListener('message', (e) => { post('/order', e.data); say(null); });
        document.addEventListener('visibilitychange', () => post('/seen', !document.hidden));
        window.ring = () => say({ id: 'm1', name: 'Ayşe', detail: 'sesli arıyor…', listen: false });
        (async () => {
          // As the voice of somebody in a call arrives.
          const context = new AudioContext();
          const voice = new Audio();
          voice.srcObject = context.createMediaStreamDestination().stream;
          const sound = await voice.play().then(() => 'plays', (e) => e.name);
          await post('/diag', `context:${context.state} touched:${navigator.userActivation.hasBeenActive} stream:${sound} at:${Math.round(performance.now())}`);
          const microphone = await navigator.mediaDevices.getUserMedia({ audio: true }).then(() => 'open', (e) => e.name);
          await post('/facts', { hidden: document.hidden, notifications: Notification.permission, sound, microphone });
          new Notification('Ayşe', { body: 'Merhaba' }).onclick = () => post('/clicked', true);
          say(null);
          setTimeout(window.ring, 500);
        })();
        </script>
        """;

    private readonly ITestOutputHelper _output;
    private readonly string _folder = Directory.CreateTempSubdirectory("uzek-webview-").FullName;
    private readonly HttpListener _server = new();
    private readonly ConcurrentDictionary<string, string> _posted = new();
    private readonly string _address;
    private readonly DesktopLog _log;

    private string LogFile => Path.Combine(_folder, "pencere.log");

    public WebPanelViewTests(ITestOutputHelper output)
    {
        _output = output;
        _log = new DesktopLog(LogFile);
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        _address = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}/";
        free.Stop();
        _server.Prefixes.Add(_address);
        _server.Start();
        _ = Serve();
    }

    private async Task Serve()
    {
        while (_server.IsListening)
        {
            HttpListenerContext c;
            try
            {
                c = await _server.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            var path = c.Request.Url!.AbsolutePath;
            if (c.Request.HttpMethod == "POST")
            {
                using var body = new StreamReader(c.Request.InputStream);
                _posted[path] = await body.ReadToEndAsync();
            }
            else if (path == "/file")
            {
                c.Response.AddHeader("Content-Disposition", "attachment; filename=\"dosya.bin\"");
                c.Response.OutputStream.Write("icerik"u8);
                _posted[path] = "";
            }
            else
            {
                c.Response.ContentType = "text/html; charset=utf-8";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(Page));
            }
            c.Response.Close();
        }
    }

    public void Dispose()
    {
        _server.Close();
        if (File.Exists(LogFile)) _output.WriteLine(File.ReadAllText(LogFile)); // shown when the test fails
        // The browser lets go of its files a moment after its window.
        for (var i = 0; i < 50; i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }

    [WebViewFact]
    public Task ACallReachesTheProgramFromAPageNobodyHasSeen() => Ui.Run(async () =>
    {
        var settings = DesktopSettings.Load(Path.Combine(_folder, "pencere.json"));
        settings.PanelUrl = _address;
        using var app = new DesktopContext(settings, _log, new PanelFinder(), back => new WebPanelView(Path.Combine(_folder, "WebView2"), back, _log), background: true);

        await Ui.Until(() => _posted.ContainsKey("/facts"), "the page runs", 60);
        _output.WriteLine("facts: " + _posted.GetValueOrDefault("/diag") + " " + _posted["/facts"]);
        using var facts = JsonDocument.Parse(_posted["/facts"]);
        Assert.True(facts.RootElement.GetProperty("hidden").GetBoolean());
        Assert.Equal("granted", facts.RootElement.GetProperty("notifications").GetString());
        Assert.Equal("plays", facts.RootElement.GetProperty("sound").GetString()); // without a click
        Assert.NotEqual("NotAllowedError", facts.RootElement.GetProperty("microphone").GetString());
        await Ui.Until(() => app.LastTold == "Ayşe", "the notification");

        await Ui.Until(() => app.Rings, "the call");
        Assert.True(app.CallWindow.Visible);
        Assert.False(app.Window.Visible);
        Ui.Button(app.CallWindow, "Görüntülü").PerformClick();
        await Ui.Until(() => _posted.ContainsKey("/order"), "the answer");
        Assert.Equal("""{"type":"answer","call":"m1","video":true}""", _posted["/order"]);
        await Ui.Until(() => _posted.GetValueOrDefault("/seen") == "true", "the page is seen");
        app.Window.WindowState = FormWindowState.Minimized;
        await Ui.Until(() => _posted["/seen"] == "false", "the page of a minimised window is hidden");
        app.ShowWindow();
        await Ui.Until(() => _posted["/seen"] == "true", "the page is seen again");
        app.Window.Close();
        await Ui.Until(() => _posted["/seen"] == "false", "the page of a closed window is hidden");
    });

    [WebViewFact]
    public Task ADownloadLeavesThePageAndADeadServerIsReported() => Ui.Run(async () =>
    {
        using var window = new Form();
        using var view = new WebPanelView(Path.Combine(_folder, "WebView2"), Color.Black, _log);
        window.Controls.Add(view.Control);
        _ = window.Handle;
        _ = view.Control.Handle;
        int loaded = 0, left = 0;
        string? failed = null;
        view.Loaded += () => loaded++;
        view.Leaving += () => left++;
        view.Failed += reason => failed = reason;

        await view.OpenAsync(new Uri(_address));
        await Ui.Until(() => loaded == 1, "the page", 60);
        Assert.Equal(1, left);
        var core = ((Microsoft.Web.WebView2.WinForms.WebView2)view.Control).CoreWebView2;
        core.DownloadStarting += (_, e) => e.Cancel = true; // nothing into the Downloads folder
        await core.ExecuteScriptAsync("location.href = '/file'");
        await Ui.Until(() => _posted.ContainsKey("/file"), "the download");
        await Task.Delay(1000);
        Assert.Equal((1, 1, null), (loaded, left, failed));

        _server.Stop();
        view.Reload();
        await Ui.Until(() => failed is not null, "the failure", 30);
        Assert.Equal(1, loaded);
    });
}
