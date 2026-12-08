using System.Reflection;
using ApexRig.Core.Catalog;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>Why a deep clean won't start (spec §5.2 preflight).</summary>
public enum PreflightRefusal { None, OnBattery, RestartPending, BitLockerDeclined }

/// <summary>Checks and hand-over of a deep clean, as <see cref="DriverBuildPipeline"/> uses them.</summary>
public interface IDeepCleanPreflight
{
    PreflightRefusal Check();

    /// <returns>The staged state, or null when the user declined suspending BitLocker (nothing was changed).</returns>
    DeepCleanState? Launch(DeepCleanRequest request, Func<bool> askBitLocker, string appExe, bool portable);

    /// <summary>NVIDIA's deep clean of <paramref name="plan"/>'s package.</summary>
    DeepCleanState? Launch(DriverPlan plan, string extracted, Func<bool> askBitLocker, string appExe, bool portable) =>
        Launch(DeepCleanRequest.ForNvidia(plan, extracted), askBitLocker, appExe, portable);
}

/// <summary>What to stage for the boot service.</summary>
/// <param name="Keep">NVIDIA: the closed set of components to install. AMD: one entry, the display INF's path relative to
/// <paramref name="Extracted"/>.</param>
/// <param name="Extracted">The verified package; inside <paramref name="WorkFolder"/>.</param>
public sealed record DeepCleanRequest(DeepCleanVendorKind Vendor, string ReleaseVersion, IReadOnlyList<string> Keep, string WorkFolder,
    string Extracted)
{
    public static DeepCleanRequest ForNvidia(DriverPlan plan, string extracted) =>
        new(DeepCleanVendorKind.Nvidia, plan.Release.Version, plan.Keep.Order(StringComparer.Ordinal).ToList(), plan.WorkFolder, extracted);
}

/// <summary>What <see cref="DriverBuildPipeline"/> needs to hand a deep clean over to the boot service.</summary>
/// <param name="AppExe">ApexRig's running exe.</param>
/// <param name="Portable">Portable build: the exe is copied into the admin-only work folder; installed builds run the
/// Program Files exe in place.</param>
public sealed record DeepCleanLaunch(IDeepCleanPreflight Preflight, string AppExe, bool Portable);

