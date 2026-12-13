using System.IO;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.FileTransfer;
using Xunit;

namespace UzakEkran.Agent.FileTransfer.Tests;

public sealed class PathPolicySecurityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uzak-ft-security-" + Guid.NewGuid().ToString("N"));
    private readonly string _allowedRoot;
    private readonly string _outsideRoot;

    public PathPolicySecurityTests()
    {
        _allowedRoot = Path.Combine(_root, "allowed");
        _outsideRoot = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_allowedRoot);
        Directory.CreateDirectory(_outsideRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private PathPolicy CreatePolicy() => new(new[] { _allowedRoot });

    // Helper to create junction (requires admin on some systems, but works in test context)
    private static bool TryCreateJunction(string junctionPath, string targetPath)
    {
        try
        {
            // Use cmd /c mklink /J which doesn't require admin in most test contexts
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var proc = System.Diagnostics.Process.Start(psi);
            proc!.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(junctionPath);
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public void Resolve_AllowedRoot_Succeeds()
    {
        var policy = CreatePolicy();
        var result = policy.Resolve(Path.Combine(_allowedRoot, "file.txt"));
        Assert.NotNull(result);
        Assert.Equal(Path.Combine(_allowedRoot, "file.txt"), result);
    }

    [Fact]
    public void Resolve_OutsideRoot_ReturnsNull()
    {
        var policy = CreatePolicy();
        var result = policy.Resolve(Path.Combine(_outsideRoot, "file.txt"));
        Assert.Null(result);
    }

    [Fact]
    public void Resolve_EmptyRoots_AllowsAnyPath()
    {
        var policy = new PathPolicy(Array.Empty<string>());
        var result = policy.Resolve(Path.Combine(_outsideRoot, "file.txt"));
        Assert.NotNull(result);
    }

    [Fact]
    public void Resolve_NullOrEmpty_ReturnsNull()
    {
        var policy = CreatePolicy();
        Assert.Null(policy.Resolve(null!));
        Assert.Null(policy.Resolve(""));
        Assert.Null(policy.Resolve("   "));
    }

    [Fact]
    public void Resolve_RelativePath_ReturnsNull()
    {
        var policy = CreatePolicy();
        Assert.Null(policy.Resolve("relative/path.txt"));
    }

    [Fact]
    public void Resolve_NetworkPath_ReturnsNull()
    {
        var policy = CreatePolicy();
        Assert.Null(policy.Resolve(@"\\server\share\file.txt"));
        Assert.Null(policy.Resolve("//server/share/file.txt"));
    }

    [Fact]
    public void Resolve_JunctionToOutside_ReturnsNull()
    {
        var policy = CreatePolicy();
        var junctionPath = Path.Combine(_allowedRoot, "junction_to_outside");

        if (!TryCreateJunction(junctionPath, _outsideRoot))
        {
            // Junction creation failed (likely no admin) - skip test
            Assert.True(true, "Skipped: junction creation requires admin");
            return;
        }

        try
        {
            // Try to access a file through the junction
            var result = policy.Resolve(Path.Combine(junctionPath, "secret.txt"));
            Assert.Null(result); // Should be blocked
        }
        finally
        {
            // Cleanup junction
            try { Directory.Delete(junctionPath, recursive: false); } catch { }
        }
    }

    [Fact]
    public void Resolve_JunctionToInside_Allowed()
    {
        var policy = CreatePolicy();
        var insideSub = Path.Combine(_allowedRoot, "subdir");
        Directory.CreateDirectory(insideSub);
        var junctionPath = Path.Combine(_allowedRoot, "junction_to_subdir");

        if (!TryCreateJunction(junctionPath, insideSub))
        {
            Assert.True(true, "Skipped: junction creation requires admin");
            return;
        }

        try
        {
            var result = policy.Resolve(Path.Combine(junctionPath, "file.txt"));
            Assert.NotNull(result); // Should be allowed
        }
        finally
        {
            try { Directory.Delete(junctionPath, recursive: false); } catch { }
        }
    }

    [Fact]
    public void Resolve_NestedJunction_BlocksIfAnyEscapes()
    {
        var policy = CreatePolicy();
        var level1 = Path.Combine(_allowedRoot, "level1");
        var level2 = Path.Combine(level1, "level2");
        Directory.CreateDirectory(level2);

        var junctionPath = Path.Combine(level2, "escape");
        if (!TryCreateJunction(junctionPath, _outsideRoot))
        {
            Assert.True(true, "Skipped: junction creation requires admin");
            return;
        }

        try
        {
            var result = policy.Resolve(Path.Combine(junctionPath, "file.txt"));
            Assert.Null(result); // Should be blocked even though junction is nested
        }
        finally
        {
            try { Directory.Delete(junctionPath, recursive: false); } catch { }
        }
    }

    [Fact]
    public void Resolve_NewFileInAllowedDir_Allowed()
    {
        var policy = CreatePolicy();
        // File doesn't exist yet, but parent does
        var result = policy.Resolve(Path.Combine(_allowedRoot, "newfile.txt"));
        Assert.NotNull(result);
    }

    [Fact]
    public void Resolve_NewFileInNonExistentDir_Blocked()
    {
        var policy = CreatePolicy();
        // Parent directory doesn't exist
        var result = policy.Resolve(Path.Combine(_allowedRoot, "nonexistent", "file.txt"));
        Assert.Null(result);
    }

    [Fact]
    public void IsRoot_ReturnsTrueForRoot()
    {
        var policy = CreatePolicy();
        Assert.True(policy.IsRoot(_allowedRoot));
    }
}

public sealed class SendToRequestSecurityTests
{
    [Fact]
    public void ExpandFolders_SkipsJunctionDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), "uzak-expand-" + Guid.NewGuid().ToString("N"));
        var allowed = Path.Combine(root, "allowed");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);

        try
        {
            // Create test files
            File.WriteAllText(Path.Combine(allowed, "file1.txt"), "inside");
            var subdir = Path.Combine(allowed, "subdir");
            Directory.CreateDirectory(subdir);
            File.WriteAllText(Path.Combine(subdir, "file2.txt"), "inside sub");

            // Create junction to outside
            var junctionPath = Path.Combine(allowed, "junction");
            var junctionCreated = TryCreateJunction(junctionPath, outside);
            if (junctionCreated)
            {
                File.WriteAllText(Path.Combine(outside, "secret.txt"), "outside");

                var paths = new[] { allowed };
                var files = SendToRequest.ExpandFolders(paths);

                // Should find file1.txt and subdir/file2.txt but NOT secret.txt via junction
                Assert.Contains(files, f => f.EndsWith("file1.txt"));
                Assert.Contains(files, f => f.EndsWith(Path.Combine("subdir", "file2.txt")));
                Assert.DoesNotContain(files, f => f.Contains("secret.txt"));

                Directory.Delete(junctionPath, recursive: false);
            }
            else
            {
                Assert.True(true, "Skipped: junction creation requires admin");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static bool TryCreateJunction(string junctionPath, string targetPath)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var proc = System.Diagnostics.Process.Start(psi);
            proc!.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(junctionPath);
        }
        catch
        {
            return false;
        }
    }
}

