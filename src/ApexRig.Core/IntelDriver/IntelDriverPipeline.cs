using ApexRig.Core.AmdDriver;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.Platform;

namespace ApexRig.Core.IntelDriver;

public enum IntelDriverStep { Space, Copy, Verify, Extract, FindDriver, CheckGpu, RestorePoint, Install, Done }

/// <summary>A verified, extracted Intel package that fits <see cref="Gpu"/>.</summary>
/// <param name="Package">The checked copy of Intel's installer inside the admin-only working folder.</param>
/// <param name="Inf">The display INF that lists the GPU.</param>
public sealed record IntelPrepared(string WorkFolder, string Package, string Extracted, string Inf, Version? PackageVersion,
    DriverComparison Comparison, IntelGpu Gpu);

/// <param name="RestorePointBlocked">No restore point could be made: ask the user and run again with their choice.</param>
public sealed record IntelDriverResult(bool Success, bool RebootNeeded, string Message, RestorePointResult? RestorePointBlocked = null);

/// <summary>What the Intel Driver tab needs from <see cref="IntelDriverPipeline"/>.</summary>
public interface IIntelDriverPipeline
{
    event Action<IntelDriverStep, string>? Progress;
    Task<IntelPrepared> PrepareAsync(string localFile, IntelGpu gpu, string workFolder, CancellationToken ct);
    Task<IntelDriverResult> OpenIntelInstallerAsync(IntelPrepared p, RestorePointChoice rp, CancellationToken ct);
    Task<IntelDriverResult> InstallAsync(IntelPrepared p, RestorePointChoice rp, CancellationToken ct);
}

