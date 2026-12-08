using ApexRig.Core.Catalog;

namespace ApexRig.Core.Platform;

/// <summary>The system-wide 3D settings ADLX exposes (<c>IADLX3DSettingsServices</c>).</summary>
public enum AmdFeature
{
    AntiLag, Chill, Boost, ImageSharpening, EnhancedSync, WaitForVerticalRefresh,
    FrameRateTargetControl, AntiAliasing, MorphologicalAA, AnisotropicFiltering, Tessellation,
}

/// <summary>One feature's values by field name (see <see cref="AmdFeatures.Fields"/>). Ints only; booleans are 0/1.</summary>
public sealed record AmdFeatureState(AmdFeature Feature, IReadOnlyDictionary<string, int> Values)
{
    public bool Equals(AmdFeatureState? other) =>
        other is not null && other.Feature == Feature && other.Values.Count == Values.Count
        && Values.All(kv => other.Values.TryGetValue(kv.Key, out var v) && v == kv.Value);

    public override int GetHashCode()
    {
        var h = (int)Feature;
        foreach (var kv in Values.OrderBy(kv => kv.Key, StringComparer.Ordinal)) h = HashCode.Combine(h, kv.Key, kv.Value);
        return h;
    }
}

/// <summary>A field's valid values: a range (Min..Max by Step) or, when <paramref name="Choices"/> is set, only those.</summary>
public sealed record AmdFieldRange(string Field, int Min, int Max, int Step, IReadOnlyList<int>? Choices);

public static class AmdFeatures
{
    private static readonly AmdFeature[] LinkedGroup = [AmdFeature.AntiLag, AmdFeature.Chill, AmdFeature.Boost];

    /// <summary>The fields each feature has, in display order (the ADLX getters/setters for that feature).</summary>
    public static IReadOnlyList<string> Fields(AmdFeature f) => f switch
    {
        AmdFeature.AntiLag => ["enabled"],
        AmdFeature.Chill => ["enabled", "minFps", "maxFps"],
        AmdFeature.Boost => ["enabled", "resolution"],
        AmdFeature.ImageSharpening => ["enabled", "sharpness"],
        AmdFeature.EnhancedSync => ["enabled"],
        AmdFeature.WaitForVerticalRefresh => ["mode"],
        AmdFeature.FrameRateTargetControl => ["enabled", "fps"],
        AmdFeature.AntiAliasing => ["mode", "method", "level"],
        AmdFeature.MorphologicalAA => ["enabled"],
        AmdFeature.AnisotropicFiltering => ["enabled", "level"],
        AmdFeature.Tessellation => ["mode", "level"],
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>
    /// The features the driver may switch off when <paramref name="f"/> changes, <paramref name="f"/> included. Anti-Lag,
    /// Chill and Boost exclude each other, so a change to one is snapshotted and reverted with the other two.
    /// </summary>
    public static IReadOnlyList<AmdFeature> Group(AmdFeature f) => LinkedGroup.Contains(f) ? LinkedGroup : [f];
}

/// <summary>AMD system-wide 3D settings (ADLX). Writes take effect immediately.</summary>
public interface IAmdSettings
{
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    string GpuName { get; }
    bool IsSupported(AmdFeature f);
    IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f);

    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    AmdFeatureState Read(AmdFeature f);

    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    void Write(AmdFeatureState s);

    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    void ResetShaderCache();
}

/// <param name="Executables">Normalised file names (<see cref="AmdExe.Normalize"/>).</param>
public sealed record AmdAppProfile(string Name, IReadOnlyList<string> Executables, bool IsPredefined);

/// <summary>The driver's per-program profiles (ADL application profiles). Property names are undocumented.</summary>
public interface IAmdProfiles
{
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    IReadOnlyList<AmdAppProfile> Profiles();

    /// <param name="exe">A normalised file name.</param>
    AmdAppProfile? ProfileFor(string exe);

    /// <returns>null when the profile doesn't set the property.</returns>
    string? ReadProperty(string profile, string property);

    /// <exception cref="InvalidOperationException">the profile doesn't exist or the driver refused.</exception>
    void WriteProperty(string profile, string property, string value);

    /// <exception cref="InvalidOperationException">the profile doesn't exist or the driver refused.</exception>
    void RemoveProperty(string profile, string property);

    /// <summary>Creates the profile and assigns <paramref name="exe"/> to it.</summary>
    /// <exception cref="InvalidOperationException">the driver refused.</exception>
    void CreateProfile(string profile, string exe);

    /// <exception cref="InvalidOperationException">the driver refused.</exception>
    void DeleteProfile(string profile);
}

public sealed record AmdRawValue(string Name, RegistryValue Value);

/// <summary>The AMD display adapter's driver key; its <c>UMD</c> subkey holds the raw driver settings.</summary>
public interface IAmdAdapter
{
    bool IsPresent { get; }
    string? DeviceName { get; }

    /// <summary>HKLM-relative path of the adapter's <c>UMD</c> key, e.g. <c>SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\0001\UMD</c>.</summary>
    string? UmdKeyPath { get; }

    IReadOnlyList<AmdRawValue> UmdValues();
}

public static class AmdExe
{
    /// <summary>The file name only, lower-case invariant: <c>C:\Games\Game.EXE</c> → <c>game.exe</c>.</summary>
    /// <exception cref="ArgumentException">no file name.</exception>
    public static string Normalize(string exeOrPath)
    {
        var name = Path.GetFileName(exeOrPath?.Trim() ?? "");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("No program file name.", nameof(exeOrPath));
        return name.ToLowerInvariant();
    }
}

/// <summary>Used where there is no AMD GPU or no ADLX: nothing to read, writes refused.</summary>
public sealed class NoAmdSettings : IAmdSettings
{
    public static readonly NoAmdSettings Instance = new();
    private static InvalidOperationException Unavailable() => new("AMD driver settings are not available.");
    public bool IsAvailable => false;
    public string? UnavailableReason => "No AMD GPU or AMD driver";
    public string GpuName => "";
    public bool IsSupported(AmdFeature f) => false;
    public IReadOnlyList<AmdFieldRange> Ranges(AmdFeature f) => [];
    public AmdFeatureState Read(AmdFeature f) => throw Unavailable();
    public void Write(AmdFeatureState s) => throw Unavailable();
    public void ResetShaderCache() => throw Unavailable();
}

/// <summary>Used where there is no AMD GPU or no ADL: no profiles, writes refused.</summary>
public sealed class NoAmdProfiles : IAmdProfiles
{
    public static readonly NoAmdProfiles Instance = new();
    private static InvalidOperationException Unavailable() => new("AMD game profiles are not available.");
    public bool IsAvailable => false;
    public string? UnavailableReason => "No AMD GPU or AMD driver";
    public IReadOnlyList<AmdAppProfile> Profiles() => [];
    public AmdAppProfile? ProfileFor(string exe) => null;
    public string? ReadProperty(string profile, string property) => null;
    public void WriteProperty(string profile, string property, string value) => throw Unavailable();
    public void RemoveProperty(string profile, string property) => throw Unavailable();
    public void CreateProfile(string profile, string exe) => throw Unavailable();
    public void DeleteProfile(string profile) => throw Unavailable();
}

/// <summary>Used where there is no AMD display adapter.</summary>
public sealed class NoAmdAdapter : IAmdAdapter
{
    public static readonly NoAmdAdapter Instance = new();
    public bool IsPresent => false;
    public string? DeviceName => null;
    public string? UmdKeyPath => null;
    public IReadOnlyList<AmdRawValue> UmdValues() => [];
}
