using ApexRig.Core.Catalog;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Presets;

/// <summary>Loads built-in presets from YAML. Unknown keys are rejected with file and line, like the tweak catalog.</summary>
public static class PresetLoader
{
    public const string ResourceName = "presets/presets.yaml";
    private static readonly HashSet<string> Allowed = ["id", "name", "description", "icon", "tweaks"];

    public static IReadOnlyList<PresetDefinition> LoadEmbedded()
    {
        using var s = typeof(PresetLoader).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return [];
        using var r = new StreamReader(s);
        return LoadFromYaml("presets.yaml", r.ReadToEnd());
    }

    public static IReadOnlyList<PresetDefinition> LoadFromYaml(string fileName, string yaml)
    {
        CatalogLoadException Error(Mark at, string msg) => new($"{fileName} line {at.Line}: {msg}");

        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw Error(ex.Start, ex.Message); }
        if (stream.Documents.Count == 0) return [];
        if (stream.Documents[0].RootNode is not YamlSequenceNode root)
            throw Error(stream.Documents[0].RootNode.Start, "presets file must be a list");

        var result = new List<PresetDefinition>();
        foreach (var node in root)
        {
            if (node is not YamlMappingNode m) throw Error(node.Start, "each preset must be a mapping");
            foreach (var (k, _) in m.Children)
                if (k is YamlScalarNode { Value: { } key } && !Allowed.Contains(key))
                    throw Error(k.Start, $"unknown key '{key}' (allowed: {string.Join(", ", Allowed)})");

            string Str(string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) && v is YamlScalarNode s
                ? s.Value ?? "" : throw Error(m.Start, $"missing '{key}'");
            var tweaks = m.Children.TryGetValue(new YamlScalarNode("tweaks"), out var t) && t is YamlSequenceNode seq
                ? seq.Select(n => n is YamlScalarNode sc ? sc.Value ?? "" : throw Error(n.Start, "tweak ids must be text")).ToList()
                : throw Error(m.Start, "missing 'tweaks' list");

            result.Add(new PresetDefinition(Str("id"), Str("name"), Str("description").Trim(), Str("icon"), tweaks, BuiltIn: true));
        }
        return result;
    }
}
