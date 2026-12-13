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

    /// <summary>Expands folders to the files under them (Explorer can send folders).
/// Junction/symlink directories are NOT recursed into (but their file reparse points are followed).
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

    /// <summary>
    /// Enumerates files under a directory, skipping junction/symlink directories.
    /// File reparse points (e.g., OneDrive placeholders) are followed.
    /// </summary>
    private static IEnumerable<string> EnumerateFilesSafe(string rootDir, int max)
    {
        var dirs = new Stack<string>();
        dirs.Push(rootDir);

        while (dirs.Count > 0 && max > 0)
        {
            var currentDir = dirs.Pop();
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true };

            // Files in current directory (follows file reparse points like OneDrive)
            foreach (var file in Directory.EnumerateFiles(currentDir, "*", options))
            {
                if (max <= 0) yield break;
                yield return file;
                max--;
            }

            // Subdirectories - skip junction/symlink directories
            foreach (var subDir in Directory.EnumerateDirectories(currentDir, "*", options))
            {
                if (IsReparsePointDirectory(subDir))
                {
                    // Skip junction/symlink directories entirely
                    continue;
                }
                dirs.Push(subDir);
            }
        }
    }

    /// <summary>Returns true if the directory is a junction or symlink (reparse point).</summary>
    private static bool IsReparsePointDirectory(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return attrs.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }
}
