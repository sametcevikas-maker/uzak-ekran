using System.Text.Json;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

/// <summary>The agent's side of updating itself from the panel (docs/adr/008).</summary>
public sealed class SelfUpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("uzek-guncelle-").FullName;
    private int _started;

    public SelfUpdateTests()
    {
        File.WriteAllText(Path.Combine(_dir, "guncelle.ps1"), "");
        Directory.CreateDirectory(Path.Combine(_dir, "guncelleme"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SelfUpdate Create(int build = 7, bool elevated = true, string? expectedDir = null) =>
        new(_dir, build, elevated, expectedDir ?? _dir, () => { _started++; return true; });

    private string Folder(string name) => Path.Combine(_dir, "guncelleme", name);

    [Theory]
    [InlineData("1.0.12+95dbd1b", 12)]
    [InlineData("1.0.3", 3)]
    [InlineData("1.0.0+95dbd1b", 0)]
    [InlineData("2.0.5", 0)]
    [InlineData(null, 0)]
    public void TheBuildNumber_ComesFromTheVersion(string? version, int build) =>
        Assert.Equal(build, SelfUpdate.BuildNumber(version));

    [Fact]
    public void ARequest_WritesTheVersionAndStartsTheTask()
    {
        var status = Create().Request("1.0.8");

        Assert.Equal(("started", "1.0.8"), (status.State, status.Version));
        Assert.Equal(1, _started);
        using var json = JsonDocument.Parse(File.ReadAllText(Folder("istek.json")));
        Assert.Equal("1.0.8", json.RootElement.GetProperty("version").GetString());
        Assert.NotEmpty(json.RootElement.GetProperty("id").GetString()!);
        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - json.RootElement.GetProperty("time").GetInt64();
        Assert.InRange(age, 0, 60);
    }

    [Theory]
    [InlineData("1.0.7", "not_newer")]
    [InlineData("1.0.2", "not_newer")]
    [InlineData("1.0.8; calc", "bad_version")]
    [InlineData("1.0.08", "bad_version")]
    [InlineData("..\\1.0.8", "bad_version")]
    [InlineData(null, "bad_version")]
    public void OnlyANewerWellFormedVersion_IsAccepted(string? version, string reason)
    {
        var status = Create().Request(version);

        Assert.Equal(("refused", reason), (status.State, status.Message));
        Assert.Equal(0, _started);
        Assert.False(File.Exists(Folder("istek.json")));
    }

    [Fact]
    public void AnAgentThatCannotUpdate_SaysWhy()
    {
        Assert.Equal((true, ""), (Create().Info().Updatable, Create().Info().Reason));
        Assert.Equal("1.0.7", Create().Info().Version);
        Assert.Equal("not_elevated", Create(elevated: false).Info().Reason);
        Assert.Equal("not_installed", Create(expectedDir: Path.Combine(_dir, "elsewhere")).Info().Reason);
        File.Delete(Path.Combine(_dir, "guncelle.ps1"));
        Assert.Equal("no_updater", Create().Info().Reason);
        Assert.Equal("refused", Create().Request("1.0.8").State);
    }

    [Theory]
    [InlineData("tamam", "done")]
    [InlineData("geri-alindi", "rolled_back")]
    [InlineData("hata", "failed")]
    public void TheUpdatersResult_IsTranslatedForTheServer(string written, string state)
    {
        Assert.Null(Create().LastResult());
        File.WriteAllText(Folder("sonuc.json"), $$"""{"id":"a","version":"1.0.8","from":"1.0.7","state":"{{written}}","message":"m"}""");

        Assert.Equal(new UpdateStatus(state, "1.0.8", "m"), Create().LastResult());
    }

    [Fact]
    public void AHealthyAgent_LeavesItsVersionAndProcessForTheUpdater()
    {
        Create().MarkHealthy();

        using var json = JsonDocument.Parse(File.ReadAllText(Folder("saglik.json")));
        Assert.Equal("1.0.7", json.RootElement.GetProperty("version").GetString());
        Assert.Equal(Environment.ProcessId, json.RootElement.GetProperty("pid").GetInt32());
    }
}
