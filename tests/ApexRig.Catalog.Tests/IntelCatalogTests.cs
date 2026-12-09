using ApexRig.Core.Catalog;
using ApexRig.Core.Intel;
using ApexRig.Core.Platform;

namespace ApexRig.Catalog.Tests;

public class IntelCatalogTests
{
    private const string GoodCurated = """
        - feature: frameLimit
          title: Frame limiter
          evidence: measured
          tier: safe
          description: d
          implications: i
          labels: { 0: "Off" }
          sources: [https://intel.github.io/x]
        """;

    [Fact]
    public void Curated_loads()
    {
        var s = IntelCatalog.CuratedFromYaml("intel-settings.yaml", GoodCurated).Single();
        s.Feature.ShouldBe(IntelFeature.FrameLimit);
        s.ValueLabels[0].ShouldBe("Off");
    }

    [Fact]
    public void Unknown_key_has_line() =>
        Should.Throw<CatalogLoadException>(() => IntelCatalog.CuratedFromYaml("intel-settings.yaml", GoodCurated + "\n  colour: red"))
            .Message.ShouldContain("line");

    [Fact]
    public void Missing_sources_rejected() =>
        Should.Throw<CatalogLoadException>(() => IntelCatalog.CuratedFromYaml("intel-settings.yaml",
            GoodCurated.Replace("  sources: [https://intel.github.io/x]", ""))).Message.ShouldContain("sources");

    [Fact]
    public void Http_source_rejected() =>
        Should.Throw<CatalogLoadException>(() => IntelCatalog.CuratedFromYaml("intel-settings.yaml",
            GoodCurated.Replace("https://intel.github.io/x", "http://intel.github.io/x")));

    [Fact]
    public void Unknown_feature_rejected() =>
        Should.Throw<CatalogLoadException>(() => IntelCatalog.CuratedFromYaml("intel-settings.yaml", GoodCurated.Replace("frameLimit", "turbo")));

    [Fact]
    public void Raw_name_loads_with_default() =>
        IntelCatalog.RawNamesFromYaml("r.yaml", """
            - name: AdaptiveVsyncEnable
              title: Adaptive vsync
              default: { type: dword, value: "1" }
              sources: [https://example.com/x]
            """).Single().Default.ShouldBe(new RegistryValue(RegKind.DWord, 1u));

    [Fact]
    public void Arc_devices_load_and_reject_malformed()
    {
        IntelCatalog.ArcDevicesFromYaml("a.yaml", """
            - ids: [DEV_56A0, dev_e20b]
              sources: [https://example.com/x]
            """).DeviceIds.ShouldBe(["DEV_56A0", "DEV_E20B"]);
        Should.Throw<CatalogLoadException>(() => IntelCatalog.ArcDevicesFromYaml("a.yaml", """
            - ids: [56A0]
              sources: [https://example.com/x]
            """));
    }
}

public class IntelContentTests
{
    [Fact]
    public void Every_feature_has_exactly_one_curated_entry() =>
        IntelCatalog.LoadCurated().Select(s => s.Feature).Order().ShouldBe(Enum.GetValues<IntelFeature>());

    [Fact]
    public void Every_entry_has_labels_and_https_sources()
    {
        foreach (var s in IntelCatalog.LoadCurated())
        {
            s.ValueLabels.ShouldNotBeEmpty(s.Feature.ToString());
            s.Sources.ShouldAllBe(u => u.StartsWith("https://"));
        }
    }

    [Fact]
    public void Raw_names_unique() =>
        IntelCatalog.LoadRawNames().Select(n => n.Name.ToLowerInvariant()).ShouldBeUnique();

    [Fact]
    public void Arc_devices_unique_and_include_a770_and_b580()
    {
        var arc = IntelCatalog.LoadArcDevices();
        arc.DeviceIds.ShouldBeUnique();
        arc.DeviceIds.ShouldContain("DEV_56A0");
        arc.DeviceIds.ShouldContain("DEV_E20B");
        arc.DeviceIds.ShouldNotContain("DEV_7D67");   // the owner's Arrow Lake iGPU isn't an Arc card
    }
}
