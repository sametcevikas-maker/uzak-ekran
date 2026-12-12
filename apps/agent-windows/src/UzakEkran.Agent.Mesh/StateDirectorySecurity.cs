using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UzakEkran.Agent.Mesh;

/// <summary>
/// Secures meshd's folders: the state folder (private keys, node token) for SYSTEM and
/// Administrators only, the folder of the bundled executables also readable by Users.
/// </summary>
public static class StateDirectorySecurity
{
    /// <summary>
    /// Creates the folder (on Windows with its ACL in the same step) and gives it a
    /// protected ACL with Administrators as owner; elsewhere mode 0700 (0755 with
    /// <paramref name="usersCanReadAndExecute"/>).
    /// On Windows a folder that already exists must belong to SYSTEM, Administrators or
    /// the agent's user and must not be a link: users may create folders under
    /// %ProgramData%, and as the owner of a planted folder they could read the keys later
    /// or leave a key of their own in it.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The folder belongs to someone else or is a link.</exception>
    public static void Prepare(string path, bool usersCanReadAndExecute = false)
    {
        if (OperatingSystem.IsWindows())
        {
            PrepareWindows(path, usersCanReadAndExecute);
            return;
        }
        Directory.CreateDirectory(path);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (usersCanReadAndExecute)
        {
            mode |= UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        }
        File.SetUnixFileMode(path, mode);
    }

    [SupportedOSPlatform("windows")]
    private static void PrepareWindows(string path, bool users)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(path));
        // A new folder never exists without its ACL; an existing one (whoever made it,
        // even between two calls here) is left as it is and checked next.
        dir.Create(BuildSecurity(users));
        dir.Refresh();
        CheckOwnerAndLink(dir);

        var security = BuildSecurity(users);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        try
        {
            dir.SetAccessControl(security);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or PrivilegeNotHeldException)
        {
            // The token may not allow Administrators as owner (the owner was checked
            // above); the protected ACL alone still shuts other users out.
            dir.SetAccessControl(BuildSecurity(users));
        }
    }

    [SupportedOSPlatform("windows")]
    private static DirectorySecurity BuildSecurity(bool users)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }
        if (users)
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        }
        return security;
    }

    [SupportedOSPlatform("windows")]
    private static void CheckOwnerAndLink(DirectoryInfo dir)
    {
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"{dir.FullName} is a link (reparse point); delete it and restart the agent");
        }
        var owner = dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        var trusted = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        using (var me = WindowsIdentity.GetCurrent())
        {
            if (me.User != null)
            {
                trusted.Add(me.User);
            }
        }
        if (owner == null || !trusted.Contains(owner))
        {
            string name;
            try { name = owner?.Translate(typeof(NTAccount)).Value ?? "nobody"; }
            catch (IdentityNotMappedException) { name = owner!.Value; }
            throw new UnauthorizedAccessException($"{dir.FullName} belongs to {name}, not to SYSTEM or Administrators; delete the folder and restart the agent");
        }
    }
}
