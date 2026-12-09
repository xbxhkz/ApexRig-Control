using System.Text.Json;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Intel;

/// <param name="Skipped">Entries left out because the feature is unknown or can't be set per game.</param>
public sealed record IntelImportResult(string? Exe, IReadOnlyList<IntelFeatureValue> Settings, int Skipped, string? Error)
{
    public static IntelImportResult Fail(string error) => new(null, [], 0, error);
}

/// <summary>
/// A small JSON file of one game's Intel settings. Import is strict, like the NVIDIA and AMD ones (an elevated app reading
/// a file anyone could hand the user): size and entry caps, exact property names and types, per-game features only.
/// </summary>
public static class IntelProfileExport
{
    public const string Format = "apexrig-intel-profile";
    public const int Version = 1;
    public const int MaxBytes = 1_048_576;
    public const int MaxEntries = 500;

    public static string Export(string exe, IEnumerable<IntelFeatureValue> changed) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["format"] = Format, ["version"] = Version, ["exe"] = IntelExe.Normalize(exe),
            ["settings"] = changed.Select(c => new Dictionary<string, object>
            {
                ["feature"] = JsonNamingPolicy.CamelCase.ConvertName(c.Feature.ToString()), ["value"] = c.Value,
            }),
        }, new JsonSerializerOptions { WriteIndented = true });

    /// <param name="isPerAppFeature">true for features this driver can set per game.</param>
    public static IntelImportResult Import(string json, Func<IntelFeature, bool> isPerAppFeature)
    {
        if (json.Length > MaxBytes) return IntelImportResult.Fail("The file is larger than 1 MB, which is far too big for a profile.");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return IntelImportResult.Fail("This isn't an ApexRig Intel profile file.");
            if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format)
                return IntelImportResult.Fail("This isn't an ApexRig Intel profile file.");
            foreach (var p in root.EnumerateObject())
                if (p.Name is not ("format" or "version" or "exe" or "settings"))
                    return IntelImportResult.Fail($"Unexpected '{p.Name}' in the file.");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var ver) || ver != Version)
                return IntelImportResult.Fail("This profile file was made by a different version of ApexRig.");
            if (!root.TryGetProperty("exe", out var ex) || ex.ValueKind != JsonValueKind.String
                || ex.GetString() is not { Length: > 0 and <= 260 } rawExe || Normalized(rawExe) is not { } exe)
                return IntelImportResult.Fail("The file doesn't name a game program (.exe).");
            if (!root.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Array)
                return IntelImportResult.Fail("The file has no settings list.");
            if (s.GetArrayLength() > MaxEntries) return IntelImportResult.Fail($"The file has more than {MaxEntries} settings.");

            var result = new List<IntelFeatureValue>();
            var skipped = 0;
            foreach (var e in s.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) return IntelImportResult.Fail("A setting entry is malformed.");
                foreach (var p in e.EnumerateObject())
                    if (p.Name is not ("feature" or "value")) return IntelImportResult.Fail($"Unexpected '{p.Name}' in a setting.");
                if (!e.TryGetProperty("feature", out var fe) || fe.ValueKind != JsonValueKind.String)
                    return IntelImportResult.Fail("A setting is missing its feature name.");
                if (!e.TryGetProperty("value", out var va) || va.ValueKind != JsonValueKind.Number || !va.TryGetInt32(out var value))
                    return IntelImportResult.Fail("A setting value isn't a whole number.");
                var name = fe.GetString()!;
                if (!int.TryParse(name, out _) && Enum.TryParse<IntelFeature>(name, ignoreCase: true, out var feature)
                    && Enum.IsDefined(feature) && isPerAppFeature(feature))
                    result.Add(new IntelFeatureValue(feature, value));
                else skipped++;
            }
            return new IntelImportResult(exe, result, skipped, null);
        }
        catch (JsonException) { return IntelImportResult.Fail("The file isn't valid JSON."); }
    }

    private static string? Normalized(string exe)
    {
        try { return IntelExe.Normalize(exe); }
        catch (ArgumentException) { return null; }
    }
}
