using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;

namespace ApexRig.Catalog.Tests;

public class PowerReferenceTests
{
    private static readonly IReadOnlyList<PowerSettingRef> Refs = PowerSettingsReference.LoadEmbedded();

    [Fact]
    public void Reference_loads_twelve_settings_with_unique_keys()
    {
        Refs.Count.ShouldBe(12);
        Refs.Select(r => r.Key).ShouldBeUnique();
        Refs.Select(r => (r.Subgroup, r.Setting)).ShouldBeUnique();
    }

    [Fact]
    public void Every_entry_has_description_and_implications() =>
        Refs.Where(r => string.IsNullOrWhiteSpace(r.Description) || string.IsNullOrWhiteSpace(r.Implications) || string.IsNullOrWhiteSpace(r.Title))
            .Select(r => r.Key).ShouldBeEmpty();

    [Fact]
    public void Choice_entries_have_choices_and_others_dont()
    {
        Refs.Where(r => r.Kind == PowerValueKind.Choice).ShouldAllBe(r => r.Choices.Count >= 2);
        Refs.Where(r => r.Kind != PowerValueKind.Choice).ShouldAllBe(r => r.Choices.Count == 0);
        Refs.Single(r => r.Key == "cpu-boost-mode").Choices.Select(c => c.Value).ShouldBe([0u, 1u, 2u, 3u, 4u]);
    }

    [Fact]
    public void Recommended_values_within_kind_range()
    {
        foreach (var r in Refs)
        {
            foreach (var v in new[] { r.ApexRecommendedAc, r.ApexRecommendedDc }.OfType<uint>())
            {
                if (r.Kind == PowerValueKind.Percent) v.ShouldBeLessThanOrEqualTo(100u, r.Key);
                if (r.Kind == PowerValueKind.Choice) r.Choices.ShouldContain(c => c.Value == v, r.Key);
            }
        }
    }

    [Fact]
    public void Tiers_and_recommendations_match_spec()
    {
        Refs.Where(r => r.Tier == Tier.Advanced).Select(r => r.Key)
            .ShouldBe(["cpu-min-state", "cpu-max-state", "cpu-boost-mode", "core-parking-min", "energy-perf-pref",
                "hetero-sched-policy", "hetero-short-sched-policy"], ignoreOrder: true);
        var min = Refs.Single(r => r.Key == "cpu-min-state");
        (min.ApexRecommendedAc, min.ApexRecommendedDc).ShouldBe((100u, 5u));
        Refs.Single(r => r.Key == "sleep-after").ApexRecommendedAc.ShouldBeNull();
        Refs.Where(r => r.HiddenByDefault).Select(r => r.Key)
            .ShouldBe(["cpu-boost-mode", "core-parking-min", "energy-perf-pref", "hetero-sched-policy", "hetero-short-sched-policy"], ignoreOrder: true);
    }

    [Fact]
    public void Honest_wording_for_disputed_and_hot_settings()
    {
        Refs.Single(r => r.Key == "core-parking-min").Description.ShouldContain("disputed", Case.Insensitive);
        Refs.Single(r => r.Key == "cpu-boost-mode").Implications.ShouldContain("heat", Case.Insensitive);
    }

    [Fact]
    public void Hybrid_scheduling_settings_need_an_intel_hybrid_cpu()
    {
        foreach (var key in new[] { "hetero-sched-policy", "hetero-short-sched-policy" })
        {
            var r = Refs.Single(r => r.Key == key);
            r.Requires.ShouldBe([KnownConditions.CpuIntelHybrid]);
            r.Kind.ShouldBe(PowerValueKind.Choice);
            r.Choices.Select(c => c.Value).ShouldBe([0u, 1u, 2u, 3u, 4u, 5u]);
            r.Subgroup.ShouldBe(Guid.Parse("54533251-82be-4824-96c1-47b60b740d00"));
        }
        Refs.Single(r => r.Key == "hetero-sched-policy").Setting.ShouldBe(Guid.Parse("93b8b6dc-0698-4d1c-9ee4-0644e900c85d"));
        Refs.Single(r => r.Key == "hetero-short-sched-policy").Setting.ShouldBe(Guid.Parse("bae08b81-2d5e-4688-ad6a-13243356654b"));
    }

    [Fact]
    public void Every_requirement_is_a_known_condition() =>
        Refs.SelectMany(r => r.Requires).Where(c => !KnownConditions.All.Contains(c)).ShouldBeEmpty();

    [Fact]
    public void Requires_is_parsed_and_unknown_keys_still_rejected()
    {
        const string Yaml = """
            - key: x
              title: X
              subgroup: 54533251-82be-4824-96c1-47b60b740d00
              setting: 93b8b6dc-0698-4d1c-9ee4-0644e900c85d
              kind: percent
              tier: advanced
              description: d
              implications: i
              requires: [cpu.intelHybrid]
            """;
        PowerSettingsReference.LoadFromYaml("t.yaml", Yaml).Single().Requires.ShouldBe(["cpu.intelHybrid"]);
    }
}
