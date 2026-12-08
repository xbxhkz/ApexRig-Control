using System.ServiceProcess;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Storage;
using ApexRig.Windows;
using ApexRig.Windows.NvidiaDriver;
using ApexRig.Windows.NvidiaDriver.DeepClean;

namespace ApexRig.App;

/// <summary>
/// The <c>ApexRigDeepClean</c> boot service: ApexRig's exe started by the Service Control Manager with
/// <c>--driver-deep-clean-service "&lt;state file&gt;"</c>, as LocalSystem, before anyone signs in (in Safe Mode and in
/// normal Windows). No window and no WPF host: it builds the deep-clean runner from the Windows implementations, runs
/// it on a background task (OnStart returns at once) and stops itself when the runner is done.
/// </summary>
internal sealed class DeepCleanServiceHost : ServiceBase
{
    /// <summary>Journal used when ApexRig runs from a staged portable copy (its own journal isn't known to the service,
    /// and the service never writes outside admin-only folders): in the admin-only work folder, beside the state.</summary>
    public const string PortableJournalName = "deep-clean-journal.jsonl";
    public const string LogName = "deep-clean.log";
    private const long MaxLogBytes = 1024 * 1024;

    private readonly string _statePath;
    private readonly CancellationTokenSource _cts = new();
    private Task? _run;
    private volatile bool _finished;

    public DeepCleanServiceHost(string statePath)
    {
        _statePath = statePath;
        ServiceName = DeepCleanService.Name;
        CanStop = true;
        CanShutdown = true;
        AutoLog = false;   // no event-log source left behind once the service removes itself
    }

