using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class PackageStripperTests : IDisposable
{
    private readonly string _root = FixturePackage.Create(Path.Combine(Path.GetTempPath(), "apexrig-strip-" + Guid.NewGuid().ToString("N")));
    public void Dispose() => Directory.Delete(_root, true);

    private IReadOnlySet<string> Keep(params string[] wanted) =>
        PackageComponents.Close(PackageComponents.Read(_root, out _), wanted);

    private bool Exists(string folder) => Directory.Exists(Path.Combine(_root, folder));

    [Fact]
    public void Strip_removes_unkept_folders_and_references()
    {
        var r = PackageStripper.Strip(_root, Keep("Display.NvApp.NvCPL", "Display.PhysX"));
        r.Problems.ShouldBeEmpty();
        r.Removed.ShouldBe(["Display.NvApp", "NvTelemetry", "ShadowPlay", "HDAudio.Driver"], ignoreOrder: true);
        Exists("NvApp").ShouldBeFalse();
        Exists("NvTelemetry").ShouldBeFalse();
        Exists("ShadowPlay").ShouldBeFalse();
        Exists("HDAudio").ShouldBeFalse();
        Exists("NvCpl").ShouldBeTrue();
        Exists("PhysX").ShouldBeTrue();

        var cfg = File.ReadAllText(Path.Combine(_root, "setup.cfg"));
        cfg.ShouldNotContain("package=\"ShadowPlay\"");
        cfg.ShouldNotContain("package=\"NvTelemetry\"");
        cfg.ShouldContain("package=\"Display.Driver\"");
    }

    [Fact]
    public void Shared_folder_kept_while_any_component_in_it_is_kept()
    {
        // NvCPL needs NvContainer.Session and .LocalSystem, which share the NvContainer folder.
        PackageStripper.Strip(_root, Keep("Display.NvApp.NvCPL"));
        Exists("NvContainer").ShouldBeTrue();
        PackageStripper.Validate(_root).ShouldBeEmpty();
    }

    [Fact]
    public void Shared_folder_removed_when_nothing_in_it_is_kept()
    {
        PackageStripper.Strip(_root, Keep());
        Exists("NvContainer").ShouldBeFalse();
        Exists("Display.Driver").ShouldBeTrue();
        PackageStripper.Validate(_root).ShouldBeEmpty();
    }

    [Fact]
    public void Display_driver_folder_never_touched()
    {
        var before = Directory.GetFiles(Path.Combine(_root, "Display.Driver")).Select(File.ReadAllText).ToList();
        var r = PackageStripper.Strip(_root, new HashSet<string> { "Display.PhysX" });   // caller forgot the driver
        Exists("Display.Driver").ShouldBeTrue();
        Directory.GetFiles(Path.Combine(_root, "Display.Driver")).Select(File.ReadAllText).ShouldBe(before);
        r.Removed.ShouldNotContain("Display.Driver");
    }

    [Fact]
    public void Validate_reports_missing_manifest_file()
    {
        File.Delete(Path.Combine(_root, "PhysX", "PhysX.msi"));
        PackageStripper.Validate(_root).ShouldHaveSingleItem().ShouldContain("PhysX.msi");
    }

    [Fact]
    public void Validate_reports_requires_of_removed_package()
    {
        Directory.Delete(Path.Combine(_root, "NvTelemetry"), true);   // removed by hand, App still requires it
        PackageStripper.Validate(_root).ShouldContain(p => p.Contains("NvTelemetry") && p.Contains("Display.NvApp"));
    }

    [Fact]
    public void Validate_reports_missing_setup_files()
    {
        File.Delete(Path.Combine(_root, "setup.exe"));
        PackageStripper.Validate(_root).ShouldContain(p => p.Contains("setup.exe"));
    }

    [Fact]
    public void Validate_ignores_files_already_missing_in_the_original_package()
    {
        // Real .nvi files list ARM64-only files inside <if> branches that an x64 package doesn't contain.
        File.Delete(Path.Combine(_root, "NvCpl", "nvcplui.exe"));
        var baseline = PackageStripper.MissingFiles(_root);
        baseline.ShouldHaveSingleItem();
        PackageStripper.Strip(_root, Keep("Display.NvApp.NvCPL"));
        PackageStripper.Validate(_root, baseline).ShouldBeEmpty();
        PackageStripper.Validate(_root).ShouldNotBeEmpty();
    }

    [Fact]
    public void Stripped_fixture_validates_clean()
    {
        PackageStripper.Strip(_root, Keep("Display.NvApp.NvCPL", "Display.PhysX", "HDAudio.Driver"));
        PackageStripper.Validate(_root).ShouldBeEmpty();
    }
}
