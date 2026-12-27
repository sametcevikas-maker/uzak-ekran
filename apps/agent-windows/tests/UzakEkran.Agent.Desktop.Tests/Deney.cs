using System.Collections.Concurrent;
using System.Diagnostics;
using System.Media;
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

    private void Step(string what, Action act, int seconds = 40)
    {
        var at = _clock.Elapsed;
        var thread = new Thread(() => act()) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var ended = thread.Join(TimeSpan.FromSeconds(seconds));
        Say($"{what}: {(ended ? $"{(_clock.Elapsed - at).TotalMilliseconds:0} ms" : $"HANGS after {seconds} s")}");
    }

    [Fact]
    public void Sound()
    {
        var player = new SoundPlayer(new MemoryStream(Ringtone.Wave(3, 0.25)));
        foreach (var wait in new[] { 200, 0, 200, 2000 })
        {
            Step("PlayLooping", player.PlayLooping);
            Thread.Sleep(wait);
            Step($"Stop after {wait} ms", player.Stop);
        }
        Step("all on one thread", () =>
        {
            for (var i = 0; i < 3; i++)
            {
                var at = _clock.Elapsed;
                player.PlayLooping();
                var started = _clock.Elapsed;
                Thread.Sleep(200);
                var stopping = _clock.Elapsed;
                player.Stop();
                Say($"  start {(started - at).TotalMilliseconds:0} ms, stop {(_clock.Elapsed - stopping).TotalMilliseconds:0} ms");
            }
        });
    }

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

        using var window = new Form { ClientSize = new Size(900, 700) };
        using var web = new WebView2 { Dock = DockStyle.Fill };
        web.Visible = false;
        window.Controls.Add(web);
        _ = window.Handle;
        _ = web.Handle;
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
        web.Visible = true;
        await Look("control on, window hidden");
        controller.IsVisible = false;
        await Look("IsVisible=false once more");
        controller.IsVisible = true;
        controller.IsVisible = false;
        await Look("IsVisible true, false");
        await Go("http://localhost:58123/2");
        await Look("next page, same server");
        await Go("http://127.0.0.1:58123/3");
        await Look("next page, other server");
        core.Reload();
        await Look("reloaded");
        window.Show();
        await Look("window shown");
        window.Hide();
        await Look("window hidden");
        await Go("http://localhost:58123/4");
        await Look("next page after that");
        window.Show();
        window.WindowState = FormWindowState.Minimized;
        await Look("window minimised");
    });
}
