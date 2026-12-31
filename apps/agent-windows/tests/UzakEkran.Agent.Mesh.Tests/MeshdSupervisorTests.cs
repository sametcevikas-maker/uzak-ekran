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
        public string? FileName { get; private set; }
        public Func<int, CancellationToken, Task<int>> Behaviour { get; set; } = (_, ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => -1);

        public Task<int> RunAsync(string fileName, IReadOnlyList<string> args, Action<string> onOutput, CancellationToken cancellationToken)
        {
            FileName = fileName;
            Runs.Enqueue(args);
            onOutput("fake meshd up");
            return Behaviour(Runs.Count, cancellationToken);
        }
    }

    private sealed class FakeBundle : IMeshdBundle
    {
        public Dictionary<string, byte[]> Content { get; } = new(StringComparer.Ordinal);
        public IReadOnlyList<string> Files => Content.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        public Stream Open(string name) => new MemoryStream(Content[name], writable: false);
    }

    private string AgentDir => Path.Combine(_dir, "agent");
    private string BundleDir => Path.Combine(_dir, "program-files", "mesh");

    private (MeshdSupervisor sup, FakeLauncher launcher, MeshConfig cfg) Create(Func<CancellationToken, Task<string?>> token, bool enabled = true,
        bool createMeshd = true, string? meshdPath = null, IMeshdBundle? bundle = null, bool elevated = true)
    {
        var meshd = Path.Combine(_dir, "meshd.exe");
        if (createMeshd)
        {
            File.WriteAllText(meshd, "");
        }
        Directory.CreateDirectory(AgentDir);
        var cfg = new MeshConfig
        {
            Enabled = enabled,
            MeshdPath = meshdPath ?? meshd,
            StateDirectory = Path.Combine(_dir, "state"),
        };
        var launcher = new FakeLauncher();
        var sup = new MeshdSupervisor(Options.Create(cfg), () => "https://control.example.com/", new DelegateMeshTokenSource(token),
            NullLogger<MeshdSupervisor>.Instance, launcher, bundle ?? new FakeBundle())
        {
            InitialBackoff = TimeSpan.FromMilliseconds(20),
            MaxBackoff = TimeSpan.FromMilliseconds(80),
            TokenRefreshInterval = TimeSpan.FromMilliseconds(30),
            AgentDirectory = AgentDir,
            BundleDirectory = BundleDir,
            IsElevated = () => elevated,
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
    public void MeshIsOnByDefault()
    {
        var cfg = new MeshConfig();
        Assert.True(cfg.Enabled);
        Assert.Null(cfg.ResolveMeshdPath());
    }

    [Fact]
    public async Task NotElevatedStaysOff()
    {
        var (sup, launcher, cfg) = Create(_ => Task.FromResult<string?>("t"), elevated: false);
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => sup.State == MeshdState.Unavailable, "unavailable state");
        await sup.StopAsync(CancellationToken.None);
        Assert.Empty(launcher.Runs);
        Assert.False(Directory.Exists(cfg.ResolveStateDirectory()));
    }

    [Fact]
    public async Task RunsBundledMeshdFromBundleDirectory()
    {
        var bundle = new FakeBundle();
        bundle.Content["meshd.exe"] = new byte[] { 1, 2, 3 };
        bundle.Content["wintun.dll"] = new byte[] { 4, 5 };
        bundle.Content["meshctl.exe"] = new byte[] { 6 };
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false, meshdPath: "", bundle: bundle);
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => !launcher.Runs.IsEmpty, "meshd start");
        await sup.StopAsync(CancellationToken.None);

        var expected = Path.Combine(BundleDir, "meshd.exe");
        Assert.Equal(expected, launcher.FileName);
        Assert.Equal(expected, sup.MeshdPath);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(expected));
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(Path.Combine(BundleDir, "wintun.dll")));
        Assert.True(File.Exists(Path.Combine(BundleDir, "meshctl.exe")));
        Assert.Empty(Directory.GetFiles(BundleDir, "*.new"));
    }

    [Fact]
    public async Task UsesMeshdNextToAgentWithoutBundle()
    {
        Directory.CreateDirectory(AgentDir);
        var local = Path.Combine(AgentDir, "meshd.exe");
        File.WriteAllText(local, "");
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false, meshdPath: "");
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => !launcher.Runs.IsEmpty, "meshd start");
        await sup.StopAsync(CancellationToken.None);
        Assert.Equal(local, launcher.FileName);
        Assert.False(Directory.Exists(BundleDir));
    }

    [Fact]
    public async Task PrefersBundleOverMeshdNextToAgent()
    {
        // A meshd.exe that someone put next to the agent must not win over the verified bundle.
        var bundle = new FakeBundle();
        bundle.Content["meshd.exe"] = new byte[] { 1 };
        Directory.CreateDirectory(AgentDir);
        File.WriteAllText(Path.Combine(AgentDir, "meshd.exe"), "planted");
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false, meshdPath: "", bundle: bundle);
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => !launcher.Runs.IsEmpty, "meshd start");
        await sup.StopAsync(CancellationToken.None);
        Assert.Equal(Path.Combine(BundleDir, "meshd.exe"), launcher.FileName);
    }

    [Fact]
    public async Task RestoresBundledFilesBeforeRestart()
    {
        var bundle = new FakeBundle();
        bundle.Content["meshd.exe"] = new byte[] { 1, 2, 3 };
        bundle.Content["wintun.dll"] = new byte[] { 4 };
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false, meshdPath: "", bundle: bundle);
        var exe = Path.Combine(BundleDir, "meshd.exe");
        // The first run "crashes" after its file was swapped; the second must see the bundled bytes again.
        byte[]? seenOnSecondRun = null;
        launcher.Behaviour = (run, ct) =>
        {
            if (run == 1)
            {
                File.WriteAllBytes(exe, new byte[] { 9, 9 });
                return Task.FromResult(1);
            }
            seenOnSecondRun ??= File.ReadAllBytes(exe);
            return Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => -1);
        };
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => launcher.Runs.Count >= 2, "restart");
        await sup.StopAsync(CancellationToken.None);
        Assert.Equal(new byte[] { 1, 2, 3 }, seenOnSecondRun);
    }

    [Fact]
    public void WindowsFoldersGetProtectedAclAndAdministratorsOwner()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        CheckWindowsAcls(_dir);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckWindowsAcls(string dir)
    {
        var state = Path.Combine(dir, "acl-state");
        var bin = Path.Combine(dir, "acl-bin");
        StateDirectorySecurity.Prepare(state);
        StateDirectorySecurity.Prepare(bin, usersCanReadAndExecute: true);
        StateDirectorySecurity.Prepare(state); // an existing folder of ours is accepted again

        var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
        var admins = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
        foreach (var (path, usersAllowed) in new[] { (state, false), (bin, true) })
        {
            var acl = new DirectoryInfo(path).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var sids = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .Select(r => (System.Security.Principal.SecurityIdentifier)r.IdentityReference)
                .ToList();
            Assert.Equal(usersAllowed, sids.Contains(users));
            Assert.Equal(usersAllowed ? 3 : 2, sids.Count);
            Assert.Equal(admins, acl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)));
        }
    }

    [Fact]
    public async Task NoMeshdAnywhereStaysOff()
    {
        var (sup, launcher, _) = Create(_ => Task.FromResult<string?>("t"), createMeshd: false, meshdPath: "");
        await sup.StartAsync(CancellationToken.None);
        await WaitFor(() => sup.State == MeshdState.Unavailable, "unavailable state");
        await sup.StopAsync(CancellationToken.None);
        Assert.Empty(launcher.Runs);
    }

    [Fact]
    public void ExtractorRewritesOnlyChangedFiles()
    {
        var bundle = new FakeBundle();
        bundle.Content["meshd.exe"] = new byte[] { 1, 2 };
        bundle.Content["wintun.dll"] = new byte[] { 3 };
        var dir = Path.Combine(_dir, "out");
        Assert.Equal(2, MeshdBundleExtractor.Extract(bundle, dir));
        Assert.Equal(0, MeshdBundleExtractor.Extract(bundle, dir));
        bundle.Content["meshd.exe"] = new byte[] { 9 };
        Assert.Equal(1, MeshdBundleExtractor.Extract(bundle, dir));
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(dir, "meshd.exe")));

        bundle.Content["../evil.exe"] = new byte[] { 0 };
        Assert.Throws<InvalidDataException>(() => MeshdBundleExtractor.Extract(bundle, dir));
    }

    [Fact]
    public void EmbeddedBundleHasMeshdWhenPackaged()
    {
        // apps/agent-windows/paketle.ps1 sets this after it put the files into bundle\.
        var files = new EmbeddedMeshdBundle().Files;
        if (Environment.GetEnvironmentVariable("UZEK_EXPECT_MESHD_BUNDLE") == "1")
        {
            Assert.Equal(new[] { "meshctl.exe", "meshd.exe", "wintun.dll" }, files);
            using var s = new EmbeddedMeshdBundle().Open("meshd.exe");
            var mz = new byte[2];
            Assert.Equal(2, s.Read(mz, 0, 2));
            Assert.Equal((byte)'M', mz[0]);
            Assert.Equal((byte)'Z', mz[1]);
        }
        else
        {
            Assert.All(files, f => Assert.Contains(f, new[] { "meshctl.exe", "meshd.exe", "wintun.dll" }));
        }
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
        Assert.False(root.TryGetProperty("windows_firewall_app", out _)); // the tests are not the agent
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
    public void TokenFileLeavesNoCopyWhenItCannotReplace()
    {
        var path = Path.Combine(_dir, "node.token");
        Directory.CreateDirectory(path); // like a file that is being read, on every system
        Assert.ThrowsAny<Exception>(() => TokenFile.Write(path, "abc"));
        Assert.False(File.Exists(path + ".new"));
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
        var json = MeshdConfigFile.Build(cfg, "https://cp", "/s", "/s/node.token", "pc1", @"C:\Program Files\UzakEkran\UzakEkran.Agent.exe");
        using var doc = JsonDocument.Parse(json);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(k => k).ToArray();
        // apps/meshd/internal/config rejects unknown keys.
        var known = new[] { "control_url", "derp_insecure", "derp_url", "hostname", "listen_port", "state_dir", "status_addr", "token_file", "tun", "windows_firewall", "windows_firewall_app" };
        Assert.Equal(known, keys);
        Assert.Equal(41641, doc.RootElement.GetProperty("listen_port").GetInt32());
    }

    [Theory]
    [InlineData("UzakEkran.Agent.exe", true)]
    [InlineData("uzakekran.agent.exe", true)]
    [InlineData("dotnet.exe", false)]
    [InlineData("testhost.exe", false)]
    public void OnlyTheAgentsOwnProgramGetsAFirewallRule(string file, bool own)
    {
        var path = Path.Combine(Path.GetTempPath(), file);
        Assert.Equal(own ? path : null, MeshdSupervisor.OwnProgram(path));
        Assert.Null(MeshdSupervisor.OwnProgram(null));
    }
}
