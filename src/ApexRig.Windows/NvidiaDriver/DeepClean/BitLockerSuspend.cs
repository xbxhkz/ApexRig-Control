using System.Management;
using System.Text.RegularExpressions;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Windows.NvidiaDriver.DeepClean;

/// <summary>BitLocker status (<c>Win32_EncryptableVolume.ProtectionStatus</c>) and suspension through <c>manage-bde</c>.</summary>
public sealed partial class BitLockerSuspend : IBitLocker
{
    private const string Namespace = @"root\CIMV2\Security\MicrosoftVolumeEncryption";

    [GeneratedRegex(@"^[A-Za-z]:\z", RegexOptions.CultureInvariant)]
    private static partial Regex Drive();

    /// <summary>Protection is on (or its state is unknown, e.g. a locked volume: treated as on).</summary>
    /// <exception cref="InvalidOperationException">The status couldn't be read (e.g. not elevated): never guessed as "off".</exception>
    public bool IsProtected(string drive) => ProtectionStatus(drive) is { } s && s != 0;

    /// <returns>0 off, 1 on, 2 unknown; null when Windows has no BitLocker (no such WMI namespace) or the drive isn't a volume it knows.</returns>
    public static uint? ProtectionStatus(string drive)
    {
        if (!Drive().IsMatch(drive)) throw new ArgumentException($"Not a drive letter: {drive}", nameof(drive));
        try
        {
            using var searcher = new ManagementObjectSearcher(Namespace,
                $"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{drive.ToUpperInvariant()}'");
            foreach (var volume in searcher.Get())
                using (volume)
                    return volume["ProtectionStatus"] is uint status ? status : 2;
            return null;
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
        {
            return null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException($"BitLocker's status couldn't be read: {ex.Message}", ex);
        }
    }

    public bool SuspendForRestarts(string drive, int count)
    {
        if (!Drive().IsMatch(drive)) throw new ArgumentException($"Not a drive letter: {drive}", nameof(drive));
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 15);   // manage-bde's limit
        var r = SystemTools.Run("manage-bde.exe", "-protectors", "-disable", drive.ToUpperInvariant(), "-RebootCount",
            count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return r.ExitCode == 0;
    }
}
