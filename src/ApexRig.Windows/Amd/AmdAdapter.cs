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

    public static AmdAdapter Create() => new(Registry.LocalMachine, DisplayClassPath);

    internal AmdAdapter(RegistryKey root, string classPath)
    {
        _root = root;
        try
        {
            using var cls = root.OpenSubKey(classPath);
            if (cls is null) return;
            foreach (var sub in cls.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var key = cls.OpenSubKey(sub);
                if (key?.GetValue("MatchingDeviceId") is not string id
                    || !id.Contains("ven_1002", StringComparison.OrdinalIgnoreCase)) continue;
                using var umd = key.OpenSubKey("UMD");
                if (umd is null) continue;
                DeviceName = key.GetValue("DriverDesc") as string;
                UmdKeyPath = classPath + @"\" + sub + @"\UMD";
                return;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    public bool IsPresent => UmdKeyPath is not null;
    public string? DeviceName { get; }
    public string? UmdKeyPath { get; }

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
