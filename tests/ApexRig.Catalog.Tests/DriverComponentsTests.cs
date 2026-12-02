using ApexRig.Core.Catalog;
using ApexRig.Core.NvidiaDriver;

namespace ApexRig.Catalog.Tests;

public class DriverComponentsTests
{
    private static readonly IReadOnlyList<ComponentInfo> All = ComponentReference.LoadEmbedded();

    [Fact]
    public void Loads_entries_with_unique_packages()
    {
        All.Count.ShouldBe(12);
        All.Select(c => c.Package).ShouldBeUnique();
    }

    [Fact]
    public void Display_driver_is_required_and_on()
    {
        var d = ComponentReference.Find("Display.Driver")!;
        d.Required.ShouldBeTrue();
        d.DefaultOn.ShouldBeTrue();
        All.Where(c => c.Required).ShouldHaveSingleItem();
    }

    [Fact]
    public void Defaults_match_spec()
    {
        All.Where(c => c.DefaultOn && c.Needs == HardwareNeed.None).Select(c => c.Package)
            .ShouldBe(["Display.Driver", "Display.NvApp.NvCPL", "Display.PhysX"], ignoreOrder: true);
        ComponentReference.Find("Display.NvApp")!.DefaultOn.ShouldBeFalse();
        ComponentReference.Find("NvTelemetry")!.DefaultOn.ShouldBeFalse();
        ComponentReference.Find("HDAudio.Driver")!.Needs.ShouldBe(HardwareNeed.NvidiaHdAudio);
        ComponentReference.Find("NVPCF")!.Needs.ShouldBe(HardwareNeed.Laptop);
    }

    [Fact]
    public void Every_entry_explains_what_you_lose() =>
        All.Where(c => string.IsNullOrWhiteSpace(c.Title) || string.IsNullOrWhiteSpace(c.Description) || string.IsNullOrWhiteSpace(c.WithoutIt))
            .Select(c => c.Package).ShouldBeEmpty();

    [Fact]
    public void Unknown_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => ComponentReference.LoadFromYaml("c.yaml", """
            - package: X
              title: X
              on: true
              needs: none
              description: d
              withoutIt: w
              colour: red
            """)).Message.ShouldContain("c.yaml line 7");

    [Fact]
    public void Requires_match_nvidias_graph()
    {
        ComponentReference.Find("Display.NvApp")!.Requires
            .ShouldBe(["Display.NvApp.NvCPL", "ShadowPlay", "NvTelemetry", "NvDLISR"], ignoreOrder: true);
        ComponentReference.Find("ShadowPlay")!.Requires.ShouldBe(["VirtualAudio.Driver"]);
        ComponentReference.Find("Display.Driver")!.Requires.ShouldBeEmpty();
    }

    [Fact]
    public void Requires_must_name_a_listed_package() =>
        Should.Throw<CatalogLoadException>(() => ComponentReference.LoadFromYaml("c.yaml", """
            - package: X
              title: X
              needs: none
              description: d
              withoutIt: w
              requires: [Nope]
            """)).Message.ShouldContain("Nope");
}
