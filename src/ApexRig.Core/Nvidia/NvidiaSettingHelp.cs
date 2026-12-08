namespace ApexRig.Core.Nvidia;

/// <summary>Loads catalog/nvidia-setting-help.yaml: short, documented explanations of NVIDIA driver settings.</summary>
public static class NvidiaSettingHelp
{
    public const string ResourceName = "reference/nvidia-setting-help.yaml";

    /// <summary>Shown for settings with neither a help entry nor a curated description.</summary>
    public const string Undocumented =
        "Internal NVIDIA setting with no public description; leave it unless a guide you trust says otherwise.";

    private const int MaxLength = 300;
    private static readonly HashSet<string> Allowed = ["id", "summary"];
    private static readonly Lazy<IReadOnlyDictionary<uint, string>> Embedded = new(LoadEmbedded);

    public static IReadOnlyDictionary<uint, string> LoadEmbedded()
    {
        using var s = typeof(NvidiaSettingHelp).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return new Dictionary<uint, string>();
        using var r = new StreamReader(s);
        return LoadFromYaml("nvidia-setting-help.yaml", r.ReadToEnd());
    }

    public static IReadOnlyDictionary<uint, string> LoadFromYaml(string file, string yaml)
    {
        var result = new Dictionary<uint, string>();
        foreach (var node in NvidiaYaml.RootList(file, yaml))
        {
            var m = NvidiaYaml.Mapping(file, node, Allowed);
            var id = NvidiaYaml.Hex(file, m, "id");
            var summary = NvidiaYaml.Str(file, m, "summary").Trim();
            if (summary.Length == 0) throw NvidiaYaml.Error(file, m.Start, "'summary' must not be empty");
            if (summary.Length > MaxLength)
                throw NvidiaYaml.Error(file, m.Start, $"'summary' is {summary.Length} characters (max {MaxLength})");
            if (!result.TryAdd(id, summary)) throw NvidiaYaml.Error(file, m.Start, $"duplicate id 0x{id:X8}");
        }
        return result;
    }

    /// <summary>Help entry, else the curated description, else <see cref="Undocumented"/>.</summary>
    public static string Summary(uint id, string? curatedDescription) =>
        Embedded.Value.TryGetValue(id, out var help) ? help
        : !string.IsNullOrWhiteSpace(curatedDescription) ? curatedDescription
        : Undocumented;
}
