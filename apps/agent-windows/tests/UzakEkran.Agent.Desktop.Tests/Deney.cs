using System.Net;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Desktop.Tests;

/// <summary>Temporary: measures on real Windows when a page may play sound. Removed again with the fix.</summary>
public sealed class Deney(ITestOutputHelper output)
{
    private const string Head = "<!doctype html><meta charset=\"utf-8\"><title>panel</title><script>";
    private const string Tail = "</script>";

    /// <summary>What the page does first, and then the same questions for all.</summary>
    private static readonly Dictionary<string, string> First = new()
    {
        ["nothing"] = "",
        ["context"] = "const c0 = new AudioContext();",
        ["stream"] = "const c0 = new AudioContext(); const v0 = new Audio(); v0.srcObject = c0.createMediaStreamDestination().stream; out.push('first:' + await play(v0));",
        ["file"] = "out.push('first:' + await play(new Audio('data:audio/wav;base64,WAVE')));",
        ["wait"] = "await new Promise((r) => setTimeout(r, 2000));",
    };

    private const string Rest = """
        const late = (what) => new Promise((r) => setTimeout(() => r(what), 1500));
        const play = (element) => Promise.race([element.play().then(() => 'plays', (e) => e.name + ' (' + e.message + ')'), late('waits')]);
        const probe = async (first) => {
          const out = [document.visibilityState, 'touched:' + navigator.userActivation.hasBeenActive];
          if (first) { FIRST }
          const context = new AudioContext();
          const live = new Audio(); live.srcObject = context.createMediaStreamDestination().stream;
          out.push('stream:' + await play(live));
          out.push('context:' + context.state);
          await Promise.race([context.resume(), late()]);
          out.push('resumed:' + context.state);
          await fetch('/said', { method: 'POST', body: out.join(' ') });
        };
        chrome.webview.addEventListener('message', () => probe(false));
        probe(true);
        """;

    [Theory]
    [InlineData(false, "nothing")]
    [InlineData(true, "nothing")]
    [InlineData(false, "context")]
    [InlineData(false, "stream")]
    [InlineData(true, "stream")]
    [InlineData(false, "file")]
    [InlineData(true, "file")]
    [InlineData(true, "wait")]
    public Task Sound(bool context, string first) => Ui.Run(async () =>
    {
        var name = $"{(context ? "DesktopContext" : "WebPanelView")} {first}";
        var page = Head + Rest.Replace("FIRST", First[first]).Replace("WAVE", Convert.ToBase64String(Ringtone.Wave(2, 0.1))) + Tail;
        const string server = "http://localhost:58123";
        string? said = null;
        using var listener = new HttpListener();
        listener.Prefixes.Add(server + "/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await listener.GetContextAsync();
                if (c.Request.HttpMethod == "POST")
                {
                    using var body = new StreamReader(c.Request.InputStream);
                    said = await body.ReadToEndAsync();
                }
                else
                {
                    c.Response.ContentType = "text/html";
                    c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(page));
                }
                c.Response.Close();
            }
        });
        async Task Heard(string when, Action act)
        {
            said = null;
            act();
            try
            {
                await Ui.Until(() => said is not null, when, 20);
            }
            catch (TimeoutException)
            {
                said = "no answer";
            }
            output.WriteLine($"{name} | {when}: {said}");
        }

        var folder = Directory.CreateTempSubdirectory("uzek-deney-").FullName;
        WebPanelView? view = null;
        using var window = new PanelWindow(SystemIcons.Application);
        DesktopContext? app = null;
        if (context)
        {
            var settings = DesktopSettings.Load(Path.Combine(folder, "pencere.json"));
            settings.PanelUrl = server + "/";
            await Heard("first load", () => app = new DesktopContext(settings, new DesktopLog(null), new PanelFinder(), back => view = new WebPanelView(Path.Combine(folder, "WebView2"), back, new DesktopLog(null)), background: true));
        }
        else
        {
            view = new WebPanelView(Path.Combine(folder, "WebView2"), Color.Black, new DesktopLog(null));
            _ = window.Handle;
            window.SetPage(view.Control);
            await Heard("first load", () => _ = view.OpenAsync(new Uri(server + "/")));
        }
        var core = ((WebView2)view!.Control).CoreWebView2;
        core.PermissionRequested += (_, e) => output.WriteLine($"  asked for {e.PermissionKind}, by a person: {e.IsUserInitiated}");
        await Heard("later", () => core.PostWebMessageAsString("probe"));
        await Heard("reloaded", () => core.Reload());
        output.WriteLine($"  stored: {string.Join(", ", (await core.Profile.GetNonDefaultPermissionSettingsAsync()).Select(p => $"{p.PermissionKind} {p.PermissionOrigin} {p.PermissionState}"))}");
        app?.Dispose();
        view.Dispose();
    });
}
