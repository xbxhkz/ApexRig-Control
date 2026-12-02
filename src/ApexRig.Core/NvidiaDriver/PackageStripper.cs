using System.Xml.Linq;

namespace ApexRig.Core.NvidiaDriver;

/// <param name="Removed">Component names removed from the package.</param>
/// <param name="Problems">Anything that stopped or limited the strip (the package should not be installed then).</param>
public sealed record StripResult(IReadOnlyList<string> Removed, IReadOnlyList<string> Problems);

/// <summary>
/// Removes unwanted components from an extracted NVIDIA package the way NVIDIA's installer expects: whole component
/// folders go, and remaining .nvi files and setup.cfg stop referencing them. The display driver is never touched.
/// </summary>
public static class PackageStripper
{
    public static StripResult Strip(string root, IReadOnlySet<string> keep)
    {
        var all = PackageComponents.Read(root, out var errors);
        if (errors.Count > 0) return new StripResult([], errors);

        var kept = new HashSet<string>(keep, StringComparer.Ordinal) { PackageComponents.DisplayDriver };
        var removed = all.Where(c => !kept.Contains(c.Name)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var driverFolders = all.Where(c => c.Name == PackageComponents.DisplayDriver).Select(c => c.Folder)
            .Append("Display.Driver").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();

        // References first, while every file is still there.
        foreach (var c in all.Where(c => kept.Contains(c.Name) && !driverFolders.Contains(c.Folder)))
            DropReferences(Path.Combine(root, c.NviFile), removed, problems);
        DropReferences(Path.Combine(root, "setup.cfg"), removed, problems);

        foreach (var folder in all.GroupBy(c => c.Folder, StringComparer.OrdinalIgnoreCase))
        {
            if (driverFolders.Contains(folder.Key)) continue;               // never touched
            if (folder.Any(c => kept.Contains(c.Name))) continue;          // shared folder still needed
            try { Directory.Delete(Path.Combine(root, folder.Key), recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{folder.Key}: {ex.Message}"); }
        }
        return new StripResult(removed.Order(StringComparer.Ordinal).ToList(), problems);
    }

    /// <summary>Manifest files listed by setup.cfg or any component that aren't on disk (as relative paths).</summary>
    public static IReadOnlySet<string> MissingFiles(string root)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in PackageComponents.Read(root, out _))
        {
            var dir = Path.GetDirectoryName(c.NviFile) ?? "";
            foreach (var f in c.ManifestFiles)
                if (!File.Exists(Path.Combine(root, dir, f))) missing.Add(Path.Combine(dir, f));
        }
        var cfg = Path.Combine(root, "setup.cfg");
        if (!File.Exists(cfg)) { missing.Add("setup.cfg"); return missing; }
        foreach (var f in PackageComponents.Load(cfg).Root?.Element("manifest")?.Descendants("file")
                     .Select(e => (string?)e.Attribute("name") ?? "")
                     .Where(n => n.Length > 0 && !n.Contains("${{", StringComparison.Ordinal) && !n.Contains('*')) ?? [])
            if (!File.Exists(Path.Combine(root, f))) missing.Add(f);
        return missing;
    }

    /// <summary>
    /// Problems NVIDIA's installer would call "package tampering": manifest files missing that weren't already missing
    /// in the original package (<paramref name="alreadyMissing"/>, e.g. ARM64-only files in an x64 package), and
    /// components requiring a package that isn't there.
    /// </summary>
    public static IReadOnlyList<string> Validate(string root, IReadOnlySet<string>? alreadyMissing = null)
    {
        var problems = new List<string>();
        var all = PackageComponents.Read(root, out var errors);
        problems.AddRange(errors);
        foreach (var f in MissingFiles(root).Where(f => alreadyMissing?.Contains(f) != true).Order(StringComparer.OrdinalIgnoreCase))
            problems.Add($"{f} is missing");
        var names = all.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var c in all)
            foreach (var r in c.Requires.Where(r => !names.Contains(r)))
                problems.Add($"{c.Name} requires {r}, which is not in the package");
        return problems;
    }

    private static void DropReferences(string file, IReadOnlySet<string> removed, List<string> problems)
    {
        if (!File.Exists(file)) return;
        try
        {
            var doc = PackageComponents.Load(file);
            var refs = doc.Descendants("package").Where(p => (string?)p.Attribute("package") is { } n && removed.Contains(n)).ToList();
            if (refs.Count == 0) return;
            foreach (var r in refs) r.Remove();
            doc.Save(file, SaveOptions.DisableFormatting);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
        }
    }
}
