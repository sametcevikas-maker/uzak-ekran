using Xunit;

namespace UzakEkran.Agent.Desktop.Tests;

/// <summary>The window, the icon and the ringing, with a browser that does what the test says.</summary>
public sealed class DesktopContextTests : IDisposable
{
    private const string Quiet = """{"type":"state","signedIn":true,"unread":0,"busy":false,"dark":true,"call":null}""";
    private const string Busy = """{"type":"state","signedIn":true,"unread":0,"busy":true,"dark":true,"call":null}""";

    private readonly string _folder = Directory.CreateTempSubdirectory("uzek-pencere-").FullName;
    private readonly List<FakeView> _views = [];
    private ComputerTicket? _ticket; // null: the agent does not answer

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Calls(string id, bool listen = false) =>
        $$$"""{"type":"state","signedIn":true,"unread":1,"busy":false,"dark":true,"call":{"id":"{{{id}}}","name":"Ayşe","detail":"sesli arıyor…","listen":{{{(listen ? "true" : "false")}}}}}""";

    private sealed class FakeView : IPanelView
    {
        public Control Control { get; } = new Panel();
        public List<string> Posted { get; } = [];
        public List<Uri> Opened { get; } = [];
        public Exception? Fails { get; init; }

        public event Action<string>? Message;
        public event Action<PanelNotification>? Notified;
        public event Action? Leaving;
        public event Action? Loaded;
        public event Action<string>? Failed;
        public event Action<ViewEnd>? Ended;
        public event Action<bool>? FullScreenChanged;

        public Task OpenAsync(Uri panel)
        {
            Opened.Add(panel);
            return Fails is null ? Task.CompletedTask : Task.FromException(Fails);
        }

        public void Reload() { }
        public void Post(string json) => Posted.Add(json);
        public void Dispose() => Control.Dispose();

        public void Say(string json) => Message?.Invoke(json);
        public void Notify(PanelNotification n) => Notified?.Invoke(n);
        public void Leave() => Leaving?.Invoke();
        public void Load() => Loaded?.Invoke();
        public void Fail(string reason) => Failed?.Invoke(reason);
        public void End(ViewEnd end) => Ended?.Invoke(end);
        public void Fill(bool on) => FullScreenChanged?.Invoke(on);
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => throw new HttpRequestException("offline");
    }

    private DesktopSettings Settings() => DesktopSettings.Load(Path.Combine(_folder, "pencere.json"));

    private DesktopContext Start(bool background = true, Exception? fails = null, Action<DesktopSettings>? with = null)
    {
        var settings = Settings();
        settings.PanelUrl = "https://p.invalid/";
        with?.Invoke(settings);
        return new DesktopContext(settings, new DesktopLog(null), new PanelFinder(new Offline()), _ =>
        {
            var view = new FakeView { Fails = fails };
            _views.Add(view);
            return view;
        }, () => Task.FromResult(_ticket), background);
    }

    private FakeView View => _views[^1];

    [Fact]
    public Task ACallRingsWhileTheWindowIsClosed() => Ui.Run(async () =>
    {
        using var app = Start();
        View.Load();
        View.Say(Quiet);
        Assert.False(app.Window.Visible);
        Assert.False(app.CallWindow.Visible);

        View.Say(Calls("m1"));
        Assert.True(app.Rings);
        Assert.True(app.CallWindow.Visible);
        Assert.True(Ui.Says(app.CallWindow, "Ayşe"));
        Assert.False(app.Window.Visible);
        await Task.Delay(200);
        View.Say(Calls("m1")); // the page repeats itself whenever anything changes
        Assert.True(app.Rings);

        Ui.Button(app.CallWindow, "Görüntülü").PerformClick();
        Assert.Equal(["""{"type":"answer","call":"m1","video":true}"""], View.Posted);
        Assert.False(app.Rings);
        Assert.False(app.CallWindow.Visible);
        Assert.True(app.Window.Visible);

        // Until the server has heard of the answer, the page still sees a call.
        View.Say(Calls("m1"));
        Assert.False(app.Rings);
        View.Say(Quiet);
        View.Say(Calls("m2"));
        Assert.True(app.Rings);
    });

