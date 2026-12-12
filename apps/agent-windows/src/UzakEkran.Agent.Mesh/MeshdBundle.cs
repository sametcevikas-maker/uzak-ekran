using System.Reflection;
using System.Security.Cryptography;

namespace UzakEkran.Agent.Mesh;

/// <summary>meshd files that ship inside the agent.</summary>
public interface IMeshdBundle
{
    /// <summary>File names in the bundle (meshd.exe, wintun.dll, meshctl.exe); empty when nothing is bundled.</summary>
    IReadOnlyList<string> Files { get; }

    /// <summary>Opens a bundled file.</summary>
    Stream Open(string name);
}

/// <summary>
/// The files embedded into this assembly at build time from the project's bundle\
/// folder (apps/agent-windows/paketle.ps1 fills it). Builds without them have an
/// empty bundle.
/// </summary>
public sealed class EmbeddedMeshdBundle : IMeshdBundle
{
    private const string Prefix = "meshd-bundle/";
    private static readonly Assembly Assembly = typeof(EmbeddedMeshdBundle).Assembly;

    public IReadOnlyList<string> Files { get; } = Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
        .Select(n => n[Prefix.Length..])
        .OrderBy(n => n, StringComparer.Ordinal)
        .ToArray();

    public Stream Open(string name) =>
        Assembly.GetManifestResourceStream(Prefix + name) ?? throw new FileNotFoundException(name);
}

/// <summary>Copies a bundle into a folder, rewriting only files whose content differs.</summary>
public static class MeshdBundleExtractor
{
    /// <summary>Extracts every bundled file to <paramref name="directory"/>; returns how many were (re)written.</summary>
    public static int Extract(IMeshdBundle bundle, string directory)
    {
        Directory.CreateDirectory(directory);
        var written = 0;
        foreach (var name in bundle.Files)
        {
            if (name.Contains('/') || name.Contains('\\') || name.Contains(".."))
            {
                throw new InvalidDataException($"bad bundle entry {name}");
            }
            byte[] content;
            using (var s = bundle.Open(name))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                content = ms.ToArray();
            }
            var path = Path.Combine(directory, name);
            if (File.Exists(path) && SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(SHA256.HashData(content)))
            {
                continue;
            }
            var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".new";
            File.WriteAllBytes(tmp, content);
            File.Move(tmp, path, overwrite: true);
            written++;
        }
        return written;
    }
}

/// <summary>The meshd.exe the agent runs and where it came from.</summary>
public sealed record MeshdLocation(string Path, bool FromBundle);

/// <summary>Decides which meshd.exe the agent runs.</summary>
public static class MeshdLocator
{
    public const string ExeName = "meshd.exe";

    /// <summary>
    /// Where the bundled files are extracted: %ProgramFiles%\UzakEkran\mesh. The folder
    /// gets a protected ACL (SYSTEM and Administrators full control, Users read and
    /// execute, Administrators as owner), so a local user cannot plant or swap a
    /// meshd.exe that the agent then runs as SYSTEM.
    /// </summary>
    public static string DefaultBundleDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UzakEkran", "mesh");

    /// <summary>
    /// The configured <see cref="MeshConfig.MeshdPath"/>; otherwise the copy bundled into
    /// the agent, extracted to <paramref name="bundleDirectory"/>; otherwise (builds
    /// without a bundle) meshd.exe in <paramref name="agentDirectory"/>. Null when there
    /// is none, with the reason in <paramref name="problem"/>; <paramref name="configured"/>
    /// tells whether the missing file was asked for explicitly.
    /// </summary>
    public static MeshdLocation? Find(MeshConfig config, string agentDirectory, string bundleDirectory, IMeshdBundle bundle,
        out string? problem, out bool configured)
    {
        problem = null;
        var explicitPath = config.ResolveMeshdPath();
        configured = explicitPath != null;
        if (explicitPath != null)
        {
            if (File.Exists(explicitPath))
            {
                return new MeshdLocation(explicitPath, FromBundle: false);
            }
            problem = $"{explicitPath} not found (Agent:Mesh:MeshdPath)";
            return null;
        }

        if (bundle.Files.Contains(ExeName, StringComparer.Ordinal))
        {
            ExtractBundle(bundle, bundleDirectory);
            return new MeshdLocation(Path.Combine(bundleDirectory, ExeName), FromBundle: true);
        }

        var nextToAgent = Path.Combine(agentDirectory, ExeName);
        if (File.Exists(nextToAgent))
        {
            return new MeshdLocation(nextToAgent, FromBundle: false);
        }

        problem = "this agent build has no meshd.exe (package it with apps/agent-windows/paketle.ps1, or put meshd.exe and wintun.dll next to the agent)";
        return null;
    }

    /// <summary>Secures <paramref name="bundleDirectory"/> and writes the bundle into it (again: restores changed files).</summary>
    public static void ExtractBundle(IMeshdBundle bundle, string bundleDirectory)
    {
        StateDirectorySecurity.Prepare(bundleDirectory, usersCanReadAndExecute: true);
        MeshdBundleExtractor.Extract(bundle, bundleDirectory);
    }
}
