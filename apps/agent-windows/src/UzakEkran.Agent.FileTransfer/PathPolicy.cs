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
    /// When AllowedRoots is not empty, resolves reparse points (junctions/symlinks)
    /// in existing path components and rejects if the real target is outside allowed roots.
    /// Non-existing final components (e.g., new files) are checked only against their
    /// existing parent directories.
    /// </summary>
    public string? Resolve(string path)
    {
        var full = Normalize(path);
        if (full == null) return null;
        if (_roots.Count == 0) return full;

        // When roots are configured, check each existing path component for reparse points
        // that could escape the allowed roots.
        if (!IsPathSafe(full))
            return null;

        return _roots.Any(r => IsUnder(full, r)) ? full : null;
    }

    /// <summary>
    /// Checks if a path is safe by resolving reparse points in existing components.
    /// Returns false if any reparse point (junction/symlink) points outside allowed roots.
    /// OneDrive placeholder files (reparse points with null ResolveLinkTarget) are allowed.
    /// </summary>
    private bool IsPathSafe(string full)
    {
        // Get the existing parent directory (for new files, the parent must exist)
        var existingDir = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(existingDir) || !Directory.Exists(existingDir))
            return false; // Parent doesn't exist - can't verify safety

        // Walk from the root down to the existing directory, checking each component
        var root = Path.GetPathRoot(existingDir);
        if (string.IsNullOrEmpty(root)) return false;

        var current = root;
        var relative = existingDir[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var components = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var comp in components)
        {
            if (string.IsNullOrEmpty(comp)) continue;
            current = Path.Combine(current, comp);

            // Check if this component is a reparse point
            var attrs = File.GetAttributes(current);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                var linkTarget = ResolveLinkTargetSafe(current);
                if (linkTarget != null)
                {
                    // Reparse point has a valid target - check if it's under allowed roots
                    var normalizedTarget = Normalize(linkTarget);
                    if (normalizedTarget == null || !_roots.Any(r => IsUnder(normalizedTarget, r)))
                        return false; // Target escapes allowed roots
                }
                // If linkTarget is null (e.g., OneDrive placeholder), allow it
            }
        }

        return true;
    }

    /// <summary>
    /// Safely resolves a reparse point target. Returns null for non-reparse points,
    /// OneDrive placeholders (ResolveLinkTarget returns null), or on any error.
    /// </summary>
    private static string? ResolveLinkTargetSafe(string path)
    {
        try
        {
            var info = new FileSystemInfo[] { new FileInfo(path), new DirectoryInfo(path) }[path.EndsWith(Path.DirectorySeparatorChar.ToString()) ? 1 : 0];
            // Use the correct type for the reparse point
            var dirInfo = new DirectoryInfo(path);
            var target = dirInfo.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName;
        }
        catch
        {
            return null; // Not a reparse point, or error - treat as not a link
        }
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
