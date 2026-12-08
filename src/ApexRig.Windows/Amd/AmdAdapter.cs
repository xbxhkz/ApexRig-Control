using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows.Amd;

/// <summary>
/// The first display-class driver key whose <c>MatchingDeviceId</c> is an AMD device (<c>ven_1002</c>) and that has a
/// <c>UMD</c> subkey. Read once; the values are re-read on every <see cref="UmdValues"/> call.
/// </summary>
public sealed class AmdAdapter : IAmdAdapter
{
    public const string DisplayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    private readonly RegistryKey _root;

    /// <param name="gpuName">The GPU ADLX picked (its discrete GPU), so a Ryzen iGPU listed first isn't used instead.</param>
    public static AmdAdapter Create(string? gpuName = null) => new(Registry.LocalMachine, DisplayClassPath, gpuName);

    /// <summary>
    /// Picks the AMD display key whose <c>DriverDesc</c> matches <paramref name="gpuName"/> (case and surrounding spaces
    /// ignored), else the first AMD key with a UMD subkey. On a Ryzen + Radeon PC the iGPU is often <c>0000</c>.
    /// </summary>
    internal AmdAdapter(RegistryKey root, string classPath, string? gpuName = null)
    {
        _root = root;
        try
        {
            using var cls = root.OpenSubKey(classPath);
            if (cls is null) return;
            var wanted = gpuName?.Trim();
            foreach (var sub in cls.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var key = cls.OpenSubKey(sub);
                if (key?.GetValue("MatchingDeviceId") is not string id
                    || !id.Contains("ven_1002", StringComparison.OrdinalIgnoreCase)) continue;
                using var umd = key.OpenSubKey("UMD");
                if (umd is null) continue;
                var desc = key.GetValue("DriverDesc") as string;
                var matches = !string.IsNullOrEmpty(wanted) && string.Equals(desc?.Trim(), wanted, StringComparison.OrdinalIgnoreCase);
                if (UmdKeyPath is null || matches)
                {
                    DeviceName = desc;
                    UmdKeyPath = classPath + @"\" + sub + @"\UMD";
                }
                if (matches || string.IsNullOrEmpty(wanted)) return;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    public bool IsPresent => UmdKeyPath is not null;
    public string? DeviceName { get; private set; }
    public string? UmdKeyPath { get; private set; }

    public IReadOnlyList<AmdRawValue> UmdValues()
    {
        if (UmdKeyPath is null) return [];
        try
        {
            using var umd = _root.OpenSubKey(UmdKeyPath);
            if (umd is null) return [];
            return [.. umd.GetValueNames().Where(n => n.Length > 0).Order(StringComparer.OrdinalIgnoreCase).Select(n =>
                new AmdRawValue(n, RegistryAccess.FromRaw(umd.GetValueKind(n),
                    umd.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames))))];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }
}
