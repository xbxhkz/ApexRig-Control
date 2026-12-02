namespace ApexRig.Core.Platform;

public enum NvidiaSettingType { Dword = 0, Binary = 1, String = 3 }

/// <summary>Where a setting's effective value comes from for a profile.</summary>
public enum NvidiaValueSource { Profile, Global, Default }

public sealed record NvidiaProfile(string Name, bool IsPredefined, int AppCount, int SettingCount);

/// <param name="Value">Current value (DWORD settings only).</param>
/// <param name="DefaultValue">The driver's predefined value, when it has one (DWORD only).</param>
/// <param name="IsSet">The USER (or another tool) set this value on the profile. NVIDIA's own predefined values for a
/// game are not "set": deleting a user value brings the predefined value back.</param>
public sealed record NvidiaSetting(uint Id, string? DriverName, NvidiaSettingType Type, uint? Value, uint? DefaultValue,
    bool IsSet, NvidiaValueSource Source);

/// <param name="Type">The setting's real type; only Dword settings are editable.</param>
public sealed record NvidiaAvailableSetting(uint Id, string Name, IReadOnlyList<uint> ValidValues,
    NvidiaSettingType Type = NvidiaSettingType.Dword);

/// <summary>
/// NVIDIA driver profile settings (NvAPI DRS). Profiles are addressed by name. Only DWORD settings are writable.
/// Write and Unset save immediately.
/// </summary>
public interface INvidiaDrs
{
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    string GlobalProfileName();
    IReadOnlyList<NvidiaProfile> Profiles();

    /// <summary>Settings set on the profile (not every setting the driver knows).</summary>
    IReadOnlyList<NvidiaSetting> Settings(string profile);

    /// <summary>Every public setting the driver knows, with its name and valid values.</summary>
    IReadOnlyList<NvidiaAvailableSetting> AvailableSettings();

    /// <returns>null when the profile doesn't exist; otherwise the profile's own value (user-set or NVIDIA's predefined,
    /// DWORD only, null if the profile has none) and whether the user set it.</returns>
    (uint? Value, bool IsSet)? Read(string profile, uint id);

    /// <exception cref="InvalidOperationException">the profile doesn't exist or the driver refused.</exception>
    void Write(string profile, uint id, uint value);

    /// <summary>Removes the profile's own value so the driver default applies again.</summary>
    /// <exception cref="InvalidOperationException">the profile doesn't exist or the driver refused.</exception>
    void Unset(string profile, uint id);
}

/// <summary>Used where there is no NVIDIA GPU or driver: nothing to read, writes refused.</summary>
public sealed class NoNvidia : INvidiaDrs
{
    public static readonly NoNvidia Instance = new();
    private static InvalidOperationException Unavailable() => new("NVIDIA driver settings are not available.");

    public bool IsAvailable => false;
    public string? UnavailableReason => "No NVIDIA GPU or driver";
    public string GlobalProfileName() => "";
    public IReadOnlyList<NvidiaProfile> Profiles() => [];
    public IReadOnlyList<NvidiaSetting> Settings(string profile) => [];
    public IReadOnlyList<NvidiaAvailableSetting> AvailableSettings() => [];
    public (uint? Value, bool IsSet)? Read(string profile, uint id) => null;
    public void Write(string profile, uint id, uint value) => throw Unavailable();
    public void Unset(string profile, uint id) => throw Unavailable();
}
