using System.Text.Json;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Amd;

/// <param name="Skipped">Entries left out because ApexRig knows no per-game property for their feature field.</param>
public sealed record AmdImportResult(string? Exe, IReadOnlyList<(AmdFeature Feature, string Field, int Value)> Settings, int Skipped, string? Error)
{
    public static AmdImportResult Fail(string error) => new(null, [], 0, error);
}

/// <summary>
/// A small JSON file of one game's AMD settings. Import is strict, like the NVIDIA one (an elevated app reading a file
/// anyone could hand the user): size and entry caps, exact property names and types, known game fields only.
/// </summary>
public static class AmdProfileExport
{
    public const string Format = "apexrig-amd-profile";
    public const int Version = 1;
    public const int MaxBytes = 1_048_576;
    public const int MaxEntries = 500;

    public static string Export(string exe, IEnumerable<(AmdFeature Feature, string Field, int Value)> changed) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["format"] = Format, ["version"] = Version, ["exe"] = AmdExe.Normalize(exe),
            ["settings"] = changed.Select(c => new Dictionary<string, object>
            {
                ["feature"] = JsonNamingPolicy.CamelCase.ConvertName(c.Feature.ToString()), ["field"] = c.Field, ["value"] = c.Value,
            }),
        }, new JsonSerializerOptions { WriteIndented = true });

    /// <param name="isKnownGameField">true for feature fields ApexRig can set per game.</param>
    public static AmdImportResult Import(string json, Func<AmdFeature, string, bool> isKnownGameField)
    {
        if (json.Length > MaxBytes) return AmdImportResult.Fail("The file is larger than 1 MB, which is far too big for a profile.");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return AmdImportResult.Fail("This isn't an ApexRig AMD profile file.");
            foreach (var p in root.EnumerateObject())
                if (p.Name is not ("format" or "version" or "exe" or "settings"))
                    return AmdImportResult.Fail($"Unexpected '{p.Name}' in the file.");

            if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format)
                return AmdImportResult.Fail("This isn't an ApexRig AMD profile file.");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var ver) || ver != Version)
                return AmdImportResult.Fail("This profile file was made by a different version of ApexRig.");
            if (!root.TryGetProperty("exe", out var ex) || ex.ValueKind != JsonValueKind.String
                || ex.GetString() is not { Length: > 0 and <= 260 } rawExe || Normalized(rawExe) is not { } exe)
                return AmdImportResult.Fail("The file doesn't name a game program (.exe).");
            if (!root.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Array)
                return AmdImportResult.Fail("The file has no settings list.");
            if (s.GetArrayLength() > MaxEntries) return AmdImportResult.Fail($"The file has more than {MaxEntries} settings.");

            var result = new List<(AmdFeature, string, int)>();
            var skipped = 0;
            foreach (var e in s.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) return AmdImportResult.Fail("A setting entry is malformed.");
                foreach (var p in e.EnumerateObject())
                    if (p.Name is not ("feature" or "field" or "value")) return AmdImportResult.Fail($"Unexpected '{p.Name}' in a setting.");
                if (!e.TryGetProperty("feature", out var fe) || fe.ValueKind != JsonValueKind.String
                    || !e.TryGetProperty("field", out var fi) || fi.ValueKind != JsonValueKind.String)
                    return AmdImportResult.Fail("A setting is missing its feature or field name.");
                if (!e.TryGetProperty("value", out var va) || va.ValueKind != JsonValueKind.Number || !va.TryGetInt32(out var value))
                    return AmdImportResult.Fail("A setting value isn't a whole number.");
                var field = fi.GetString()!;
                if (Enum.TryParse<AmdFeature>(fe.GetString(), ignoreCase: true, out var feature) && Enum.IsDefined(feature)
                    && !int.TryParse(fe.GetString(), out _) && isKnownGameField(feature, field))
                    result.Add((feature, field, value));
                else skipped++;
            }
            return new AmdImportResult(exe, result, skipped, null);
        }
        catch (JsonException) { return AmdImportResult.Fail("The file isn't valid JSON."); }
    }

    private static string? Normalized(string exe)
    {
        try
        {
            var n = AmdExe.Normalize(exe);
            return n.EndsWith(".exe", StringComparison.Ordinal) ? n : null;
        }
        catch (ArgumentException) { return null; }
    }
}