    /// <summary>The state file named after the switch; null when the switch isn't there.</summary>
    /// <returns>The switch with nothing after it gives an empty string (refused by the caller).</returns>
    public static string? StatePathFrom(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
            if (args[i].Equals(DeepCleanService.Switch, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Count ? args[i + 1] : "";
        return null;
    }

    /// <summary>The journal the runner writes: ApexRig's own for an installed exe (%ProgramData%), else the work folder's.</summary>
    internal static string JournalPath(string exe, string statePath, string programData)
    {
        var exeDir = Path.GetDirectoryName(Path.GetFullPath(exe))!;
        var stateDir = Path.GetDirectoryName(Path.GetFullPath(statePath))!;
        var paths = DataPaths.Resolve(exeDir, programData);
        // A portable data folder may be user-writable: LocalSystem never writes there.
        return exeDir.Equals(stateDir, StringComparison.OrdinalIgnoreCase) || paths.IsPortable
            ? Path.Combine(stateDir, PortableJournalName)
            : paths.JournalFile;
    }

    protected override void OnStart(string[] args) => _run = Task.Run(RunAsync);

    protected override void OnStop()
    {
        _cts.Cancel();   // stops between steps; NVIDIA's installer is never stopped half-way
        if (_finished || _run is null) return;
        RequestAdditionalTime(30_000);
        _run.Wait(TimeSpan.FromSeconds(25));
    }

    protected override void OnShutdown() => _cts.Cancel();

    private async Task RunAsync()
    {
        try
        {
            await RunServiceAsync(new SafeBoot(), BuildRunner, () => new DeepCleanPlatform(new DriverInstaller()).Restart(), Log, _cts.Token,
                unregister: new DeepCleanService().Unregister,
                recordFailure: m => RecordFailure(_statePath, Environment.ProcessPath, m));
        }
        catch (Exception ex)
        {
            Log($"Deep clean service failed: {ex}");
        }
        finally
        {
            _finished = true;
            if (!_cts.IsCancellationRequested)
            {
                try { Stop(); }
                catch (InvalidOperationException) { }
            }
        }
    }

    /// <summary>
    /// The service's order of work. Its FIRST action is switching Safe Mode off (idempotent), before the journal folder,
    /// the Windows implementations or anything else that could throw: whatever fails afterwards, the next boot is a
    /// normal one. If the runner can't even be built: in Safe Mode the PC restarts into normal Windows, where the service
    /// runs again; in normal Windows the failure is written to the state file and the service removes itself, so it
    /// doesn't repeat at every boot. Both only when Safe Mode really was switched off (a restart would otherwise boot
    /// straight back into it, and the service is the only way out of such a boot).
    /// </summary>
    /// <param name="build">Builds the runner; returns its run.</param>
    /// <param name="unregister">Removes the service (best effort).</param>
    /// <param name="recordFailure">Writes a Failed state with this message (best effort).</param>
    internal static async Task RunServiceAsync(ISafeBoot safeBoot, Func<Func<CancellationToken, Task>> build, Action restart,
        Action<string> log, CancellationToken ct, Action? unregister = null, Action<string>? recordFailure = null)
    {
        var cleared = false;
        try
        {
            safeBoot.Clear();
            cleared = true;
        }
        catch (Exception ex) { log($"Switching Safe Mode off failed: {ex.Message}"); }

        Func<CancellationToken, Task> run;
        try { run = build(); }
        catch (Exception ex)
        {
            log($"The deep clean couldn't start: {ex}");
            if (!cleared) return;
            var safeMode = true;   // unreadable counts as Safe Mode, as in the runner
            try { safeMode = safeBoot.IsSafeMode; }
            catch (Exception rex) { log($"Checking for Safe Mode failed: {rex.Message}"); }
            if (safeMode)
            {
                try { restart(); }
                catch (Exception rex) { log($"Restarting into normal Windows failed: {rex.Message}"); }
                return;
            }
            try { recordFailure?.Invoke($"The deep clean couldn't start: {ex.Message} {DeepCleanRunner.BasicDisplay}"); }
            catch (Exception rex) { log($"Recording the failure failed: {rex.Message}"); }
            try { unregister?.Invoke(); }
            catch (Exception rex) { log($"Removing the deep-clean service failed: {rex.Message}"); }
            return;
        }
        await run(ct);
    }

    /// <summary>Marks the deep clean Failed with <paramref name="message"/>, if the state file can be trusted.</summary>
    /// <returns>false when the state couldn't be read (it is then never rewritten) or written.</returns>
    internal static bool RecordFailure(string statePath, string? installedExe, string message)
    {
        var state = DeepCleanStateFile.Read(statePath, out _, installedExe);
        if (state is null) return false;
        try
        {
            DeepCleanStateFile.Write(statePath, state with { Stage = DeepCleanStage.Failed, Message = message, UpdatedAt = DateTimeOffset.UtcNow });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    private Func<CancellationToken, Task> BuildRunner()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("ApexRig's exe path is unknown.");
        var journalPath = JournalPath(exe, _statePath, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        var journalDir = Path.GetDirectoryName(journalPath)!;
        if (!Path.GetFileName(journalPath).Equals(PortableJournalName, StringComparison.Ordinal)) SecureDirectory.EnsureAdminOnly(journalDir);

        var installer = new DriverInstaller();
        var journal = new FileJournal(journalPath);
        var runner = new DeepCleanRunner(new SafeBoot(), new DeepCleanService(), new DeepCleanPlatform(installer),
            DeepCleanFinishes.All(installer, journal), journal, TimeProvider.System, installedExe: exe);
        runner.Diagnostic += Log;
        return ct => runner.RunAsync(_statePath, ct);
    }

    /// <summary>Appends to <see cref="LogName"/> beside the state file (the admin-only work folder); never throws.</summary>
    private void Log(string message)
    {
        try
        {
            if (!Path.IsPathFullyQualified(_statePath) || _statePath.StartsWith(@"\\", StringComparison.Ordinal)) return;
            var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_statePath))!, LogName);
            if (File.Exists(file) && new FileInfo(file).Length > MaxLogBytes) return;
            File.AppendAllText(file, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cts.Dispose();
        base.Dispose(disposing);
    }
}
