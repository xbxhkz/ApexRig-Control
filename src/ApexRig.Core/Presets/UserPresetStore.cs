using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ApexRig.Core.Catalog;

namespace ApexRig.Core.Presets;

public sealed record ImportResult(PresetDefinition? Preset, IReadOnlyList<string> UnknownIds, string? Error);
public sealed record UserPresetLoad(IReadOnlyList<PresetDefinition> Presets, IReadOnlyList<string> SkippedFiles);

/// <summary>
/// The user's own presets, one JSON file each in &lt;data root&gt;\presets. Files and imports may contain only
/// a name, a description and a list of tweak ids — never actions or values — so a shared preset can only
/// ever ask to turn on tweaks that ship in the catalog. File names come from a slug, so a preset name can't
/// point outside the folder.
/// </summary>
public sealed partial class UserPresetStore(string directory)
{
    public const int MaxImportChars = 1_048_576;
    public const int MaxNameLength = 80;
    public const int MaxDescriptionLength = 500;
    private static readonly HashSet<string> Allowed = ["name", "description", "tweaks"];
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex NonSlug();
    [GeneratedRegex(@"^user\.[a-z0-9-]+$")] private static partial Regex UserId();

    public UserPresetLoad LoadAll()
    {
        if (!Directory.Exists(directory)) return new([], []);
        var presets = new List<PresetDefinition>();
        var skipped = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            try
            {
                var (name, description, tweaks, error) = Parse(File.ReadAllText(file));
                if (error is not null || !UserId().IsMatch(id)) { skipped.Add(Path.GetFileName(file)); continue; }
                presets.Add(new PresetDefinition(id, name!, description!, "Person24", tweaks!, BuiltIn: false));
            }
            catch (IOException) { skipped.Add(Path.GetFileName(file)); }
        }
        return new(presets, skipped);
    }

    public PresetDefinition Save(string name, string description, IEnumerable<string> tweakIds)
    {
        var id = $"user.{Slug(name)}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";
        var preset = new PresetDefinition(id, name.Trim(), description.Trim(), "Person24", tweakIds.Distinct().ToList(), BuiltIn: false);
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathFor(id), Export(preset), Encoding.UTF8);
        return preset;
    }

    public void Delete(string id)
    {
        if (!UserId().IsMatch(id)) throw new ArgumentException($"'{id}' is not a user preset id.", nameof(id));
        var path = PathFor(id);
        if (File.Exists(path)) File.Delete(path);
    }

    public string Export(PresetDefinition p) =>
        JsonSerializer.Serialize(new { name = p.Name, description = p.Description, tweaks = p.TweakIds }, Pretty);

    public ImportResult Import(string json, TweakCatalog catalog)
    {
        if (json.Length > MaxImportChars) return Fail("The file is larger than 1 MB, which is far too big for a preset.");
        var (name, description, tweaks, error) = Parse(json);
        if (error is not null) return Fail(error);

        var unknown = tweaks!.Where(id => catalog.Find(id) is null).Distinct().ToList();
        var known = tweaks!.Where(id => catalog.Find(id) is not null).Distinct().ToList();
        if (known.Count == 0) return new(null, unknown, "None of the tweaks in this preset exist in this version of ApexRig.");
        return new(Save(name!, description!, known), unknown, null);
    }

    private static ImportResult Fail(string error) => new(null, [], error);

    private static (string? Name, string? Description, List<string>? Tweaks, string? Error) Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return (null, null, null, "The file isn't valid preset JSON."); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null, null, "A preset must be a JSON object.");
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (!Allowed.Contains(prop.Name))
                    return (null, null, null, $"Presets may only contain a name, a description and tweak ids ('{prop.Name}' isn't allowed).");

            if (!doc.RootElement.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(n.GetString()))
                return (null, null, null, "The preset needs a name.");
            var description = doc.RootElement.TryGetProperty("description", out var d)
                ? d.ValueKind == JsonValueKind.String ? d.GetString()! : null
                : "";
            if (description is null) return (null, null, null, "The description must be text.");
            if (n.GetString()!.Trim().Length > MaxNameLength) return (null, null, null, $"The preset name is longer than {MaxNameLength} characters.");
            if (description.Trim().Length > MaxDescriptionLength) return (null, null, null, $"The description is longer than {MaxDescriptionLength} characters.");
            if (!doc.RootElement.TryGetProperty("tweaks", out var t) || t.ValueKind != JsonValueKind.Array)
                return (null, null, null, "The preset needs a list of tweak ids.");
            var tweaks = new List<string>();
            foreach (var e in t.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String) return (null, null, null, "Tweak ids must be text.");
                tweaks.Add(e.GetString()!);
            }
            return (n.GetString()!.Trim(), description.Trim(), tweaks, null);
        }
    }

    private static string Slug(string name)
    {
        var s = NonSlug().Replace(name.ToLowerInvariant(), "-").Trim('-');
        if (s.Length > 40) s = s[..40].TrimEnd('-');
        return s.Length == 0 ? "preset" : s;
    }

    private string PathFor(string id)
    {
        var root = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(root, id + ".json"));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Preset path escapes the presets folder.");
        return path;
    }
}
