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
                c.Response.OutputStream.Write(Encoding.UTF8.GetBytes(page));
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

        await Look("before any page");
        await Go("http://localhost:58123/");
        await Look("first page, never shown");
        window.ShowPage();
        await Look("ShowPage, window hidden");
        window.BringUp();
        await Look("window shown");
        window.Hide();
        await Look("window hidden");
        await Go("http://localhost:58123/2");
        window.ShowPage();
        await Look("next page, window hidden");
        window.BringUp();
        await Look("window shown again");
        window.WindowState = FormWindowState.Minimized;
        await Look("window minimised");
        window.WindowState = FormWindowState.Normal;
        await Look("window restored");
        window.ShowMessage("Koptu", "", ("Dene", () => { }));
        await Look("message in place of the page");
        window.ShowPage();
        await Look("page back");
        window.Hide();
        await Look("window hidden");
    });
}
