using System.Management;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using Microsoft.Win32;

namespace ApexRig.Windows;

/// <summary>
/// System Restore through WMI root\default:SystemRestore.
/// CreateRestorePoint returns success even when the 24-hour frequency limit made Windows skip the point,
/// so success is only reported when the highest sequence number actually increased.
/// </summary>
public sealed class RestorePoints : IRestorePoints
{
    private const string Scope = @"root\default";
    private const uint ModifySettings = 12;
    private const uint BeginSystemChange = 100;
    private const uint ErrorServiceDisabled = 1058;

    public RestorePointResult TryCreate(string description)
    {
        try
        {
            var before = MaxSequence();
            using var cls = new ManagementClass(Scope, "SystemRestore", null);
            var rc = Convert.ToUInt32(cls.InvokeMethod("CreateRestorePoint", [description, ModifySettings, BeginSystemChange]));
            if (rc == ErrorServiceDisabled) return new(RestorePointOutcome.Disabled, "System Restore is off on this PC");
            if (rc != 0) return new(RestorePointOutcome.Failed, $"error {rc}");
            return MaxSequence() > before
                ? new(RestorePointOutcome.Created, null)
                : new(RestorePointOutcome.RateLimited, "Windows only allows one restore point every 24 hours");
        }
        catch (ManagementException ex)
        {
            return new(RestorePointOutcome.Failed, ex.Message);
        }
    }

    public void EnableOnSystemDrive()
    {
        using var cls = new ManagementClass(Scope, "SystemRestore", null);
        var drive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + @"\";
        var rc = Convert.ToUInt32(cls.InvokeMethod("Enable", [drive]));
        if (rc != 0) throw new InvalidOperationException($"Could not turn on System Restore for {drive} (error {rc}).");
    }

    public int? GetCreationFrequencyMinutes()
    {
        using var key = Hklm().OpenSubKey(BatchExecutor.FrequencyKeyPath);
        return key?.GetValue(BatchExecutor.FrequencyValueName) is int v ? v : null;
    }

    public void SetCreationFrequencyMinutes(int? minutes)
    {
        using var key = Hklm().CreateSubKey(BatchExecutor.FrequencyKeyPath, writable: true);
        if (minutes is { } m) key.SetValue(BatchExecutor.FrequencyValueName, m, RegistryValueKind.DWord);
        else key.DeleteValue(BatchExecutor.FrequencyValueName, throwOnMissingValue: false);
    }

    private static uint MaxSequence()
    {
        using var searcher = new ManagementObjectSearcher(Scope, "SELECT SequenceNumber FROM SystemRestore");
        return searcher.Get().Cast<ManagementBaseObject>()
            .Select(o => Convert.ToUInt32(o["SequenceNumber"])).DefaultIfEmpty(0u).Max();
    }

    private static RegistryKey Hklm() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
}
