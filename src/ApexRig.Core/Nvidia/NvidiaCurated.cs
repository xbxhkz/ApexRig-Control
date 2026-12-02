using ApexRig.Core.Catalog;

namespace ApexRig.Core.Nvidia;

/// <summary>One commonly tuned NVIDIA setting with ApexRig's explanation.</summary>
public sealed record NvidiaCuratedSetting(string Key, uint Id, string Title, string Description, string Implications,
    Evidence Evidence, Tier Tier, IReadOnlyList<(uint Value, string Label)> Values, uint? Recommended, string? Recovery);

/// <summary>Loads catalog/nvidia-settings.yaml. Entries without 'values' take labels from the name table.</summary>
public static class NvidiaCurated
{
    public const string ResourceName = "reference/nvidia-settings.yaml";
    private static readonly HashSet<string> Allowed =
        ["key", "id", "title", "evidence", "tier", "description", "implications", "values", "recommended", "recovery"];

    public static IReadOnlyList<NvidiaCuratedSetting> LoadEmbedded()
    {
        using var s = typeof(NvidiaCurated).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return [];
        using var r = new StreamReader(s);
        return LoadFromYaml("nvidia-settings.yaml", r.ReadToEnd());
    }

    public static IReadOnlyList<NvidiaCuratedSetting> LoadFromYaml(string fileName, string yaml)
    {
        var result = new List<NvidiaCuratedSetting>();
        foreach (var node in NvidiaYaml.RootList(fileName, yaml))
        {
            var m = NvidiaYaml.Mapping(fileName, node, Allowed);
            var id = NvidiaYaml.Hex(fileName, m, "id");
            T E<T>(string key) where T : struct, Enum =>
                Enum.TryParse<T>(NvidiaYaml.Str(fileName, m, key), ignoreCase: true, out var e) && Enum.IsDefined(e) ? e
                    : throw NvidiaYaml.Error(fileName, m.Start, $"'{key}' must be one of: {string.Join(", ", Enum.GetNames<T>())}");

            var values = NvidiaYaml.Values(fileName, m, "values");
            if (values.Count == 0) values = NvidiaSettingNames.Find(id)?.Values ?? [];
            uint? recommended = NvidiaYaml.OptStr(m, "recommended") is { } rec
                ? NvidiaYaml.ParseHex(rec) ?? throw NvidiaYaml.Error(fileName, m.Start, "'recommended' must be hex")
                : null;
            var tier = E<Tier>("tier");
            var recovery = NvidiaYaml.OptStr(m, "recovery")?.Trim();
            if (tier == Tier.Critical && string.IsNullOrWhiteSpace(recovery))
                throw NvidiaYaml.Error(fileName, m.Start, "critical entries must explain recovery");

            result.Add(new NvidiaCuratedSetting(NvidiaYaml.Str(fileName, m, "key"), id, NvidiaYaml.Str(fileName, m, "title"),
                NvidiaYaml.Str(fileName, m, "description").Trim(), NvidiaYaml.Str(fileName, m, "implications").Trim(),
                E<Evidence>("evidence"), tier, values, recommended, recovery));
        }
        return result;
    }
}
