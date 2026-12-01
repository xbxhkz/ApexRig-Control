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
    public void Pre_created_folder_and_file_are_taken_over_by_administrators()
    {
        Gate.VmAdmin();
        var dir = Path.Combine(Path.GetTempPath(), "apexrig-takeover-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "journal.jsonl");
            File.WriteAllText(file, "");
            var fs = new FileInfo(file).GetAccessControl();
            fs.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(file).SetAccessControl(fs);

            SecureDirectory.EnsureAdminOnly(dir);

            var after = new FileInfo(file).GetAccessControl();
            after.GetOwner(typeof(SecurityIdentifier))!.Value.ShouldBe("S-1-5-32-544");
            after.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Select(r => ((SecurityIdentifier)r.IdentityReference).Value).ShouldNotContain("S-1-5-32-545");
        }
        finally { Directory.Delete(dir, true); }
    }
}
