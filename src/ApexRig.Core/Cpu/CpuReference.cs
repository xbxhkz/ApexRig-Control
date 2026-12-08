using System.Globalization;
using ApexRig.Core.Catalog;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Cpu;

/// <param name="VminFixMicrocode">Intel's microcode that fixes the 13th/14th Gen Vmin Shift Instability issue.</param>
/// <param name="AmdDualCcdX3d">Ryzen X3D models with two CCDs, as <see cref="CpuModel.AmdModel"/> returns them.</param>
public sealed record CpuReference(uint VminFixMicrocode, IReadOnlySet<string> AmdDualCcdX3d);

/// <summary>Loads catalog/cpu-reference.yaml. Unknown keys are rejected with file and line, like the tweak catalog.</summary>
public static class CpuReferences
{
    public const string ResourceName = "reference/cpu-reference.yaml";
    private static readonly HashSet<string> Allowed = ["vminFixMicrocode", "amdDualCcdX3d"];

    public static CpuReference LoadEmbedded()
    {
        using var s = typeof(CpuReferences).Assembly.GetManifestResourceStream(ResourceName)
                      ?? throw new CatalogLoadException($"{ResourceName} is not embedded");
        using var r = new StreamReader(s);
        return LoadFromYaml("cpu-reference.yaml", r.ReadToEnd());
    }

    public static CpuReference LoadFromYaml(string fileName, string yaml)
    {
        CatalogLoadException Error(Mark at, string msg) => new($"{fileName} line {at.Line}: {msg}");

        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw Error(ex.Start, ex.Message); }
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode m)
            throw new CatalogLoadException($"{fileName}: must be a mapping");
        foreach (var (k, _) in m.Children)
            if (k is YamlScalarNode { Value: { } key } && !Allowed.Contains(key))
                throw Error(k.Start, $"unknown key '{key}' (allowed: {string.Join(", ", Allowed)})");

        YamlNode Get(string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : throw Error(m.Start, $"missing '{key}'");

        var fix = Get("vminFixMicrocode") is YamlScalarNode { Value: { } hex } f && hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                  && uint.TryParse(hex[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u)
            ? u : throw Error(m.Start, "'vminFixMicrocode' must be a hex number like 0x12F");
        if (Get("amdDualCcdX3d") is not YamlSequenceNode list) throw Error(m.Start, "'amdDualCcdX3d' must be a list");
        var models = list.Select(n => n is YamlScalarNode { Value: { Length: > 0 } v } ? v : throw Error(n.Start, "model must be text"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new CpuReference(fix, models);
    }
}
