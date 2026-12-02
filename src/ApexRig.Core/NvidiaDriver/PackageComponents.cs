using System.Xml;
using System.Xml.Linq;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>One component of an extracted NVIDIA driver package (one .nvi file).</summary>
/// <param name="Folder">The top-level folder holding the .nvi (several components can share one, e.g. NvContainer).</param>
/// <param name="ManifestFiles">File names its manifest lists (relative to its folder), templated names excluded.</param>
public sealed record PackageComponent(string Name, string Folder, string NviFile, bool Hidden, IReadOnlyList<string> Requires,
    IReadOnlyList<string> ManifestFiles);

/// <summary>Reads the component graph of an extracted NVIDIA package and computes dependency closures.</summary>
public static class PackageComponents
{
    public const string DisplayDriver = "Display.Driver";

    /// <summary>Parses every *.nvi up to two folders deep. Unreadable files are reported, never thrown.</summary>
    public static IReadOnlyList<PackageComponent> Read(string root, out IReadOnlyList<string> errors)
    {
        var problems = new List<string>();
        var result = new List<PackageComponent>();
        var files = Directory.EnumerateFiles(root, "*.nvi", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 });
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(root, file);
            try
            {
                var doc = Load(file);
                var nvi = doc.Root;
                if (nvi is null || nvi.Name.LocalName != "nvi") { problems.Add($"{rel}: not an .nvi file"); continue; }
                var strings = nvi.Elements("strings").Elements("string")
                    .Where(e => (string?)e.Attribute("name") is { Length: > 0 })
                    .GroupBy(e => (string)e.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Attribute("value") ?? "");
                string R(string? v) => Resolve(v ?? "", strings);

                var name = R((string?)nvi.Attribute("name"));
                if (name.Length == 0 || name.Contains("${{", StringComparison.Ordinal)) continue;   // unresolvable template

                var requires = nvi.Element("dependencies")?.Elements("package")
                    .Where(p => (string?)p.Attribute("type") == "requires")
                    .Select(p => R((string?)p.Attribute("package")))
                    .Where(p => p.Length > 0 && !p.Contains("${{", StringComparison.Ordinal))
                    .Distinct().ToList() ?? [];
                var manifest = nvi.Element("manifest")?.Descendants("file")
                    .Select(f => R((string?)f.Attribute("name")))
                    .Where(f => f.Length > 0 && !f.Contains("${{", StringComparison.Ordinal) && !f.Contains('*'))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
                var folder = rel.Split(Path.DirectorySeparatorChar)[0];
                result.Add(new PackageComponent(name, folder, rel, (string?)nvi.Attribute("hidden") == "true", requires, manifest));
            }
            catch (XmlException ex) { problems.Add($"{rel}: {ex.Message}"); }
        }
        errors = problems;
        return result;
    }

    /// <summary>The wanted components plus everything they require, transitively; always includes the display driver.</summary>
    public static IReadOnlySet<string> Close(IReadOnlyList<PackageComponent> all, IEnumerable<string> wanted)
    {
        var byName = all.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(wanted.Append(DisplayDriver));
        while (stack.Count > 0)
        {
            var name = stack.Pop();
            if (!keep.Add(name)) continue;
            if (byName.TryGetValue(name, out var c)) foreach (var r in c.Requires) stack.Push(r);
        }
        return keep;
    }

    /// <summary>Replaces ${{key}} with the .nvi's own string values (a few levels deep); unknown keys stay as they are.</summary>
    internal static string Resolve(string value, IReadOnlyDictionary<string, string> strings)
    {
        for (var depth = 0; depth < 8 && value.Contains("${{", StringComparison.Ordinal); depth++)
        {
            var next = System.Text.RegularExpressions.Regex.Replace(value, @"\$\{\{(\w+)\}\}",
                m => strings.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
            if (next == value) break;
            value = next;
        }
        return value;
    }

    /// <summary>Strict XML load: no DTDs, no external entities.</summary>
    internal static XDocument Load(string file)
    {
        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
