using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SshManager.Core.Keys;

/// <summary>
/// Windows OpenSSH refuses a private key that other users can read ("bad permissions").
/// Only the owner, SYSTEM and Administrators may have access. On Linux the file must be private to its owner (mode 600).
/// </summary>
public static class KeyPermissions
{
    [SupportedOSPlatform("windows")]
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    [SupportedOSPlatform("windows")]
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private const UnixFileMode GroupBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
    private const UnixFileMode OtherBits = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static IReadOnlyList<string> FindProblems(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var mode = File.GetUnixFileMode(path);
                var found = new List<string>();
                if ((mode & GroupBits) != 0) found.Add("the file's group");
                if ((mode & OtherBits) != 0) found.Add("everyone else");
                return found;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return []; }
        }
        var me = WindowsIdentity.GetCurrent().User;
        var problems = new List<string>();
        try
        {
            var acl = new FileInfo(path).GetAccessControl();
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if ((rule.FileSystemRights & (FileSystemRights.ReadData | FileSystemRights.Read)) == 0) continue;
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (sid == me || sid == System || sid == Administrators) continue;
                problems.Add(Describe(sid));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Can't read the ACL: not something we can judge.
        }
        return problems.Distinct().ToList();
    }

    /// <summary>
    /// Replaces the file's access list with a single entry: full control for the current user.
    /// Inherited and explicit entries for anyone else are dropped. The owner is not changed.
    /// </summary>
    public static void RestrictToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }
        var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Unknown current user.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static string Describe(SecurityIdentifier sid)
    {
        try { return sid.Translate(typeof(NTAccount)).Value; }
        catch (IdentityNotMappedException) { return sid.Value; }
    }
}
