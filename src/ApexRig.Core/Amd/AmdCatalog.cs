using System.Globalization;
using System.Text;
using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Amd;

/// <summary>One ADLX feature with ApexRig's explanation (catalog/amd-settings.yaml).</summary>
/// <param name="ValueLabels">Per field, friendly labels for values (fields with free ranges have none).</param>
public sealed record AmdCuratedSetting(AmdFeature Feature, string Title, string Description, string Implications,
    Evidence Evidence, Tier Tier, IReadOnlyDictionary<string, int>? Recommended,
    IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> ValueLabels, IReadOnlyList<string> Sources);

/// <summary>An undocumented ADL profile property that sets one feature field per game (catalog/amd-profile-properties.yaml).</summary>
/// <param name="Values">Field value → the property's text value.</param>
public sealed record AmdProfileProperty(AmdFeature Feature, string Field, string Property,
    IReadOnlyDictionary<int, string> Values, IReadOnlyList<string> Sources);

/// <summary>A known raw driver setting under the adapter's UMD key (catalog/amd-umd-names.yaml).</summary>
public sealed record AmdUmdName(string Name, string Title, RegistryValue? Default, IReadOnlyList<string> Sources);

public static class AmdCatalog
{
    public const string CuratedResource = "reference/amd-settings.yaml";
    public const string PropertiesResource = "reference/amd-profile-properties.yaml";
    public const string UmdResource = "reference/amd-umd-names.yaml";

    private static readonly HashSet<string> CuratedKeys =
        ["feature", "title", "evidence", "tier", "description", "implications", "recommended", "labels", "sources"];
    private static readonly HashSet<string> PropertyKeys = ["feature", "field", "property", "values", "sources", "predefinedProfile"];
    private static readonly HashSet<string> UmdKeys = ["name", "title", "default", "sources"];

    public static IReadOnlyList<AmdCuratedSetting> LoadCurated() => Embedded(CuratedResource, CuratedFromYaml);
    public static IReadOnlyList<AmdProfileProperty> LoadProfileProperties() => Embedded(PropertiesResource, ProfilePropertiesFromYaml);
    public static IReadOnlyList<AmdUmdName> LoadUmdNames() => Embedded(UmdResource, UmdNamesFromYaml);

    /// <summary>A UMD binary text value as the driver stores it: UTF-16LE, no terminator.</summary>
    public static byte[] Utf16(string text) => Encoding.Unicode.GetBytes(text);

    public static IReadOnlyList<AmdCuratedSetting> CuratedFromYaml(string file, string yaml) =>
        NvidiaYaml.RootList(file, yaml).Select(node =>
        {
            var m = NvidiaYaml.Mapping(file, node, CuratedKeys);
            var feature = Feature(file, m);
            var fields = AmdFeatures.Fields(feature);
            IReadOnlyDictionary<string, int>? recommended = NvidiaYaml.Opt(m, "recommended") is { } r
                ? FieldMap(file, r, fields, v => Int(file, v)) : null;
            var labels = NvidiaYaml.Opt(m, "labels") is { } l
                ? FieldMap(file, l, fields, v => IntMap(file, v, s => s))
                : new Dictionary<string, IReadOnlyDictionary<int, string>>();
            return new AmdCuratedSetting(feature, NvidiaYaml.Str(file, m, "title"),
                NvidiaYaml.Str(file, m, "description").Trim(), NvidiaYaml.Str(file, m, "implications").Trim(),
                Enum<Evidence>(file, m, "evidence"), Enum<Tier>(file, m, "tier"), recommended, labels, Sources(file, m, 1));
        }).ToList();

    public static IReadOnlyList<AmdProfileProperty> ProfilePropertiesFromYaml(string file, string yaml) =>
        NvidiaYaml.RootList(file, yaml).Select(node =>
        {
            var m = NvidiaYaml.Mapping(file, node, PropertyKeys);
            var feature = Feature(file, m);
            var field = NvidiaYaml.Str(file, m, "field");
            if (!AmdFeatures.Fields(feature).Contains(field))
                throw NvidiaYaml.Error(file, m.Start, $"'{field}' is not a field of {feature} ({string.Join(", ", AmdFeatures.Fields(feature))})");
            var predefined = !string.IsNullOrWhiteSpace(NvidiaYaml.OptStr(m, "predefinedProfile"));
            var sources = Sources(file, m, 1);
            if (sources.Count < 2 && !predefined)
                throw NvidiaYaml.Error(file, m.Start, "profile properties need two independent sources, or one plus 'predefinedProfile'");
            var values = NvidiaYaml.Opt(m, "values") is { } v ? IntMap(file, v, s => s) : throw NvidiaYaml.Error(file, m.Start, "missing 'values'");
            return new AmdProfileProperty(feature, field, NvidiaYaml.Str(file, m, "property"), values, sources);
        }).ToList();

