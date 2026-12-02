using System.Text.RegularExpressions;
using ApexRig.Core.Catalog;

namespace ApexRig.Core.Presets;

public static partial class PresetValidator
{
    public const int MinTweaks = 3;

    [GeneratedRegex(@"^preset\.[a-z0-9-]+$")] private static partial Regex BuiltInId();
    [GeneratedRegex(@"^user\.[a-z0-9-]+$")] private static partial Regex UserId();

    /// <summary>Returns every problem; the ValidationError.TweakId field carries the preset id.</summary>
    public static IReadOnlyList<ValidationError> Validate(IReadOnlyList<PresetDefinition> presets, TweakCatalog catalog)
    {
        var errors = new List<ValidationError>();
        foreach (var dup in presets.GroupBy(p => p.Id).Where(g => g.Count() > 1))
            errors.Add(new(dup.Key, "preset-duplicate-id", $"preset id '{dup.Key}' is used {dup.Count()} times"));

        foreach (var p in presets)
        {
            void Err(string rule, string msg) => errors.Add(new(p.Id, rule, msg));
            if (!(p.BuiltIn ? BuiltInId() : UserId()).IsMatch(p.Id))
                Err("preset-id-format", p.BuiltIn ? "built-in preset ids look like 'preset.name'" : "user preset ids look like 'user.name'");
            if (string.IsNullOrWhiteSpace(p.Name)) Err("preset-name-required", "a preset needs a name");
            if (p.TweakIds.Count < MinTweaks) Err("preset-min-tweaks", $"a preset needs at least {MinTweaks} tweaks");
            foreach (var id in p.TweakIds.Where(id => catalog.Find(id) is null))
                Err("preset-unknown-tweak", $"tweak '{id}' is not in the catalog");
            foreach (var dup in p.TweakIds.GroupBy(x => x).Where(g => g.Count() > 1))
                Err("preset-duplicate-tweak", $"tweak '{dup.Key}' is listed more than once");
        }
        return errors;
    }
}
