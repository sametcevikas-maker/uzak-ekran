using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UzakEkran.Agent.Mesh;

/// <summary>Limits meshd's state folder (private keys, node token) to SYSTEM, Administrators and the agent's user.</summary>
public static class StateDirectorySecurity
{
    /// <summary>Creates the folder and, on Windows, gives it a protected ACL; elsewhere mode 0700.</summary>
    public static void Prepare(string path)
    {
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
    private static void SecureWindows(DirectoryInfo dir)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var sids = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        using (var me = WindowsIdentity.GetCurrent())
        {
            if (me.User != null && !sids.Contains(me.User))
            {
                sids.Add(me.User);
            }
        }
        foreach (var sid in sids)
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
