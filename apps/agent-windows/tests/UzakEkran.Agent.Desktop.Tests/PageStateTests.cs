using System.Text;
using Xunit;

namespace UzakEkran.Agent.Desktop.Tests;

public class PageStateTests
{
    [Fact]
    public void ReadsWhatThePageSays()
    {
        Assert.Equal(new PageState(true, 3, false, true, new IncomingCall("m1", "Ayşe", "görüntülü arıyor…", false)),
            PageState.Parse("""{"type":"state","signedIn":true,"unread":3,"busy":false,"dark":true,"call":{"id":"m1","name":"Ayşe","detail":"görüntülü arıyor…","listen":false}}"""));
        Assert.Equal(new PageState(false, 0, true, false, null), PageState.Parse("""{"type":"state","signedIn":false,"unread":-1,"busy":true,"dark":false,"call":null}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("\"state\"")]
    [InlineData("""{"type":"other"}""")]
    [InlineData("""{"type":"state"}""")]
    [InlineData("""{"type":"state","signedIn":1,"unread":0,"busy":false,"dark":true}""")]
    [InlineData("""{"type":"state","signedIn":true,"unread":1.5,"busy":false,"dark":true}""")]
    [InlineData("""{"type":"state","signedIn":true,"unread":0,"busy":false,"dark":true,"call":{"id":"m1"}}""")]
    public void AnythingElseIsIgnored(string json) => Assert.Null(PageState.Parse(json));

    [Fact]
    public void ALongNameIsCut()
    {
        var name = new string('a', 5000);
        var state = PageState.Parse($$$"""{"type":"state","signedIn":true,"unread":0,"busy":false,"dark":true,"call":{"id":"m","name":"{{{name}}}","detail":"","listen":false}}""");
        Assert.Equal(200, state?.Call?.Name.Length);
    }

    [Fact]
    public void AnswersAreJson()
    {
        Assert.Equal("""{"type":"answer","call":"m1","video":true}""", PageState.Answer("m1", true));
        Assert.Equal("""{"type":"refuse","call":"m1"}""", PageState.Refuse("m1"));
    }
}

public class RingtoneTests
{
    [Fact]
    public void IsAWaveFileThatCanBeHeard()
    {
        var file = Ringtone.Wave(3, 0.25);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal(file.Length - 8, BitConverter.ToInt32(file, 4));
        Assert.Equal(file.Length - 44, BitConverter.ToInt32(file, 40));
        Assert.Equal(3 * 22050 * 2, file.Length - 44);
        var samples = Enumerable.Range(0, 3 * 22050).Select(i => BitConverter.ToInt16(file, 44 + 2 * i)).ToArray();
        Assert.InRange(samples.Max(), 0.2 * short.MaxValue, 0.25 * short.MaxValue);
        // Quiet at both ends, so that rounds follow each other without a click.
        Assert.Equal(0, samples[0]);
        Assert.All(samples[(2 * 22050)..], s => Assert.Equal(0, s));
    }
}

public sealed class DesktopSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("uzek-pencere-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AreThereAgainTheNextTime()
    {
        var path = Path.Combine(_folder, "alt", "pencere.json");
        var settings = DesktopSettings.Load(path);
        Assert.True(settings.StartWithWindows);
        settings.PanelUrl = "https://p.ornek/";
        settings.StartWithWindows = false;
        settings.Bounds = [1, 2, 3, 4];
        settings.Save();
        settings.Save();

        var again = DesktopSettings.Load(path);
        Assert.Equal("https://p.ornek/", again.PanelUrl);
        Assert.False(again.StartWithWindows);
        Assert.Equal("1,2,3,4", string.Join(',', again.Bounds!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"PanelUrl\":")]
    public void ABrokenFileStartsOver(string content)
    {
        var path = Path.Combine(_folder, "pencere.json");
        File.WriteAllText(path, content);
        Assert.Equal("", DesktopSettings.Load(path).PanelUrl);
    }

    [Theory]
    [InlineData("""{"ControlPlaneUrl":"http://sunucu:8080"}""", "http://sunucu:8080")]
    [InlineData("""{"ControlPlaneUrl":null}""", "")]
    [InlineData("{}", "")]
    [InlineData("x", "")]
    public void TheInstallersNoteNamesTheServer(string content, string expected)
    {
        File.WriteAllText(Path.Combine(_folder, "pencere.json"), content);
        Assert.Equal(expected, DesktopSettings.InstalledServer(_folder));
        Assert.Equal("", DesktopSettings.InstalledServer(Path.Combine(_folder, "yok")));
    }
}
