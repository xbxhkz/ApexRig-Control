using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows;

public sealed class WindowsInfo : IWindowsInfo
{
    public WindowsInfo()
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        Build = int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out var b) ? b : 0;
        Edition = MapEdition(key?.GetValue("EditionID") as string);
        DisplayVersion = key?.GetValue("DisplayVersion") as string ?? "";
    }

    public int Build { get; }
    public WindowsEdition Edition { get; }

    /// <summary>e.g. "24H2".</summary>
    public string DisplayVersion { get; }

    public static WindowsEdition MapEdition(string? editionId) => editionId switch
    {
        null => WindowsEdition.Other,
        _ when editionId.StartsWith("Core", StringComparison.OrdinalIgnoreCase) => WindowsEdition.Home,
        _ when editionId.StartsWith("Professional", StringComparison.OrdinalIgnoreCase) => WindowsEdition.Pro,
        _ when editionId.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase) => WindowsEdition.Enterprise,
        _ when editionId.StartsWith("Education", StringComparison.OrdinalIgnoreCase) => WindowsEdition.Education,
        _ => WindowsEdition.Other,
    };
}
