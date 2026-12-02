using ApexRig.Core.Catalog;
using ApexRig.Core.Presets;

namespace ApexRig.Catalog.Tests;

public class PresetContentTests
{
    private static readonly TweakCatalog Catalog = CatalogLoader.LoadEmbedded();
    private static readonly IReadOnlyList<PresetDefinition> Presets = PresetLoader.LoadEmbedded();
    private static PresetDefinition P(string id) => Presets.Single(p => p.Id == id);
    private static Tier Highest(PresetDefinition p) => p.TweakIds.Select(id => Catalog.Find(id)!.Tier).Max();

    [Fact]
    public void Builtin_presets_validate_against_catalog() =>
        PresetValidator.Validate(Presets, Catalog).Select(e => $"{e.TweakId} [{e.Rule}] {e.Message}").ShouldBeEmpty();

    [Fact]
    public void Exactly_six_builtin_presets_with_expected_ids() =>
        Presets.Select(p => p.Id).ShouldBe(["preset.privacy", "preset.balanced-gaming", "preset.competitive",
            "preset.debloat-light", "preset.debloat-aggressive", "preset.laptop-battery"], ignoreOrder: true);

    [Fact]
    public void Laptop_battery_excludes_power_throttling_off() =>
        P("preset.laptop-battery").TweakIds.ShouldNotContain("perf.power-throttling.disable");

    [Fact]
    public void Balanced_gaming_and_debloat_light_are_safe_only()
    {
        Highest(P("preset.balanced-gaming")).ShouldBe(Tier.Safe);
        Highest(P("preset.debloat-light")).ShouldBe(Tier.Safe);
    }

    [Fact]
    public void Competitive_contains_all_of_balanced_gaming() =>
        P("preset.balanced-gaming").TweakIds.ShouldAllBe(id => P("preset.competitive").TweakIds.Contains(id));

    [Fact]
    public void Debloat_aggressive_contains_all_of_debloat_light() =>
        P("preset.debloat-light").TweakIds.ShouldAllBe(id => P("preset.debloat-aggressive").TweakIds.Contains(id));

    [Fact]
    public void Every_preset_has_a_description_of_substance() =>
        Presets.ShouldAllBe(p => p.Description.Length >= 40);
}
