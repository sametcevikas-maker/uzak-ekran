using System.Buffers.Binary;
using System.Text;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Reads the CF_HDROP clipboard format (a DROPFILES header followed by a
/// double-NUL-terminated list of paths) and turns paths into a text/uri-list.
/// </summary>
public static class DropFiles
{
    private const int HeaderSize = 20; // DWORD pFiles, POINT pt, BOOL fNC, BOOL fWide

    /// <summary>Returns the paths in a CF_HDROP block; empty when it is malformed.</summary>
    public static List<string> Parse(byte[] block)
    {
        var paths = new List<string>();
        if (block.Length < HeaderSize) return paths;
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(block);
        var wide = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(16)) != 0;
        if (offset < HeaderSize || offset >= block.Length) return paths;

        var text = wide
            ? Encoding.Unicode.GetString(block, (int)offset, (block.Length - (int)offset) & ~1)
            : Encoding.Default.GetString(block, (int)offset, block.Length - (int)offset);
        foreach (var part in text.Split('\0'))
        {
            if (part.Length == 0) break; // the empty string before the final NUL ends the list
            paths.Add(part);
        }
        return paths;
    }

    /// <summary>Builds a text/uri-list (CRLF-separated file:/// URIs) from local paths.</summary>
    public static string ToUriList(IEnumerable<string> paths) =>
        string.Join("\r\n", paths.Select(p => new Uri(p).AbsoluteUri));

    /// <summary>Reads local paths back from a text/uri-list; skips comments and non-file URIs.</summary>
    public static List<string> FromUriList(string uriList)
    {
        var paths = new List<string>();
        foreach (var line in uriList.Split('\n'))
        {
            var s = line.Trim();
            if (s.Length == 0 || s.StartsWith('#')) continue;
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.IsFile) paths.Add(uri.LocalPath);
        }
        return paths;
    }
}
