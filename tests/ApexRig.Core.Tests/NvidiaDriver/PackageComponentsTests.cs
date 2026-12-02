using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Core.Tests.NvidiaDriver;

public sealed class PackageComponentsTests : IDisposable
{
    private readonly string _root = FixturePackage.Create(Path.Combine(Path.GetTempPath(), "apexrig-pkg-" + Guid.NewGuid().ToString("N")));
    public void Dispose() => Directory.Delete(_root, true);

    private IReadOnlyList<PackageComponent> Read()
    {
        var all = PackageComponents.Read(_root, out var errors);
        errors.ShouldBeEmpty();
        return all;
    }

    [Fact]
    public void Reads_components_and_requires()
    {
        var all = Read();
        all.Select(c => c.Name).ShouldBe(["Display.Driver", "Display.NvApp", "NvTelemetry", "ShadowPlay", "Display.NvApp.NvCPL",
            "NvContainer.Session", "NvContainer.LocalSystem", "Display.PhysX", "HDAudio.Driver"], ignoreOrder: true);
        var cpl = all.Single(c => c.Name == "Display.NvApp.NvCPL");
        cpl.Folder.ShouldBe("NvCpl");
        cpl.Requires.ShouldBe(["NvContainer.Session", "NvContainer.LocalSystem"], ignoreOrder: true);
        cpl.ManifestFiles.ShouldContain("nvcplui.exe");
        all.Single(c => c.Name == "NvContainer.Session").Folder.ShouldBe("NvContainer");
    }

    [Fact]
    public void Close_adds_requirements_transitively()
    {
        var keep = PackageComponents.Close(Read(), ["Display.NvApp.NvCPL"]);
        keep.ShouldBe(["Display.NvApp.NvCPL", "NvContainer.Session", "NvContainer.LocalSystem", "Display.Driver"], ignoreOrder: true);
    }

    [Fact]
    public void Close_always_keeps_display_driver() =>
        PackageComponents.Close(Read(), []).ShouldBe(["Display.Driver"]);

    [Fact]
    public void Wanting_app_pulls_telemetry_and_shadowplay()
    {
        var keep = PackageComponents.Close(Read(), ["Display.NvApp"]);
        keep.ShouldContain("NvTelemetry");
        keep.ShouldContain("ShadowPlay");
        keep.ShouldContain("Display.NvApp.NvCPL");
        keep.ShouldNotContain("Display.PhysX");
    }

    [Fact]
    public void Templated_names_are_resolved_from_the_nvi_strings()
    {
        // Real NvContainer .nvi files use name="${{PackageId}}" and requires="${{RequiredPackage}}".
        File.WriteAllText(Path.Combine(_root, "NvContainer", "NvPluginWatchdog.nvi"), """
            <?xml version="1.0" encoding="utf-8"?>
            <nvi name="${{PackageId}}" hidden="true">
              <strings>
                <string name="PackageId" value="NvPlugin.Watchdog"/>
                <string name="RequiredPackage" value="${{Base}}.LocalSystem"/>
                <string name="Base" value="NvContainer"/>
                <string name="nviName" value="NvPluginWatchdog.nvi"/>
              </strings>
              <dependencies><package type="requires" package="${{RequiredPackage}}"/></dependencies>
              <manifest><file name="${{nviName}}"/><file name="${{NvidiaProgramFiles}}\x.dll"/></manifest>
            </nvi>
            """);
        var wd = Read().Single(c => c.Name == "NvPlugin.Watchdog");
        wd.Folder.ShouldBe("NvContainer");
        wd.Requires.ShouldBe(["NvContainer.LocalSystem"]);
        wd.ManifestFiles.ShouldBe(["NvPluginWatchdog.nvi"]);   // globals like ${{NvidiaProgramFiles}} aren't checkable
    }

    [Fact]
    public void Malformed_nvi_is_reported_not_crashing()
    {
        File.WriteAllText(Path.Combine(_root, "PhysX", "PhysX.nvi"), "<nvi name=");
        var all = PackageComponents.Read(_root, out var errors);
        errors.ShouldHaveSingleItem().ShouldContain("PhysX.nvi");
        all.ShouldNotContain(c => c.Name == "Display.PhysX");
    }

    [Fact]
    public void Dtd_in_nvi_is_rejected()
    {
        File.WriteAllText(Path.Combine(_root, "HDAudio", "HDAudio.nvi"),
            """<?xml version="1.0"?><!DOCTYPE nvi [<!ENTITY x "y">]><nvi name="HDAudio.Driver">&x;</nvi>""");
        PackageComponents.Read(_root, out var errors);
        errors.ShouldHaveSingleItem().ShouldContain("HDAudio.nvi");
    }
}
