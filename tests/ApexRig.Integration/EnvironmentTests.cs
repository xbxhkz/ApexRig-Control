using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using ApexRig.Windows;

namespace ApexRig.Integration;

public class RestorePointsTests
{
    [Fact]
    public void RestorePoint_second_create_within_limit_reports_RateLimited()
    {
        Gate.VmAdmin();
        var rp = new RestorePoints();
        Assert.SkipWhen(rp.GetCreationFrequencyMinutes() is 0, "Frequency limit is disabled on this machine.");
        var first = rp.TryCreate("ApexRig integration test 1");
        first.Outcome.ShouldBeOneOf(RestorePointOutcome.Created, RestorePointOutcome.RateLimited);
        rp.TryCreate("ApexRig integration test 2").Outcome.ShouldBe(RestorePointOutcome.RateLimited);
    }
}

public class InteractiveUserTests
{
    [Fact]
    public void InteractiveUser_resolves_to_explorer_owner()
    {
        Gate.Vm();
        var u = new InteractiveUserResolver().Resolve();
        u.ShouldNotBeNull();
        var explorer = Process.GetProcessesByName("explorer").First(p => p.SessionId == u.SessionId);
        explorer.ShouldNotBeNull();
        // In a normal (non-split-token) session the test runner is the same user as Explorer.
        u.Sid.ShouldBe(WindowsIdentity.GetCurrent().User!.Value);
        u.AccountName.ShouldContain("\\");
    }
}

public class EnvironmentInfoTests
{
    [Fact]
    public void WindowsInfo_reads_build_and_edition()
    {
        Gate.Vm();
        var w = new WindowsInfo();
        w.Build.ShouldBeGreaterThan(22000);
        Enum.IsDefined(w.Edition).ShouldBeTrue();
    }

    [Fact]
    public void LiveConditions_evaluates_every_known_condition()
    {
        Gate.Vm();
        var c = new LiveConditions();
        foreach (var id in KnownConditions.All) Should.NotThrow(() => c.IsTrue(id));
    }

    [Fact]
    public void LiveConditions_unknown_id_throws()
    {
        Gate.Vm();
        Should.Throw<ArgumentException>(() => new LiveConditions().IsTrue("made.up"));
    }
}

public class SecureDirectoryTests
{
    [Fact]
    public void SecureDirectory_denies_users_write()
    {
        Gate.VmAdmin();
        var dir = Path.Combine(Path.GetTempPath(), "apexrig-secure-" + Guid.NewGuid().ToString("N"));
        try
        {
            SecureDirectory.EnsureAdminOnly(dir);
            var acl = new DirectoryInfo(dir).GetAccessControl();
            acl.AreAccessRulesProtected.ShouldBeTrue();
            var sids = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Select(r => ((SecurityIdentifier)r.IdentityReference).Value).ToList();
            sids.ShouldBe(["S-1-5-32-544", "S-1-5-18"], ignoreOrder: true);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SecureDirectoryTakeoverTests
{
    [Fact]
    public void Pre_created_folder_with_planted_file_is_moved_aside_not_reused()
    {
        Gate.VmAdmin();
        var parent = Path.Combine(Path.GetTempPath(), "apexrig-takeover-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(parent, "ApexRig-Control");
        try
        {
            Directory.CreateDirectory(dir);
            var ds = new DirectoryInfo(dir).GetAccessControl();
            // An admin may only assign itself or an owner-eligible group as owner; the current user's SID
            // (not Administrators) stands in for "a folder some other account created".
            ds.SetOwner(WindowsIdentity.GetCurrent().User!);
            new DirectoryInfo(dir).SetAccessControl(ds);
            File.WriteAllText(Path.Combine(dir, "journal.jsonl"), "planted");

            SecureDirectory.EnsureAdminOnly(dir);

            File.Exists(Path.Combine(dir, "journal.jsonl")).ShouldBeFalse();
            new DirectoryInfo(dir).GetAccessControl().GetOwner(typeof(SecurityIdentifier))!.Value.ShouldBe("S-1-5-32-544");
            Directory.GetDirectories(parent, "ApexRig-Control.untrusted-*").ShouldNotBeEmpty();
        }
        finally { Directory.Delete(parent, true); }
    }
}

/// <summary>Link-following hardening (automated security review): untrusted folders are moved aside, never walked.</summary>
public sealed class SecureDirectoryLinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apexrig-links-" + Guid.NewGuid().ToString("N"));

    public SecureDirectoryLinkTests() => Directory.CreateDirectory(_root);

    /// <summary>Directory junctions need no privilege — exactly what a standard user could plant.</summary>
    private static void Junction(string link, string target)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Directory.Exists(link).ShouldBeTrue("junction was not created");
    }

    public void Dispose()
    {
        foreach (var d in Directory.GetDirectories(_root))
            if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(d); // remove link only
        Directory.Delete(_root, true);
    }

    [Fact]
    public void Folder_owned_by_a_non_admin_user_is_untrusted()
    {
        Gate.Vm();
        Assert.SkipWhen(Gate.IsAdmin, "Needs a non-elevated runner so the new folder is owned by a regular user.");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "plain"));
        SecureDirectory.IsTrusted(dir).ShouldBeFalse();
    }

    [Fact]
    public void Junction_is_untrusted()
    {
        Gate.Vm();
        var target = Directory.CreateDirectory(Path.Combine(_root, "target"));
        var link = Path.Combine(_root, "link");
        Junction(link, target.FullName);
        SecureDirectory.IsTrusted(new DirectoryInfo(link)).ShouldBeFalse();
    }

    [Fact]
    public void Untrusted_folder_is_moved_aside_and_recreated_without_touching_link_targets()
    {
        Gate.VmAdmin();
        var victim = Directory.CreateDirectory(Path.Combine(_root, "victim"));
        var victimAclBefore = victim.GetAccessControl().GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);
        var data = Path.Combine(_root, "ApexRig-Control");
        Junction(data, victim.FullName);

        SecureDirectory.EnsureAdminOnly(data);

        (new DirectoryInfo(data).Attributes & FileAttributes.ReparsePoint).ShouldBe((FileAttributes)0);
        new DirectoryInfo(data).GetAccessControl().GetOwner(typeof(SecurityIdentifier))!.Value.ShouldBe("S-1-5-32-544");
        victim.GetAccessControl().GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access)
            .ShouldBe(victimAclBefore);
        Directory.GetDirectories(_root, "ApexRig-Control.untrusted-*").ShouldNotBeEmpty();
    }
}
