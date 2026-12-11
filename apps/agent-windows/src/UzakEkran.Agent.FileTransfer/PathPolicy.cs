namespace UzakEkran.Agent.FileTransfer;

/// <summary>
/// Decides which paths the panel may touch and turns names from the panel into
/// safe local file names.
/// </summary>
public sealed class PathPolicy
{
    private readonly List<string> _roots;
    private static readonly StringComparison Cmp =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Creates a policy; an empty root list allows every local path.</summary>
    public PathPolicy(IEnumerable<string> allowedRoots)
    {
        _roots = allowedRoots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Normalize(Environment.ExpandEnvironmentVariables(r)))
            .Where(r => r != null)
            .Select(r => r!)
            .ToList();
    }

    /// <summary>The configured roots, normalized; empty when everything is allowed.</summary>
    public IReadOnlyList<string> Roots => _roots;

    /// <summary>
    /// Returns the full local path for a path from the panel, or null when it is
    /// relative, a network or device path, or outside the allowed roots.
    /// </summary>
    public string? Resolve(string path)
    {
        var full = Normalize(path);
        if (full == null) return null;
        if (_roots.Count == 0) return full;
        return _roots.Any(r => IsUnder(full, r)) ? full : null;
    }

    /// <summary>True when <paramref name="full"/> is an allowed root itself.</summary>
    public bool IsRoot(string full) =>
        _roots.Any(r => string.Equals(TrimEnd(full), TrimEnd(r), Cmp));

    private static string? Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return null;
        // \\server\share, \\?\ and \\.\ paths: no network access or raw devices.
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!Path.IsPathFullyQualified(path)) return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsUnder(string full, string root)
    {
        var r = TrimEnd(root);
        var f = TrimEnd(full);
        if (string.Equals(f, r, Cmp)) return true;
        return f.StartsWith(r + Path.DirectorySeparatorChar, Cmp)
            || (Path.AltDirectorySeparatorChar != Path.DirectorySeparatorChar && f.StartsWith(r + Path.AltDirectorySeparatorChar, Cmp));
    }

    private static string TrimEnd(string p)
    {
        var root = Path.GetPathRoot(p) ?? string.Empty;
        return p.Length > root.Length ? p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : p;
    }

    private static readonly char[] InvalidNameChars =
        "<>:\"/\\|?*".ToCharArray().Concat(Enumerable.Range(0, 32).Select(i => (char)i)).ToArray();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Turns a name sent by the panel into a plain Windows file name: no folders,
    /// no invalid characters, no reserved device names.
    /// </summary>
    public static string SafeFileName(string name)
    {
        var last = (name ?? string.Empty).Split('/', '\\').LastOrDefault() ?? string.Empty;
        var chars = last.Select(c => InvalidNameChars.Contains(c) ? '_' : c).ToArray();
        var safe = new string(chars).Trim().TrimEnd('.', ' ');
        if (safe.Length == 0 || safe == "." || safe == "..") safe = "dosya";
        var stem = safe.Split('.')[0];
        if (ReservedNames.Contains(stem)) safe = "_" + safe;
        if (safe.Length > 200)
        {
            var ext = Path.GetExtension(safe);
            if (ext.Length > 20) ext = string.Empty;
            safe = safe[..(200 - ext.Length)] + ext;
        }
        return safe;
    }

    /// <summary>Returns a path in <paramref name="dir"/> that does not exist yet: "a.txt", "a (1).txt", …</summary>
    public static string UniquePath(string dir, string fileName)
    {
        var candidate = Path.Combine(dir, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
