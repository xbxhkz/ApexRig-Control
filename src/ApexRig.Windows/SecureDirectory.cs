using System.Security.AccessControl;
using System.Security.Principal;

namespace ApexRig.Windows;

public static class SecureDirectory
{
    /// <summary>
    /// Creates the directory (if needed) with a protected ACL granting access only to Administrators and SYSTEM,
    /// so a standard user cannot tamper with the journal that "Revert all" trusts.
    /// </summary>
    public static void EnsureAdminOnly(string path)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

        var dir = new DirectoryInfo(path);
        if (dir.Exists) dir.SetAccessControl(security);
        else dir.Create(security);
    }
}
