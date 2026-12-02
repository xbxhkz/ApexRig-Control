using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Platform;

namespace ApexRig.Core.NvidiaDriver;

/// <summary>Pipeline steps in the order they run. Uninstall only happens in the fallback.</summary>
public enum DriverStep { CheckSpace, Download, Verify, Extract, Strip, Validate, RestorePoint, Reverify, Install, Uninstall, Done, Failed, Cancelled }

/// <param name="Keep">Components to keep, already closed over their requirements (<see cref="PackageComponents.Close"/>).</param>
/// <param name="WorkFolder">Admin-only folder for the package and its extraction, e.g. <c>D:\ApexRig-NvidiaDriver\621.47</c>.</param>
public sealed record DriverPlan(DriverRelease Release, IReadOnlySet<string> Keep, string WorkFolder, RestorePointChoice RestorePoint);

/// <param name="OfferFallback">The slim install was refused: "install everything, then remove the extras" is worth offering.</param>
/// <param name="RestorePointBlocked">Set when no restore point could be made: ask the user (same choices as Critical
/// tweaks) and run again with their choice.</param>
/// <param name="Removed">Components left out of the install (slim) or uninstalled afterwards (fallback).</param>
public sealed record DriverResult(bool Success, bool RebootNeeded, bool OfferFallback, string Message, IReadOnlyList<string> Removed,
    RestorePointResult? RestorePointBlocked = null);

public interface IDriverBuildPipeline
{
    event Action<DriverStep, string>? Progress;
    Task<DriverResult> RunAsync(DriverPlan plan, CancellationToken ct);
    Task<DriverResult> RunFallbackAsync(DriverPlan plan, CancellationToken ct);
}

/// <summary>
/// Download → verify → extract → strip → validate → restore point → re-verify → install, with a fallback that installs
/// the whole package and then uninstalls what the user didn't want. Every failure stops before NVIDIA's installer runs
/// and leaves the current driver alone; only a completed install is journaled.
/// </summary>
public sealed class DriverBuildPipeline(
    IDriverDownloader downloader, INvidiaSignature signature, IPackageExtractor extractor, IDriverInstaller installer,
    IDiskSpace disk, IRestorePoints restorePoints, IJournal journal, Action<string> secureFolder, TimeProvider? time = null)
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

    private async Task<DriverResult> RunCoreAsync(DriverPlan plan, bool slim, CancellationToken ct)
    {
        var package = PackagePath(plan);
        var extracted = ExtractedPath(plan);
        var step = DriverStep.CheckSpace;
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
            IReadOnlyList<string> removed = components.Select(c => c.Name).Where(n => !keep.Contains(n)).Order(StringComparer.Ordinal).ToList();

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

            // 8. Re-verify what is about to run, as late as possible (the folder could have changed since extraction).
            step = DriverStep.Reverify;
            Report(step, "Checking NVIDIA's signature on the installer");
            foreach (var exe in new[] { Path.Combine(extracted, "setup.exe"), Path.Combine(extracted, "NVI2", "NVI2.dll") })
                if (!signature.IsSignedByNvidia(exe))
                {
                    Log(JournalKind.BatchCompleted, detail: $"stopped: {Path.GetFileName(exe)} not signed by NVIDIA");
                    return Fail(step, $"{Path.GetFileName(exe)} in the working folder isn't validly signed by NVIDIA, so it wasn't run. " + Untouched);
                }

            // 9. Install. Not cancellable: NVIDIA's installer must never be stopped half-way.
            step = DriverStep.Install;
            Report(step, slim ? "Installing (the screen may flicker)" : "Installing the full package (the screen may flicker)");
            var code = await installer.InstallAsync(extracted, CancellationToken.None);
            if (code is not (0 or 1))
            {
                Log(JournalKind.BatchCompleted, detail: $"failed: NVIDIA installer exit code {code}");
                return Fail(step, $"NVIDIA's installer stopped with code {code}. Its logs are in {installer.LogFolder}. " +
                                  (slim ? "Installing the full package and removing the extras afterwards usually works." : ""),
                    offerFallback: slim);
            }

            // 10. Fallback: remove the extras, dependents before what they depend on.
            var notRemoved = new List<string>();
            if (!slim)
            {
                step = DriverStep.Uninstall;
                var installed = installer.InstalledPackages().ToHashSet(StringComparer.Ordinal);
                var done = new List<string>();
                foreach (var name in UninstallOrder(components, removed.Where(installed.Contains).ToHashSet(StringComparer.Ordinal)))
                {
                    if (name == PackageComponents.DisplayDriver) continue;
                    Report(step, $"Removing {name}");
                    if (await installer.UninstallAsync(name, CancellationToken.None)) done.Add(name);
                    else notRemoved.Add(name);
                }
                removed = done;
            }

            var how = slim ? "slim" : "full fallback";
            Log(JournalKind.Note, detail: $"NVIDIA driver {plan.Release.Version} installed ({how}; removed: " +
                                          (removed.Count == 0 ? "nothing" : string.Join(", ", removed)) + "). " + Recovery);
            Log(JournalKind.BatchCompleted);

            var msg = $"NVIDIA driver {plan.Release.Version} is installed.";
            if (notRemoved.Count > 0) msg += $" These couldn't be removed: {string.Join(", ", notRemoved)} (Settings → Apps can remove them).";
            if (code == 1) msg += " Restart Windows to finish.";
            Report(DriverStep.Done, msg);
            return new DriverResult(true, code == 1, false, msg, removed);
        }
        catch (OperationCanceledException)
        {
            if (step == DriverStep.Download) TryDelete(package);
            TryDeleteFolder(extracted);
            const string msg = "Cancelled. " + Untouched;
            Report(DriverStep.Cancelled, msg);
            return new DriverResult(false, false, false, msg, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            if (step == DriverStep.Download) TryDelete(package);
            if (step == DriverStep.Extract) TryDeleteFolder(extracted);
            return Fail(step, $"{ex.Message} {Untouched}");
        }
    }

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
