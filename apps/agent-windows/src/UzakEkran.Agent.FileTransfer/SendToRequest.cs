using System.Text;

namespace UzakEkran.Agent.FileTransfer;

/// <summary>
/// The tiny line protocol between "UzakEkran.Agent.exe send-to FILE..." (started by
/// Explorer) and the running agent, over the local named pipe <see cref="PipeName"/>.
/// </summary>
/// <remarks>
/// Request: the header line, one full path per line, then an empty line.
/// Response: one line, "OK n" (n files offered) or "ERR message".
/// </remarks>
public static class SendToRequest
{
    /// <summary>Named pipe the running agent listens on.</summary>
    public const string PipeName = "UzakEkran.SendTo";

    /// <summary>First line of every request.</summary>
    public const string Header = "UZAKEKRAN-SENDTO 1";

    /// <summary>Most paths accepted in one request.</summary>
    public const int MaxPaths = 1000;

    /// <summary>Builds a request for the given paths.</summary>
    public static string Encode(IEnumerable<string> paths)
    {
        var sb = new StringBuilder(Header).Append('\n');
        foreach (var p in paths)
        {
            if (p.Contains('\n') || p.Contains('\r')) throw new ArgumentException("Path contains a line break", nameof(paths));
            sb.Append(p).Append('\n');
        }
        return sb.Append('\n').ToString();
    }

    /// <summary>Reads a request; null when the header is wrong or it has too many paths.</summary>
    public static async Task<List<string>?> ReadAsync(TextReader reader, CancellationToken ct = default)
    {
        var header = await reader.ReadLineAsync(ct);
        if (header != Header) return null;
        var paths = new List<string>();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line == null || line.Length == 0) return paths;
            if (paths.Count >= MaxPaths) return null;
            paths.Add(line);
        }
    }

    /// <summary>
    /// Expands folders to the files under them (Explorer can send folders). Linked
    /// folders (junctions, symbolic links) are not entered: they can lead anywhere
    /// on the disk or back into the same folder. OneDrive folders and files are
    /// reparse points too, but not links, so they are included.
    /// </summary>
    public static List<string> ExpandFolders(IEnumerable<string> paths, int max = MaxPaths)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (files.Count >= max) break;
            if (Directory.Exists(p))
            {
                // Use custom recursion that skips junction/symlink directories
                files.AddRange(EnumerateFilesSafe(p, max - files.Count));
            }
            else
            {
                files.Add(p);
            }
        }
        return files;
    }

    /// <summary>Files under <paramref name="rootDir"/>, without entering linked folders.</summary>
    private static IEnumerable<string> EnumerateFilesSafe(string rootDir, int max)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true };
        var dirs = new Stack<string>();
        dirs.Push(rootDir);

        while (dirs.Count > 0 && max > 0)
        {
            var currentDir = dirs.Pop();
            foreach (var file in Directory.EnumerateFiles(currentDir, "*", options))
            {
                if (max <= 0) yield break;
                yield return file;
                max--;
            }
            foreach (var subDir in new DirectoryInfo(currentDir).EnumerateDirectories("*", options))
            {
                if (!IsLink(subDir)) dirs.Push(subDir.FullName);
            }
        }
    }

    private static bool IsLink(FileSystemInfo entry)
    {
        try
        {
            return entry.LinkTarget != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // cannot tell: do not enter
        }
    }
}
