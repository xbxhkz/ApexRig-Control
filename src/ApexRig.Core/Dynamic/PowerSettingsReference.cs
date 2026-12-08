using System.Globalization;
using ApexRig.Core.Catalog;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Dynamic;

public enum PowerValueKind { Percent, Seconds, Choice }

/// <summary>One curated power plan setting: what it is, what changing it costs, and what ApexRig suggests.</summary>
public sealed record PowerSettingRef(string Key, string Title, Guid Subgroup, Guid Setting, PowerValueKind Kind,
    string Description, string Implications, IReadOnlyList<BreakItem> Breaks, Tier Tier,
    IReadOnlyList<(uint Value, string Label)> Choices, uint? ApexRecommendedAc, uint? ApexRecommendedDc, bool HiddenByDefault)
{
    /// <summary>Conditions this PC must meet for the setting to be offered (e.g. <c>cpu.intelHybrid</c>).</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];
}

/// <summary>Loads catalog/power-settings.yaml. Unknown keys are rejected with file and line, like the tweak catalog.</summary>
public static class PowerSettingsReference
{
    public const string ResourceName = "reference/power-settings.yaml";
    private static readonly HashSet<string> Allowed =
        ["key", "title", "subgroup", "setting", "kind", "tier", "description", "implications", "breaks", "choices", "recommended", "hidden", "requires"];

    /// <summary>The settings this PC meets every requirement of.</summary>
    public static IReadOnlyList<PowerSettingRef> For(IReadOnlyList<PowerSettingRef> reference, ApexRig.Core.Platform.ILiveConditions conditions) =>
        reference.Where(r => r.Requires.All(conditions.IsTrue)).ToList();

    public static IReadOnlyList<PowerSettingRef> LoadEmbedded()
    {
        using var s = typeof(PowerSettingsReference).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return [];
        using var r = new StreamReader(s);
        return LoadFromYaml("power-settings.yaml", r.ReadToEnd());
    }

    public static IReadOnlyList<PowerSettingRef> LoadFromYaml(string fileName, string yaml)
    {
        CatalogLoadException Error(Mark at, string msg) => new($"{fileName} line {at.Line}: {msg}");

        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw Error(ex.Start, ex.Message); }
        if (stream.Documents.Count == 0) return [];
        if (stream.Documents[0].RootNode is not YamlSequenceNode root)
            throw Error(stream.Documents[0].RootNode.Start, "power settings file must be a list");

        var result = new List<PowerSettingRef>();
        foreach (var node in root)
        {
            if (node is not YamlMappingNode m) throw Error(node.Start, "each entry must be a mapping");
            foreach (var (k, _) in m.Children)
                if (k is YamlScalarNode { Value: { } key } && !Allowed.Contains(key))
                    throw Error(k.Start, $"unknown key '{key}' (allowed: {string.Join(", ", Allowed)})");

            YamlNode? Opt(YamlMappingNode map, string key) => map.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : null;
            string Str(YamlMappingNode map, string key) => Opt(map, key) is YamlScalarNode s
                ? s.Value ?? "" : throw Error(map.Start, $"missing '{key}'");
            Guid G(string key) => Guid.TryParse(Str(m, key), out var g) ? g : throw Error(m.Start, $"'{key}' must be a GUID");
            uint U(YamlMappingNode map, string key) =>
                uint.TryParse(Str(map, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) ? u
                    : throw Error(map.Start, $"'{key}' must be a whole number");
            T E<T>(string key) where T : struct, Enum =>
                Enum.TryParse<T>(Str(m, key), ignoreCase: true, out var e) && Enum.IsDefined(e) ? e
                    : throw Error(m.Start, $"'{key}' must be one of: {string.Join(", ", Enum.GetNames<T>())}");
            IEnumerable<YamlMappingNode> Maps(string key) => Opt(m, key) switch
            {
                null => [],
                YamlSequenceNode seq => seq.Select(n => n as YamlMappingNode ?? throw Error(n.Start, $"'{key}' items must be mappings")),
                var n => throw Error(n.Start, $"'{key}' must be a list"),
            };

            var kind = E<PowerValueKind>("kind");
            var choices = Maps("choices").Select(c => (U(c, "value"), Str(c, "label"))).ToList();
            if (kind == PowerValueKind.Choice && choices.Count < 2) throw Error(m.Start, "a choice setting needs at least two 'choices'");
            if (kind != PowerValueKind.Choice && choices.Count > 0) throw Error(m.Start, "'choices' is only for kind: choice");

            uint? recAc = null, recDc = null;
            if (Opt(m, "recommended") is { } rn)
            {
                var rec = rn as YamlMappingNode ?? throw Error(rn.Start, "'recommended' must be a mapping");
                (recAc, recDc) = (U(rec, "ac"), U(rec, "dc"));
            }
            var hidden = Opt(m, "hidden") is YamlScalarNode h
                ? bool.TryParse(h.Value, out var hb) ? hb : throw Error(h.Start, "'hidden' must be true or false")
                : false;

            result.Add(new PowerSettingRef(Str(m, "key"), Str(m, "title"), G("subgroup"), G("setting"), kind,
                Str(m, "description").Trim(), Str(m, "implications").Trim(),
                Maps("breaks").Select(b => new BreakItem(Str(b, "feature"), Str(b, "detail").Trim())).ToList(),
                E<Tier>("tier"), choices, recAc, recDc, hidden)
            {
                Requires = Opt(m, "requires") switch
                {
                    null => [],
                    YamlSequenceNode seq => seq.Select(n => n is YamlScalarNode { Value: { } v } ? v : throw Error(n.Start, "'requires' entries must be text")).ToList(),
                    var n => throw Error(n.Start, "'requires' must be a list"),
                },
            });
        }
        return result;
    }
}
