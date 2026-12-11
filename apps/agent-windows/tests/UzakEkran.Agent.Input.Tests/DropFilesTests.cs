using System.Text;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class DropFilesTests
{
    private static byte[] Block(bool wide, params string[] paths)
    {
        var list = string.Join("\0", paths) + "\0\0";
        var text = wide ? Encoding.Unicode.GetBytes(list) : Encoding.ASCII.GetBytes(list);
        var block = new byte[20 + text.Length];
        BitConverter.GetBytes(20u).CopyTo(block, 0);
        BitConverter.GetBytes(wide ? 1 : 0).CopyTo(block, 16);
        text.CopyTo(block, 20);
        return block;
    }

    [Fact]
    public void Parses_wide_path_list()
    {
        var paths = DropFiles.Parse(Block(true, @"C:\Belgeler\şu rapor.pdf", @"D:\x"));
        Assert.Equal(new[] { @"C:\Belgeler\şu rapor.pdf", @"D:\x" }, paths);
    }

    [Fact]
    public void Parses_ansi_path_list()
    {
        Assert.Equal(new[] { @"C:\a.txt" }, DropFiles.Parse(Block(false, @"C:\a.txt")));
    }

    [Fact]
    public void Malformed_block_gives_no_paths()
    {
        Assert.Empty(DropFiles.Parse(new byte[5]));
        var bad = Block(true, @"C:\a");
        BitConverter.GetBytes(9999u).CopyTo(bad, 0);
        Assert.Empty(DropFiles.Parse(bad));
    }

    [Fact]
    public void Uri_list_round_trips()
    {
        var paths = new[] { @"C:\Belgeler\şu rapor.pdf", @"D:\a#b.txt" };
        var list = DropFiles.ToUriList(paths);
        Assert.Equal("file:///C:/Belgeler/%C5%9Fu%20rapor.pdf\r\nfile:///D:/a%23b.txt", list);
        Assert.Equal(paths, DropFiles.FromUriList(list));
    }
}
