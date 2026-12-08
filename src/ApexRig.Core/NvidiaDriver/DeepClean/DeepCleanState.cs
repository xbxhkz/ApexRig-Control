using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>Where a deep clean has got to. Each step writes its stage before it starts, so a restart resumes there.</summary>
public enum DeepCleanStage { Staged, SafeModeStarted, PackagesRemoved, DevicesRemoved, DriverStoreCleaned, LeftoversRemoved, Installing, Done, Failed }

/// <summary>
/// What the deep-clean boot service needs across the two restarts. Lives in the admin-only work folder.
/// </summary>
/// <param name="Version">Format version; only <see cref="DeepCleanStateFile.CurrentVersion"/> is accepted.</param>
/// <param name="Keep">The plan's closed set of NVIDIA components to install.</param>
/// <param name="ExtractedPath">The verified, stripped package; must be inside <paramref name="WorkFolder"/>.</param>
/// <param name="StagedExe">ApexRig's exe the service runs from: inside <paramref name="WorkFolder"/> (portable copy) or
/// the installed exe in Program Files (see <see cref="DeepCleanStateFile.Read"/>).</param>
/// <param name="NotRemoved">Things that couldn't be removed (locked, in use), shown in the result.</param>
/// <param name="Vendor">Whose driver is being cleaned. Absent in files written before 0.10 (NVIDIA only), which read as NVIDIA.
/// For AMD, <paramref name="Keep"/> holds one entry: the display INF's path relative to <paramref name="ExtractedPath"/>.</param>
public sealed record DeepCleanState(int Version, Guid BatchId, string ReleaseVersion, IReadOnlyList<string> Keep, string WorkFolder,
    string ExtractedPath, string StagedExe, DeepCleanStage Stage, bool BitLockerSuspended, string? Message,
    IReadOnlyList<string> NotRemoved, DateTimeOffset UpdatedAt, DeepCleanVendorKind Vendor = DeepCleanVendorKind.Nvidia);

/// <summary>
/// Reads and writes the deep-clean state. The service runs as LocalSystem from it, so it is treated as untrusted:
/// size-capped, strictly parsed (unknown, missing or null members rejected) and every path re-checked.
/// </summary>
public static class DeepCleanStateFile
{
    public const long MaxBytes = 64 * 1024;
    public const string FileName = "deep-clean.json";
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <param name="installedExe">For installed (non-portable) builds: ApexRig's own exe in Program Files, which the
    /// service runs in place. <see cref="DeepCleanState.StagedExe"/> may equal this path (compared case-insensitively
    /// after normalising) instead of being inside the work folder. Null = only the work folder is allowed.</param>
    /// <returns>The state, or null with <paramref name="error"/> saying why it was refused (never throws).</returns>
    public static DeepCleanState? Read(string path, out string? error, string? installedExe = null)
    {
        DeepCleanState? state;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes)
            {
                error = $"The deep-clean state file is larger than {MaxBytes} bytes.";
                return null;
            }
            // Read at most MaxBytes + 1 so a file that grows after the length check is still refused.
            var buffer = new byte[MaxBytes + 1];
            var total = 0;
            int n;
            while (total < buffer.Length && (n = stream.Read(buffer, total, buffer.Length - total)) > 0) total += n;
            if (total > MaxBytes)
            {
                error = $"The deep-clean state file is larger than {MaxBytes} bytes.";
                return null;
            }
            state = JsonSerializer.Deserialize<DeepCleanState>(buffer.AsSpan(0, total), Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException
                                       or ArgumentException)
        {
            error = $"The deep-clean state file couldn't be read: {ex.Message}";
            return null;
        }

        error = state is null ? "The deep-clean state file is empty." : Validate(state, path, installedExe);
        return error is null ? state : null;
    }

    /// <summary>Writes atomically (temp file + replace).</summary>
    /// <exception cref="InvalidOperationException">The state would be larger than <see cref="MaxBytes"/> (it couldn't be read back).</exception>
    public static void Write(string path, DeepCleanState s)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(s, Options);
        if (bytes.Length > MaxBytes)
            throw new InvalidOperationException($"The deep-clean state would be larger than {MaxBytes} bytes.");
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);   // on disk before it replaces the old state (a power cut is expected here)
        }
        File.Move(tmp, full, overwrite: true);
    }

    private static string? Validate(DeepCleanState s, string statePath, string? installedExe)
    {
        if (s.Version != CurrentVersion) return $"Unsupported deep-clean state version {s.Version}.";
        if (!Enum.IsDefined(s.Stage)) return "The deep-clean state has an unknown stage.";
        if (s.BatchId == Guid.Empty) return "The deep-clean state has no batch id.";
        if (string.IsNullOrWhiteSpace(s.ReleaseVersion)) return "The deep-clean state has no release version.";
        if (s.Keep.Any(k => k is null) || s.NotRemoved.Any(k => k is null)) return "The deep-clean state has an empty list entry.";

        if (!DrivePath.TryFull(s.WorkFolder, out var work)) return "The deep-clean work folder isn't a local full path.";
        // The work folder is the one the state file sits in, never one the file names for itself.
        if (!DrivePath.TryFull(statePath, out var stateFull)
            || !Path.TrimEndingDirectorySeparator(work).Equals(Path.GetDirectoryName(stateFull), StringComparison.OrdinalIgnoreCase))
            return "The deep-clean work folder isn't the folder holding the state file.";
        var workRoot = Path.TrimEndingDirectorySeparator(work) + Path.DirectorySeparatorChar;
        if (!IsInside(s.ExtractedPath, workRoot)) return "The extracted package isn't inside the deep-clean work folder.";
        if (!IsInside(s.StagedExe, workRoot) && !IsInstalledExe(s.StagedExe, installedExe))
            return "ApexRig's exe isn't inside the deep-clean work folder.";
        return null;
    }

    private static bool IsInstalledExe(string exe, string? installedExe) =>
        installedExe is not null && DrivePath.TryFull(exe, out var a) && DrivePath.TryFull(installedExe, out var b)
        && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Strictly below <paramref name="root"/> (which ends with a separator) after resolving <c>..</c>.</summary>
    private static bool IsInside(string path, string root) =>
        DrivePath.TryFull(path, out var full) && full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.Length > root.Length;
}

/// <summary>
/// Only plain drive-letter paths (<c>C:\…</c>): no relative, rooted-without-drive, UNC, device (<c>\\?\</c>, <c>\\.\</c>)
/// or NT (<c>\??\</c>) forms, which <see cref="Path.GetFullPath(string)"/> would not normalise.
/// </summary>
internal static class DrivePath
{
    /// <param name="full">The normalised path (<c>..</c> resolved) when accepted.</param>
    public static bool TryFull(string? path, out string full)
    {
        full = "";
        if (path is not { Length: >= 3 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return false;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        return full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\';
    }
}
