using UzakEkran.Agent.FileTransfer;
using Xunit;

namespace UzakEkran.Agent.FileTransfer.Tests;

public class SendToRequestTests
{
    [Fact]
    public async Task Request_round_trips()
    {
        var paths = new[] { @"C:\Belgeler\şu rapor.pdf", @"D:\x y\z.txt" };
        var text = SendToRequest.Encode(paths);
        Assert.StartsWith(SendToRequest.Header + "\n", text);
        var back = await SendToRequest.ReadAsync(new StringReader(text));
        Assert.Equal(paths, back);
    }

    [Fact]
    public async Task Wrong_header_is_refused()
    {
        Assert.Null(await SendToRequest.ReadAsync(new StringReader("HELLO\nC:\\a\n\n")));
    }

    [Fact]
    public void Line_breaks_in_paths_are_refused()
    {
        Assert.Throws<ArgumentException>(() => SendToRequest.Encode(new[] { "a\nb" }));
    }

    [Fact]
    public void Folders_expand_to_their_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "uzak-sendto-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "alt"));
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            File.WriteAllText(Path.Combine(root, "alt", "b.txt"), "b");
            var single = Path.Combine(Path.GetTempPath(), "tek.txt");
            var files = SendToRequest.ExpandFolders(new[] { root, single });
            Assert.Equal(3, files.Count);
            Assert.Contains(Path.Combine(root, "alt", "b.txt"), files);
            Assert.Equal(single, files[^1]);
            Assert.Single(SendToRequest.ExpandFolders(new[] { root }, max: 1));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
