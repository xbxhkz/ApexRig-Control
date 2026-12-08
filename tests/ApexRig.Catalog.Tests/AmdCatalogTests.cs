using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;

namespace ApexRig.Catalog.Tests;

public class AmdCatalogTests
{
    private const string GoodCurated = """
        - feature: chill
          title: Chill
          evidence: measured
          tier: safe
          description: d
          implications: i
          sources: [https://gpuopen.com/x]
        """;

    [Fact]
    public void Curated_loads() =>
        AmdCatalog.CuratedFromYaml("amd-settings.yaml", GoodCurated).Single().Feature.ShouldBe(Core.Platform.AmdFeature.Chill);

    [Fact]
    public void Unknown_key_has_line() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.CuratedFromYaml("amd-settings.yaml", GoodCurated + "\n  colour: red"))
            .Message.ShouldContain("line");

    [Fact]
    public void Missing_sources_rejected() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.CuratedFromYaml("amd-settings.yaml",
            GoodCurated.Replace("  sources: [https://gpuopen.com/x]", ""))).Message.ShouldContain("sources");

    [Fact]
    public void Unknown_feature_rejected() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.CuratedFromYaml("amd-settings.yaml", GoodCurated.Replace("chill", "turbo")));

    [Fact]
    public void Unknown_recommended_field_rejected() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.CuratedFromYaml("amd-settings.yaml",
            GoodCurated + "\n  recommended: { sparkle: 1 }")).Message.ShouldContain("sparkle");

    private const string GoodProperty = """
        - feature: tessellation
          field: mode
          property: Tessellation_OPTION
          values: { 0: "0", 1: "1", 2: "2" }
          sources: [https://a.example/x, https://b.example/y]
        """;

    [Fact]
    public void Profile_property_loads() =>
        AmdCatalog.ProfilePropertiesFromYaml("p.yaml", GoodProperty).Single().Values[2].ShouldBe("2");

    [Fact]
    public void Profile_property_needs_two_sources() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.ProfilePropertiesFromYaml("p.yaml",
            GoodProperty.Replace("[https://a.example/x, https://b.example/y]", "[https://a.example/x]"))).Message.ShouldContain("two");

    [Fact]
    public void Profile_property_one_source_plus_predefined_ok() =>
        AmdCatalog.ProfilePropertiesFromYaml("p.yaml", GoodProperty.Replace("[https://a.example/x, https://b.example/y]", "[https://a.example/x]")
            + "\n  predefinedProfile: Used by AMD's predefined profile for X").Count.ShouldBe(1);

    [Fact]
    public void Profile_property_unknown_field_rejected() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.ProfilePropertiesFromYaml("p.yaml", GoodProperty.Replace("field: mode", "field: speed")));

    [Fact]
    public void Umd_name_loads_with_default()
    {
        var n = AmdCatalog.UmdNamesFromYaml("u.yaml", """
            - name: TFQ
              title: Texture filtering quality
              default: { type: text, value: "0" }
              sources: [https://a.example/x]
            """).Single();
        n.Default.ShouldBe(new RegistryValue(RegKind.Binary, AmdCatalog.Utf16("0")));
    }

    [Fact]
    public void Http_source_rejected() =>
        Should.Throw<CatalogLoadException>(() => AmdCatalog.CuratedFromYaml("amd-settings.yaml", GoodCurated.Replace("https://", "http://")));
}
