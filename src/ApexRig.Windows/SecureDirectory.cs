using System.Security.AccessControl;
using System.Security.Principal;

namespace ApexRig.Windows;

public static class SecureDirectory
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary>
    /// Makes the directory owned by Administrators with a protected ACL granting access only to Administrators
    /// and SYSTEM, so a standard user cannot tamper with the journal that "Revert all" trusts. A folder or files
    /// pre-created by another user are taken over: ownership moves to Administrators and their explicit ACEs are
    /// removed so only the inherited admin-only rules remain.
    /// </summary>
    public static void EnsureAdminOnly(string path)
    {
        var security = new DirectorySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { Administrators, LocalSystem })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            dir.Create(security);
            return;
        }

        dir.SetAccessControl(security);
        foreach (var entry in dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (entry is DirectoryInfo sub)
            {
                var ds = new DirectorySecurity();
                ds.SetOwner(Administrators);
                ds.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                sub.SetAccessControl(ds);
            }
            else if (entry is FileInfo file)
            {
                var fs = new FileSecurity();
                fs.SetOwner(Administrators);
                fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                file.SetAccessControl(fs);
            }
        }
    }
}
