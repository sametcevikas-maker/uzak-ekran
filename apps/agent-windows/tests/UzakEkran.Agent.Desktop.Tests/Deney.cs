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
    private const string Page = """
        <!doctype html><title>x</title><script>
        const late = (what) => new Promise((r) => setTimeout(() => r(what), 1500));
        const play = (element) => Promise.race([element.play().then(() => 'plays', (e) => e.name), late('waits')]);
        const probe = async () => {
          const out = [document.visibilityState, 'touched:' + navigator.userActivation.hasBeenActive];
          out.push('file:' + await play(new Audio('data:audio/wav;base64,WAVE')));
          const context = new AudioContext();
          out.push('context:' + context.state);
          await Promise.race([context.resume(), late()]);
          out.push('resumed:' + context.state);
          const to = context.createMediaStreamDestination();
          const live = new Audio(); live.srcObject = to.stream;
          out.push('stream:' + await play(live));
          chrome.webview.postMessage(out.join(' '));
        };
        chrome.webview.addEventListener('message', probe);
        probe();
        </script>x
        """;

    private const string All = "Microphone,Camera,Notifications,ClipboardRead,Autoplay,MultipleAutomaticDownloads";

    [Theory]
    [InlineData("Autoplay", false, false)]
    [InlineData("Autoplay", true, false)]
    [InlineData("Autoplay", false, true)]
    [InlineData(All, false, false)]
    [InlineData(All, true, false)]
    [InlineData("Microphone,Camera,Notifications,ClipboardRead,Autoplay", false, false)]
    [InlineData("Autoplay,MultipleAutomaticDownloads", false, false)]
    [InlineData("Microphone,Autoplay", false, false)]
    [InlineData("Notifications,Autoplay", false, false)]
    [InlineData("Microphone,Camera,Notifications,ClipboardRead,MultipleAutomaticDownloads,Autoplay", false, false)]
    [InlineData("", false, false)]
    public Task Sound(string kinds, bool wait, bool turkish) => Ui.Run(async () =>
    {
        var name = $"{(kinds == All ? "all" : kinds == "" ? "WebPanelView" : kinds)}{(wait ? " wait" : "")}{(turkish ? " tr" : "")}";
        const string server = "http://localhost:58123";
        using var listener = new HttpListener();
        listener.Prefixes.Add(server + "/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await listener.GetContextAsync();
                c.Response.ContentType = "text/html";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(Page.Replace("WAVE", Convert.ToBase64String(Ringtone.Wave(2, 0.1)))));
                c.Response.Close();
            }
        });
        using var window = new PanelWindow(SystemIcons.Application);
        var folder = Directory.CreateTempSubdirectory("uzek-deney-").FullName;
        using var view = new WebPanelView(folder, Color.Black, new DesktopLog(null));
        using var plain = new WebView2 { Dock = DockStyle.Fill };
        var web = kinds == "" ? (WebView2)view.Control : plain;
        _ = window.Handle;
        window.SetPage(web);
        if (kinds == "")
        {
            await view.OpenAsync(new Uri(server + "/0"));
        }
        else
        {
            var options = new CoreWebView2EnvironmentOptions();
            if (turkish) options.Language = "tr";
            await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, folder, options));
            foreach (var kind in kinds.Split(','))
                await web.CoreWebView2.Profile.SetPermissionStateAsync(Enum.Parse<CoreWebView2PermissionKind>(kind), server, CoreWebView2PermissionState.Allow);
            if (wait) await Task.Delay(1000);
        }
        var core = web.CoreWebView2;
        core.PermissionRequested += (_, e) => output.WriteLine($"  asked for {e.PermissionKind}, by a person: {e.IsUserInitiated}");
        string? said = null;
        core.WebMessageReceived += (_, e) => said = e.TryGetWebMessageAsString();

        async Task Probe(string when, Action act)
        {
            said = null;
            act();
            try
            {
                await Ui.Until(() => said is not null, when);
            }
            catch (TimeoutException)
            {
                said = "no answer";
            }
            output.WriteLine($"{name} | {when}: {said}");
        }

        if (kinds == "") await Probe("first load, probed later", () => core.PostWebMessageAsString("probe"));
        await Probe("at load", () => core.Navigate(server + "/1"));
        await Probe("later", () => core.PostWebMessageAsString("probe"));
        await Probe("next load", () => core.Navigate(server + "/2"));
        output.WriteLine($"  stored: {string.Join(", ", (await core.Profile.GetNonDefaultPermissionSettingsAsync()).Select(p => $"{p.PermissionKind} {p.PermissionState}"))}");
        window.ShowPage();
        window.BringUp();
        await Task.Delay(500);
        await Probe("shown", () => core.PostWebMessageAsString("probe"));
    });
}
