using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;

namespace ApexRig.Catalog.Tests;

public class NvidiaNamesTests
{
    private static readonly IReadOnlyList<NvidiaSettingName> Names = NvidiaSettingNames.LoadEmbedded();

    [Fact]
    public void Loads_at_least_150_names_with_unique_ids()
    {
        Names.Count.ShouldBeGreaterThanOrEqualTo(150);
        Names.Select(n => n.Id).ShouldBeUnique();
        Names.Count(n => n.Source == "nvapi").ShouldBeGreaterThanOrEqualTo(100);
        Names.Count(n => n.Source == "profile-inspector").ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Every_entry_has_name_and_source() =>
        Names.Where(n => string.IsNullOrWhiteSpace(n.Name) || n.Source is not ("nvapi" or "profile-inspector"))
            .Select(n => $"0x{n.Id:X8}").ShouldBeEmpty();

    [Fact]
    public void Known_ids_resolve()
    {
        NvidiaSettingNames.Find(0x10835002)!.Name.ShouldContain("Frame Rate", Case.Insensitive);   // FRL_FPS_ID
        var pstate = NvidiaSettingNames.Find(0x1057EB71)!;                                          // PREFERRED_PSTATE_ID
        pstate.Name.ShouldBe("Power management mode");
        pstate.Values.ShouldContain(v => v.Value == 1 && v.Label.Contains("maximum", StringComparison.OrdinalIgnoreCase));
        NvidiaSettingNames.Find(0xDEADBEEF).ShouldBeNull();
    }

    [Fact]
    public void Unknown_yaml_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => NvidiaSettingNames.LoadFromYaml("n.yaml", """
            - id: 0x00000001
              name: 'A'
              source: nvapi
              colour: red
            """)).Message.ShouldContain("n.yaml line 4");

    [Fact]
    public void Bad_id_rejected() =>
        Should.Throw<CatalogLoadException>(() => NvidiaSettingNames.LoadFromYaml("n.yaml", """
            - id: banana
              name: 'A'
              source: nvapi
            """)).Message.ShouldContain("hex");
}
