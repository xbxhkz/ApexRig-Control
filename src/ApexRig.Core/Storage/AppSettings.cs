using System.Text.Json;

namespace ApexRig.Core.Storage;

/// <param name="Theme">"system" | "dark" | "light"</param>
public sealed record AppSettings(bool AdvancedMode, bool AdvancedIntroShown, string Theme)
{
    public static AppSettings Defaults { get; } = new(false, false, "system");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Missing or unreadable settings fall back to defaults rather than blocking startup.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? Defaults
                : Defaults;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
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
