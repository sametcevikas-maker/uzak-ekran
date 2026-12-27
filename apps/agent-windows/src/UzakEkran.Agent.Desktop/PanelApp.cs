using System.Runtime.InteropServices;

namespace UzakEkran.Agent.Desktop;

/// <summary><c>UzakEkran.Agent.exe panel [--arka-planda]</c>: the panel in a window of its own (ADR-015).</summary>
public static class PanelApp
{
    private const string Name = "UzakEkranPencere";

    /// <summary>Runs until the person quits.</summary>
    /// <param name="programFolder">Where kur.ps1 left a note about the server.</param>
    public static int Run(IReadOnlyCollection<string> args, string programFolder)
    {
        // Windows and the browser need a thread of this kind. [STAThread] does not make the
        // first thread one: the compiler leaves it off the real entry point of an async Main.
        var thread = new Thread(() => RunHere(args.Contains("--arka-planda"), programFolder)) { Name = "Pencere" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }

    private static void RunHere(bool background, string programFolder)
    {
        // Once per person who is signed in to Windows.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{Name}Goster");
        using var only = new Mutex(true, $"Local\\{Name}", out var first);
        if (!first)
        {
            if (background) return;
            AllowSetForegroundWindow(-1); // whoever was just clicked may pass that on
            show.Set();
            return;
        }

        var settings = DesktopSettings.Load(Path.Combine(DesktopSettings.Folder, "pencere.json"));
        // Nobody asked for a window yet, or they do not want it with Windows. After an update it comes back all the same.
        if (background && (settings.PanelUrl.Length == 0 || !settings.StartWithWindows && !settings.Running)) return;

        var log = new DesktopLog(Path.Combine(DesktopSettings.Folder, "pencere.log"));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.Write($"Beklenmeyen hata: {e.Exception}");
        // Continuations of the first awaits have to come back to this thread.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        var finder = new PanelFinder();
        if (settings.PanelUrl.Length == 0 && !FirstStart(settings, finder, programFolder)) return;

        var data = Path.Combine(DesktopSettings.Folder, "WebView2");
        using var context = new DesktopContext(settings, log, finder, back => new WebPanelView(data, back, log), ComputerTicket.AskAsync, background);
        var wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => context.Window.BeginInvoke(context.ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        Application.Run(context);
        wait.Unregister(null);
    }

    private static bool FirstStart(DesktopSettings settings, PanelFinder finder, string programFolder)
    {
        // The server that this computer belongs to may know the address.
        var server = DesktopSettings.InstalledServer(programFolder);
        var suggested = server.Length == 0 ? null : Task.Run(() => finder.OfServerAsync(server)).GetAwaiter().GetResult();
        using var icon = Look.AppIcon();
        using var ask = new AddressWindow(icon, finder, suggested?.AbsoluteUri.TrimEnd('/') ?? "", Look.Of(settings.Dark));
        if (ask.ShowDialog() != DialogResult.OK) return false;
        settings.PanelUrl = ask.Panel!.AbsoluteUri;
        settings.Save();
        return true;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}
