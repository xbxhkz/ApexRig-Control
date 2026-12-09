using System.Globalization;
using System.Text.RegularExpressions;
using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;
using ApexRig.Core.Platform;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Intel;

/// <summary>One IGCL 3D feature with ApexRig's explanation (catalog/intel-settings.yaml).</summary>
/// <param name="ValueLabels">Friendly labels for values (range features label only special values such as 0 = off).</param>
public sealed record IntelCuratedSetting(IntelFeature Feature, string Title, string Description, string Implications,
    Evidence Evidence, Tier Tier, int? Recommended, IReadOnlyDictionary<int, string> ValueLabels, IReadOnlyList<string> Sources);

/// <summary>A known raw value in the Intel adapter's class key (catalog/intel-raw-names.yaml).</summary>
public sealed record IntelRawName(string Name, string Title, RegistryValue? Default, IReadOnlyList<string> Sources);

/// <summary>PCI device ids (<c>DEV_56A0</c> form) of Intel Arc discrete GPUs (catalog/intel-arc-devices.yaml).</summary>
public sealed record IntelArcDevices(IReadOnlyList<string> DeviceIds, IReadOnlyList<string> Sources)
{
    /// <summary>Whether a PNP id (<c>PCI\VEN_8086&amp;DEV_56A0&amp;…</c>) is an Arc discrete GPU.</summary>
    public bool IsArc(string pnpDeviceId) =>
        pnpDeviceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
        && DeviceIds.Any(d => pnpDeviceId.Contains(d + "&", StringComparison.OrdinalIgnoreCase)
                              || pnpDeviceId.EndsWith(d, StringComparison.OrdinalIgnoreCase));
}

public static partial class IntelCatalog
{
    public const string CuratedResource = "reference/intel-settings.yaml";
    public const string RawResource = "reference/intel-raw-names.yaml";
    public const string ArcResource = "reference/intel-arc-devices.yaml";

    private static readonly HashSet<string> CuratedKeys =
        ["feature", "title", "evidence", "tier", "description", "implications", "recommended", "labels", "sources"];
    private static readonly HashSet<string> RawKeys = ["name", "title", "default", "sources"];
    private static readonly HashSet<string> ArcKeys = ["ids", "sources"];

    [GeneratedRegex("^DEV_[0-9A-F]{4}$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceId();

    public static IReadOnlyList<IntelCuratedSetting> LoadCurated() => Embedded(CuratedResource, CuratedFromYaml);
    public static IReadOnlyList<IntelRawName> LoadRawNames() => Embedded(RawResource, RawNamesFromYaml);
    public static IntelArcDevices LoadArcDevices() => Embedded(ArcResource, ArcDevicesFromYaml);

    public static IReadOnlyList<IntelCuratedSetting> CuratedFromYaml(string file, string yaml) =>
        NvidiaYaml.RootList(file, yaml).Select(node =>
        {
            var m = NvidiaYaml.Mapping(file, node, CuratedKeys);
            var feature = Enum<IntelFeature>(file, m, "feature");
            int? recommended = NvidiaYaml.Opt(m, "recommended") is { } r ? Int(file, r) : null;
            var labels = NvidiaYaml.Opt(m, "labels") is { } l ? IntMap(file, l) : new Dictionary<int, string>();
            return new IntelCuratedSetting(feature, NvidiaYaml.Str(file, m, "title"),
                NvidiaYaml.Str(file, m, "description").Trim(), NvidiaYaml.Str(file, m, "implications").Trim(),
                Enum<Evidence>(file, m, "evidence"), Enum<Tier>(file, m, "tier"), recommended, labels, Sources(file, m));
        }).ToList();

    public static IReadOnlyList<IntelRawName> RawNamesFromYaml(string file, string yaml) =>
        NvidiaYaml.RootList(file, yaml).Select(node =>
        {
            var m = NvidiaYaml.Mapping(file, node, RawKeys);
            RegistryValue? def = null;
            if (NvidiaYaml.Opt(m, "default") is { } d)
            {
                var dm = NvidiaYaml.Mapping(file, d, new HashSet<string> { "type", "value" });
                var text = NvidiaYaml.Str(file, dm, "value");
                def = NvidiaYaml.Str(file, dm, "type") switch
                {
                    "string" => new RegistryValue(RegKind.String, text),
                    "dword" when uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) => new RegistryValue(RegKind.DWord, u),
                    _ => throw NvidiaYaml.Error(file, dm.Start, "default type must be string or dword (with a number)"),
                };
            }
            return new IntelRawName(NvidiaYaml.Str(file, m, "name"), NvidiaYaml.Str(file, m, "title"), def, Sources(file, m));
        }).ToList();

    public static IntelArcDevices ArcDevicesFromYaml(string file, string yaml)
    {
        var ids = new List<string>();
        var sources = new List<string>();
        foreach (var node in NvidiaYaml.RootList(file, yaml))
        {
            var m = NvidiaYaml.Mapping(file, node, ArcKeys);
            if (NvidiaYaml.Opt(m, "ids") is not YamlSequenceNode seq) throw NvidiaYaml.Error(file, m.Start, "missing 'ids' (a list of DEV_xxxx)");
            foreach (var n in seq)
            {
                var id = (n as YamlScalarNode)?.Value ?? "";
                if (!DeviceId().IsMatch(id)) throw NvidiaYaml.Error(file, n.Start, $"'{id}' isn't a device id like DEV_56A0");
                ids.Add(id.ToUpperInvariant());
            }
            sources.AddRange(Sources(file, m));
        }
        return new IntelArcDevices(ids, sources);
    }

    private static T Embedded<T>(string resource, Func<string, string, T> parse)
    {
        using var s = typeof(IntelCatalog).Assembly.GetManifestResourceStream(resource)
                      ?? throw new CatalogLoadException($"{resource} is not embedded");
        using var r = new StreamReader(s);
        return parse(Path.GetFileName(resource), r.ReadToEnd());
    }

    private static T Enum<T>(string file, YamlMappingNode m, string key) where T : struct, Enum =>
        System.Enum.TryParse<T>(NvidiaYaml.Str(file, m, key), ignoreCase: true, out var e) && System.Enum.IsDefined(e) ? e
            : throw NvidiaYaml.Error(file, m.Start, $"'{key}' must be one of: {string.Join(", ", System.Enum.GetNames<T>())}");

    private static IReadOnlyList<string> Sources(string file, YamlMappingNode m)
    {
        if (NvidiaYaml.Opt(m, "sources") is not YamlSequenceNode seq || seq.Children.Count == 0)
            throw NvidiaYaml.Error(file, m.Start, "missing 'sources' (a list of https URLs)");
        return seq.Select(n => n is YamlScalarNode { Value: { } u } && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? u : throw NvidiaYaml.Error(file, n.Start, "sources must be https URLs")).ToList();
    }

    private static int Int(string file, YamlNode n) =>
        n is YamlScalarNode { Value: { } s } && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i
            : throw NvidiaYaml.Error(file, n.Start, "must be a whole number");

    private static IReadOnlyDictionary<int, string> IntMap(string file, YamlNode node)
    {
        if (node is not YamlMappingNode m) throw NvidiaYaml.Error(file, node.Start, "must be a mapping of numbers to text");
        return m.Children.ToDictionary(kv => Int(file, kv.Key),
            kv => kv.Value is YamlScalarNode { Value: { } s } ? s : throw NvidiaYaml.Error(file, kv.Value.Start, "must be text"));
    }
}
