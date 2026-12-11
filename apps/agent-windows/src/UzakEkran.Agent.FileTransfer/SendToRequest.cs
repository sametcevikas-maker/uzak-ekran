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

    /// <summary>Expands folders to the files under them (Explorer can send folders).</summary>
    public static List<string> ExpandFolders(IEnumerable<string> paths, int max = MaxPaths)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (files.Count >= max) break;
            if (Directory.Exists(p))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                files.AddRange(Directory.EnumerateFiles(p, "*", options).Take(max - files.Count));
            }
            else
            {
                files.Add(p);
            }
        }
        return files;
    }
}
