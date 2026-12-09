using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using ApexRig.Core.IntelDriver;
using ApexRig.Windows.AmdDriver;
using ApexRig.Windows.NvidiaDriver;

namespace ApexRig.Windows.IntelDriver;

/// <summary>Authenticode check (WinVerifyTrust) plus "the signer is Intel Corporation".</summary>
public sealed partial class IntelSignature : IIntelSignature
{
    [GeneratedRegex(@"(^|,\s*)O=""?Intel Corporation""?(,|$)")]
    private static partial Regex IntelOrg();

    public bool IsSignedByIntel(string file) => NvidiaSignature.SignerSubject(file) is { } subject && IsIntelSubject(subject);

    public static bool IsIntelSubject(string subject) => IntelOrg().IsMatch(subject);

    public bool IsDriverCatalogTrusted(string cat) =>
        cat.EndsWith(".cat", StringComparison.OrdinalIgnoreCase)
        && NvidiaSignature.SignerSubject(cat) is { } subject && (IsIntelSubject(subject) || AmdSignature.IsWhqlSubject(subject));
}

/// <summary>Intel display devices from Win32_VideoController (like <see cref="AmdCardInfo"/>).</summary>
public sealed class IntelGpuInfo : IIntelGpuInfo
{
    public IReadOnlyList<IntelGpu> All()
    {
        var result = new List<IntelGpu>();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, DriverVersion, PNPDeviceID FROM Win32_VideoController");
            foreach (var o in s.Get().Cast<ManagementObject>())
                using (o)
                {
                    if (IntelGpus.HardwareIdFrom(o["PNPDeviceID"] as string) is not { } id) continue;
                    var name = (o["Name"] as string)?.Trim() is { Length: > 0 } n ? n : "Intel graphics";
                    result.Add(new IntelGpu(name, id, o["DriverVersion"] as string is { Length: > 0 } v ? v : null));
                }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return result;
    }
}

/// <summary>Starts Intel's installer (no switches) for the user to click through.</summary>
public static class IntelInstallerLauncher
{
    /// <returns>0 when it started.</returns>
    /// <exception cref="InvalidOperationException">It couldn't be started.</exception>
    public static Task<int> StartAsync(string installer)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(installer)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installer)!,
            });
            return Task.FromResult(p is null ? 1 : 0);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"Intel's installer couldn't be started: {ex.Message}", ex);
        }
    }
}
