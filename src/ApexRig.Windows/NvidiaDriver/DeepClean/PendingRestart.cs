using ApexRig.Core.NvidiaDriver.DeepClean;
using Microsoft.Win32;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>
/// Windows already wants a restart: component servicing (<c>RebootPending</c>), Windows Update (<c>RebootRequired</c>)
/// or file renames waiting for a restart (<c>PendingFileRenameOperations</c>).
/// </summary>
public sealed class PendingRestart : IPendingRestart
{
    private const string Cbs = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
    private const string WindowsUpdate = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    private const string SessionManager = @"SYSTEM\CurrentControlSet\Control\Session Manager";

    public bool IsPending() => Reasons().Count > 0;

    /// <summary>Which of the three signals are set (read-only).</summary>
    public static IReadOnlyList<string> Reasons()
    {
        var reasons = new List<string>();
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using (var k = hklm.OpenSubKey(Cbs)) if (k is not null) reasons.Add("Component Based Servicing");
        using (var k = hklm.OpenSubKey(WindowsUpdate)) if (k is not null) reasons.Add("Windows Update");
        using (var k = hklm.OpenSubKey(SessionManager))
            if (k?.GetValue("PendingFileRenameOperations") is string[] renames && renames.Any(r => r.Length > 0))
                reasons.Add("Pending file renames");
        return reasons;
    }
}
