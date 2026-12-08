using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>
/// Pipeline steps. RemoveOld and ClearCaches only happen in a clean install, Uninstall only in the fallback (which runs
/// it after Install and before ClearCaches). A deep clean stops after RestorePoint with DeepClean (staging and restart).
/// </summary>
public enum DriverStep
{
    CheckSpace, Download, Verify, Extract, Strip, Validate, RestorePoint, RemoveOld, Reverify, Install, ClearCaches, Uninstall,
    Done, Failed, Cancelled, DeepClean,
}

/// <summary>
/// <see cref="Clean"/>: remove old NVIDIA extras, NVIDIA's clean install (<c>-clean</c>: settings back to defaults), then
/// clear the shader caches and stop History offering to revert ApexRig's NVIDIA profile changes.
/// <see cref="KeepSettings"/>: upgrade over the current driver (Phase 6 behaviour).
/// </summary>
public enum DriverInstallType { Clean, KeepSettings }

/// <param name="Keep">Components to keep, already closed over their requirements (<see cref="PackageComponents.Close"/>).</param>
/// <param name="WorkFolder">Admin-only folder for the package and its extraction, e.g. <c>D:\ApexRig-NvidiaDriver\621.47</c>.</param>
/// <param name="DeepClean">Safe Mode removal of every NVIDIA driver first (only with <see cref="DriverInstallType.Clean"/>).</param>
/// <param name="SuspendBitLocker">The user agreed to suspending BitLocker for the deep clean's restarts (asked before the
/// run starts; without it a BitLocker-protected PC's deep clean is cancelled).</param>
public sealed record DriverPlan(DriverRelease Release, IReadOnlySet<string> Keep, string WorkFolder, RestorePointChoice RestorePoint,
    DriverInstallType InstallType = DriverInstallType.Clean, bool DeepClean = false, bool SuspendBitLocker = false);

/// <param name="OfferFallback">The slim install was refused: "install everything, then remove the extras" is worth offering.</param>
/// <param name="RestorePointBlocked">Set when no restore point could be made: ask the user (same choices as Critical
/// tweaks) and run again with their choice.</param>
/// <param name="Removed">Components left out of the install (slim), uninstalled afterwards (fallback) or old extras
/// uninstalled before a clean install.</param>
public sealed record DriverResult(bool Success, bool RebootNeeded, bool OfferFallback, string Message, IReadOnlyList<string> Removed,
    RestorePointResult? RestorePointBlocked = null)
{
    /// <summary>Packages that should have been uninstalled but couldn't be (the install still went ahead).</summary>
    public IReadOnlyList<string> NotRemoved { get; init; } = [];
}

public interface IDriverBuildPipeline
{
    event Action<DriverStep, string>? Progress;
    Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct);
    Task<DriverResult> RunFallbackAsync(DriverPlan plan, CancellationToken ct);
}

