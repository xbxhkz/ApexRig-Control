using ApexRig.Core.Catalog;

namespace ApexRig.Core.Platform;

/// <summary>
/// The IGCL 3D features ApexRig curates (<c>ctl_3d_feature_t</c>). Only features whose value is a single int (enum, int,
/// bool as 0/1, or flags bitmask); the custom-struct ones (adaptive sync plus, app profiles, …) are out.
/// </summary>
public enum IntelFeature
{
    FramePacing, EnduranceGaming, FrameLimit, Anisotropic, Cmaa, TextureFilteringQuality, AdaptiveTessellation,
    SharpeningFilter, Msaa, GamingFlipModes, VrrWindowedBlt, LowLatency, FrameGeneration, PrebuiltShaderDownload,
}

/// <param name="PerApp">IGCL reports the feature can be set per application.</param>
/// <param name="Conflicts">Features the driver may switch off when this one changes (IGCL's <c>ConflictingFeatures</c>).</param>
/// <param name="Choices">The valid values of an enum or bool feature; null for a range (<paramref name="Min"/>..<paramref name="Max"/>).</param>
/// <param name="IsFlags">The value is a bitmask of <paramref name="Choices"/>.</param>
public sealed record IntelFeatureInfo(IntelFeature Feature, bool PerApp, IReadOnlyList<IntelFeature> Conflicts,
    int Min, int Max, IReadOnlyList<int>? Choices, bool IsFlags);

/// <summary>Intel 3D settings through IGCL, system-wide (app null) or for one application. Writes take effect immediately.</summary>
public interface IIntelSettings
{
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    string AdapterName { get; }
    bool IsDiscrete { get; }
    IReadOnlyList<IntelFeatureInfo> Supported();

    /// <param name="app">null = global; else a normalised file name (<see cref="IntelExe.Normalize"/>).</param>
    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    int Read(IntelFeature f, string? app);

    /// <exception cref="InvalidOperationException">unsupported or the driver refused.</exception>
    void Write(IntelFeature f, string? app, int value);

    /// <summary>Whether the application has its own settings entry; true when IGCL can't tell (nothing is removed unseen).</summary>
    bool HasEntry(string app);

    /// <returns>The applications with their own settings; null when IGCL can't list them.</returns>
    IReadOnlyList<string>? Apps();

    bool CanRemoveApp { get; }

    /// <exception cref="InvalidOperationException">removal isn't possible or the driver refused.</exception>
    void RemoveApp(string app);

    /// <summary>Per-app values only take effect while IGCL's global-or-per-app switch is on.</summary>
    bool PerAppNeedsSwitch { get; }
    bool PerAppSwitchOn { get; }

    /// <exception cref="InvalidOperationException">the driver refused.</exception>
    void SetPerAppSwitch(bool on);
}

public sealed record IntelRawValue(string Name, RegistryValue Value);

/// <summary>The present Intel display device's driver key (its top-level values are the raw driver settings).</summary>
public interface IIntelAdapter
{
    bool IsPresent { get; }
    string? DeviceName { get; }

    /// <summary>HKLM-relative, e.g. <c>SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\0003</c>.</summary>
    string? ClassKeyPath { get; }

    IReadOnlyList<IntelRawValue> Values();
}

public static class IntelExe
{
    /// <summary>Longest application name passed to IGCL (its name-length field is a signed byte).</summary>
    public const int MaxLength = 127;

    /// <summary>The file name only, lower-case invariant: <c>C:\Games\Game.EXE</c> → <c>game.exe</c>. IGCL takes no paths.</summary>
    /// <exception cref="ArgumentException">empty, not an .exe, or too long.</exception>
    public static string Normalize(string exeOrPath)
    {
        var name = Path.GetFileName(exeOrPath?.Trim() ?? "").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("No program file name.", nameof(exeOrPath));
        if (!name.EndsWith(".exe", StringComparison.Ordinal) || name.Length == ".exe".Length)
            throw new ArgumentException($"{name} isn't a program (.exe).", nameof(exeOrPath));
        if (name.Length > MaxLength) throw new ArgumentException($"{name} is too long for Intel's settings.", nameof(exeOrPath));
        return name;
    }
}

public static class IntelVisibility
{
    /// <summary>Every present PCI display adapter is Intel (Microsoft Basic Display, remote and other non-PCI ids ignored).</summary>
    public static bool OnlyIntel(IEnumerable<string> pnpDeviceIds)
    {
        var pci = pnpDeviceIds.Where(id => id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)).ToList();
        return pci.Count > 0 && pci.All(id => id.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Intel page shows for Arc, for Intel-only PCs, or when the user switched it on — and only if something works.</summary>
    public static bool ShowPage(bool anyBackend, bool discrete, bool onlyIntel, bool settingOn) =>
        anyBackend && (discrete || onlyIntel || settingOn);
}

/// <summary>Used where there is no Intel GPU or no IGCL: nothing to read, writes refused.</summary>
public sealed class NoIntelSettings : IIntelSettings
{
    public static readonly NoIntelSettings Instance = new();
    private static InvalidOperationException Unavailable() => new("Intel driver settings are not available.");
    public bool IsAvailable => false;
    public string? UnavailableReason => "No Intel GPU or Intel driver";
    public string AdapterName => "";
    public bool IsDiscrete => false;
    public IReadOnlyList<IntelFeatureInfo> Supported() => [];
    public int Read(IntelFeature f, string? app) => throw Unavailable();
    public void Write(IntelFeature f, string? app, int value) => throw Unavailable();
    public bool HasEntry(string app) => true;
    public IReadOnlyList<string>? Apps() => null;
    public bool CanRemoveApp => false;
    public void RemoveApp(string app) => throw Unavailable();
    public bool PerAppNeedsSwitch => false;
    public bool PerAppSwitchOn => false;
    public void SetPerAppSwitch(bool on) => throw Unavailable();
}

public sealed class NoIntelAdapter : IIntelAdapter
{
    public static readonly NoIntelAdapter Instance = new();
    public bool IsPresent => false;
    public string? DeviceName => null;
    public string? ClassKeyPath => null;
    public IReadOnlyList<IntelRawValue> Values() => [];
}
