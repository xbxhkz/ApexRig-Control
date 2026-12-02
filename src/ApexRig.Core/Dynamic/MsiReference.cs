using System.Globalization;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Dynamic;

public enum MsiBenefit { High, Medium, Low, Unknown }

/// <summary>What ApexRig knows about switching one kind of PCI device to message-signaled interrupts.</summary>
/// <param name="PciBaseClass">PCI base class (high byte of the class code); null only for the "other" fallback.</param>
/// <param name="PciSubClass">PCI subclass; null matches any subclass of the base class.</param>
public sealed record MsiClassRef(string Key, string Title, int? PciBaseClass, int? PciSubClass, MsiBenefit Benefit,
    string UsualDefault, Tier Tier, string Notes, string? Recovery);

/// <summary>Loads catalog/msi-reference.yaml and classifies devices against it.</summary>
public static class MsiReference
{
    public const string ResourceName = "reference/msi-reference.yaml";
    public const string FallbackKey = "other";
    private static readonly HashSet<string> Allowed =
        ["key", "title", "baseClass", "subClass", "benefit", "usualDefault", "tier", "notes", "recovery"];

    private static readonly Lazy<IReadOnlyList<MsiClassRef>> Embedded = new(LoadEmbedded);

    public static IReadOnlyList<MsiClassRef> LoadEmbedded()
    {
        using var s = typeof(MsiReference).Assembly.GetManifestResourceStream(ResourceName);
        if (s is null) return [];
        using var r = new StreamReader(s);
        return LoadFromYaml("msi-reference.yaml", r.ReadToEnd());
    }

    /// <summary>Most specific match wins: base+subclass, then base class, then "other".</summary>
    public static MsiClassRef Classify(PciDevice d) => Classify(d, Embedded.Value);

    public static MsiClassRef Classify(PciDevice d, IReadOnlyList<MsiClassRef> refs)
    {
        var fallback = refs.FirstOrDefault(r => r.Key == FallbackKey)
            ?? new MsiClassRef(FallbackKey, "Other device", null, null, MsiBenefit.Unknown, "Varies", Tier.Advanced, "No specific guidance.", null);
        if (d.PciClassCode is not { } cc) return fallback;
        var (baseClass, sub) = (cc >> 8, cc & 0xFF);
        return refs.FirstOrDefault(r => r.PciBaseClass == baseClass && r.PciSubClass == sub)
            ?? refs.FirstOrDefault(r => r.PciBaseClass == baseClass && r.PciSubClass is null)
            ?? fallback;
    }

    public static IReadOnlyList<MsiClassRef> LoadFromYaml(string fileName, string yaml)
    {
        CatalogLoadException Error(Mark at, string msg) => new($"{fileName} line {at.Line}: {msg}");

        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw Error(ex.Start, ex.Message); }
        if (stream.Documents.Count == 0) return [];
        if (stream.Documents[0].RootNode is not YamlSequenceNode root)
            throw Error(stream.Documents[0].RootNode.Start, "MSI reference must be a list");

        var result = new List<MsiClassRef>();
        foreach (var node in root)
        {
            if (node is not YamlMappingNode m) throw Error(node.Start, "each entry must be a mapping");
            foreach (var (k, _) in m.Children)
                if (k is YamlScalarNode { Value: { } key } && !Allowed.Contains(key))
                    throw Error(k.Start, $"unknown key '{key}' (allowed: {string.Join(", ", Allowed)})");

            string? Opt(string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) && v is YamlScalarNode s ? s.Value : null;
            string Str(string key) => Opt(key) ?? throw Error(m.Start, $"missing '{key}'");
            int? Hex(string key) => Opt(key) is not { } s ? null
                : int.TryParse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 0xFF ? v
                : throw Error(m.Start, $"'{key}' must be a byte in hex, like 0x03");
            T E<T>(string key) where T : struct, Enum =>
                Enum.TryParse<T>(Str(key), ignoreCase: true, out var e) && Enum.IsDefined(e) ? e
                    : throw Error(m.Start, $"'{key}' must be one of: {string.Join(", ", Enum.GetNames<T>())}");

            var baseClass = Hex("baseClass");
            var subClass = Hex("subClass");
            if (subClass is not null && baseClass is null) throw Error(m.Start, "'subClass' needs a 'baseClass'");
            var tier = E<Tier>("tier");
            var recovery = Opt("recovery")?.Trim();
            if (tier == Tier.Critical && string.IsNullOrWhiteSpace(recovery)) throw Error(m.Start, "critical entries must explain recovery");

            result.Add(new MsiClassRef(Str("key"), Str("title"), baseClass, subClass, E<MsiBenefit>("benefit"),
                Str("usualDefault"), tier, Str("notes").Trim(), recovery));
        }
        return result;
    }
}
