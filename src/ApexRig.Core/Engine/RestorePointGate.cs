using ApexRig.Core.Catalog;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.Core.Engine;

/// <summary>
/// Creates the restore point before a Critical change, honouring what the user chose when the first attempt failed.
/// Shared by tweak batches and the NVIDIA driver install so both behave (and journal) the same way.
/// </summary>
public static class RestorePointGate
{
    public const string FrequencyValueName = "SystemRestorePointCreationFrequency";
    public const string FrequencyKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";

    /// <param name="log">Journals into the caller's batch: a Before of the frequency value before it is lifted, and a
    /// Reverted (detail = <paramref name="batch"/>) once it is put back, so a crash in between is recoverable.</param>
    public static RestorePointResult Create(IRestorePoints restorePoints, RestorePointChoice choice, string description,
        Guid batch, Action<JournalKind, ActionSnapshot?, string?> log)
    {
        try
        {
            switch (choice)
            {
                case RestorePointChoice.EnableSystemRestore:
                    restorePoints.EnableOnSystemDrive();
                    return restorePoints.TryCreate(description);

                case RestorePointChoice.LiftLimitOnce:
                    var original = restorePoints.GetCreationFrequencyMinutes();
                    var snap = new RegistrySnapshot(RegHive.Machine, FrequencyKeyPath, FrequencyValueName,
                        original is { } m ? new RegistryValue(RegKind.DWord, (uint)m) : null);
                    log(JournalKind.Before, snap, FrequencyValueName);
                    restorePoints.SetCreationFrequencyMinutes(0);
                    try { return restorePoints.TryCreate(description); }
                    finally
                    {
                        restorePoints.SetCreationFrequencyMinutes(original);
                        log(JournalKind.Reverted, null, batch.ToString());
                    }

                default:
                    return restorePoints.TryCreate(description);
            }
        }
        catch (Exception ex)
        {
            return new RestorePointResult(RestorePointOutcome.Failed, ex.Message);
        }
    }

    /// <summary>The journal detail recorded for a restore point attempt.</summary>
    public static string Describe(RestorePointResult rp) => rp.Detail is null ? rp.Outcome.ToString() : $"{rp.Outcome}: {rp.Detail}";
}
