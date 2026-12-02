using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;

namespace ApexRig.Catalog.Tests;

public class NvidiaCuratedTests
{
    private static readonly IReadOnlyList<NvidiaCuratedSetting> Curated = NvidiaCurated.LoadEmbedded();

    [Fact]
    public void Loads_20_to_30_settings_unique_keys_and_ids()
    {
        Curated.Count.ShouldBeInRange(20, 30);
        Curated.Select(c => c.Key).ShouldBeUnique();
        Curated.Select(c => c.Id).ShouldBeUnique();
    }

    [Fact]
    public void Every_id_is_in_the_name_table() =>
        Curated.Where(c => NvidiaSettingNames.Find(c.Id) is null).Select(c => c.Key).ShouldBeEmpty();

    [Fact]
    public void Every_entry_has_description_implications_and_values() =>
        Curated.Where(c => string.IsNullOrWhiteSpace(c.Description) || string.IsNullOrWhiteSpace(c.Implications)
                           || string.IsNullOrWhiteSpace(c.Title) || c.Values.Count < 2)
            .Select(c => c.Key).ShouldBeEmpty();

    [Fact]
    public void Critical_entries_have_recovery()
    {
        Curated.Where(c => c.Tier == Tier.Critical).ShouldNotBeEmpty();
        Curated.Where(c => c.Tier == Tier.Critical).ShouldAllBe(c => !string.IsNullOrWhiteSpace(c.Recovery));
        Curated.Single(c => c.Key == "rbar-enable").Tier.ShouldBe(Tier.Critical);
    }

    [Fact]
    public void Recommended_value_is_one_of_values() =>
        Curated.Where(c => c.Recommended is { } r && !c.Values.Any(v => v.Value == r)).Select(c => c.Key).ShouldBeEmpty();

    [Fact]
    public void Missing_values_come_from_the_name_table()
    {
        var pstate = Curated.Single(c => c.Key == "power-management-mode");
        pstate.Values.ShouldContain(v => v.Value == 1 && v.Label == "Prefer maximum performance");
    }

    [Fact]
    public void Display_only_settings_are_not_curated()
    {
        // Review I6: 0x0005F543 only records what NVIDIA Control Panel shows; it changes nothing.
        Curated.ShouldNotContain(c => c.Id == 0x0005F543);
        var ull = Curated.Single(c => c.Key == "ultra-low-latency");
        ull.Id.ShouldBe(0x10835000u);
        Curated.Single(c => c.Key == "max-prerendered-frames").Recommended.ShouldBe(1u);
    }

    [Fact]
    public void Unknown_key_rejected_with_line() =>
        Should.Throw<CatalogLoadException>(() => NvidiaCurated.LoadFromYaml("c.yaml", """
            - key: x
              id: 0x1057EB71
              title: X
              evidence: reported
              tier: safe
              description: d
              implications: i
              bogus: 1
            """)).Message.ShouldContain("c.yaml line 8");
}
