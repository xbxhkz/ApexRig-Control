using ApexRig.Core.Catalog;
using ApexRig.Core.Presets;
using ApexRig.Core.Tests.Fakes;
using static ApexRig.Core.Tests.Fakes.TweakBuilder;

namespace ApexRig.Core.Tests.Presets;

public class PresetLoaderTests
{
    private const string Yaml = """
        - id: preset.privacy
          name: Privacy
          description: Cuts telemetry.
          icon: ShieldLock24
          tweaks: [a.a, b.b, c.c]
        """;

    private static readonly TweakCatalog Cat = TweakBuilder.Catalog(Safe("a.a"), Safe("b.b"), Safe("c.c"), Safe("d.d"));

    private static PresetDefinition P(string id = "preset.x", string name = "X", bool builtIn = true, params string[] tweaks) =>
        new(id, name, "desc", "Star24", tweaks.Length == 0 ? ["a.a", "b.b", "c.c"] : tweaks, builtIn);

    private static IEnumerable<string> Rules(params PresetDefinition[] p) => PresetValidator.Validate(p, Cat).Select(e => e.Rule);

    [Fact]
    public void Loads_preset_fields()
    {
        var p = PresetLoader.LoadFromYaml("presets.yaml", Yaml).Single();
        p.ShouldBe(new PresetDefinition("preset.privacy", "Privacy", "Cuts telemetry.", "ShieldLock24", ["a.a", "b.b", "c.c"], true), new PresetComparer());
    }

    [Fact]
    public void Unknown_key_throws_with_file_and_line()
    {
        var ex = Should.Throw<CatalogLoadException>(() => PresetLoader.LoadFromYaml("presets.yaml", Yaml + "\n  actions: []"));
        ex.Message.ShouldContain("presets.yaml");
        ex.Message.ShouldContain("line");
        ex.Message.ShouldContain("actions");
    }

    [Fact]
    public void Valid_preset_has_no_errors() => Rules(P()).ShouldBeEmpty();

    [Fact]
    public void Rule_preset_id_format_rejects_builtin_without_prefix() => Rules(P(id: "privacy")).ShouldContain("preset-id-format");

    [Fact]
    public void Rule_preset_id_format_rejects_user_with_builtin_prefix() => Rules(P(id: "preset.mine", builtIn: false)).ShouldContain("preset-id-format");

    [Fact]
    public void Rule_preset_name_required_rejects_blank_name() => Rules(P(name: " ")).ShouldContain("preset-name-required");

    [Fact]
    public void Rule_preset_min_tweaks_rejects_two() => Rules(P(tweaks: ["a.a", "b.b"])).ShouldContain("preset-min-tweaks");

    [Fact]
    public void Rule_preset_unknown_tweak_rejects_missing_id() => Rules(P(tweaks: ["a.a", "b.b", "zz.zz"])).ShouldContain("preset-unknown-tweak");

    [Fact]
    public void Rule_preset_duplicate_tweak_rejects_repeat() => Rules(P(tweaks: ["a.a", "b.b", "b.b"])).ShouldContain("preset-duplicate-tweak");

    [Fact]
    public void Rule_preset_duplicate_id_rejects_two_with_same_id() => Rules(P(), P()).ShouldContain("preset-duplicate-id");

    [Fact]
    public void LoadEmbedded_does_not_throw() => Should.NotThrow(() => PresetLoader.LoadEmbedded());

    private sealed class PresetComparer : IEqualityComparer<PresetDefinition>
    {
        public bool Equals(PresetDefinition? a, PresetDefinition? b) => a is not null && b is not null &&
            a.Id == b.Id && a.Name == b.Name && a.Description == b.Description && a.Icon == b.Icon && a.BuiltIn == b.BuiltIn && a.TweakIds.SequenceEqual(b.TweakIds);
        public int GetHashCode(PresetDefinition p) => p.Id.GetHashCode();
    }
}
