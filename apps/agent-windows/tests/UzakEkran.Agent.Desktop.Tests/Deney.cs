using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Desktop.Tests;

/// <summary>Temporary: measures on real Windows what the two failures come from. Removed again with the fix.</summary>
public sealed class Deney(ITestOutputHelper output)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private void Say(string text) => output.WriteLine($"{_clock.Elapsed.TotalSeconds,7:0.000} {text}");

    [Fact]
    public Task Visibility() => Ui.Run(async () =>
    {
        const string page = """
            <!doctype html><title>x</title><script>
            window.log = [`start:${document.visibilityState}`];
            document.addEventListener('visibilitychange', () => log.push(`${Math.round(performance.now())}:${document.visibilityState}`));
            window.probe = async () => {
              const late = (what) => new Promise((r) => setTimeout(() => r(what), 2500));
              const wav = 'data:audio/wav;base64,WAVE';
              const out = [];
              const element = new Audio(wav);
              out.push('element:' + await Promise.race([element.play().then(() => 'plays', (e) => e.name), late('waits')]));
              await new Promise((r) => setTimeout(r, 600));
              out.push('at:' + element.currentTime.toFixed(2));
              const context = new AudioContext();
              let error = '';
              context.onerror = () => { error = 'error'; };
              out.push('context:' + context.state);
              await Promise.race([context.resume().catch((e) => { error += e.name; }), late()]);
              out.push('resumed:' + context.state + error);
              const to = context.createMediaStreamDestination();
              const osc = context.createOscillator(); osc.connect(to); osc.start();
              const live = new Audio(); live.srcObject = to.stream;
              out.push('stream:' + await Promise.race([live.play().then(() => 'plays', (e) => e.name), late('waits')]));
              out.push('mic:' + await Promise.race([navigator.mediaDevices.getUserMedia({ audio: true }).then(() => 'open', (e) => e.name), late('waits')]));
              window.result = out.join(' ');
            };
            </script>x
            """;
        var folder = Directory.CreateTempSubdirectory("uzek-deney-").FullName;
        using var server = new HttpListener();
        server.Prefixes.Add("http://localhost:58123/");
        server.Prefixes.Add("http://127.0.0.1:58123/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await server.GetContextAsync();
                c.Response.ContentType = "text/html";
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(page.Replace("WAVE", Convert.ToBase64String(Ringtone.Wave(2, 0.1)))));
                c.Response.Close();
            }
        });

        using var window = new PanelWindow(SystemIcons.Application);
        using var web = new WebView2 { Dock = DockStyle.Fill };
        _ = window.Handle;
        window.SetPage(web);
        window.ShowMessage("Bekleyin", "");
        await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, folder));
        var core = web.CoreWebView2;
        var controller = (CoreWebView2Controller)typeof(WebView2).GetField("_coreWebView2Controller", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(web)!;

        async Task Look(string what)
        {
            await Task.Delay(1500);
            Say($"{what}: IsVisible={controller.IsVisible} control={web.Visible} log={await core.ExecuteScriptAsync("window.log ? log.join(' ') + ' now:' + document.visibilityState + ' focus:' + document.hasFocus() : document.visibilityState")}");
        }
        async Task Go(string address)
        {
            var there = new TaskCompletionSource();
            void Done(object? s, CoreWebView2NavigationCompletedEventArgs e) => there.TrySetResult();
            core.NavigationCompleted += Done;
            core.Navigate(address);
            await there.Task;
            core.NavigationCompleted -= Done;
        }

        core.PermissionRequested += (_, e) => Say($"  asked for {e.PermissionKind}");
        async Task Probe(string what)
        {
            await core.ExecuteScriptAsync("window.result = ''; probe()");
            var result = "\"\"";
            for (var i = 0; i < 60 && result == "\"\""; i++)
            {
                await Task.Delay(250);
                result = await core.ExecuteScriptAsync("window.result");
            }
            Say($"{what}: {result}");
        }
        async Task Permit(CoreWebView2PermissionState state)
        {
            foreach (var kind in new[] { CoreWebView2PermissionKind.Autoplay, CoreWebView2PermissionKind.Microphone })
                await core.Profile.SetPermissionStateAsync(kind, "http://localhost:58123", state);
        }

        await Look("before any page");
        await Go("http://localhost:58123/1");
        window.ShowPage();
        await Probe("no permission, hidden");
        await Permit(CoreWebView2PermissionState.Allow);
        await Go("http://localhost:58123/2");
        await Probe("allowed, hidden");
        window.BringUp();
        await Look("window shown");
        await Probe("allowed, visible");
        await Permit(CoreWebView2PermissionState.Default);
        await Go("http://localhost:58123/3");
        await Probe("no permission, visible");
    });
}
