using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UzakEkran.Agent.Mesh;

/// <summary>Limits meshd's state folder (private keys, node token) to SYSTEM, Administrators and the agent's user.</summary>
public static class StateDirectorySecurity
{
    /// <summary>
    /// Creates the folder and, on Windows, gives it a protected ACL; elsewhere mode 0700.
    /// On Windows an existing folder must belong to SYSTEM, Administrators or the agent's
    /// user and must not be a link: users may create folders under %ProgramData%, and
    /// as the owner of a planted folder they could read the keys later or leave a key
    /// of their own in it.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The folder exists and belongs to someone else.</exception>
    public static void Prepare(string path)
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(path))
        {
            CheckExisting(new DirectoryInfo(path));
        }
        var dir = Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
        {
            SecureWindows(dir);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<SecurityIdentifier> TrustedSids()
    {
        var sids = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        using var me = WindowsIdentity.GetCurrent();
        if (me.User != null && !sids.Contains(me.User))
        {
            sids.Add(me.User);
        }
        return sids;
    }

    [SupportedOSPlatform("windows")]
    private static void CheckExisting(DirectoryInfo dir)
    {
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"{dir.FullName} is a link (reparse point); delete it and restart the agent");
        }
        var owner = dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner == null || !TrustedSids().Contains(owner))
        {
            string name;
            try { name = owner?.Translate(typeof(NTAccount)).Value ?? "nobody"; }
            catch (IdentityNotMappedException) { name = owner!.Value; }
            throw new UnauthorizedAccessException($"{dir.FullName} belongs to {name}, not to SYSTEM or Administrators; delete the folder and restart the agent");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void SecureWindows(DirectoryInfo dir)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in TrustedSids())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }
        dir.SetAccessControl(security);
    }
}