    public static IReadOnlyList<AmdUmdName> UmdNamesFromYaml(string file, string yaml) =>
        NvidiaYaml.RootList(file, yaml).Select(node =>
        {
            var m = NvidiaYaml.Mapping(file, node, UmdKeys);
            RegistryValue? def = null;
            if (NvidiaYaml.Opt(m, "default") is { } d)
            {
                var dm = NvidiaYaml.Mapping(file, d, new HashSet<string> { "type", "value" });
                var text = NvidiaYaml.Str(file, dm, "value");
                def = NvidiaYaml.Str(file, dm, "type") switch
                {
                    "text" => new RegistryValue(RegKind.Binary, Utf16(text)),
                    "string" => new RegistryValue(RegKind.String, text),
                    "dword" when uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) => new RegistryValue(RegKind.DWord, u),
                    _ => throw NvidiaYaml.Error(file, dm.Start, "default type must be text, string or dword (with a number)"),
                };
            }
            return new AmdUmdName(NvidiaYaml.Str(file, m, "name"), NvidiaYaml.Str(file, m, "title"), def, Sources(file, m, 1));
        }).ToList();

    private static IReadOnlyList<T> Embedded<T>(string resource, Func<string, string, IReadOnlyList<T>> parse)
    {
        using var s = typeof(AmdCatalog).Assembly.GetManifestResourceStream(resource)
                      ?? throw new CatalogLoadException($"{resource} is not embedded");
        using var r = new StreamReader(s);
        return parse(Path.GetFileName(resource), r.ReadToEnd());
    }

    private static AmdFeature Feature(string file, YamlMappingNode m) =>
        System.Enum.TryParse<AmdFeature>(NvidiaYaml.Str(file, m, "feature"), ignoreCase: true, out var f) && System.Enum.IsDefined(f) ? f
            : throw NvidiaYaml.Error(file, m.Start, $"'feature' must be one of: {string.Join(", ", System.Enum.GetNames<AmdFeature>())}");

    private static T Enum<T>(string file, YamlMappingNode m, string key) where T : struct, Enum =>
        System.Enum.TryParse<T>(NvidiaYaml.Str(file, m, key), ignoreCase: true, out var e) && System.Enum.IsDefined(e) ? e
            : throw NvidiaYaml.Error(file, m.Start, $"'{key}' must be one of: {string.Join(", ", System.Enum.GetNames<T>())}");

    private static IReadOnlyList<string> Sources(string file, YamlMappingNode m, int min)
    {
        if (NvidiaYaml.Opt(m, "sources") is not YamlSequenceNode seq || seq.Children.Count < min)
            throw NvidiaYaml.Error(file, m.Start, "missing 'sources' (a list of https URLs)");
        return seq.Select(n => n is YamlScalarNode { Value: { } u } && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? u : throw NvidiaYaml.Error(file, n.Start, "sources must be https URLs")).ToList();
    }

    private static int Int(string file, YamlNode n) =>
        n is YamlScalarNode { Value: { } s } && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i
            : throw NvidiaYaml.Error(file, n.Start, "must be a whole number");

    private static IReadOnlyDictionary<string, T> FieldMap<T>(string file, YamlNode node, IReadOnlyList<string> fields, Func<YamlNode, T> value)
    {
        if (node is not YamlMappingNode m) throw NvidiaYaml.Error(file, node.Start, "must be a mapping of field names");
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (k, v) in m.Children)
        {
            var key = (k as YamlScalarNode)?.Value ?? "";
            if (!fields.Contains(key)) throw NvidiaYaml.Error(file, k.Start, $"unknown field '{key}' (fields: {string.Join(", ", fields)})");
            result[key] = value(v);
        }
        return result;
    }

    private static IReadOnlyDictionary<int, T> IntMap<T>(string file, YamlNode node, Func<string, T> value)
    {
        if (node is not YamlMappingNode m) throw NvidiaYaml.Error(file, node.Start, "must be a mapping of numbers to text");
        return m.Children.ToDictionary(kv => Int(file, kv.Key),
            kv => kv.Value is YamlScalarNode { Value: { } s } ? value(s) : throw NvidiaYaml.Error(file, kv.Value.Start, "must be text"));
    }
}
