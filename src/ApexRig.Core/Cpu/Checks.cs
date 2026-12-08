using System.Text.RegularExpressions;
using ApexRig.Core.Catalog;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ApexRig.Core.Cpu;

public enum CheckOutcome { Problem, Ok, Unknown }

/// <summary>A check: tells people something about their PC and how to fix it. Nothing to apply or undo.</summary>
/// <param name="Problem">Shown when the check finds a problem.</param>
/// <param name="Ok">Shown when it passes.</param>
/// <param name="Fix">What to do about the problem.</param>
public sealed record CheckDefinition(string Id, string Title, string Category, IReadOnlyList<string> Requires, Severity Severity,
    string Problem, string Ok, string Fix, IReadOnlyList<string> Sources);

/// <param name="UnknownReason">Why the check couldn't tell (only for <see cref="CheckOutcome.Unknown"/>).</param>
public sealed record CheckResult(string Id, CheckOutcome Outcome, string? UnknownReason = null);

public static class CpuCategories
{
    public const string Intel = "Intel CPU";
    public const string Amd = "AMD CPU";

    /// <summary>A CPU category is shown only on a PC with that vendor's processor (unknown vendor: neither).</summary>
    public static bool IsHidden(string category, CpuVendor vendor) => category switch
    {
        Intel => vendor != CpuVendor.Intel,
        Amd => vendor != CpuVendor.Amd,
        _ => false,
    };
}

/// <summary>Loads and validates catalog/cpu-checks.yaml (the text; the logic is <see cref="CpuChecks"/>).</summary>
public static partial class CheckCatalog
{
    public const string ResourceName = "reference/cpu-checks.yaml";
    private static readonly HashSet<string> Allowed = ["id", "title", "category", "requires", "severity", "problem", "ok", "fix", "sources"];

    public static IReadOnlyList<CheckDefinition> LoadEmbedded()
    {
        using var s = typeof(CheckCatalog).Assembly.GetManifestResourceStream(ResourceName)
                      ?? throw new CatalogLoadException($"{ResourceName} is not embedded");
        using var r = new StreamReader(s);
        return LoadFromYaml("cpu-checks.yaml", r.ReadToEnd());
    }

    public static IReadOnlyList<CheckDefinition> LoadFromYaml(string fileName, string yaml)
    {
        CatalogLoadException Error(Mark at, string msg) => new($"{fileName} line {at.Line}: {msg}");

        var stream = new YamlStream();
        try { stream.Load(new StringReader(yaml)); }
        catch (YamlException ex) { throw Error(ex.Start, ex.Message); }
        if (stream.Documents.Count == 0) return [];
        if (stream.Documents[0].RootNode is not YamlSequenceNode root)
            throw Error(stream.Documents[0].RootNode.Start, "checks file must be a list");

        var result = new List<CheckDefinition>();
        foreach (var node in root)
        {
            if (node is not YamlMappingNode m) throw Error(node.Start, "each check must be a mapping");
            foreach (var (k, _) in m.Children)
                if (k is YamlScalarNode { Value: { } key } && !Allowed.Contains(key))
                    throw Error(k.Start, $"unknown key '{key}' (allowed: {string.Join(", ", Allowed)})");

            string Str(string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) && v is YamlScalarNode s
                ? (s.Value ?? "").Trim() : "";
            IReadOnlyList<string> List(string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v)
                ? v is YamlSequenceNode seq
                    ? seq.Select(n => n is YamlScalarNode { Value: { } x } ? x : throw Error(n.Start, $"'{key}' entries must be text")).ToList()
                    : throw Error(v.Start, $"'{key}' must be a list")
                : [];
            var severity = Enum.TryParse<Severity>(Str("severity"), ignoreCase: true, out var sev) && Enum.IsDefined(sev) ? sev
                : throw Error(m.Start, $"'severity' must be one of: {string.Join(", ", Enum.GetNames<Severity>())}");

            result.Add(new CheckDefinition(Str("id"), Str("title"), Str("category"), List("requires"), severity,
                Str("problem"), Str("ok"), Str("fix"), List("sources")));
        }
        return result;
    }

    /// <param name="logicIds">The ids <see cref="CpuChecks"/> has logic for.</param>
    public static IReadOnlyList<ValidationError> Validate(IReadOnlyList<CheckDefinition> checks, IReadOnlySet<string> logicIds,
        IReadOnlySet<string> knownConditions)
    {
        var errors = new List<ValidationError>();
        foreach (var c in checks)
        {
            void Err(string rule, string msg) => errors.Add(new(c.Id, rule, msg));
            if (!IdFormat().IsMatch(c.Id)) Err("id-format", $"id '{c.Id}' must look like check.<vendor>.<name>");
            if (!logicIds.Contains(c.Id)) Err("check-logic", $"no logic for check '{c.Id}'");
            if (c.Category is not (CpuCategories.Intel or CpuCategories.Amd))
                Err("check-category", $"category must be '{CpuCategories.Intel}' or '{CpuCategories.Amd}'");
            foreach (var (name, value) in new[] { ("title", c.Title), ("problem", c.Problem), ("ok", c.Ok), ("fix", c.Fix) })
                if (string.IsNullOrWhiteSpace(value)) Err("text-required", $"{name} is required");
            foreach (var cond in c.Requires)
                if (!knownConditions.Contains(cond)) Err("known-condition", $"unknown condition '{cond}'");
            if (c.Sources.Count == 0) Err("check-sources", "a check needs at least one source");
        }
        foreach (var id in logicIds.Where(id => checks.All(c => c.Id != id)))
            errors.Add(new(id, "check-yaml", $"check '{id}' has logic but no entry in cpu-checks.yaml"));
        return errors;
    }

    [GeneratedRegex(@"^check\.(intel|amd)\.[a-z0-9-]+$")]
    private static partial Regex IdFormat();
}
