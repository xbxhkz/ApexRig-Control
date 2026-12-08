using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;

namespace ApexRig.Core.AmdDriver;

public enum AmdDriverStep { Space, Download, Verify, Extract, FindDriver, CheckCard, RestorePoint, RemoveOld, Install, Done }

/// <summary>A verified, extracted AMD package that fits <see cref="Card"/>.</summary>
/// <param name="Inf">The display INF that lists the card.</param>
/// <param name="SetupExe">AMD's Setup.exe at the package root, or "" when the package has none (driver-only packages).</param>
/// <param name="HasAdlx">The package carries amdadlx64.dll (ApexRig's AMD settings need it).</param>
public sealed record AmdPrepared(string WorkFolder, string Extracted, string Inf, string SetupExe, Version? PackageVersion,
    DriverComparison Comparison, bool HasAdlx, AmdCard Card);

/// <param name="RestorePointBlocked">No restore point could be made: ask the user and run again with their choice.</param>
public sealed record AmdDriverResult(bool Success, bool RebootNeeded, string Message, RestorePointResult? RestorePointBlocked = null);

/// <summary>
/// Prepare (space → download or copy → AMD signature → extract → find the display INF → check it lists the card), then
/// either open AMD's own installer or (build switch on) install the INF with pnputil, optionally removing the card's old
/// AMD packages first. Both journal a batch with a restore point and recovery text. Nothing from the package runs
/// before the signature and card checks pass.
/// </summary>
/// <param name="secureFolder">Makes the work folder admin-only (<c>SecureDirectory.EnsureAdminOnly</c>).</param>
/// <param name="launch">Starts AMD's Setup.exe (no switches); returns 0 when it started.</param>
/// <param name="installEnabled">Null: <see cref="AmdDriverSwitch.InstallEnabled"/>. Tests turn it on.</param>
/// <param name="deepCleanEnabled">Null: <see cref="AmdDriverSwitch.DeepCleanEnabled"/>. Tests turn it on.</param>
public sealed class AmdDriverPipeline(
    IAmdDownloader downloader, IAmdSignature signature, IPackageExtractor extractor, IPnpUtil pnputil, IAmdDriverStore store,
    IDiskSpace disk, IRestorePoints restorePoints, IJournal journal, Action<string> secureFolder, Func<string, Task<int>> launch,
    bool? installEnabled = null, TimeProvider? time = null, bool? deepCleanEnabled = null) : IAmdDriverPipeline
{
    public const long MinFreeBytes = 6L * 1024 * 1024 * 1024;
    public const string Recovery =
        "Device Manager → Display adapters → your Radeon → Properties → Driver → Roll Back Driver, or the restore point made before the change.";
    public const string OtherCard =
        "Your PC has another AMD graphics device this driver doesn't support; a deep clean would leave it without a driver.";
    private const string Untouched = "Your current driver hasn't been changed.";
    private const string LocalCopy = "local.exe";

    private readonly bool _installEnabled = installEnabled ?? AmdDriverSwitch.InstallEnabled;
    private readonly bool _deepCleanEnabled = deepCleanEnabled ?? AmdDriverSwitch.DeepCleanEnabled;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public event Action<AmdDriverStep, string>? Progress;

    public static string ExtractedPath(string workFolder) => Path.Combine(workFolder, "extracted");

    /// <summary>Gets the package ready and checks it fits <paramref name="card"/>. Changes nothing on the PC.</summary>
    /// <exception cref="ArgumentException">Not exactly one of <paramref name="release"/> and <paramref name="localFile"/>.</exception>
    /// <exception cref="InvalidOperationException">A check failed (plain message for the user).</exception>
    public async Task<AmdPrepared> PrepareAsync(AmdRelease? release, string? localFile, AmdCard card, string workFolder, CancellationToken ct)
    {
        if ((release is null) == (localFile is null)) throw new ArgumentException("Give either AMD's release or a downloaded file.");
        var extracted = ExtractedPath(workFolder);

        Report(AmdDriverStep.Space, "Checking free space");
        var free = disk.FreeBytes(workFolder);
        if (free < MinFreeBytes)
            throw new InvalidOperationException($"The working folder's drive has {Gb(free)} free; at least 6 GB is needed for the package " +
                                                "and its extraction. Pick a folder on another drive or free some space.");
        Directory.CreateDirectory(workFolder);
        secureFolder(workFolder);

        // The package is always checked and extracted from a copy inside the admin-only folder.
        var package = Path.Combine(workFolder, release is null ? LocalCopy : release.Version + ".exe");
        Report(AmdDriverStep.Download, release is null ? "Copying the file you picked" : $"Downloading AMD Software {release.Version}");
        TryDelete(package);
        if (release is not null)
        {
            var last = -1;
            await downloader.DownloadAsync(release.Url, package, new Sync(p =>
            {
                var pct = (int)(p * 100);
                if (pct != last) { last = pct; Report(AmdDriverStep.Download, $"{pct}%"); }
            }), ct);
        }
        else
        {
            if (!File.Exists(localFile)) throw new InvalidOperationException($"{localFile} doesn't exist.");
            await using (var from = new FileStream(localFile!, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
            await using (var to = new FileStream(package, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                await from.CopyToAsync(to, ct);
        }

        Report(AmdDriverStep.Verify, "Checking AMD's signature");
        if (!signature.IsSignedByAmd(package))
        {
            TryDelete(package);
            throw new InvalidOperationException("The package isn't validly signed by Advanced Micro Devices, Inc., so it was deleted and " +
                                                "nothing was run. " + Untouched);
        }

        Report(AmdDriverStep.Extract, "Extracting the package");
        TryDeleteFolder(extracted);
        try
        {
            await extractor.ExtractAsync(package, extracted, ct);
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            TryDeleteFolder(extracted);
            throw;
        }

        Report(AmdDriverStep.FindDriver, "Finding the display driver");
        var displayInfs = new List<(string Path, string Text, IReadOnlySet<string> Ids)>();
        foreach (var inf in Directory.EnumerateFiles(extracted, "*.inf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var text = File.ReadAllText(inf);
            var ids = AmdInf.SupportedIds(text);
            if (ids.Count > 0) displayInfs.Add((inf, text, ids));
        }

        Report(AmdDriverStep.CheckCard, $"Checking it supports {card.Name}");
        var match = displayInfs.FirstOrDefault(d => AmdInf.Supports(d.Ids, card.HardwareId));
        if (match.Path is null) throw new InvalidOperationException(AmdInf.WrongCard);

        var version = AmdInf.DriverVer(match.Text);
        var setup = Directory.EnumerateFiles(extracted, "setup.exe", SearchOption.TopDirectoryOnly).FirstOrDefault() ?? "";
        var adlx = Directory.EnumerateFiles(extracted, "amdadlx64.dll", SearchOption.AllDirectories).Any();
        return new AmdPrepared(workFolder, extracted, match.Path, setup, version, AmdInf.Compare(version, card.DriverVersion), adlx, card);
    }

    /// <summary>Re-checks AMD's Setup.exe, makes a restore point, journals, then starts it for the user to click through.</summary>
    public async Task<AmdDriverResult> OpenAmdInstallerAsync(AmdPrepared p, RestorePointChoice rp, CancellationToken ct)
    {
        if (p.SetupExe.Length == 0 || !signature.IsSignedByAmd(p.SetupExe))
            return Fail(AmdDriverStep.Install, "AMD's Setup.exe in the working folder isn't validly signed by AMD, so it wasn't run. " + Untouched);
        ct.ThrowIfCancellationRequested();

        var (log, blocked) = Begin(p, "AMD's installer", rp);
        if (blocked is not null) return blocked;

        Report(AmdDriverStep.Install, "Opening AMD's installer");
        int code;
        try { code = await launch(p.SetupExe); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            log(JournalKind.BatchCompleted, $"failed: AMD's installer didn't start: {ex.Message}");
            return Fail(AmdDriverStep.Install, $"AMD's installer didn't start: {ex.Message} {Untouched}");
        }
        if (code != 0)
        {
            log(JournalKind.BatchCompleted, $"failed: AMD's installer didn't start (code {code})");
            return Fail(AmdDriverStep.Install, $"AMD's installer didn't start (code {code}). {Untouched}");
        }
        log(JournalKind.Note, $"AMD's installer opened for {Describe(p)}. If something goes wrong: {Recovery}");
        log(JournalKind.BatchCompleted, null);
        var msg = $"AMD's installer is open. Follow its steps; a restore point was made first. If something goes wrong: {Recovery}";
        Report(AmdDriverStep.Done, msg);
        return new AmdDriverResult(true, false, msg);
    }

    /// <summary>
    /// Installs the display INF with pnputil (build switch only). <paramref name="clean"/> first removes AMD display packages
    /// bound to this card and to no other present device (a Ryzen iGPU keeps its driver). Not cancellable once started.
    /// </summary>
    /// <exception cref="InvalidOperationException">The build switch is off.</exception>
    public Task<AmdDriverResult> InstallAsync(AmdPrepared p, bool clean, RestorePointChoice rp, CancellationToken ct)
    {
        if (!_installEnabled) throw new InvalidOperationException(AmdDriverSwitch.OffMessage);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Install(p, clean, rp));
    }

    private AmdDriverResult Install(AmdPrepared p, bool clean, RestorePointChoice rp)
    {
        var folder = Path.GetDirectoryName(p.Inf)!;
        var cats = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cat") : [];
        if (!File.Exists(p.Inf) || cats.Length == 0 || cats.Any(c => !signature.IsDriverCatalogTrusted(c)))
            return Fail(AmdDriverStep.Install, "The driver's catalog in the working folder isn't validly signed by AMD or Microsoft, so " +
                                               "nothing was installed. " + Untouched);

        var (log, blocked) = Begin(p, "install" + (clean ? ", clean" : ""), rp);
        if (blocked is not null) return blocked;

        var removed = new List<string>();
        var notRemoved = new List<string>();
        int code;
        try
        {
            if (clean)
            {
                var old = store.AmdDisplayPackages()
                    .Where(pkg => pkg.BoundHardwareIds.Count > 0
                                  && pkg.BoundHardwareIds.All(id => id.Equals(p.Card.HardwareId, StringComparison.OrdinalIgnoreCase)))
                    .Select(pkg => pkg.OemInf).ToList();
                Report(AmdDriverStep.RemoveOld, old.Count == 0 ? "No old AMD driver packages to remove" : "Removing old AMD driver packages");
                foreach (var oem in old)
                {
                    Report(AmdDriverStep.RemoveOld, $"Removing {oem}");
                    if (pnputil.DeleteDriver(oem) is 0 or 3010) removed.Add(oem);
                    else notRemoved.Add(oem);
                }
            }

            Report(AmdDriverStep.Install, "Installing (the screen may flicker or go black for a moment)");
            code = pnputil.AddDriver(p.Inf);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            log(JournalKind.BatchCompleted, $"failed: {ex.Message}" + RemovedNote(removed));
            return Fail(AmdDriverStep.Install, $"pnputil couldn't run: {ex.Message}" + AfterRemoval(removed));
        }

        if (code is not (0 or 3010))
        {
            log(JournalKind.BatchCompleted, $"failed: pnputil exit code {code}" + RemovedNote(removed));
            return Fail(AmdDriverStep.Install, $"pnputil couldn't install the driver (exit code {code})." + AfterRemoval(removed));
        }

        log(JournalKind.Note, $"{Describe(p)} installed ({(clean ? "clean" : "kept settings")}; removed: " +
                              (removed.Count == 0 ? "nothing" : string.Join(", ", removed)) + $"). If something goes wrong: {Recovery}");
        log(JournalKind.BatchCompleted, null);
        var msg = $"{Describe(p)} is installed.";
        if (notRemoved.Count > 0) msg += $" These old packages couldn't be removed: {string.Join(", ", notRemoved)}.";
        if (code == 3010) msg += " Restart Windows to finish.";
        Report(AmdDriverStep.Done, msg);
        return new AmdDriverResult(true, code == 3010, msg);
    }

    /// <summary>
    /// Stages an AMD deep clean (build switch only): every other AMD display device must be supported by the package (a
    /// Ryzen iGPU would otherwise be left without a driver), the preflight must pass, the catalog is re-checked, a restore
    /// point is made, then the boot service takes over and the PC restarts into Safe Mode.
    /// </summary>
    /// <param name="allCards">Every present AMD display device.</param>
    /// <exception cref="InvalidOperationException">The build switch is off.</exception>
    public Task<AmdDriverResult> DeepCleanAsync(AmdPrepared p, IReadOnlyList<AmdCard> allCards, DeepCleanLaunch deepClean,
        RestorePointChoice rp, bool suspendBitLocker, CancellationToken ct)
    {
        if (!_deepCleanEnabled) throw new InvalidOperationException(AmdDriverSwitch.OffMessage);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DeepClean(p, allCards, deepClean, rp, suspendBitLocker));
    }

    private AmdDriverResult DeepClean(AmdPrepared p, IReadOnlyList<AmdCard> allCards, DeepCleanLaunch deepClean, RestorePointChoice rp,
        bool suspendBitLocker)
    {
        const AmdDriverStep step = AmdDriverStep.Install;
        IReadOnlySet<string> ids;
        try { ids = AmdInf.SupportedIds(File.ReadAllText(p.Inf)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail(step, $"{ex.Message} {Untouched}"); }
        if (allCards.Any(c => !c.HardwareId.Equals(p.Card.HardwareId, StringComparison.OrdinalIgnoreCase) && !AmdInf.Supports(ids, c.HardwareId)))
            return Fail(step, $"{OtherCard} {Untouched}");

        Report(step, "Checking the PC is ready for a deep clean");
        PreflightRefusal refusal;
        try { refusal = deepClean.Preflight.Check(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(step, $"The deep clean's checks couldn't run: {ex.Message} {Untouched}");
        }
        if (refusal != PreflightRefusal.None) return Fail(step, DeepCleanPreflight.Describe(refusal) + " " + Untouched);

        var folder = Path.GetDirectoryName(p.Inf)!;
        var cats = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cat") : [];
        if (cats.Length == 0 || cats.Any(c => !signature.IsDriverCatalogTrusted(c)))
            return Fail(step, "The driver's catalog in the working folder isn't validly signed by AMD or Microsoft, so nothing was " +
                              "changed. " + Untouched);

        var (log, blocked) = Begin(p, "deep clean", rp);
        if (blocked is not null) return blocked;

        // Checked again: the restore point can take minutes (the charger may have come out meanwhile).
        try { refusal = deepClean.Preflight.Check(); }
        catch (Exception ex)
        {
            log(JournalKind.BatchCompleted, $"stopped: deep clean checks failed: {ex.Message}");
            return Fail(step, $"The deep clean's checks couldn't run: {ex.Message} {Untouched}");
        }
        if (refusal != PreflightRefusal.None)
        {
            log(JournalKind.BatchCompleted, "stopped: " + DeepCleanPreflight.Describe(refusal));
            return Fail(step, DeepCleanPreflight.Describe(refusal) + " " + Untouched);
        }
        log(JournalKind.BatchCompleted, "handed over to the deep clean");

        var request = new DeepCleanRequest(DeepCleanVendorKind.Amd, p.PackageVersion?.ToString() ?? "unknown",
            [Path.GetRelativePath(p.Extracted, p.Inf)], p.WorkFolder, p.Extracted);
        DeepCleanState? staged;
        try { staged = deepClean.Preflight.Launch(request, () => suspendBitLocker, deepClean.AppExe, deepClean.Portable); }
        catch (Exception ex)
        {
            return Fail(step, ex.Message.Contains(Untouched, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} {Untouched}");
        }
        if (staged is null) return Fail(step, DeepCleanPreflight.Describe(PreflightRefusal.BitLockerDeclined));
        const string msg = "The deep clean is staged and the PC is restarting into Safe Mode. ApexRig carries on by itself and " +
                           "shows the result here the next time it opens.";
        Report(AmdDriverStep.Done, msg);
        return new AmdDriverResult(true, true, msg);
    }

    /// <summary>Starts the batch and makes the restore point. Returns the batch's logger, or a blocked result.</summary>
    private (Action<JournalKind, string?> Log, AmdDriverResult? Blocked) Begin(AmdPrepared p, string how, RestorePointChoice rp)
    {
        Report(AmdDriverStep.RestorePoint, "Creating a restore point");
        var batch = Guid.NewGuid();
        void Append(JournalKind k, ActionSnapshot? snap, string? detail) =>
            journal.Append(new JournalEntry(batch, _time.GetUtcNow(), k, null, JournalEntry.MachineTarget, null, snap, detail));
        Append(JournalKind.BatchStarted, null, $"{Describe(p)} ({how})");
        var result = RestorePointGate.Create(restorePoints, rp, $"ApexRig-Control: before {Describe(p)}", batch, Append);
        Append(JournalKind.RestorePoint, null, RestorePointGate.Describe(result));
        if (result.Outcome != RestorePointOutcome.Created && rp != RestorePointChoice.OwnBackup)
        {
            Append(JournalKind.BatchCompleted, null, "blocked: no restore point");
            return ((_, _) => { }, new AmdDriverResult(false, false,
                $"A restore point couldn't be created ({RestorePointGate.Describe(result)}). Changing the graphics driver needs one first. " +
                Untouched, result));
        }
        if (rp == RestorePointChoice.OwnBackup) Append(JournalKind.OwnBackupAcknowledged, null, "I have my own backup — proceed anyway");
        Append(JournalKind.Note, null, $"Before: {p.Card.Name}, driver {p.Card.DriverVersion ?? "unknown"}; AMD display packages: " +
                                        PackagesNow());
        return ((k, d) => Append(k, null, d), null);
    }

    private string PackagesNow()
    {
        try
        {
            var all = store.AmdDisplayPackages();
            return all.Count == 0 ? "none" : string.Join(", ", all.Select(x => x.OemInf));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return "couldn't be listed"; }
    }

    private static string Describe(AmdPrepared p) => $"AMD driver {p.PackageVersion?.ToString() ?? "(unknown version)"}";

    private static string RemovedNote(List<string> removed) => removed.Count == 0 ? "" : $" (removed first: {string.Join(", ", removed)})";

    private static string AfterRemoval(List<string> removed) =>
        removed.Count == 0 ? " " + Untouched
            : $" Old packages were removed first ({string.Join(", ", removed)}), so Windows may be using its basic display driver. {Recovery}";

    private AmdDriverResult Fail(AmdDriverStep step, string message)
    {
        Report(step, message);
        return new AmdDriverResult(false, false, message);
    }

    private void Report(AmdDriverStep step, string text) => Progress?.Invoke(step, text);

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

    private sealed class Sync(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
