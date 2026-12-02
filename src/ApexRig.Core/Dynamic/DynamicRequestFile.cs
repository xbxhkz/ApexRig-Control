using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApexRig.Core.Dynamic;

/// <summary>
/// Persists a dynamic source's requests so its tweaks still exist after the app restarts (every MSI change needs a
/// reboot), which is what lets History undo them. The elevated app treats the file as untrusted: it is size-capped,
/// strictly parsed, and every entry is re-validated by the source on load.
/// </summary>
public sealed class DynamicRequestFile(string path)
{
    public const long MaxBytes = 256 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public string Path { get; } = path;

    /// <summary>Entries from disk; empty when the file is missing, too large or unreadable.</summary>
    public IReadOnlyList<T> Load<T>()
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists || info.Length > MaxBytes) return [];
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path), Options)?.Where(e => e is not null).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Writes atomically (temp file + replace). Failures are swallowed: persistence must never break staging.</summary>
    public void Save<T>(IEnumerable<T> entries)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries.ToList(), Options));
            File.Move(tmp, Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
