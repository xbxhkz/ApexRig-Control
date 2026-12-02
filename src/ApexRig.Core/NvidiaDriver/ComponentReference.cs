using ApexRig.Core.Nvidia;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>Hardware a component only makes sense with; rows with a need are shown only when the PC has it.</summary>
public enum HardwareNeed { None, NvidiaHdAudio, NvidiaUsbC, Laptop }

/// <summary>An NVIDIA driver package component as the Driver tab explains it.</summary>
public sealed record ComponentInfo(string Package, string Title, string Description, string WithoutIt, bool DefaultOn,
    bool Required, HardwareNeed Needs);

/// <summary>Loads catalog/nvidia-driver-components.yaml.</summary>
public static class ComponentReference
{
    public const string ResourceName = "reference/nvidia-driver-components.yaml";
    private static readonly HashSet<string> Allowed = ["package", "title", "required", "on", "needs", "description", "withoutIt"];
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
                B("on", false), B("required", false), need));
        }
        return result;
    }
}
