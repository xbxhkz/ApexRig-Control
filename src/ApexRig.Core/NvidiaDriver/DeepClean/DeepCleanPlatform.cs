namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>Windows' Safe Mode boot option (<c>bcdedit … {current} safeboot</c>).</summary>
public interface ISafeBoot
{
    /// <summary>This boot is a Safe Mode boot.</summary>
    bool IsSafeMode { get; }

    /// <summary>Next boot (and every one after it until <see cref="Clear"/>) is Safe Mode (minimal).</summary>
    /// <exception cref="InvalidOperationException">bcdedit failed.</exception>
    void EnableMinimal();

    /// <summary>Next boot is a normal one. Fine when Safe Mode isn't set.</summary>
    /// <exception cref="InvalidOperationException">Safe Mode is still set afterwards.</exception>
    void Clear();
}

/// <summary>The temporary <c>ApexRigDeepClean</c> boot service that runs the deep clean across the restarts.</summary>
public interface IDeepCleanService
{
    /// <summary>Registers (or re-points) the service and lets it start in Safe Mode.</summary>
    /// <exception cref="InvalidOperationException">The service couldn't be registered.</exception>
    void Register(string stagedExe, string statePath);

    /// <summary>Removes the service and its Safe Mode entry. Fine when they're already gone.</summary>
    /// <exception cref="InvalidOperationException">The service couldn't be removed.</exception>
    void Unregister();
}

/// <summary>The PC-changing parts of a deep clean. Every remove is safe to repeat (an earlier run may have done it).</summary>
public interface IDeepCleanPlatform
{
    DeepCleanInventory Inventory(DeepCleanVendor vendor);

    /// <returns>false when the device couldn't be removed (already gone counts as removed).</returns>
    bool RemoveDevice(string id);

    /// <summary>Deletes an <c>oemNN.inf</c> driver package from the driver store (uninstalling it from devices first).</summary>
    /// <returns>false when it couldn't be deleted (already gone counts as deleted).</returns>
    /// <remarks>Re-checked against <paramref name="vendor"/>'s rule just before the delete.</remarks>
    bool DeleteDriver(string oemInf, DeepCleanVendor vendor);

    /// <summary>Services, folders and registry keys of the plan (allowlisted again for <paramref name="vendor"/>), plus its
    /// kernel service's key (<c>nvlddmkm</c>, <c>amdkmdag</c>) when none of its display driver packages is left in the store.</summary>
    /// <returns>What couldn't be removed (locked, in use, a link that wasn't followed).</returns>
    IReadOnlyList<string> RemoveLeftovers(DeepCleanPlan plan, DeepCleanVendor vendor);

    void Restart();

    /// <summary>Deletes the file at the next restart (it may be the running exe).</summary>
    void DeleteOnReboot(string path);
}

public interface IBitLocker
{
    /// <param name="drive">E.g. <c>C:</c>.</param>
    bool IsProtected(string drive);

    /// <returns>false when protection couldn't be suspended.</returns>
    bool SuspendForRestarts(string drive, int count);
}

/// <summary>Windows already wants a restart (Windows Update, component servicing, pending file renames).</summary>
public interface IPendingRestart
{
    bool IsPending();
}