/// <summary>
/// Prepare (space → copy the user's file → Intel signature → extract → find the display INF → check it lists the GPU),
/// then either open Intel's own installer or (build switch on) install the INF with pnputil. Both journal a batch with a
/// restore point and recovery text. Nothing from the package runs before the signature and GPU checks pass.
/// </summary>
/// <param name="secureFolder">Makes the work folder admin-only (<c>SecureDirectory.EnsureAdminOnly</c>).</param>
/// <param name="launch">Starts Intel's installer (no switches); returns 0 when it started.</param>
/// <param name="installEnabled">Null: <see cref="IntelDriverSwitch.InstallEnabled"/>. Tests turn it on.</param>
public sealed class IntelDriverPipeline(
    IIntelSignature signature, IPackageExtractor extractor, IPnpUtil pnputil, IDiskSpace disk, IRestorePoints restorePoints,
    IJournal journal, Action<string> secureFolder, Func<string, Task<int>> launch, bool? installEnabled = null,
    TimeProvider? time = null) : IIntelDriverPipeline
{
    public const long MinFreeBytes = 4L * 1024 * 1024 * 1024;
    public const string Recovery =
        "Device Manager → Display adapters → your Intel graphics → Properties → Driver → Roll Back Driver, or the restore point made " +
        "before the change.";
    private const string Untouched = "Your current driver hasn't been changed.";
    private const string PackageName = "intel-driver.exe";

    private readonly bool _installEnabled = installEnabled ?? IntelDriverSwitch.InstallEnabled;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public event Action<IntelDriverStep, string>? Progress;

    public static string ExtractedPath(string workFolder) => Path.Combine(workFolder, "extracted");

    /// <summary>Gets the package ready and checks it fits <paramref name="gpu"/>. Changes nothing on the PC.</summary>
    /// <exception cref="InvalidOperationException">A check failed (plain message for the user).</exception>
    public async Task<IntelPrepared> PrepareAsync(string localFile, IntelGpu gpu, string workFolder, CancellationToken ct)
    {
        var extracted = ExtractedPath(workFolder);

        Report(IntelDriverStep.Space, "Checking free space");
        var free = disk.FreeBytes(workFolder);
        if (free < MinFreeBytes)
            throw new InvalidOperationException($"The working folder's drive has {Gb(free)} free; at least 4 GB is needed for the package " +
                                                "and its extraction. Pick a folder on another drive or free some space.");
        Directory.CreateDirectory(workFolder);
        secureFolder(workFolder);

        // Always checked and extracted from a copy inside the admin-only folder: the user's file could change afterwards.
        var package = Path.Combine(workFolder, PackageName);
        Report(IntelDriverStep.Copy, "Copying the file you picked");
        TryDelete(package);
        if (!File.Exists(localFile)) throw new InvalidOperationException($"{localFile} doesn't exist.");
        await using (var from = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        await using (var to = new FileStream(package, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            await from.CopyToAsync(to, ct);

        Report(IntelDriverStep.Verify, "Checking Intel's signature");
        if (!signature.IsSignedByIntel(package))
        {
            TryDelete(package);
            throw new InvalidOperationException("The file isn't validly signed by Intel Corporation, so it was deleted and nothing was run. " +
                                                Untouched);
        }

        Report(IntelDriverStep.Extract, "Extracting the package");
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

        Report(IntelDriverStep.FindDriver, "Finding the display driver");
        var displayInfs = new List<(string Path, string Text, IReadOnlySet<string> Ids)>();
        foreach (var inf in Directory.EnumerateFiles(extracted, "*.inf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var text = File.ReadAllText(inf);
            if (!IsDisplayInf(text)) continue;
            var ids = IntelInf.SupportedIds(text);
            if (ids.Count > 0) displayInfs.Add((inf, text, ids));
        }
        if (displayInfs.Count == 0)
            throw new InvalidOperationException("The package has no Intel display driver in it. Make sure you picked Intel's graphics driver " +
                                                "installer. " + Untouched);

        Report(IntelDriverStep.CheckGpu, $"Checking it supports {gpu.Name}");
        var match = displayInfs.FirstOrDefault(d => d.Ids.Contains(gpu.HardwareId));
        if (match.Path is null) throw new InvalidOperationException(IntelInf.WrongGpu);

        var version = AmdInf.DriverVer(match.Text);
        return new IntelPrepared(workFolder, package, extracted, match.Path, version, AmdInf.Compare(version, gpu.DriverVersion), gpu);
    }

    /// <summary>Re-checks Intel's signature on the package copy, makes a restore point, journals, then starts it.</summary>
    public async Task<IntelDriverResult> OpenIntelInstallerAsync(IntelPrepared p, RestorePointChoice rp, CancellationToken ct)
    {
        if (!File.Exists(p.Package) || !signature.IsSignedByIntel(p.Package))
            return Fail(IntelDriverStep.Install, "Intel's installer in the working folder isn't validly signed by Intel, so it wasn't run. " + Untouched);
        ct.ThrowIfCancellationRequested();

        var (log, blocked) = Begin(p, "Intel's installer", rp);
        if (blocked is not null) return blocked;

        Report(IntelDriverStep.Install, "Opening Intel's installer");
        int code;
        try { code = await launch(p.Package); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            log(JournalKind.BatchCompleted, $"failed: Intel's installer didn't start: {ex.Message}");
            return Fail(IntelDriverStep.Install, $"Intel's installer didn't start: {ex.Message} {Untouched}");
        }
        if (code != 0)
        {
            log(JournalKind.BatchCompleted, $"failed: Intel's installer didn't start (code {code})");
            return Fail(IntelDriverStep.Install, $"Intel's installer didn't start (code {code}). {Untouched}");
        }
        log(JournalKind.Note, $"Intel's installer opened for {Describe(p)}. If something goes wrong: {Recovery}");
        log(JournalKind.BatchCompleted, null);
        var msg = $"Intel's installer is open. Follow its steps; a restore point was made first. If something goes wrong: {Recovery}";
        Report(IntelDriverStep.Done, msg);
        return new IntelDriverResult(true, false, msg);
    }

    /// <summary>Installs the display INF with pnputil (build switch only). Not cancellable once started.</summary>
    /// <exception cref="InvalidOperationException">The build switch is off.</exception>
    public Task<IntelDriverResult> InstallAsync(IntelPrepared p, RestorePointChoice rp, CancellationToken ct)
    {
        if (!_installEnabled) throw new InvalidOperationException(IntelDriverSwitch.OffMessage);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Install(p, rp));
    }

    private IntelDriverResult Install(IntelPrepared p, RestorePointChoice rp)
    {
        var folder = Path.GetDirectoryName(p.Inf)!;
        var cats = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cat") : [];
        if (!File.Exists(p.Inf) || cats.Length == 0 || cats.Any(c => !signature.IsDriverCatalogTrusted(c)))
            return Fail(IntelDriverStep.Install, "The driver's catalog in the working folder isn't validly signed by Intel or Microsoft, so " +
                                                 "nothing was installed. " + Untouched);

        var (log, blocked) = Begin(p, "install", rp);
        if (blocked is not null) return blocked;

        int code;
        try
        {
            Report(IntelDriverStep.Install, "Installing (the screen may flicker or go black for a moment)");
            code = pnputil.AddDriver(p.Inf);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            log(JournalKind.BatchCompleted, $"failed: {ex.Message}");
            return Fail(IntelDriverStep.Install, $"pnputil couldn't run: {ex.Message} {Untouched}");
        }
        if (code is not (0 or 3010))
        {
            log(JournalKind.BatchCompleted, $"failed: pnputil exit code {code}");
            return Fail(IntelDriverStep.Install, $"pnputil couldn't install the driver (exit code {code}). {Untouched}");
        }

        log(JournalKind.Note, $"{Describe(p)} installed (driver only). If something goes wrong: {Recovery}");
        log(JournalKind.BatchCompleted, null);
        var msg = $"{Describe(p)} is installed.";
        if (code == 3010) msg += " Restart Windows to finish.";
        Report(IntelDriverStep.Done, msg);
        return new IntelDriverResult(true, code == 3010, msg);
    }

    /// <summary>Starts the batch and makes the restore point. Returns the batch's logger, or a blocked result.</summary>
    private (Action<JournalKind, string?> Log, IntelDriverResult? Blocked) Begin(IntelPrepared p, string how, RestorePointChoice rp)
    {
        Report(IntelDriverStep.RestorePoint, "Creating a restore point");
        var batch = Guid.NewGuid();
        void Append(JournalKind k, ActionSnapshot? snap, string? detail) =>
            journal.Append(new JournalEntry(batch, _time.GetUtcNow(), k, null, JournalEntry.MachineTarget, null, snap, detail));
        Append(JournalKind.BatchStarted, null, $"{Describe(p)} ({how})");
        var result = RestorePointGate.Create(restorePoints, rp, $"ApexRig-Control: before {Describe(p)}", batch, Append);
        Append(JournalKind.RestorePoint, null, RestorePointGate.Describe(result));
        if (result.Outcome != RestorePointOutcome.Created && rp != RestorePointChoice.OwnBackup)
        {
            Append(JournalKind.BatchCompleted, null, "blocked: no restore point");
            return ((_, _) => { }, new IntelDriverResult(false, false,
                $"A restore point couldn't be created ({RestorePointGate.Describe(result)}). Changing the graphics driver needs one first. " +
                Untouched, result));
        }
        if (rp == RestorePointChoice.OwnBackup) Append(JournalKind.OwnBackupAcknowledged, null, "I have my own backup — proceed anyway");
        Append(JournalKind.Note, null, $"Before: {p.Gpu.Name}, driver {p.Gpu.DriverVersion ?? "unknown"}");
        return ((k, d) => Append(k, null, d), null);
    }

    /// <summary>An INF whose [Version] section says Class = Display (Intel packages also carry audio, NPU and other INFs).</summary>
    public static bool IsDisplayInf(string infText) =>
        infText.Split('\n').Any(l => l.Split(';')[0].Replace(" ", "").Replace("\t", "").Trim()
            .Equals("Class=Display", StringComparison.OrdinalIgnoreCase));

    private static string Describe(IntelPrepared p) => $"Intel driver {p.PackageVersion?.ToString() ?? "(unknown version)"}";

    private IntelDriverResult Fail(IntelDriverStep step, string message)
    {
        Report(step, message);
        return new IntelDriverResult(false, false, message);
    }

    private void Report(IntelDriverStep step, string text) => Progress?.Invoke(step, text);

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
}
