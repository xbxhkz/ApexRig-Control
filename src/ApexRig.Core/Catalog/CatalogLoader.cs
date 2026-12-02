using System.Globalization;
using System.Reflection;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Catalog;

public sealed class CatalogLoadException(string message) : Exception(message);

/// <summary>
/// Maps YAML nodes to the immutable catalog records by hand (rather than via DTO deserialization)
/// so every error can name the file and line, and unknown action keys are rejected.
/// </summary>
public static class CatalogLoader
{
    public static TweakCatalog LoadEmbedded()
    {
        var asm = typeof(CatalogLoader).Assembly;
        var files = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("catalog/", StringComparison.Ordinal) && n.EndsWith(".yaml", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => (n, ReadResource(asm, n)));
        return LoadFromYaml(files);
    }

    public static TweakCatalog LoadFromYaml(IEnumerable<(string fileName, string yaml)> files)
    {
        var all = new List<TweakDefinition>();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (file, yaml) in files)
        {
            var ctx = new Ctx(file);
            YamlStream stream = new();
            try { stream.Load(new StringReader(yaml)); }
            catch (YamlException ex) { throw ctx.Error(ex.Start, ex.Message); }
            if (stream.Documents.Count == 0) continue;
            if (stream.Documents[0].RootNode is not YamlSequenceNode root)
                throw ctx.Error(stream.Documents[0].RootNode.Start, "catalog file must be a list of tweaks");
            foreach (var node in root)
            {
                var t = ParseTweak(ctx, ctx.Map(node));
                if (seen.TryGetValue(t.Id, out var other))
                    throw ctx.Error(node.Start, $"duplicate id '{t.Id}' (also defined in {other})");
                seen[t.Id] = file;
                all.Add(t);
            }
        }
        return new TweakCatalog(all);
    }

    private static TweakDefinition ParseTweak(Ctx c, YamlMappingNode m)
    {
        var appliesNode = c.OptMap(m, "appliesTo");
        var applies = new AppliesTo(
            appliesNode is null ? AppliesTo.DefaultMinBuild : c.OptInt(appliesNode, "minBuild") ?? AppliesTo.DefaultMinBuild,
            appliesNode is null ? null : c.OptInt(appliesNode, "maxBuild"),
            appliesNode is null || c.Opt(appliesNode, "editions") is null ? null
                : c.StrList(appliesNode, "editions").Select(e => c.Enum<WindowsEdition>(appliesNode, e)).ToList(),
            appliesNode is null ? [] : c.StrList(appliesNode, "requires"));

        return new TweakDefinition(
            Id: c.Str(m, "id"),
            Title: c.Str(m, "title"),
            Category: c.Str(m, "category"),
            Subcategory: c.OptStr(m, "subcategory"),
            Tags: c.StrList(m, "tags"),
            Tier: c.Enum<Tier>(m, c.Str(m, "tier")),
            Evidence: c.Enum<Evidence>(m, c.Str(m, "evidence")),
            Reversibility: c.Enum<Reversibility>(m, c.Str(m, "reversibility")),
            Restart: c.Enum<RestartKind>(m, c.OptStr(m, "restart") ?? "none"),
            Description: c.Str(m, "description").Trim(),
            Implications: c.Str(m, "implications").Trim(),
            Breaks: c.MapList(m, "breaks").Select(b => new BreakItem(c.Str(b, "feature"), c.Str(b, "detail").Trim())).ToList(),
            DependsOn: c.StrList(m, "dependsOn"),
            ConflictsWith: c.StrList(m, "conflictsWith"),
            Affects: c.StrList(m, "affects"),
            AppliesTo: applies,
            Recovery: c.OptStr(m, "recovery")?.Trim(),
            Warnings: c.MapList(m, "warnings").Select(w => new LiveWarning(
                c.Str(w, "when"), c.Enum<Severity>(w, c.Str(w, "severity")), c.Str(w, "message").Trim())).ToList(),
            Actions: c.MapList(m, "actions").Select(a => ParseAction(c, a)).ToList());
    }

    private static TweakAction ParseAction(Ctx c, YamlMappingNode node)
    {
        if (node.Children.Count != 1)
            throw c.Error(node.Start, "each action must have exactly one key");
        var (keyNode, valueNode) = node.Children.First();
        var key = ((YamlScalarNode)keyNode).Value ?? "";
        var a = c.Map(valueNode);
        return key switch
        {
            "registry.set" => new RegistrySetAction(
                c.Enum<RegHive>(a, c.Str(a, "hive")), c.Str(a, "path"), c.Str(a, "name"),
                ParseValue(c, a, c.Str(a, "type"), c.Req(a, "value")), ParseDefault(c, a)),
            "registry.delete" => new RegistryDeleteAction(
                c.Enum<RegHive>(a, c.Str(a, "hive")), c.Str(a, "path"), c.Str(a, "name"), ParseDefault(c, a)),
            "service.startType" => new ServiceStartAction(
                c.Str(a, "name"), c.Enum<ServiceStart>(a, c.Str(a, "target")),
                c.Enum<ServiceStart>(a, c.Str(a, "default")), c.OptBool(a, "stopNow") ?? false),
            "scheduledTask" => new ScheduledTaskAction(
                c.Str(a, "path"), c.Bool(a, "enabled"), c.Bool(a, "default")),
            "powercfg.setting" => ParsePower(c, a),
            _ => throw c.Error(keyNode.Start, $"unknown action '{key}'"),
        };
    }

    private static PowerSettingAction ParsePower(Ctx c, YamlMappingNode a)
    {
        Guid G(YamlMappingNode m, string key) => Guid.TryParse(c.Str(m, key), out var g) ? g
            : throw c.Error(m.Start, $"'{key}' must be a GUID");
        uint U(YamlMappingNode m, string key) => uint.TryParse(c.Str(m, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) ? u
            : throw c.Error(m.Start, $"'{key}' must be a whole number");
        var scheme = c.Str(a, "scheme");
        Guid? schemeId = scheme == "active" ? null
            : Guid.TryParse(scheme, out var sg) ? sg : throw c.Error(a.Start, "'scheme' must be 'active' or a GUID");
        var d = c.Map(c.Req(a, "default"));
        return new PowerSettingAction(schemeId, G(a, "subgroup"), G(a, "setting"), U(a, "ac"), U(a, "dc"), U(d, "ac"), U(d, "dc"));
    }

    private static RegistryValue? ParseDefault(Ctx c, YamlMappingNode a)
    {
        var d = c.Req(a, "default");
        if (d is YamlScalarNode { Value: "absent" }) return null;
        var dm = c.Map(d);
        return ParseValue(c, dm, c.Str(dm, "type"), c.Req(dm, "value"));
    }

    private static RegistryValue ParseValue(Ctx c, YamlNode owner, string type, YamlNode value)
    {
        var kind = c.Enum<RegKind>(owner, type);
        try
        {
            return kind switch
            {
                RegKind.String or RegKind.ExpandString => new(kind, Scalar(value)),
                RegKind.DWord => new(kind, ParseUInt(Scalar(value))),
                RegKind.QWord => new(kind, ParseULong(Scalar(value))),
                RegKind.Binary => new(kind, Convert.FromHexString(Scalar(value))),
                RegKind.MultiString => new(kind, ((YamlSequenceNode)value).Select(Scalar).ToArray()),
                _ => throw new FormatException(),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            throw c.Error(value.Start, $"value is not a valid {type}");
        }
    }

    private static uint ParseUInt(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? uint.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        : uint.Parse(s, CultureInfo.InvariantCulture);

    private static ulong ParseULong(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? ulong.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        : ulong.Parse(s, CultureInfo.InvariantCulture);

    private static string Scalar(YamlNode n) => ((YamlScalarNode)n).Value ?? "";

    private static string ReadResource(Assembly asm, string name)
    {
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private sealed class Ctx(string file)
    {
        public CatalogLoadException Error(Mark at, string msg) =>
            new($"{file} line {at.Line}: {msg}");

        public YamlMappingNode Map(YamlNode n) =>
            n as YamlMappingNode ?? throw Error(n.Start, "expected a mapping");

        public YamlNode? Opt(YamlMappingNode m, string key) =>
            m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : null;

        public YamlNode Req(YamlMappingNode m, string key) =>
            Opt(m, key) ?? throw Error(m.Start, $"missing '{key}'");

        public string Str(YamlMappingNode m, string key) =>
            Req(m, key) is YamlScalarNode s ? s.Value ?? "" : throw Error(m.Start, $"'{key}' must be text");

        public string? OptStr(YamlMappingNode m, string key) =>
            Opt(m, key) is YamlScalarNode s ? s.Value : null;

        public int? OptInt(YamlMappingNode m, string key) =>
            OptStr(m, key) is { } s ? int.TryParse(s, CultureInfo.InvariantCulture, out var i) ? i
                : throw Error(m.Start, $"'{key}' must be a whole number") : null;

        public bool Bool(YamlMappingNode m, string key) =>
            OptBool(m, key) ?? throw Error(m.Start, $"missing '{key}'");

        public bool? OptBool(YamlMappingNode m, string key) =>
            OptStr(m, key) is { } s ? bool.TryParse(s, out var b) ? b
                : throw Error(m.Start, $"'{key}' must be true or false") : null;

        public YamlMappingNode? OptMap(YamlMappingNode m, string key) =>
            Opt(m, key) is { } n ? Map(n) : null;

        public IReadOnlyList<string> StrList(YamlMappingNode m, string key) => Opt(m, key) switch
        {
            null => [],
            YamlSequenceNode seq => seq.Select(n => n is YamlScalarNode s ? s.Value ?? ""
                : throw Error(n.Start, $"'{key}' items must be text")).ToList(),
            var n => throw Error(n.Start, $"'{key}' must be a list"),
        };

        public IReadOnlyList<YamlMappingNode> MapList(YamlMappingNode m, string key) => Opt(m, key) switch
        {
            null => [],
            YamlSequenceNode seq => seq.Select(Map).ToList(),
            var n => throw Error(n.Start, $"'{key}' must be a list"),
        };

        public T Enum<T>(YamlNode at, string value) where T : struct, System.Enum =>
            System.Enum.TryParse<T>(value, ignoreCase: true, out var v) && System.Enum.IsDefined(v) && !int.TryParse(value, out _)
                ? v
                : throw Error(at.Start, $"'{value}' is not one of: {string.Join(", ", System.Enum.GetNames<T>())}");
    }
}
