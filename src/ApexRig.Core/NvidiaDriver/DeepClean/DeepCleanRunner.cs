using ApexRig.Core.Journal;

namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <summary>
/// The deep clean's stage machine, run by the boot service (spec §5.2). Each step writes the state file and a journal
/// Note before it starts, and every step is safe to run again, so a power cut at any point resumes from the step it
/// cut. Safe Mode is switched off before anything else, and never switched on again: a deep clean interrupted in Safe
/// Mode finishes its removal steps in normal Windows.
/// </summary>
/// <param name="installedExe">The running exe for installed (non-portable) builds, which the service runs in place: the
/// state's <see cref="DeepCleanState.StagedExe"/> may name it instead of a copy in the work folder (and it is never deleted).</param>
public sealed class DeepCleanRunner(
    ISafeBoot safeBoot, IDeepCleanService service, IDeepCleanPlatform platform, IDriverInstaller installer, INvidiaSignature signature,
    IShaderCaches caches, IJournal journal, TimeProvider time, string? installedExe = null)
{
    public const string BasicDisplay =
        "Windows is running its basic display driver (low resolution, no games) until an NVIDIA driver is installed: open " +
        "ApexRig's Driver tab to retry the install or install the full package.";

    public const string LeaveSafeMode =
        "Safe Mode couldn't be switched off: run bcdedit /deletevalue {current} safeboot in an administrator Command Prompt, " +
        "or open msconfig → Boot and untick Safe boot.";

    private const string Recovery =
        "Roll Back Driver is no longer available: recovery is the restore point made before the deep clean, or ApexRig's Driver tab.";

    /// <summary>What went wrong where nothing can be shown (the service appends it to <c>deep-clean.log</c> beside the
    /// state file).</summary>
    public event Action<string>? Diagnostic;

    private sealed record Step(DeepCleanStage From, DeepCleanStage To, string Note, Func<List<string>, Task> Run);

    public async Task RunAsync(string statePath, CancellationToken ct)
    {
        var state = DeepCleanStateFile.Read(statePath, out var error, installedExe);
        if (state is null)
        {
            // Not trustworthy (or gone): touch nothing it names; make sure the PC boots normally and the service goes.
            Report($"Deep clean stopped: {error}");
            Try("switching Safe Mode off", safeBoot.Clear);
            Try("removing the deep-clean service", service.Unregister);
            return;
        }

        // 1. First action, whatever the stage: the next restart is a normal one.
        var safeBootLeft = !Try("switching Safe Mode off", safeBoot.Clear);
        // Unreadable counts as Safe Mode: removal still happens, but nothing is installed until a boot known to be normal.
        var safeMode = true;
        Try("checking for Safe Mode", () => { safeMode = safeBoot.IsSafeMode; });
        if (safeBootLeft && safeMode)
        {
            // Restarting now would come back to Safe Mode: do nothing, keep the service for the next attempt.
            var unchanged = state;
            Try("recording that Safe Mode is still on", () => Save(ref unchanged, statePath, unchanged.Stage, message: LeaveSafeMode));
            return;
        }

        if (state.Stage is DeepCleanStage.Done or DeepCleanStage.Failed)
        {
            FinishCleanup(state);   // an earlier run was cut off after writing its result
            return;
        }
        if (safeMode && state.Stage >= DeepCleanStage.Installing) return;   // a Safe Mode boot the user chose: install in normal Windows

        var notRemoved = state.NotRemoved.ToList();
        var vendor = DeepCleanVendor.For(state.Vendor);
        try
        {
            notRemoved = state.NotRemoved.ToList();
            // A fresh inventory before each step: an earlier step (or a restart) may have removed or renumbered things,
            // e.g. NVIDIA's uninstallers free oemNN.inf names that Windows reuses for other packages.
            DeepCleanPlan Plan() => DeepCleanPlanner.Plan(platform.Inventory(vendor),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), vendor);

            if (state.Stage == DeepCleanStage.Staged)
                Save(ref state, statePath, DeepCleanStage.SafeModeStarted, notRemoved,
                    note: safeMode ? "Deep clean: Safe Mode switched off for the next restart" : "Deep clean: started in normal Windows");

            Step[] steps =
            [
                new(DeepCleanStage.SafeModeStarted, DeepCleanStage.PackagesRemoved, "Deep clean: removing NVIDIA's installed packages",
                    async nr =>
                    {
                        foreach (var p in Plan().Packages)
                            if (!await installer.UninstallAsync(p, CancellationToken.None)) nr.Add($"NVIDIA package {p}");
                    }),
                new(DeepCleanStage.PackagesRemoved, DeepCleanStage.DevicesRemoved, "Deep clean: removing NVIDIA devices",
                    nr =>
                    {
                        foreach (var d in Plan().Devices)
                            if (!platform.RemoveDevice(d)) nr.Add($"Device {d}");
                        return Task.CompletedTask;
                    }),
                new(DeepCleanStage.DevicesRemoved, DeepCleanStage.DriverStoreCleaned, "Deep clean: deleting NVIDIA driver packages",
                    nr =>
                    {
                        foreach (var d in Plan().Drivers)
                            if (!platform.DeleteDriver(d, vendor)) nr.Add($"Driver package {d}");
                        return Task.CompletedTask;
                    }),
                new(DeepCleanStage.DriverStoreCleaned, DeepCleanStage.LeftoversRemoved,
                    "Deep clean: removing NVIDIA services, folders and registry keys",
                    nr =>
                    {
                        nr.AddRange(platform.RemoveLeftovers(Plan(), vendor));
                        return Task.CompletedTask;
                    }),
            ];

            var resumeAt = state.Stage;
            foreach (var step in steps.Where(s => s.From >= resumeAt))
            {
                ct.ThrowIfCancellationRequested();
                Save(ref state, statePath, step.From, notRemoved, note: step.Note);
                try { await step.Run(notRemoved); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    notRemoved.Add($"{step.Note["Deep clean: ".Length..]}: {ex.Message}");   // best effort: the rest still runs
                }
                state = state with { Stage = step.To };
            }

            ct.ThrowIfCancellationRequested();
            if (state.Stage < DeepCleanStage.Installing)
                Save(ref state, statePath, DeepCleanStage.Installing, notRemoved,
                    note: safeMode ? "Deep clean: restarting into normal Windows to install the driver" : "Deep clean: installing the driver");
            if (safeMode)
            {
                platform.Restart();   // the still-registered service installs after this restart
                return;
            }

            await InstallAsync(state, statePath, notRemoved, safeBootLeft);
        }
        catch (OperationCanceledException)
        {
            Report("Deep clean interrupted; it resumes at the next start.");   // the state names the step to run again
        }
        catch (Exception ex) when (safeMode)
        {
            // Never leave the PC sitting in Safe Mode: Safe Mode is already off, so restart into normal Windows, where the
            // still-registered service resumes from the last recorded step.
            Report($"Deep clean failed in Safe Mode: {ex.Message}");
            Try("restarting into normal Windows", platform.Restart);
        }
        catch (Exception ex)
        {
            // Normal Windows: record the failure and remove the service, so NVIDIA's installer isn't re-run at every boot.
            Report($"Deep clean failed: {ex}");
            var failed = state;
            Try("recording the failure", () => Save(ref failed, statePath, DeepCleanStage.Failed, notRemoved,
                $"The deep clean stopped: {ex.Message} {BasicDisplay}"));
            FinishCleanup(failed);
        }
    }

    private async Task InstallAsync(DeepCleanState state, string statePath, List<string> notRemoved, bool safeBootLeft)
    {
        var extracted = state.ExtractedPath;
        var version = state.ReleaseVersion;
        var tail = (notRemoved.Count == 0 ? "" : $" These couldn't be removed: {string.Join(", ", notRemoved)}.") +
                   (safeBootLeft ? " " + LeaveSafeMode : "");

        // NVIDIA's settings were deleted with everything else: History must not write old values over the new driver.
        Try("clearing History's NVIDIA changes", () => { NvidiaHistory.ClearProfileChanges(journal, time); });

        // Re-verify what is about to run: it sat on disk across two restarts.
        if (DriverBuildPipeline.UnsignedInstallerFile(signature, extracted) is { } unsigned)
        {
            Finish(ref state, statePath, notRemoved, false,
                $"NVIDIA driver {version} not installed (deep clean; {unsigned} not signed by NVIDIA). {BasicDisplay}",
                $"{unsigned} in the working folder isn't validly signed by NVIDIA, so it wasn't run. {BasicDisplay}{tail}");
            return;
        }

        // Not cancellable: NVIDIA's installer must never be stopped half-way.
        var code = await installer.InstallAsync(extracted, true, CancellationToken.None);
        if (code is not (0 or 1))
        {
            Report($"NVIDIA's installer stopped with code {code} on the clean install; trying again without -clean.");
            code = await installer.InstallAsync(extracted, false, CancellationToken.None);   // nothing is left to reset anyway
        }
        if (code is not (0 or 1))
        {
            Finish(ref state, statePath, notRemoved, false,
                $"NVIDIA driver {version} not installed (deep clean; NVIDIA installer exit code {code}). {BasicDisplay}",
                $"NVIDIA's installer stopped with code {code}. Its logs are in {installer.LogFolder}. {BasicDisplay}{tail}");
            return;
        }

        var cacheMsg = "";
        try
        {
            var r = caches.Clear(allUsers: true);
            if (r.Skipped.Count > 0) cacheMsg = $" {r.Skipped.Count} shader cache item{(r.Skipped.Count == 1 ? "" : "s")} couldn't be removed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            cacheMsg = " NVIDIA's shader caches couldn't be cleared (games rebuild them anyway).";
        }

        Finish(ref state, statePath, notRemoved, true,
            $"NVIDIA driver {version} installed (deep clean; removed: every NVIDIA package, device, driver package and leftover" +
            (notRemoved.Count == 0 ? "" : $"; not removed: {string.Join(", ", notRemoved)}") + $"; NVIDIA settings reset to defaults). {Recovery}",
            $"NVIDIA driver {version} is installed after a deep clean. NVIDIA settings are back at their defaults.{tail}{cacheMsg}" +
            (code == 1 ? " Restart Windows to finish." : ""));
    }

    /// <summary>The state file first (it is the source of truth), then the journal (best effort), then clean-up.</summary>
    private void Finish(ref DeepCleanState state, string statePath, List<string> notRemoved, bool success, string note, string message)
    {
        Save(ref state, statePath, success ? DeepCleanStage.Done : DeepCleanStage.Failed, notRemoved, message);
        var batch = state.BatchId;
        Note(batch, note);
        Try("journaling the deep clean's end", () => journal.Append(new JournalEntry(batch, time.GetUtcNow(), JournalKind.BatchCompleted,
            null, JournalEntry.MachineTarget, null, null, success ? null : "failed: deep clean install")));
        FinishCleanup(state);
    }

    /// <summary>Last actions: the service goes, then ApexRig's staged copy (it is the running exe, so at the next restart).</summary>
    private void FinishCleanup(DeepCleanState state)
    {
        Try("removing the deep-clean service", service.Unregister);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(state.WorkFolder)) + Path.DirectorySeparatorChar;
        var exe = Path.GetFullPath(state.StagedExe);
        if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase))   // never the installed exe in Program Files
            Try("scheduling the staged exe's removal", () => platform.DeleteOnReboot(exe));
    }

    private void Save(ref DeepCleanState state, string statePath, DeepCleanStage stage, IReadOnlyList<string>? notRemoved = null,
        string? message = null, string? note = null)
    {
        state = state with
        {
            Stage = stage, NotRemoved = (notRemoved ?? state.NotRemoved).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Message = message ?? state.Message, UpdatedAt = time.GetUtcNow(),
        };
        DeepCleanStateFile.Write(statePath, state);
        if (note is not null) Note(state.BatchId, note);
    }

    /// <summary>Best effort: a journal that can't be written (e.g. held open by the app) never stops the deep clean.</summary>
    private void Note(Guid batch, string detail) =>
        Try("journaling a step", () => journal.Append(new JournalEntry(batch, time.GetUtcNow(), JournalKind.Note, null,
            JournalEntry.MachineTarget, null, null, detail)));

    /// <returns>false when it threw (logged, never rethrown).</returns>
    private bool Try(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            Report($"Deep clean: {what} failed: {ex.Message}");
            return false;
        }
    }

    private void Report(string message) => Diagnostic?.Invoke(message);
}
