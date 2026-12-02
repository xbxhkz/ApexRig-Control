using System.Text.Json;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Nvidia;

/// <param name="Skipped">Entries left out because their setting is unknown or not a DWORD.</param>
public sealed record ImportResult(string? Profile, IReadOnlyList<(uint Id, uint Value)> Settings, int Skipped, string? Error)
{
    public static ImportResult Fail(string error) => new(null, [], 0, error);
}

/// <summary>
/// A small JSON file of one profile's changed DWORD settings. Import is strict (an elevated app reading a file
/// anyone could hand the user): size and entry caps, exact property names and types, known DWORD ids only.
/// </summary>
public static class NvidiaProfileExport
{
    public const string Format = "apexrig-nvidia-profile";
    public const int Version = 1;
    public const int MaxBytes = 1_048_576;
    public const int MaxEntries = 500;

    public static string Export(string profile, IEnumerable<NvidiaSetting> changed)
    {
        var settings = changed.Where(s => s.Type == NvidiaSettingType.Dword && s.Value is not null)
            .Select(s => new Dictionary<string, object> { ["id"] = $"0x{s.Id:X8}", ["value"] = s.Value!.Value });
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["format"] = Format, ["version"] = Version, ["profile"] = profile, ["settings"] = settings,
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <param name="isKnownDword">true for setting ids ApexRig knows to be DWORD settings.</param>
    public static ImportResult Import(string json, Func<uint, bool> isKnownDword)
    {
        if (json.Length > MaxBytes) return ImportResult.Fail("The file is larger than 1 MB, which is far too big for a profile.");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ImportResult.Fail("This isn't an ApexRig NVIDIA profile file.");
            foreach (var p in root.EnumerateObject())
                if (p.Name is not ("format" or "version" or "profile" or "settings"))
                    return ImportResult.Fail($"Unexpected '{p.Name}' in the file.");

            if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format)
                return ImportResult.Fail("This isn't an ApexRig NVIDIA profile file.");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var ver) || ver != Version)
                return ImportResult.Fail("This profile file was made by a different version of ApexRig.");
            if (!root.TryGetProperty("profile", out var pr) || pr.ValueKind != JsonValueKind.String
                || pr.GetString() is not { Length: > 0 and <= 2047 } profile)
                return ImportResult.Fail("The file doesn't name a profile.");
            if (!root.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Array)
                return ImportResult.Fail("The file has no settings list.");
            if (s.GetArrayLength() > MaxEntries) return ImportResult.Fail($"The file has more than {MaxEntries} settings.");

            var result = new List<(uint, uint)>();
            var skipped = 0;
            foreach (var e in s.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) return ImportResult.Fail("A setting entry is malformed.");
                foreach (var p in e.EnumerateObject())
                    if (p.Name is not ("id" or "value")) return ImportResult.Fail($"Unexpected '{p.Name}' in a setting.");
                if (!e.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String
                    || NvidiaYaml.ParseHex(idEl.GetString() ?? "") is not { } id)
                    return ImportResult.Fail("A setting id isn't a hex number like \"0x10835002\".");
                if (!e.TryGetProperty("value", out var valEl) || valEl.ValueKind != JsonValueKind.Number || !valEl.TryGetUInt32(out var value))
                    return ImportResult.Fail("A setting value isn't a whole number from 0 to 4294967295.");
                if (isKnownDword(id)) result.Add((id, value));
                else skipped++;
            }
            return new ImportResult(profile, result, skipped, null);
        }
        catch (JsonException) { return ImportResult.Fail("The file isn't valid JSON."); }
    }
}