    [Fact]
    public Task ThePageLearnsWhichComputerItIsOnWhenSomebodySignsIn() => Ui.Run(() =>
    {
        const string Nobody = """{"type":"state","signedIn":false,"unread":0,"busy":false,"dark":true,"call":null}""";
        using var app = Start();
        View.Say(Quiet);
        Assert.Empty(View.Posted);

        _ticket = new ComputerTicket("pc-1", 1_800_000_000, "aW16YQ==");
        View.Say(Nobody);
        Assert.Empty(View.Posted);
        View.Say(Quiet);
        View.Say(Quiet);
        Assert.Equal(["""{"type":"computer","id":"pc-1","at":1800000000,"signature":"aW16YQ=="}"""], View.Posted);
        View.Leave(); // a page that starts over has forgotten it
        View.Say(Quiet);
        Assert.Equal(2, View.Posted.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task RefusingLeavesTheWindowClosed() => Ui.Run(() =>
    {
        using var app = Start();
        View.Say(Calls("m1"));
        Ui.Button(app.CallWindow, "Reddet").PerformClick();
        Assert.Equal(["""{"type":"refuse","call":"m1"}"""], View.Posted);
        Assert.False(app.Rings);
        Assert.False(app.CallWindow.Visible);
        Assert.False(app.Window.Visible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task WithoutAMicrophoneOneCanListen() => Ui.Run(() =>
    {
        using var app = Start();
        View.Say(Calls("m1", listen: true));
        Assert.Throws<InvalidOperationException>(() => Ui.Button(app.CallWindow, "Görüntülü"));
        Ui.Button(app.CallWindow, "Dinle").PerformClick();
        Assert.Equal(["""{"type":"answer","call":"m1","video":false}"""], View.Posted);
        return Task.CompletedTask;
    });

    [Fact]
    public Task RingingStopsWhenTheCallerGivesUpOrThePageIsGone() => Ui.Run(() =>
    {
        using var app = Start();
        foreach (var end in new Action[] { () => View.Say(Quiet), () => View.Leave(), () => View.Fail("kapalı"), () => View.End(ViewEnd.Crashed) })
        {
            View.Say(Calls("m1"));
            Assert.True(app.Rings);
            end();
            Assert.False(app.Rings);
            Assert.False(app.CallWindow.Visible);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ClosingHidesTheWindowAndMinimisesItDuringAMeeting() => Ui.Run(() =>
    {
        using var app = Start(background: false);
        View.Load();
        Assert.True(app.Window.Visible);
        View.Say(Busy);
        app.Window.Close();
        Assert.True(app.Window.Visible);
        Assert.Equal(FormWindowState.Minimized, app.Window.WindowState);
        Assert.False(View.Control.Visible); // the page knows that nobody sees it

        app.ShowWindow();
        Assert.NotEqual(FormWindowState.Minimized, app.Window.WindowState);
        Assert.True(View.Control.Visible);
        View.Say(Quiet);
        app.Window.Close();
        Assert.False(app.Window.Visible);
        Assert.False(app.Window.IsDisposed);
        Assert.False(Settings().Open);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AfterAnUpdateTheWindowComesBackAsItWas() => Ui.Run(() =>
    {
        using (var app = Start(background: true, with: s => (s.Running, s.Open) = (true, true))) Assert.True(app.Window.Visible);
        using (var app = Start(background: true, with: s => (s.Running, s.Open) = (true, false))) Assert.False(app.Window.Visible);
        using (var app = Start(background: true, with: s => (s.Running, s.Open) = (false, true))) Assert.False(app.Window.Visible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AServerThatDoesNotAnswerIsTriedAgain() => Ui.Run(async () =>
    {
        using var app = Start(background: false);
        View.Fail("Sunucu yanıt vermiyor.");
        Assert.True(Ui.Says(app.Window, "Sunucu yanıt vermiyor."));
        Assert.False(View.Control.Visible);
        await Ui.Until(() => View.Opened.Count == 2, "a second try");
        View.Load();
        Assert.True(View.Control.Visible);
        Assert.False(Ui.Says(app.Window, "Sunucu yanıt vermiyor."));
        Assert.Single(_views);
    });

    [Fact]
    public Task ABrowserThatStopsIsReplaced() => Ui.Run(async () =>
    {
        using var app = Start();
        var old = View;
        old.End(ViewEnd.Crashed);
        await Ui.Until(() => _views.Count == 2, "a new browser");
        old.Say(Calls("m1")); // what is left of the old one has nothing to say
        Assert.False(app.Rings);
        View.Say(Calls("m1"));
        Assert.True(app.Rings);
    });

    [Fact]
    public Task AMissingBrowserIsExplained() => Ui.Run(() =>
    {
        using var app = Start(background: false, fails: new BrowserMissingException(new Exception()));
        Assert.True(Ui.Says(app.Window, "WebView2"));
        Ui.Button(app.Window, "Yeniden dene").PerformClick();
        Assert.Equal(2, View.Opened.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheIconSaysWhatIsUnread() => Ui.Run(() =>
    {
        using var app = Start();
        Assert.Equal("Uzak Ekran: giriş yapılmadı", app.Tray.Text);
        View.Say("""{"type":"state","signedIn":true,"unread":4,"busy":false,"dark":false,"call":null}""");
        Assert.Equal("Uzak Ekran: 4 okunmamış mesaj", app.Tray.Text);
        Assert.Equal("(4) Uzak Ekran", app.Window.Text);
        Assert.False(Settings().Dark);
        View.Say(Quiet);
        Assert.Equal("Uzak Ekran", app.Tray.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task WhoeverIsSignedOutIsToldThatNothingWillRing() => Ui.Run(() =>
    {
        using var app = Start();
        app.RemindToSignIn();
        Assert.Equal("Giriş yapılmadı", app.LastTold);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FullScreenComesAndGoes() => Ui.Run(() =>
    {
        using var app = Start(background: false);
        View.Load();
        var before = app.Window.Bounds;
        View.Fill(true);
        Assert.Equal(Screen.FromControl(app.Window).Bounds, app.Window.Bounds);
        View.Fill(false);
        Assert.Equal(before, app.Window.Bounds);
        Assert.Equal(FormBorderStyle.Sizable, app.Window.FormBorderStyle);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ANotificationWithoutTextOrWithTooMuchIsShown() => Ui.Run(() =>
    {
        using var app = Start();
        View.Notify(new PanelNotification("Ayşe", "", () => { }));
        Assert.Equal("Ayşe", app.LastTold);
        View.Notify(new PanelNotification(new string('a', 300), new string('b', 3000), () => { }));
        return Task.CompletedTask;
    });
}
