using ApexRig.Core.Catalog;
using ApexRig.Core.Nvidia;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>Hardware a component only makes sense with; rows with a need are shown only when the PC has it.</summary>
public enum HardwareNeed { None, NvidiaHdAudio, NvidiaUsbC, Laptop }

/// <summary>An NVIDIA driver package component as the Driver tab explains it.</summary>
/// <param name="Requires">Other listed components it needs (from NVIDIA's .nvi files), so the tab can show the closure
/// before anything is downloaded. The pipeline closes again over the real package, which has the final say.</param>
public sealed record ComponentInfo(string Package, string Title, string Description, string WithoutIt, bool DefaultOn,
    bool Required, HardwareNeed Needs, IReadOnlyList<string> Requires)
{
    public ComponentInfo(string package, string title, string description, string withoutIt, bool defaultOn, bool required, HardwareNeed needs)
        : this(package, title, description, withoutIt, defaultOn, required, needs, []) { }
}

/// <summary>Loads catalog/nvidia-driver-components.yaml.</summary>
public static class ComponentReference
{
    public const string ResourceName = "reference/nvidia-driver-components.yaml";
    private static readonly HashSet<string> Allowed = ["package", "title", "required", "on", "needs", "description", "withoutIt", "requires"];
    private static readonly Lazy<IReadOnlyList<ComponentInfo>> Embedded = new(LoadEmbedded);

    public static IReadOnlyList<ComponentInfo> LoadEmbedded()
    {
        using var s = typeof(ComponentReference).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return [];
        using var r = new StreamReader(s);
        return LoadFromYaml("nvidia-driver-components.yaml", r.ReadToEnd());
    }

    public static ComponentInfo? Find(string package) => Embedded.Value.FirstOrDefault(c => c.Package == package);

    public static IReadOnlyList<ComponentInfo> LoadFromYaml(string fileName, string yaml)
    {
        var result = new List<ComponentInfo>();
        foreach (var node in NvidiaYaml.RootList(fileName, yaml))
        {
            var m = NvidiaYaml.Mapping(fileName, node, Allowed);
            bool B(string key, bool fallback) => NvidiaYaml.OptStr(m, key) switch
            {
                null => fallback,
                var v when bool.TryParse(v, out var b) => b,
                _ => throw NvidiaYaml.Error(fileName, m.Start, $"'{key}' must be true or false"),
            };
            var needs = NvidiaYaml.Str(fileName, m, "needs");
            var need = Enum.TryParse<HardwareNeed>(needs, ignoreCase: true, out var n) && Enum.IsDefined(n) ? n
                : throw NvidiaYaml.Error(fileName, m.Start, $"'needs' must be one of: {string.Join(", ", Enum.GetNames<HardwareNeed>())}");
            result.Add(new ComponentInfo(NvidiaYaml.Str(fileName, m, "package"), NvidiaYaml.Str(fileName, m, "title"),
                NvidiaYaml.Str(fileName, m, "description").Trim(), NvidiaYaml.Str(fileName, m, "withoutIt").Trim(),
                B("on", false), B("required", false), need, Requires(m)));
        }
        var names = result.Select(c => c.Package).ToHashSet(StringComparer.Ordinal);
        foreach (var c in result)
            foreach (var r in c.Requires.Where(r => !names.Contains(r)))
                throw new CatalogLoadException($"{fileName}: {c.Package} requires '{r}', which isn't listed");
        return result;

        IReadOnlyList<string> Requires(YamlDotNet.RepresentationModel.YamlMappingNode m) => NvidiaYaml.Opt(m, "requires") switch
        {
            null => [],
            YamlDotNet.RepresentationModel.YamlSequenceNode seq => seq.Children.Select(n => n is YamlDotNet.RepresentationModel.YamlScalarNode { Value: { Length: > 0 } v } ? v
                : throw NvidiaYaml.Error(fileName, n.Start, "'requires' entries must be package names")).ToList(),
            var n => throw NvidiaYaml.Error(fileName, n.Start, "'requires' must be a list of package names"),
        };
    }
}