/// <summary>
/// Download → verify → extract → strip → validate → restore point → [clean: remove old extras] → re-verify → install
/// → [clean: clear shader caches and History's NVIDIA changes], with a fallback that installs the whole package and then
/// uninstalls what the user didn't want. Every failure stops before NVIDIA's installer runs and leaves the current driver
/// alone; only a completed install is journaled. A deep clean (<see cref="DriverPlan.DeepClean"/>) runs its preflight
/// first, stops after the restore point and hands over to the boot service (<see cref="IDeepCleanPreflight.Launch"/>).
/// </summary>
/// <param name="drs">Reads ApexRig's NVIDIA profile values back after a clean install, to check the settings really were reset.</param>
/// <param name="deepClean">Null: deep cleans are refused.</param>
public sealed class DriverBuildPipeline(
    IDriverDownloader downloader, INvidiaSignature signature, IPackageExtractor extractor, IDriverInstaller installer,
    IDiskSpace disk, IRestorePoints restorePoints, IJournal journal, IShaderCaches caches, INvidiaDefaults defaults,
    INvidiaDrs drs, Action<string> secureFolder, TimeProvider? time = null, DeepCleanLaunch? deepClean = null)
    : IDriverBuildPipeline
{
    public const long MinFreeBytes = 6L * 1024 * 1024 * 1024;
    public const string Recovery =
        "If something goes wrong: Device Manager → Display adapters → your NVIDIA GPU → Properties → Driver → Roll Back Driver, " +
        "or use the restore point made before the install.";
    private const string Untouched = "Your current driver hasn't been changed.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Raised for every step and progress line (download percentage, component being removed, …).</summary>
    public event Action<DriverStep, string>? Progress;

    public Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct) => RunCoreAsync(plan, slim: true, ct);

    /// <summary>Installs the unmodified package, then removes the components the plan doesn't keep, dependents first.</summary>
    public Task<DriverResult> RunFallbackAsync(DriverPlan plan, CancellationToken ct) => RunCoreAsync(plan, slim: false, ct);

    public static string PackagePath(DriverPlan plan) => Path.Combine(plan.WorkFolder, plan.Release.Version + ".exe");
    public static string ExtractedPath(DriverPlan plan) => Path.Combine(plan.WorkFolder, "extracted");

    /// <summary>How a clean install's settings reset turned out (spec 5.1: the wording stays true either way).</summary>
    private enum SettingsReset
    {
        /// <summary>NVIDIA's <c>-clean</c>, checked: none of ApexRig's NVIDIA values is still set.</summary>
        Verified,
        /// <summary>Reset through NvAPI (the installer refused <c>-clean</c>, or it left ApexRig's values in place).</summary>
        ByApi,
        /// <summary><c>-clean</c> was used, but ApexRig had no NVIDIA values on the driver to check it with.</summary>
        Unverified,
        /// <summary>The installer refused <c>-clean</c> and the NvAPI reset failed.</summary>
        Failed,
        /// <summary><c>-clean</c> left ApexRig's values in place and the NvAPI reset failed.</summary>
        NotConfirmed,
    }

    private async Task<DriverResult> RunCoreAsync(DriverPlan plan, bool slim, CancellationToken ct)
    {
        var package = PackagePath(plan);
        var extracted = ExtractedPath(plan);
        var step = DriverStep.CheckSpace;
        var installed = false;   // NVIDIA's installer finished: from here on a problem never means "nothing changed"
        var code = 0;
        IReadOnlyList<string> removed = [];
        var notRemoved = new List<string>();
        if (plan.DeepClean)
        {
            // Preflight, before anything is downloaded or changed.
            if (deepClean is null || plan.InstallType != DriverInstallType.Clean || !slim)
                return Fail(step, "A deep clean only runs as a clean install of the slimmed package. " + Untouched);
            Report(step, "Checking the PC is ready for a deep clean");
            PreflightRefusal refusal;
            try { refusal = deepClean.Preflight.Check(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Fail(step, $"The deep clean's checks couldn't run: {ex.Message} {Untouched}");
            }
            if (refusal != PreflightRefusal.None) return Fail(step, DeepCleanPreflight.Describe(refusal) + " " + Untouched);
        }
        try
        {
            // 1. Space (the package already downloaded by an earlier attempt counts towards what's needed).
            Report(step, "Checking free space");
            var have = File.Exists(package) ? new FileInfo(package).Length : 0;
            var free = disk.FreeBytes(plan.WorkFolder);
            if (free + have < MinFreeBytes)
                return Fail(step, $"The working folder's drive has {Gb(free)} free; at least 6 GB is needed for the download and " +
                                  "its extraction. Pick a folder on another drive or free some space.");
            Directory.CreateDirectory(plan.WorkFolder);
            secureFolder(plan.WorkFolder);

            // 2. Download (reused when an earlier attempt already has it; it is verified again below either way).
            step = DriverStep.Download;
            if (File.Exists(package)) Report(step, "Using the package downloaded earlier");
            else
            {
                Report(step, $"Downloading {plan.Release.Name} {plan.Release.Version}");
                var last = -1;
                await downloader.DownloadAsync(plan.Release.Download, package, new Sync(p =>
                {
                    var pct = (int)(p * 100);
                    if (pct != last) { last = pct; Report(DriverStep.Download, $"{pct}%"); }
                }), ct);
            }

            // 3. The package must be NVIDIA's.
            step = DriverStep.Verify;
            Report(step, "Checking NVIDIA's signature");
            if (!signature.IsSignedByNvidia(package))
            {
                TryDelete(package);
                return Fail(step, "The downloaded package isn't validly signed by NVIDIA Corporation, so it was deleted and nothing was run. " + Untouched);
            }

            // 4. Extract fresh (an earlier attempt's folder may be stripped).
            step = DriverStep.Extract;
            Report(step, "Extracting the package");
            TryDeleteFolder(extracted);
            await extractor.ExtractAsync(package, extracted, ct);
            ct.ThrowIfCancellationRequested();

            var components = PackageComponents.Read(extracted, out var readErrors);
            if (readErrors.Count > 0) return Fail(step, "The package's component list couldn't be read: " + string.Join("; ", readErrors));
            var keep = PackageComponents.Close(components, plan.Keep);
            removed = components.Select(c => c.Name).Where(n => !keep.Contains(n)).Order(StringComparer.Ordinal).ToList();

            if (slim)
            {
                // 5–6. Strip, then make sure NVIDIA's installer won't see a damaged package.
                step = DriverStep.Strip;
                var baseline = PackageStripper.MissingFiles(extracted);
                Report(step, removed.Count == 0 ? "Keeping every component" : "Leaving out: " + string.Join(", ", removed));
                var strip = PackageStripper.Strip(extracted, keep);
                if (strip.Problems.Count > 0) return Fail(step, "Components couldn't be removed from the package: " + string.Join("; ", strip.Problems));
                removed = strip.Removed;
                ct.ThrowIfCancellationRequested();

                step = DriverStep.Validate;
                Report(step, "Checking the slimmed package");
                var problems = PackageStripper.Validate(extracted, baseline);
                if (problems.Count > 0)
                    return Fail(step, "The slimmed package wouldn't install cleanly (" + string.Join("; ", problems.Take(5)) +
                                      "). " + Untouched + " Installing the full package and removing the extras afterwards still works.",
                        offerFallback: true);
            }
            ct.ThrowIfCancellationRequested();

            // 7. Restore point (Critical), journaled as its own batch.
            step = DriverStep.RestorePoint;
            Report(step, "Creating a restore point");
            var batch = Guid.NewGuid();
            void Log(JournalKind k, ActionSnapshot? snap = null, string? detail = null) =>
                journal.Append(new JournalEntry(batch, _time.GetUtcNow(), k, null, JournalEntry.MachineTarget, null, snap, detail));
            Log(JournalKind.BatchStarted, detail: $"NVIDIA driver {plan.Release.Version}");
            var rp = RestorePointGate.Create(restorePoints, plan.RestorePoint, $"ApexRig-Control: before NVIDIA driver {plan.Release.Version}",
                batch, (k, s, d) => Log(k, s, d));
            Log(JournalKind.RestorePoint, detail: RestorePointGate.Describe(rp));
            if (rp.Outcome != RestorePointOutcome.Created && plan.RestorePoint != RestorePointChoice.OwnBackup)
            {
                Log(JournalKind.BatchCompleted, detail: "blocked: no restore point");
                Report(DriverStep.Failed, "No restore point");
                return new DriverResult(false, false, false,
                    $"A restore point couldn't be created ({RestorePointGate.Describe(rp)}). Replacing the graphics driver needs one first. " + Untouched,
                    [], RestorePointBlocked: rp);
            }
            if (plan.RestorePoint == RestorePointChoice.OwnBackup)
                Log(JournalKind.OwnBackupAcknowledged, detail: "I have my own backup — proceed anyway");

            // 7b. Deep clean: nothing is removed or installed in this session. The boot service does it across two restarts.
            if (plan.DeepClean) return HandOver(plan, extracted, Log);

            // 8. Clean install: uninstall old NVIDIA extras the plan doesn't keep (NVIDIA's own clean install leaves e.g. an
            // NVIDIA App from an earlier full install behind). Not cancellable; a failure is reported, not fatal.
            var clean = plan.InstallType == DriverInstallType.Clean;
            var oldRemoved = new List<string>();
            if (clean)
            {
                step = DriverStep.RemoveOld;
                var old = PackagesToRemove(installer.InstalledPackages(), keep, components);
                Report(step, old.Count == 0 ? "No old NVIDIA extras to remove" : "Removing old NVIDIA extras");
                foreach (var name in old)
                {
                    Report(step, $"Removing {name}");
                    if (await installer.UninstallAsync(name, CancellationToken.None)) oldRemoved.Add(name);
                    else notRemoved.Add(name);
                }
            }
            var removedFirst = oldRemoved.Count == 0 ? "" : $" Old NVIDIA extras removed first: {string.Join(", ", oldRemoved)}.";

            // 9. Re-verify what is about to run, as late as possible (the folder could have changed since extraction).
            step = DriverStep.Reverify;
            Report(step, "Checking NVIDIA's signature on the installer");
            if (UnsignedInstallerFile(signature, extracted) is { } unsigned)
            {
                Log(JournalKind.BatchCompleted, detail: $"stopped: {unsigned} not signed by NVIDIA");
                return Fail(step, $"{unsigned} in the working folder isn't validly signed by NVIDIA, so it wasn't run. " +
                                  Untouched + removedFirst);
            }

            // 10. Install. Not cancellable: NVIDIA's installer must never be stopped half-way.
            step = DriverStep.Install;
            Report(step, slim ? "Installing (the screen may flicker)" : "Installing the full package (the screen may flicker)");
            // ApexRig's NVIDIA values on the driver now: read back afterwards, they show whether -clean really reset them.
            var toVerify = clean ? ProfileValuesToVerify() : [];
            code = await installer.InstallAsync(extracted, clean, CancellationToken.None);
            var reset = SettingsReset.Unverified;
            if (clean && code is not (0 or 1))
            {
                // How setup.exe treats an unsupported -clean is unproven: install once more without it, then reset NVIDIA's
                // settings through the driver API instead (spec 5.1 step 5).
                Report(step, $"NVIDIA's installer stopped with code {code} on the clean install; trying again without -clean");
                code = await installer.InstallAsync(extracted, false, CancellationToken.None);
                if (code is 0 or 1)
                {
                    Report(step, "Resetting NVIDIA settings to defaults through NVIDIA's driver API");
                    reset = TryRestoreDefaults() ? SettingsReset.ByApi : SettingsReset.Failed;
                }
            }
            else if (clean && code is 0 or 1 && toVerify.Count > 0)
            {
                // -clean was accepted, but a silently ignored -clean must not produce a "settings reset" result.
                if (!StillSet(toVerify)) reset = SettingsReset.Verified;
                else
                {
                    Report(step, "NVIDIA's clean install left settings in place; resetting them through NVIDIA's driver API");
                    reset = TryRestoreDefaults() ? SettingsReset.ByApi : SettingsReset.NotConfirmed;
                }
            }
            if (code is not (0 or 1))
            {
                Log(JournalKind.BatchCompleted, detail: $"failed: NVIDIA installer exit code {code}" +
                                                        (oldRemoved.Count == 0 ? "" : $" (removed first: {string.Join(", ", oldRemoved)})"));
                return Fail(step, $"NVIDIA's installer stopped with code {code}. Its logs are in {installer.LogFolder}. " +
                                  (slim ? "Installing the full package and removing the extras afterwards usually works." : "") + removedFirst,
                    offerFallback: slim);
            }

            installed = true;

            // From here on every step is a follow-up: the driver is installed whatever happens, the Note is written and
            // the message says which follow-up didn't work.
            var followUp = "";

            // 11. Fallback: remove the extras, dependents before what they depend on.
            if (!slim)
            {
                step = DriverStep.Uninstall;
                var done = new List<string>();
                try
                {
                    var present = installer.InstalledPackages().ToHashSet(StringComparer.Ordinal);
                    foreach (var name in UninstallOrder(components, removed.Where(present.Contains).ToHashSet(StringComparer.Ordinal)))
                    {
                        if (name == PackageComponents.DisplayDriver) continue;
                        Report(step, $"Removing {name}");
                        if (await installer.UninstallAsync(name, CancellationToken.None)) done.Add(name);
                        else notRemoved.Add(name);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                               or System.Security.SecurityException)
                {
                    followUp += $" The unchecked components couldn't be removed afterwards ({ex.Message}); Settings → Apps can remove them.";
                }
                removed = done;
            }
            removed = oldRemoved.Concat(removed).Distinct(StringComparer.Ordinal).ToList();

            // 12. Clean install: shader caches (signed-in user + machine-wide), then History stops offering to revert
            // NVIDIA profile changes, but only if the driver's settings really were reset.
            var cacheMsg = "";
            var historyMsg = "";
            if (clean)
            {
                step = DriverStep.ClearCaches;
                Report(step, "Clearing NVIDIA's shader caches");
                cacheMsg = ClearCaches();
                if (reset is SettingsReset.Verified or SettingsReset.ByApi)
                {
                    try { NvidiaHistory.ClearProfileChanges(journal, _time); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        historyMsg = $" History couldn't be updated ({ex.Message}), so it may still offer to undo NVIDIA changes the " +
                                     "reset already removed: don't use those.";
                    }
                }
            }

            var how = (clean ? "clean" : "keep settings") + (slim ? "" : ", full fallback");
            var settings = !clean ? "" : reset switch
            {
                SettingsReset.Verified => "; NVIDIA settings reset to defaults",
                SettingsReset.ByApi => "; NVIDIA settings reset through NVIDIA's driver API",
                SettingsReset.Unverified => "; NVIDIA's clean-install option used, reset not verified",
                SettingsReset.NotConfirmed => "; NVIDIA settings couldn't be confirmed reset",
                _ => "; NVIDIA settings couldn't be reset",
            };
            Log(JournalKind.Note, detail: $"NVIDIA driver {plan.Release.Version} installed ({how}; removed: " +
                                          (removed.Count == 0 ? "nothing" : string.Join(", ", removed)) + settings + "). " + Recovery);
            Log(JournalKind.BatchCompleted);

            var msg = $"NVIDIA driver {plan.Release.Version} is installed.";
            if (clean)
                msg += reset switch
                {
                    SettingsReset.Verified or SettingsReset.ByApi => " NVIDIA settings are back at their defaults.",
                    SettingsReset.Unverified => " NVIDIA's clean-install option was used, which resets NVIDIA settings to their defaults." +
                                                (HasNvidiaChanges() ? " ApexRig had nothing on the driver to check that with, so History " +
                                                                      "still lists your earlier NVIDIA changes." : ""),
                    SettingsReset.NotConfirmed => " NVIDIA settings couldn't be confirmed reset to defaults, so History still lets you " +
                                                  "undo your NVIDIA changes.",
                    _ => " NVIDIA settings couldn't be reset to defaults, so History still lets you undo your NVIDIA changes.",
                };
            if (notRemoved.Count > 0) msg += $" These couldn't be removed: {string.Join(", ", notRemoved)} (Settings → Apps can remove them).";
            msg += followUp + cacheMsg + historyMsg;
            if (code == 1) msg += " Restart Windows to finish.";
            Report(DriverStep.Done, msg);
            return new DriverResult(true, code == 1, false, msg, removed) { NotRemoved = notRemoved };
        }
        catch (OperationCanceledException)
        {
            if (step == DriverStep.Download) TryDelete(package);
            TryDeleteFolder(extracted);
            const string msg = "Cancelled. " + Untouched;
            Report(DriverStep.Cancelled, msg);
            return new DriverResult(false, false, false, msg, []);
        }
        catch (Exception ex) when (installed && ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Only the journal is left after the install (its Note or BatchCompleted couldn't be written).
            var msg = $"NVIDIA driver {plan.Release.Version} is installed, but History couldn't record it ({ex.Message}). " + Recovery +
                      (code == 1 ? " Restart Windows to finish." : "");
            Report(DriverStep.Done, msg);
            return new DriverResult(true, code == 1, false, msg, removed) { NotRemoved = notRemoved };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            if (step == DriverStep.Download) TryDelete(package);
            if (step == DriverStep.Extract) TryDeleteFolder(extracted);
            return Fail(step, $"{ex.Message} {Untouched}");
        }
    }

    /// <summary>
    /// Stages the deep clean and restarts (in <see cref="IDeepCleanPreflight.Launch"/>). This run's batch (the restore point)
    /// is completed first: the restart may come before anything after Launch is written. The deep clean journals its own batch.
    /// </summary>
    private DriverResult HandOver(DriverPlan plan, string extracted, Action<JournalKind, ActionSnapshot?, string?> log)
    {
        const DriverStep step = DriverStep.DeepClean;
        Report(step, "Preparing the deep clean: the PC restarts into Safe Mode next");
        // Checked again: the download and restore point can take minutes (the charger may have come out meanwhile).
        PreflightRefusal refusal;
        try { refusal = deepClean!.Preflight.Check(); }
        catch (Exception ex)
        {
            log(JournalKind.BatchCompleted, null, $"stopped: deep clean checks failed: {ex.Message}");
            return Fail(step, $"The deep clean's checks couldn't run: {ex.Message} {Untouched}");
        }
        if (refusal != PreflightRefusal.None)
        {
            log(JournalKind.BatchCompleted, null, "stopped: " + DeepCleanPreflight.Describe(refusal));
            return Fail(step, DeepCleanPreflight.Describe(refusal) + " " + Untouched);
        }
        log(JournalKind.BatchCompleted, null, "handed over to the deep clean");
        DeepCleanState? staged;
        try { staged = deepClean.Preflight.Launch(plan, extracted, () => plan.SuspendBitLocker, deepClean.AppExe, deepClean.Portable); }
        catch (Exception ex)
        {
            return Fail(step, ex.Message.Contains(Untouched, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} {Untouched}");
        }
        if (staged is null) return Fail(step, DeepCleanPreflight.Describe(PreflightRefusal.BitLockerDeclined));
        const string msg = "The deep clean is staged and the PC is restarting into Safe Mode. ApexRig carries on by itself and " +
                           "shows the result here the next time it opens.";
        Report(DriverStep.Done, msg);
        return new DriverResult(true, true, false, msg, []);
    }

    /// <summary>
    /// Installed NVIDIA packages a clean install uninstalls first: everything not kept except the display driver, each
    /// before anything it requires. Requirements come from the new package's <paramref name="components"/>; packages it
    /// doesn't know (e.g. ones NVIDIA dropped) have none.
    /// </summary>
    public static IReadOnlyList<string> PackagesToRemove(IReadOnlyList<string> installed, IReadOnlySet<string> keep,
        IReadOnlyList<PackageComponent>? components = null) =>
        UninstallOrder(components ?? [], installed
            .Where(n => n != PackageComponents.DisplayDriver && !keep.Contains(n))
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>Re-checks what NVIDIA's installer runs (<c>setup.exe</c>, <c>NVI2\NVI2.dll</c>) just before it runs.</summary>
    /// <returns>The first file that isn't validly signed by NVIDIA, or null when both are.</returns>
    internal static string? UnsignedInstallerFile(INvidiaSignature signature, string extracted) =>
        new[] { Path.Combine(extracted, "setup.exe"), Path.Combine(extracted, "NVI2", "NVI2.dll") }
            .Where(f => !signature.IsSignedByNvidia(f)).Select(Path.GetFileName).FirstOrDefault();

    /// <summary>Packages to remove ordered so that each comes before anything it requires.</summary>
    internal static IReadOnlyList<string> UninstallOrder(IReadOnlyList<PackageComponent> all, IReadOnlySet<string> remove)
    {
        var dependents = remove.ToDictionary(n => n, n => all.Where(c => remove.Contains(c.Name) && c.Requires.Contains(n))
            .Select(c => c.Name).Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);   // also stops on a (malformed) dependency cycle
        void Place(string n)
        {
            if (!seen.Add(n)) return;
            foreach (var d in dependents[n]) Place(d);   // everything that needs n goes first
            order.Add(n);
        }
        foreach (var n in remove.Order(StringComparer.Ordinal)) Place(n);
        return order;
    }

    /// <summary>
    /// ApexRig's NVIDIA profile changes still revertible in History (profile and setting from each Before's
    /// <see cref="NvidiaSnapshot"/>), with the value each has set on the driver right now. A change whose setting isn't
    /// set (e.g. one that put the driver default back) or can't be read can't show whether a reset happened: left out.
    /// </summary>
    private List<(string Profile, uint Id, uint Value)> ProfileValuesToVerify()
    {
        var result = new List<(string, uint, uint)>();
        try
        {
            foreach (var (profile, id) in NvidiaBefores().Select(b => b.Snapshot).OfType<NvidiaSnapshot>()
                         .Select(s => (s.Profile, s.SettingId)).Distinct())
            {
                try { if (drs.Read(profile, id) is ({ } value, true)) result.Add((profile, id, value)); }
                catch (Exception) { }   // the driver refused (or NvAPI is missing): this one can't be used to check
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // unreadable History: nothing to check
        return result;
    }

    /// <returns>true when any of ApexRig's values is still set as it was, or can't be read (not confirmed reset).</returns>
    private bool StillSet(List<(string Profile, uint Id, uint Value)> values) => values.Any(v =>
    {
        try { return drs.Read(v.Profile, v.Id) is ({ } now, true) && now == v.Value; }
        catch (Exception) { return true; }
    });

    private bool HasNvidiaChanges()
    {
        try { return NvidiaBefores().Count > 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private List<JournalEntry> NvidiaBefores()
    {
        var all = journal.ReadAll().Entries;
        return all.Where(e => e.Kind == JournalKind.Before && e.TweakId is not null && e.TweakId.StartsWith("nvidia.", StringComparison.Ordinal))
            .Select(e => e.TweakId!).Distinct(StringComparer.Ordinal)
            .SelectMany(id => JournalQueries.RevertibleBefores(all, id))
            .ToList();
    }

    private bool TryRestoreDefaults()
    {
        try { return defaults.RestoreAllDefaults(); }
        catch (Exception) { return false; }   // the driver is installed: a reset failure (even a missing nvapi64.dll) never turns it into a failed install
    }

    /// <returns>Text for the result message (empty when there's nothing to say).</returns>
    private string ClearCaches()
    {
        CacheClearResult r;
        try { r = caches.Clear(allUsers: false); }
        catch (Exception)   // after the install: whatever went wrong, the driver stays installed
        {
            return " NVIDIA's shader caches couldn't be cleared (games rebuild them anyway).";
        }
        var msg = "";
        if (r.UserCachesSkipped) msg += " Your own shader caches weren't cleared because no signed-in user was found (games rebuild them anyway).";
        if (r.Skipped.Count > 0) msg += $" {r.Skipped.Count} shader cache file{(r.Skipped.Count == 1 ? "" : "s")} couldn't be removed and {(r.Skipped.Count == 1 ? "was" : "were")} left in place.";
        return msg;
    }

    private DriverResult Fail(DriverStep step, string message, bool offerFallback = false)
    {
        Report(DriverStep.Failed, $"{step}: {message}");
        return new DriverResult(false, false, offerFallback, message, []);
    }

    private void Report(DriverStep step, string text) => Progress?.Invoke(step, text);

    private static string Gb(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Reports progress on the caller's thread (Progress&lt;T&gt; would post to a UI context out of order).</summary>
    private sealed class Sync(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