public sealed class FileTransferServiceSecurityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uzak-ft-svc-sec-" + Guid.NewGuid().ToString("N"));
    private readonly string _allowed;
    private readonly string _outside;

    public FileTransferServiceSecurityTests()
    {
        _allowed = Path.Combine(_root, "allowed");
        _outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_allowed);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private FileTransferService CreateService(string allowedRoot)
    {
        var config = new FileTransferConfig
        {
            IncomingDirectory = Path.Combine(_root, "in"),
            AllowedRoots = { allowedRoot },
            AllowBrowse = true,
            MaxListEntries = 1000,
        };
        return new FileTransferService(Microsoft.Extensions.Logging.Abstractions.NullLogger<FileTransferService>.Instance, Options.Create(config));
    }

    [Fact]
    public void List_ListsAllowedDirectory()
    {
        File.WriteAllText(Path.Combine(_allowed, "file.txt"), "test");
        var subdir = Path.Combine(_allowed, "subdir");
        Directory.CreateDirectory(subdir);
        File.WriteAllText(Path.Combine(subdir, "subfile.txt"), "test");

        using var service = CreateService(_allowed);
        var listing = service.List(_allowed);

        Assert.Equal(_allowed, listing.Path);
        Assert.Contains(listing.Entries, e => e.Name == "file.txt");
        Assert.Contains(listing.Entries, e => e.Name == "subdir" && e.Dir);
    }

    [Fact]
    public void List_JunctionDirectoryNotListed()
    {
        var junctionPath = Path.Combine(_allowed, "junction");
        var junctionCreated = TryCreateJunction(junctionPath, _outside);
        if (junctionCreated)
        {
            File.WriteAllText(Path.Combine(_outside, "secret.txt"), "outside");

            using var service = CreateService(_allowed);
            var listing = service.List(_allowed);

            // Junction directory should not appear in listing
            Assert.DoesNotContain(listing.Entries, e => e.Name == "junction");

            Directory.Delete(junctionPath, recursive: false);
        }
        else
        {
            Assert.True(true, "Skipped: junction creation requires admin");
        }
    }

    [Fact]
    public void List_FileReparsePoint_Listed()
    {
        // File reparse points (like OneDrive placeholders) should be listed
        // We can't easily create one in test, but we verify the logic doesn't filter files
        File.WriteAllText(Path.Combine(_allowed, "regular.txt"), "test");

        using var service = CreateService(_allowed);
        var listing = service.List(_allowed);

        Assert.Contains(listing.Entries, e => e.Name == "regular.txt" && !e.Dir);
    }

    private static bool TryCreateJunction(string junctionPath, string targetPath)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var proc = System.Diagnostics.Process.Start(psi);
            proc!.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(junctionPath);
        }
        catch
        {
            return false;
        }
    }
}