/// <summary>
/// Deep clean, normal Windows side (spec §5.2): refuses on battery or with a restart already pending, then — after the
/// pipeline has validated the package and made the restore point — suspends BitLocker (only with the user's agreement),
/// stages ApexRig's exe and the state file in the admin-only work folder, registers the boot service, switches Safe Mode
/// on, journals the hand-over and restarts. A failure from the registration on undoes the service and Safe Mode, so the
/// PC never restarts into a deep clean that wasn't fully set up.
/// </summary>
/// <param name="secureFolder">Makes the work folder admin-only (<c>SecureDirectory.EnsureAdminOnly</c>) before staging.</param>
public sealed class DeepCleanPreflight(
    ILiveConditions conditions, IPendingRestart pendingRestart, IBitLocker bitLocker, ISafeBoot safeBoot, IDeepCleanService service,
    IDeepCleanPlatform platform, IJournal journal, Action<string> secureFolder, TimeProvider? time = null) : IDeepCleanPreflight
{
    /// <summary>Restarts BitLocker stays suspended for: Safe Mode, then back to normal Windows.</summary>
    public const int BitLockerRestarts = 2;

    /// <summary>How to get out of Safe Mode by hand (shown wherever the deep clean is confirmed).</summary>
    public const string LeaveSafeMode =
        "If the PC keeps starting in Safe Mode: run bcdedit /deletevalue {current} safeboot in an administrator Command Prompt, " +
        "or open msconfig → Boot and untick Safe boot.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>From the MSBuild property DeepCleanEnabled (default false): the option is hidden unless a build turns it on.</summary>
    public static bool EnabledInBuild { get; } = string.Equals(
        typeof(DeepCleanPreflight).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ApexRig.DeepCleanEnabled")?.Value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows' drive, e.g. <c>C:</c>.</summary>
    public static string SystemDrive => (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');

    public static string Describe(PreflightRefusal refusal) => refusal switch
    {
        PreflightRefusal.OnBattery => "A deep clean needs the PC plugged in: it restarts twice and must not run out of battery half-way. " +
                                      "Plug the charger in and try again.",
        PreflightRefusal.RestartPending => "Windows is waiting for a restart (an update or another install). Restart first, then " +
                                           "start the deep clean.",
        PreflightRefusal.BitLockerDeclined => "Deep clean cancelled: it needs BitLocker suspended for its two restarts. Nothing was changed.",
        _ => "",
    };

    /// <summary>Battery first, then a pending restart. Changes nothing.</summary>
    public PreflightRefusal Check()
    {
        if (conditions.IsTrue(KnownConditions.OnBattery)) return PreflightRefusal.OnBattery;
        if (pendingRestart.IsPending()) return PreflightRefusal.RestartPending;
        return PreflightRefusal.None;
    }

    /// <exception cref="InvalidOperationException">Something couldn't be set up; everything from the registration on was undone.</exception>
    /// <exception cref="IOException">Staging failed (nothing was registered).</exception>
    public DeepCleanState? Launch(DriverPlan plan, string extracted, Func<bool> askBitLocker, string appExe, bool portable) =>
        Launch(DeepCleanRequest.ForNvidia(plan, extracted), askBitLocker, appExe, portable);

    public DeepCleanState? Launch(DeepCleanRequest request, Func<bool> askBitLocker, string appExe, bool portable)
    {
        // 0. A portable copy runs on its own from the work folder: it must be the single-file build (a framework-dependent
        // exe would leave its .dll behind, and the service couldn't start in Safe Mode).
        var exe = Path.GetFullPath(appExe);
        if (portable && File.Exists(Path.ChangeExtension(exe, ".dll")))
            throw new InvalidOperationException("This copy of ApexRig isn't the single-file portable build, so it can't run the deep " +
                                                "clean across the restarts. Use the installed or the portable release. Nothing was changed.");

        // 1. BitLocker: ask before anything changes; declining changes nothing.
        var drive = SystemDrive;
        var suspended = false;
        if (bitLocker.IsProtected(drive))
        {
            if (!askBitLocker()) return null;
            if (!bitLocker.SuspendForRestarts(drive, BitLockerRestarts))
                throw new InvalidOperationException($"BitLocker protection on {drive} couldn't be suspended, so the deep clean didn't start. " +
                                                    "Nothing was changed.");
            suspended = true;
        }

        // 2. Stage in the admin-only work folder (re-secured: the service runs from here as LocalSystem).
        var work = Path.GetFullPath(request.WorkFolder);
        secureFolder(work);
        var statePath = Path.Combine(work, DeepCleanStateFile.FileName);
        var staged = portable ? Path.Combine(work, Path.GetFileName(exe)) : exe;
        var copy = portable && !staged.Equals(exe, StringComparison.OrdinalIgnoreCase);   // already running from the work folder: no copy
        var state = new DeepCleanState(DeepCleanStateFile.CurrentVersion, Guid.NewGuid(), request.ReleaseVersion,
            request.Keep.ToList(), work, Path.GetFullPath(request.Extracted), staged, DeepCleanStage.Staged, suspended,
            null, [], _time.GetUtcNow(), request.Vendor);
        try
        {
            if (copy) File.Copy(exe, staged, overwrite: true);
            DeepCleanStateFile.Write(statePath, state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RemoveStaged(statePath, staged, copy);
            throw;
        }

        // 3. Service → Safe Mode → journal → restart; any failure undoes the service and Safe Mode.
        var batchStarted = false;
        var safeBootTouched = false;
        try
        {
            service.Register(staged, statePath);
            safeBootTouched = true;   // set before the call: a failing bcdedit may still have switched it on
            safeBoot.EnableMinimal();
            Journal(state.BatchId, JournalKind.BatchStarted, $"{DeepCleanVendor.For(request.Vendor).Name} driver {request.ReleaseVersion} (deep clean)");
            batchStarted = true;
            Journal(state.BatchId, JournalKind.Note, "Deep clean: staged; restarting into Safe Mode" +
                                                     (suspended ? $" (BitLocker suspended for {BitLockerRestarts} restarts)" : ""));
            platform.Restart();
            return state;
        }
        catch (Exception ex)
        {
            // Safe Mode off FIRST. If it can't be switched off, the next boot is Safe Mode: the service (whose first action
            // is switching it off) and its state stay, so that boot gets out of Safe Mode and ApexRig's banner can still
            // abandon it. Only a Safe Mode this run never touched lets the service go regardless.
            var problems = new List<string>();
            var safeBootLeft = !Undo("switching Safe Mode off", safeBoot.Clear, problems) && safeBootTouched;
            // The state goes only with the service: an auto-start service left without its state would be an orphan the
            // Driver tab can't show (no banner, no Abandon).
            var serviceLeft = false;
            if (!safeBootLeft)
            {
                if (Undo("removing the deep-clean service", service.Unregister, problems)) RemoveStaged(statePath, staged, copy);
                else serviceLeft = true;
            }
            if (batchStarted)
                Undo("journaling", () => Journal(state.BatchId, JournalKind.BatchCompleted, $"failed: deep clean couldn't start: {ex.Message}"),
                    problems);
            throw new InvalidOperationException(
                $"The deep clean couldn't start: {ex.Message} Your current driver hasn't been changed." +
                (problems.Count == 0 ? "" : $" Undoing it also failed ({string.Join("; ", problems)}).") +
                (safeBootLeft
                    ? " Safe Mode couldn't be switched off, so the deep-clean service was left in place: at the next restart it " +
                      "switches Safe Mode off and carries on with the deep clean. To stop it instead, choose Abandon on ApexRig's " +
                      "Driver tab before restarting. " + LeaveSafeMode
                    : "") +
                (serviceLeft
                    ? " The deep-clean service couldn't be removed, so it was left in place with its state: at the next restart " +
                      "it carries on with the deep clean (in normal Windows). To stop it instead, choose Abandon on ApexRig's " +
                      "Driver tab before restarting."
                    : "") +
                (suspended ? $" BitLocker stays suspended until {BitLockerRestarts} restarts have passed." : ""), ex);
        }
    }

    private void Journal(Guid batch, JournalKind kind, string detail) =>
        journal.Append(new JournalEntry(batch, _time.GetUtcNow(), kind, null, JournalEntry.MachineTarget, null, null, detail));

    private static bool Undo(string what, Action action, List<string> problems)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            problems.Add($"{what}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Nothing left for a later start to resume (the state file) or run (the portable copy).</summary>
    private static void RemoveStaged(string statePath, string staged, bool copied)
    {
        foreach (var f in copied ? new[] { statePath, statePath + ".tmp", staged } : [statePath, statePath + ".tmp"])
        {
            try { File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
