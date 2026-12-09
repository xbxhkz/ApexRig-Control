using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApexRig.Core.Storage;

public enum AnimationMode { FollowWindows, On, Off }

/// <summary>Persisted user preferences. The app is dark-only, so there is no theme setting.</summary>
/// <summary>Whether the user agreed to the opt-in GitHub update check. Missing in older settings files → Unasked.</summary>
public enum UpdateCheckChoice { Unasked, On, Off }

/// <param name="ShowIntelPage">Show the Intel page on PCs where it isn't shown automatically (an Intel iGPU beside another GPU).</param>
/// <param name="DeepCleanFolder">Work folder of the last NVIDIA deep clean started (its state file is looked for there).</param>
public sealed record AppSettings(bool AdvancedMode, bool AdvancedIntroShown, AnimationMode Animations,
    UpdateCheckChoice UpdateCheck = UpdateCheckChoice.Unasked, string? DeepCleanFolder = null, bool ShowIntelPage = false)
{
    public static AppSettings Defaults { get; } = new(false, false, AnimationMode.FollowWindows);

    // Unknown properties (e.g. Phase 1's "Theme") are ignored on load and dropped on the next save.
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Missing or unreadable settings fall back to defaults rather than blocking startup.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return Defaults;
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
            return loaded ?? Defaults;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Defaults;
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
