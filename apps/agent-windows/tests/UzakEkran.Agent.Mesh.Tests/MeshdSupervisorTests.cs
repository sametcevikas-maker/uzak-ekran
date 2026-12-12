using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Mesh;
using Xunit;

namespace UzakEkran.Agent.Mesh.Tests;

public sealed class MeshdSupervisorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uzak-mesh-test-" + Guid.NewGuid().ToString("N"));

    public MeshdSupervisorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeLauncher : IMeshdLauncher
    {
        public ConcurrentQueue<IReadOnlyList<string>> Runs { get; } = new();
        public Func<int, CancellationToken, Task<int>> Behaviour { get; set; } = (_, ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => -1);

        public Task<int> RunAsync(string fileName, IReadOnlyList<string> args, Action<string> onOutput, CancellationToken cancellationToken)
        {
            Runs.Enqueue(args);
            onOutput("fake meshd up");
            return Behaviour(Runs.Count, cancellationToken);
        }
    }

    private (MeshdSupervisor sup, FakeLauncher launcher, MeshConfig cfg) Create(Func<CancellationToken, Task<string?>> token, bool enabled = true, bool createMeshd = true)
    {
        var meshd = Path.Combine(_dir, "meshd.exe");
        if (createMeshd)
        {
            File.WriteAllText(meshd, "");
        }
        var cfg = new MeshConfig
        {
            Enabled = enabled,
            MeshdPath = meshd,
            StateDirectory = Path.Combine(_dir, "state"),
        };
        var launcher = new FakeLauncher();
        var sup = new MeshdSupervisor(Options.Create(cfg), () => "https://control.example.com/", new DelegateMeshTokenSource(token),
            NullLogger<MeshdSupervisor>.Instance, launcher)
        {
            InitialBackoff = TimeSpan.FromMilliseconds(20),
            MaxBackoff = TimeSpan.FromMilliseconds(80),
            TokenRefreshInterval = TimeSpan.FromMilliseconds(30),
        };
        return (sup, launcher, cfg);
    }

    private static async Task WaitFor(Func<bool> cond, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (cond())
            {
                return;
            }
            await Task.Delay(20);
        }
        throw new Xunit.Sdk.XunitException("timed out waiting for " + what);
    }

    [Fact]
    public async Task DisabledDoesNotStartMeshd()
    {
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), enabled: false);
        await sup.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        await sup.StopAsync(CancellationToken.None);
        Assert.Empty(launcher.Runs);
        Assert.Equal(MeshdState.Disabled, sup.State);
    }

    [Fact]
    public async Task MissingMeshdFails()
    {
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false);
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => sup.State == MeshdState.Failed, "failed state");
        await sup.StopAsync(CancellationToken.None);
        Assert.Empty(launcher.Runs);
    }

    [Fact]
    public async Task WritesConfigAndTokenThenRunsMeshd()
    {
        var calls = 0;
        var (sup, launcher, cfg) = Create(_ => Task.FromResult<string?>(Interlocked.Increment(ref calls) < 3 ? null : "token-1"));
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => !launcher.Runs.IsEmpty, "meshd start");

        var state = cfg.ResolveStateDirectory();
        var tokenFile = Path.Combine(state, "node.token");
        Assert.Equal("token-1", File.ReadAllText(tokenFile).Trim());

        Assert.True(launcher.Runs.TryPeek(out var args));
        Assert.Equal(new[] { "-config", Path.Combine(state, "meshd.json") }, args);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "meshd.json")));
        var root = doc.RootElement;
        Assert.Equal("https://control.example.com", root.GetProperty("control_url").GetString());
        Assert.Equal(tokenFile, root.GetProperty("token_file").GetString());
        Assert.Equal(state, root.GetProperty("state_dir").GetString());
        Assert.Equal("UzakMesh", root.GetProperty("tun").GetString());
        Assert.False(root.TryGetProperty("derp_url", out _));
        Assert.Equal(MeshdState.Running, sup.State);

        await sup.StopAsync(CancellationToken.None);
        Assert.Equal(MeshdState.Stopped, sup.State);
    }

    [Fact]
    public async Task RenewsTokenFile()
    {
        var n = 0;
        var (sup, launcher, cfg) = Create(_ => Task.FromResult<string?>("token-" + Interlocked.Increment(ref n)));
        await sup.StartAsync(CancellationToken.None);
        var tokenFile = Path.Combine(cfg.ResolveStateDirectory(), "node.token");
        await WaitFor(() => File.Exists(tokenFile) && File.ReadAllText(tokenFile).Trim() != "token-1", "token renewal");
        await sup.StopAsync(CancellationToken.None);
        Assert.False(File.Exists(tokenFile + ".new"));
    }

    [Fact]
    public async Task RestartsMeshdWhenItExits()
    {
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"));
        // The first two runs crash at once; the third keeps running.
        launcher.Behaviour = (run, ct) => run < 3 ? Task.FromResult(1) : Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => -1);
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => launcher.Runs.Count >= 3, "three starts");
        await Task.Delay(100);
        Assert.Equal(3, sup.Starts);
        Assert.Equal(MeshdState.Running, sup.State);
        await sup.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void TokenFileSkipsUnchangedToken()
    {
        var path = Path.Combine(_dir, "node.token");
        Assert.True(TokenFile.Write(path, "abc"));
        Assert.False(TokenFile.Write(path, "abc\n"));
        Assert.True(TokenFile.Write(path, "def"));
        Assert.Equal("def", File.ReadAllText(path).Trim());
        Assert.Throws<ArgumentException>(() => TokenFile.Write(path, "  "));
    }

    [Fact]
    public void ConfigFileHasOnlyKeysMeshdKnows()
    {
        var cfg = new MeshConfig { DerpUrl = "wss://derp.example.com/derp", DerpInsecure = true, ListenPort = 41641 };
        var json = MeshdConfigFile.Build(cfg, "https://cp", "/s", "/s/node.token", "pc1");
        using var doc = JsonDocument.Parse(json);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(k => k).ToArray();
        // apps/meshd/internal/config rejects unknown keys.
        var known = new[] { "control_url", "derp_insecure", "derp_url", "hostname", "listen_port", "state_dir", "status_addr", "token_file", "tun", "windows_firewall" };
        Assert.Equal(known, keys);
        Assert.Equal(41641, doc.RootElement.GetProperty("listen_port").GetInt32());
    }
}
