namespace ApexRig.Core.Platform;

public enum RestorePointOutcome { Created, RateLimited, Disabled, Failed }

public sealed record RestorePointResult(RestorePointOutcome Outcome, string? Detail);

public interface IRestorePoints
{
    /// <summary>Must report RateLimited (not Created) when Windows silently skipped the point.</summary>
    RestorePointResult TryCreate(string description);
    void EnableOnSystemDrive();

    /// <returns>null when the value is absent (Windows default: 1440 minutes).</returns>
    int? GetCreationFrequencyMinutes();
    void SetCreationFrequencyMinutes(int? minutes);
}

/// <summary>What the user chose when a restore point could not be created.</summary>
public enum RestorePointChoice { Default, EnableSystemRestore, LiftLimitOnce, OwnBackup }
