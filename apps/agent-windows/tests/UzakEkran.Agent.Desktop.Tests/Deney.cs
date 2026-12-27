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

    [Theory]
    [InlineData("stored and answered", true, true, null)]
    [InlineData("answered", false, true, null)]
    [InlineData("nothing", false, false, null)]
    [InlineData("flag", false, false, "--autoplay-policy=no-user-gesture-required")]
    [InlineData("nothing, script first", false, false, "")]
    public Task Sound(string name, bool stored, bool answered, string? flag) => Ui.Run(async () =>
    {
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
        using var web = new WebView2 { Dock = DockStyle.Fill };
        _ = window.Handle;
        window.SetPage(web);
        var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = flag };
        await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Directory.CreateTempSubdirectory("uzek-deney-").FullName, options));
        var core = web.CoreWebView2;
        core.PermissionRequested += (_, e) =>
        {
            output.WriteLine($"  asked for {e.PermissionKind}, by a person: {e.IsUserInitiated}");
            if (answered) e.State = CoreWebView2PermissionState.Allow;
        };
        if (stored) await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay, server, CoreWebView2PermissionState.Allow);
        foreach (var p in await core.Profile.GetNonDefaultPermissionSettingsAsync()) output.WriteLine($"  stored: {p.PermissionKind} {p.PermissionOrigin} {p.PermissionState}");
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

        await Probe("never shown, at load", () => core.Navigate(server + "/1"));
        await Probe("never shown, later", () => core.PostWebMessageAsString("probe"));
        window.ShowPage();
        window.BringUp();
        await Task.Delay(500);
        await Probe("just shown", () => core.PostWebMessageAsString("probe"));
        await Probe("shown, at load", () => core.Navigate(server + "/2"));
        window.Hide();
        await Task.Delay(500);
        if (flag == "") await core.ExecuteScriptAsync("1");
        await Probe("hidden again", () => core.PostWebMessageAsString("probe"));
    });
}
