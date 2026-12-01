using System.Security.AccessControl;
using System.Security.Principal;

namespace ApexRig.Windows;

public static class SecureDirectory
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary>
    /// Ensures the folder is owned by Administrators with a protected ACL granting access only to Administrators
    /// and SYSTEM, so a standard user cannot tamper with the journal that "Revert all" trusts.
    /// <para>
    /// This runs elevated on a path a standard user can pre-create, so it never walks or re-ACLs the contents of
    /// a folder it doesn't trust: following a planted junction, symlink or hard link would let the elevated
    /// process rewrite permissions on system files. An untrusted folder (a reparse point, or not owned by
    /// Administrators/SYSTEM) is moved aside as "&lt;name&gt;.untrusted-&lt;time&gt;" (moving a link moves the link,
    /// not its target) and a fresh folder is created. A trusted folder only has its own ACL re-applied.
    /// </para>
    /// </summary>
    public static void EnsureAdminOnly(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Exists && !IsTrusted(dir))
        {
            var aside = $"{dir.FullName.TrimEnd(Path.DirectorySeparatorChar)}.untrusted-{DateTime.UtcNow:yyyyMMddHHmmss}";
            Directory.Move(dir.FullName, aside);
            dir.Refresh();
        }

        var security = AdminOnlySecurity();
        if (!dir.Exists) dir.Create(security);
        else dir.SetAccessControl(security);
    }

    /// <summary>True only for a real (non-link) folder owned by Administrators or SYSTEM.</summary>
    public static bool IsTrusted(DirectoryInfo dir)
    {
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        var owner = dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return owner is not null && (owner.Equals(Administrators) || owner.Equals(LocalSystem));
    }

    private static DirectorySecurity AdminOnlySecurity()
    {
        var security = new DirectorySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { Administrators, LocalSystem })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }
}
