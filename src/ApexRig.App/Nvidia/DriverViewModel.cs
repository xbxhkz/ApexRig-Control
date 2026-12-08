using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Nvidia;

public enum StepState { Waiting, Running, Done, Failed, Cancelled }

public sealed partial class DriverStepRow(DriverStep step, string title) : ObservableObject
{
    public DriverStep Step => step;
    public string Title => title;
    [ObservableProperty] public partial StepState State { get; internal set; }
    [ObservableProperty] public partial string Detail { get; internal set; } = "";
}

public sealed record ReleaseRow(DriverRelease Release)
{
    public string Version => Release.Version;

    public string Label =>
        string.Join("  ·  ", new[]
        {
            Release.Version,
            Release.Released?.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
            Release.SizeBytes is { } b ? $"{b / (1024.0 * 1024):0} MB" : null,
        }.Where(s => s is not null));
}

/// <summary>
/// NVIDIA page → Driver tab: pick a release and components, then download, slim and install it through
/// <see cref="IDriverBuildPipeline"/> after the same Critical confirmation and restore-point handling as tweaks.
/// </summary>
public sealed partial class DriverViewModel : ObservableObject
{
    public const string FolderName = "ApexRig-NvidiaDriver";
    private const int MaxLogChars = 64 * 1024;

    private readonly CatalogState _state;
    private readonly IDriverCatalog _catalog;
    private readonly IDriverBuildPipeline _pipeline;
    private readonly IDiskSpace _disk;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _files;
    private readonly SettingsStore _settings;
    private readonly DeepCleanSupport? _deep;
    private readonly Func<IReadOnlyList<string>> _installedPackages;
    private readonly NvidiaGpu? _gpu;
    private readonly Dictionary<string, ComponentInfo> _reference;
    private readonly HashSet<string> _wanted = new(StringComparer.Ordinal);
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;
    private DriverPlan? _lastPlan;
    private SynchronizationContext? _ui;

    public DriverViewModel(CatalogState state, IGpuInfo gpu, IDriverCatalog catalog, IDriverBuildPipeline pipeline,
        IDeviceInventory devices, ILiveConditions conditions, IDiskSpace disk, SettingsStore settings, IDialogService dialogs,
        IFileDialogs files, DeepCleanSupport? deepClean = null, Func<IReadOnlyList<string>>? installedPackages = null)
    {
        _installedPackages = installedPackages ?? (() => []);
        _state = state;
        _catalog = catalog;
        _pipeline = pipeline;
        _disk = disk;
        _dialogs = dialogs;
        _files = files;
        _settings = settings;
        _deep = deepClean;
        IsDeepCleanAvailable = deepClean?.Enabled == true;
        _gpu = gpu.Find();
        IsAvailable = _gpu is not null;
        GpuName = _gpu?.Name ?? "No NVIDIA graphics card found";
        CurrentVersion = _gpu?.DriverVersion ?? "unknown";

        var reference = ComponentReference.LoadEmbedded();
        _reference = reference.ToDictionary(c => c.Package, StringComparer.Ordinal);
        var has = Hardware(devices, conditions);
        foreach (var info in reference.Where(c => c.Needs == HardwareNeed.None || has.Contains(c.Needs)))
        {
            Components.Add(new ComponentRow(info, Toggle));
            if (info.DefaultOn || info.Required) _wanted.Add(info.Package);
        }
        Recompute();

        WorkFolder = DefaultWorkFolder();
        IsAdvanced = settings.Current.AdvancedMode;
        settings.Changed += (_, s) => IsAdvanced = s.AdvancedMode;
        pipeline.Progress += OnProgress;
        UpdateCanBuild();
        CheckDeepCleanState();
    }

    /// <summary>The Driver tab was opened: deep clean is off every time, and an earlier deep clean's state is looked at again.</summary>
    public void TabOpened()
    {
        if (IsRunning) return;
        DeepClean = false;
        CheckDeepCleanState();
    }

    // ---- GPU and releases ----
    public bool IsAvailable { get; }
    public string GpuName { get; }
    public string CurrentVersion { get; }

    [ObservableProperty] public partial bool IsStudio { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<ReleaseRow> Releases { get; private set; } = [];
    [ObservableProperty] public partial ReleaseRow? SelectedRelease { get; set; }
    [ObservableProperty] public partial string ReleaseStatus { get; private set; } = "";

    partial void OnSelectedReleaseChanged(ReleaseRow? value) => UpdateCanBuild();
    partial void OnIsStudioChanged(bool value)
    {
        Releases = [];
        SelectedRelease = null;
        if (_gpu is not null && !IsLoading) LoadReleasesCommand.Execute(null);   // the other branch's list
    }

    [RelayCommand]
    private async Task LoadReleases()
    {
        if (_gpu is null) { ReleaseStatus = "No NVIDIA graphics card was found on this PC."; return; }
        IsLoading = true;
        ReleaseStatus = "Asking NVIDIA for drivers…";
        try
        {
            var pfid = await _catalog.FindProductIdAsync(_gpu.Name, CancellationToken.None);
            if (pfid is null)
            {
                Releases = [];
                ReleaseStatus = $"NVIDIA's driver service didn't recognise \"{_gpu.Name}\", or couldn't be reached. Check the connection and try again.";
                return;
            }
            var branch = IsStudio ? DriverBranch.Studio : DriverBranch.GameReady;
            Releases = (await _catalog.ReleasesAsync(pfid.Value, branch, CancellationToken.None)).Select(r => new ReleaseRow(r)).ToList();
            SelectedRelease = Releases.FirstOrDefault();
            ReleaseStatus = Releases.Count == 0
                ? "NVIDIA's driver service returned no drivers, or couldn't be reached. Try again later."
                : $"{Releases.Count} {(IsStudio ? "Studio" : "Game Ready")} driver(s) from NVIDIA.";
        }
        finally { IsLoading = false; }
    }

    // ---- Components ----
    public ObservableCollection<ComponentRow> Components { get; } = [];
    [ObservableProperty] public partial string? ComponentNotice { get; private set; }

    /// <summary>The kept components: what the user chose plus everything it needs.</summary>
    public IReadOnlySet<string> Keep => Close(_wanted);

    private void Toggle(ComponentRow row, bool on)
    {
        ComponentNotice = null;
        if (on) _wanted.Add(row.Package);
        else
        {
            _wanted.Remove(row.Package);
            var dependents = _wanted.Where(w => Close([w]).Contains(row.Package)).ToList();
            foreach (var d in dependents) _wanted.Remove(d);
            if (dependents.Count > 0)
                ComponentNotice = $"{string.Join(", ", dependents.Select(TitleOf))} turned off too: {(dependents.Count == 1 ? "it needs" : "they need")} {row.Title}.";
        }
        Recompute();
    }

    private void Recompute()
    {
        var keep = Close(_wanted);
        foreach (var row in Components)
        {
            row.SetOn(keep.Contains(row.Package));
            var byWhat = _wanted.Where(w => w != row.Package && Close([w]).Contains(row.Package)).Select(TitleOf).Order().ToList();
            row.PulledInBy = row.IsOn && !_wanted.Contains(row.Package) && byWhat.Count > 0 ? "Needed by " + string.Join(", ", byWhat) : null;
        }
    }

    private IReadOnlySet<string> Close(IEnumerable<string> wanted)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(wanted.Append(PackageComponents.DisplayDriver));
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            if (!keep.Add(p)) continue;
            if (_reference.TryGetValue(p, out var info)) foreach (var r in info.Requires) stack.Push(r);
        }
        return keep;
    }

    private string TitleOf(string package) => _reference.TryGetValue(package, out var i) ? i.Title : package;

    /// <returns>The NVIDIA packages installed now, or null when the list can't be read.</returns>
    private IReadOnlyList<string>? InstalledPackages()
    {
        try { return _installedPackages(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Keep"/> plus every installed package whose row isn't shown (its hardware wasn't detected, e.g. a laptop
    /// hiding its NVIDIA HD Audio function): a clean install never uninstalls what the user never saw, and the new package
    /// updates it. When the installed list can't be read, every hidden row is kept.
    /// </summary>
    private IReadOnlySet<string> PlanKeep()
    {
        var shown = Components.Select(c => c.Package).ToHashSet(StringComparer.Ordinal);
        var hidden = _reference.Keys.Where(p => !shown.Contains(p));
        var installed = InstalledPackages();
        if (installed is not null) hidden = hidden.Where(installed.Contains);
        return Close(_wanted.Concat(hidden));
    }

    private static HashSet<HardwareNeed> Hardware(IDeviceInventory devices, ILiveConditions conditions)
    {
        var has = new HashSet<HardwareNeed>();
        try
        {
            foreach (var d in devices.PresentPciDevices().Where(d => d.InstanceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
            {
                if (d.PciClassCode == 0x0403) has.Add(HardwareNeed.NvidiaHdAudio);
                if (d.PciClassCode == 0x0C03) has.Add(HardwareNeed.NvidiaUsbC);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        try { if (conditions.IsTrue(KnownConditions.IsLaptop)) has.Add(HardwareNeed.Laptop); }
        catch (ArgumentException) { }
        return has;
    }

    // ---- Working folder ----
    [ObservableProperty] public partial string WorkFolder { get; set; } = "";
    [ObservableProperty] public partial string FreeSpaceText { get; private set; } = "";
    [ObservableProperty] public partial bool HasEnoughSpace { get; private set; }

    partial void OnWorkFolderChanged(string value)
    {
        long free;
        try { free = _disk.FreeBytes(value); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { free = 0; }
        HasEnoughSpace = free >= DriverBuildPipeline.MinFreeBytes;
        FreeSpaceText = $"{free / (1024.0 * 1024 * 1024):0.0} GB free" + (HasEnoughSpace ? "" : " — at least 6 GB is needed");
        UpdateCanBuild();
    }

    private string DefaultWorkFolder()
    {
        var best = _disk.FixedDrives()
            .Select(d => (Drive: d, Free: Try(() => _disk.FreeBytes(d))))
            .OrderByDescending(d => d.Free).FirstOrDefault().Drive ?? Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return Path.Combine(best, FolderName);

        static long Try(Func<long> f) { try { return f(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; } }
    }

    [RelayCommand]
    private async Task BrowseFolder()
    {
        var picked = await _files.PickFolder("Folder for the driver download (needs about 6 GB)", WorkFolder);
        if (picked is null) return;
        // Always a dedicated subfolder: it is made admin-only and offered for deletion afterwards.
        WorkFolder = Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar)).Equals(FolderName, StringComparison.OrdinalIgnoreCase)
            ? picked
            : Path.Combine(picked, FolderName);
    }

    // ---- Build ----
    public ObservableCollection<DriverStepRow> Steps { get; } = [];
    [ObservableProperty] public partial bool IsRunning { get; private set; }
    [ObservableProperty] public partial bool CanBuild { get; private set; }
    [ObservableProperty] public partial bool CanFallback { get; private set; }
    [ObservableProperty] public partial bool CanDeleteWorkFolder { get; private set; }
    [ObservableProperty] public partial string Log { get; private set; } = "";
    [ObservableProperty] public partial string ResultText { get; private set; } = "";
    [ObservableProperty] public partial bool ResultIsError { get; private set; }

    [ObservableProperty] public partial DriverInstallType InstallType { get; set; } = DriverInstallType.Clean;
    public bool IsCleanInstall
    {
        get => InstallType == DriverInstallType.Clean;
        set { if (value) InstallType = DriverInstallType.Clean; }
    }
    public bool IsKeepSettings
    {
        get => InstallType == DriverInstallType.KeepSettings;
        set { if (value) InstallType = DriverInstallType.KeepSettings; }
    }

    partial void OnInstallTypeChanged(DriverInstallType value)
    {
        OnPropertyChanged(nameof(IsCleanInstall));
        OnPropertyChanged(nameof(IsKeepSettings));
        if (value != DriverInstallType.Clean) DeepClean = false;
        OnPropertyChanged(nameof(CanDeepClean));
    }

    // ---- Deep clean ----

    /// <summary>This build offers the deep clean (the checkbox is hidden otherwise).</summary>
    public bool IsDeepCleanAvailable { get; }

    /// <summary>Only with a clean install, never while running or while an earlier deep clean is unfinished.</summary>
    public bool CanDeepClean => IsDeepCleanAvailable && InstallType == DriverInstallType.Clean && !IsRunning && !HasUnfinishedDeepClean;

    private bool _deepClean;

    /// <summary>Remove every NVIDIA driver in Safe Mode before installing. Off by default every time the tab opens.</summary>
    public bool DeepClean
    {
        get => _deepClean;
        set => SetProperty(ref _deepClean, value && CanDeepClean);
    }

    [ObservableProperty] public partial string? DeepCleanBanner { get; private set; }
    [ObservableProperty] public partial bool HasUnfinishedDeepClean { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(FinishDeepCleanCommand))]
    public partial bool CanFinishDeepClean { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AbandonDeepCleanCommand))]
    public partial bool CanAbandonDeepClean { get; private set; }

    partial void OnHasUnfinishedDeepCleanChanged(bool value)
    {
        if (value) DeepClean = false;
        OnPropertyChanged(nameof(CanDeepClean));
        UpdateCanBuild();
    }

    private string? _dcStatePath;

    private const string DeepCleanWorstCase =
        "The PC restarts twice, once into Safe Mode with a basic display. Every NVIDIA driver, device, driver package, " +
        "service, folder and registry key is removed first; if the final install fails, Windows runs on its basic display " +
        "driver (low resolution, no games) until a driver is installed.";

    private const string DeepCleanRecovery =
        "Roll Back Driver is no longer available — recovery is the restore point, or running ApexRig's Driver tab again.";

    /// <summary>Reads the last deep clean's state file (if any): an unfinished one gets the banner, a finished one its result
    /// (shown once: the state file is deleted afterwards).</summary>
    private void CheckDeepCleanState()
    {
        _dcStatePath = null;
        DeepCleanBanner = null;
        HasUnfinishedDeepClean = CanFinishDeepClean = CanAbandonDeepClean = false;
        if (_deep is null || _settings.Current.DeepCleanFolder is not { Length: > 0 } folder) return;

        string path;
        try
        {
            path = Path.Combine(folder, DeepCleanStateFile.FileName);
            if (!File.Exists(path)) return;
        }
        catch (ArgumentException) { return; }
        _dcStatePath = path;

        var state = DeepCleanStateFile.Read(path, out var error, _deep.InstalledExe);
        if (state is null)
        {
            HasUnfinishedDeepClean = CanAbandonDeepClean = true;
            DeepCleanBanner = $"An earlier deep clean left a state file ApexRig can't use: {error} Abandon removes it, makes sure " +
                              "Windows starts normally and removes the deep-clean service.";
            return;
        }
        if (state.Stage is DeepCleanStage.Done or DeepCleanStage.Failed)
        {
            ShowDeepCleanResult(state, path);
            return;
        }

        HasUnfinishedDeepClean = true;
        var running = false;
        try { running = _deep.ServiceRunning(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var when = state.UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        if (running)
        {
            DeepCleanBanner = $"The deep clean for NVIDIA driver {state.ReleaseVersion} is still running in the background " +
                              $"({StageText(state.Stage)}). Open this tab again in a few minutes to see the result.";
            return;
        }
        CanFinishDeepClean = CanAbandonDeepClean = true;
        DeepCleanBanner = $"A deep clean for NVIDIA driver {state.ReleaseVersion} didn't finish (last step: {StageText(state.Stage)}, {when}). " +
                          "Finish runs the remaining steps now and installs the driver; Abandon stops it, makes sure Windows starts " +
                          "normally and removes the deep-clean service." + (state.Message is { } m ? " " + m : "");
    }

    private static string StageText(DeepCleanStage stage) => stage switch
    {
        DeepCleanStage.Staged => "prepared, waiting for the restart into Safe Mode",
        DeepCleanStage.SafeModeStarted => "started",
        DeepCleanStage.PackagesRemoved => "NVIDIA's packages removed",
        DeepCleanStage.DevicesRemoved => "NVIDIA devices removed",
        DeepCleanStage.DriverStoreCleaned => "NVIDIA driver packages deleted",
        DeepCleanStage.LeftoversRemoved => "NVIDIA leftovers removed",
        DeepCleanStage.Installing => "installing the driver",
        _ => stage.ToString(),
    };

    [RelayCommand(CanExecute = nameof(CanFinishDeepClean))]
    private async Task FinishDeepClean()
    {
        if (_deep is null || _dcStatePath is null || IsRunning) return;
        if (!await _dialogs.Ask("Finish the deep clean now?",
                "ApexRig removes what's left of the old NVIDIA driver and installs the new one, without restarting. The screen goes " +
                "black for a few seconds and may run at a low resolution until the install finishes. " + DeepCleanRecovery,
                "Finish now"))
            return;

        var path = _dcStatePath;
        _ui = SynchronizationContext.Current;
        IsRunning = true;
        CanFinishDeepClean = CanAbandonDeepClean = false;
        ResultText = "";
        ResultIsError = ResultIsSuccess = false;
        DeepCleanBanner = "Finishing the deep clean…";
        var runner = _deep.Runner();
        runner.Diagnostic += m => OnProgress(DriverStep.DeepClean, m);
        try { await Task.Run(() => runner.RunAsync(path, CancellationToken.None)); }
        catch (Exception ex)
        {
            AppendLog($"Deep clean failed: {ex.Message}");
        }
        finally { IsRunning = false; }

        var state = DeepCleanStateFile.Read(path, out _, _deep.InstalledExe);
        if (state is { Stage: DeepCleanStage.Done or DeepCleanStage.Failed })
        {
            ShowDeepCleanResult(state, path);
            if (state.Stage == DeepCleanStage.Done) await _state.RefreshAsync();   // History shows the install note
        }
        else CheckDeepCleanState();   // still unfinished: the banner again (with the runner's message)
    }

    [RelayCommand(CanExecute = nameof(CanAbandonDeepClean))]
    private async Task AbandonDeepClean()
    {
        if (_deep is null || _dcStatePath is null || IsRunning) return;
        if (!await _dialogs.Ask("Abandon the deep clean?",
                "ApexRig makes sure Windows starts normally and removes the deep-clean service; nothing more is removed or " +
                "installed. If the deep clean already removed NVIDIA's drivers, Windows stays on its basic display driver " +
                "(low resolution, no games) until a driver is installed: use this tab to install one.",
                "Abandon"))
            return;
        var path = _dcStatePath;
        var state = DeepCleanStateFile.Read(path, out _, _deep.InstalledExe);
        try
        {
            _deep.SafeBoot.Clear();
            _deep.Service.Unregister();
        }
        catch (Exception ex)   // includes a Windows tool that couldn't even start (Win32Exception)
        {
            ResultText = $"The deep clean couldn't be abandoned: {ex.Message} {DeepCleanPreflight.LeaveSafeMode}";
            ResultIsError = true;
            ResultIsSuccess = false;
            return;
        }
        if (state is not null && MergePortableJournal(state, clearHistory: false) is { } problem)
        {
            ResultText = $"The deep clean is abandoned: Windows starts normally and the deep-clean service is removed. {problem}";
            ResultIsError = true;
            ResultIsSuccess = false;
            return;   // the state stays, so the merge is tried again
        }
        TryDelete(path);
        if (state is not null && _deep.Portable && IsInside(state.StagedExe, state.WorkFolder)) TryDelete(state.StagedExe);
        AppendLog("Deep clean abandoned: Windows starts normally and the deep-clean service is removed.");
        CheckDeepCleanState();
    }

    /// <summary>
    /// A finished deep clean's result. Shown once: the state file is deleted, but only after its journal is safely in
    /// History (otherwise it is kept and the merge is tried again the next time).
    /// </summary>
    private void ShowDeepCleanResult(DeepCleanState state, string path)
    {
        var ok = state.Stage == DeepCleanStage.Done;
        var problem = MergePortableJournal(state, clearHistory: ok);
        ResultText = (state.Message ?? (ok ? $"NVIDIA driver {state.ReleaseVersion} is installed after a deep clean." : "The deep clean stopped.")) +
                     (problem is null ? "" : " " + problem);
        ResultIsSuccess = ok;
        ResultIsError = !ok;
        if (problem is null) TryDelete(path);
        DeepCleanBanner = null;
        HasUnfinishedDeepClean = CanFinishDeepClean = CanAbandonDeepClean = false;
        _dcStatePath = null;
    }

    /// <summary>
    /// A portable copy's service journaled beside the state (<see cref="DeepCleanServiceHost.PortableJournalName"/>): its
    /// entries go into ApexRig's journal (skipping ones already there, so a retry after a partial merge adds only the rest),
    /// then the file is deleted. A portable build's History is then cleared of NVIDIA changes as an installed build's
    /// service already did (the service couldn't reach this journal).
    /// </summary>
    /// <returns>null when done; otherwise what to tell the user (the state must then be kept for a retry).</returns>
    private string? MergePortableJournal(DeepCleanState state, bool clearHistory)
    {
        if (_deep is null) return null;
        var file = Path.Combine(state.WorkFolder, DeepCleanServiceHost.PortableJournalName);
        IReadOnlyList<JournalEntry> merged = [];
        try
        {
            if (File.Exists(file))
            {
                var have = _deep.Journal.ReadAll().Entries.Select(Key).ToHashSet();
                merged = new FileJournal(file).ReadAll().Entries;
                foreach (var e in merged.Where(e => !have.Contains(Key(e))))
                    _deep.Journal.Append(e);
            }
            if (clearHistory && _deep.Portable
                && !merged.Any(e => e.Kind == JournalKind.BatchStarted && e.Detail == NvidiaHistory.ClearedDetail))
                NvidiaHistory.ClearProfileChanges(_deep.Journal, _deep.Time);
            if (File.Exists(file)) File.Delete(file);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                       or InvalidOperationException)
        {
            AppendLog($"The deep clean's journal couldn't be merged into History: {ex.Message}");
            return $"Its steps couldn't be added to History yet ({ex.Message}); ApexRig tries again the next time this tab opens.";
        }

        static (Guid, JournalKind, DateTimeOffset, string?, int?, string?) Key(JournalEntry e) =>
            (e.BatchId, e.Kind, e.At, e.TweakId, e.ActionIndex, e.Detail);
    }

    private static bool IsInside(string file, string folder)
    {
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [ObservableProperty] public partial bool IsAdvanced { get; private set; }
    [ObservableProperty] public partial bool ResultIsSuccess { get; private set; }

    partial void OnIsAdvancedChanged(bool value) => UpdateCanBuild();

    /// <remarks>Not while an earlier deep clean is unfinished (its service may still be registered): finish or abandon it first.</remarks>
    private void UpdateCanBuild() => CanBuild = IsAdvanced && IsAvailable && SelectedRelease is not null && HasEnoughSpace && !IsRunning
                                                && !HasUnfinishedDeepClean;

    partial void OnIsRunningChanged(bool value)
    {
        UpdateCanBuild();
        OnPropertyChanged(nameof(CanDeepClean));
    }

    [RelayCommand]
    private async Task Build()
    {
        if (!CanBuild || SelectedRelease is null) return;
        var plan = new DriverPlan(SelectedRelease.Release, PlanKeep(), Path.Combine(WorkFolder, SelectedRelease.Version), RestorePointChoice.Default,
            InstallType, DeepClean: DeepClean && CanDeepClean);
        CanFallback = false;
        await Run(plan, fallback: false);
    }

    [RelayCommand]
    private async Task Fallback()
    {
        if (!CanFallback || _lastPlan is null || IsRunning) return;
        CanFallback = false;
        // The fallback is a normal clean install of the full package (a deep clean installs the slimmed one).
        await Run(_lastPlan with { RestorePoint = RestorePointChoice.Default, DeepClean = false, SuspendBitLocker = false }, fallback: true);
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task DeleteWorkFolder()
    {
        if (_lastPlan is null || IsRunning) return;
        var folder = _lastPlan.WorkFolder;
        if (!await _files.Confirm("Delete the driver download?", $"This deletes {folder} (the downloaded package and its extracted files).")) return;
        try
        {
            await Task.Run(() => { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); });
            CanDeleteWorkFolder = false;
            AppendLog($"Deleted {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog($"Couldn't delete {folder}: {ex.Message}"); }
    }

    private async Task Run(DriverPlan plan, bool fallback)
    {
        if (!await _dialogs.ConfirmCritical([CriticalTweak(plan, fallback)])) return;
        if (plan.DeepClean)
        {
            if (await AskBitLocker() is not { } suspend) return;
            plan = plan with { SuspendBitLocker = suspend };
            _settings.Update(s => s with { DeepCleanFolder = plan.WorkFolder });   // its state is looked for here at the next start
        }

        _lastPlan = plan;
        _ui = SynchronizationContext.Current;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        ResultText = "";
        ResultIsError = false;
        ResultIsSuccess = false;
        CanDeleteWorkFolder = false;
        try
        {
            while (true)
            {
                ResetSteps(fallback);
                var current = plan;
                var token = _cts.Token;
                var result = await Task.Run(() => fallback ? _pipeline.RunFallbackAsync(current, token) : _pipeline.RunAsync(current, token));
                if (result.RestorePointBlocked is { } rp)
                {
                    var choice = await _dialogs.ResolveRestorePointBlocked(rp);
                    if (choice is null) { Finish(result); return; }
                    plan = plan with { RestorePoint = choice.Value };
                    continue;
                }
                Finish(result);
                CanFallback = result.OfferFallback && !fallback;
                if (result.Success) await _state.RefreshAsync();   // History shows the install note
                return;
            }
        }
        finally
        {
            IsRunning = false;
            CanDeleteWorkFolder = true;   // even after a failure the download can be removed (a missing folder is fine)
            _cts.Dispose();
            _cts = null;
            // A launch whose undo had to keep the service and state (Safe Mode couldn't be switched off): the banner and its
            // Abandon button now, not only at the next start.
            if (plan.DeepClean) CheckDeepCleanState();
        }
    }

    /// <summary>Asked before the run (not half-way through it): only when Windows' drive is BitLocker-protected.</summary>
    /// <returns>Whether to suspend BitLocker; null cancels the deep clean (declined, or the status couldn't be read).</returns>
    private async Task<bool?> AskBitLocker()
    {
        var drive = DeepCleanPreflight.SystemDrive;
        bool on;
        try { on = _deep!.BitLocker.IsProtected(drive); }
        catch (Exception ex)   // includes WMI/COM failures (Win32Exception, ManagementException)
        {
            ResultText = $"BitLocker's status couldn't be read ({ex.Message}), so the deep clean didn't start. Nothing was changed.";
            ResultIsError = true;
            ResultIsSuccess = false;
            return null;
        }
        if (!on) return false;
        var yes = await _dialogs.Ask("Suspend BitLocker for the deep clean?",
            $"BitLocker protects {drive}. The deep clean restarts twice (once into Safe Mode), so BitLocker protection is suspended for " +
            $"those {DeepCleanPreflight.BitLockerRestarts} restarts (manage-bde -protectors -disable {drive} -RebootCount " +
            $"{DeepCleanPreflight.BitLockerRestarts}) and turns itself back on afterwards. Keep your BitLocker recovery key at hand anyway. " +
            "Declining cancels the deep clean; nothing is changed. " + DeepCleanPreflight.LeaveSafeMode,
            "Suspend and continue");
        return yes ? true : null;
    }

    private void Finish(DriverResult result)
    {
        ResultText = result.Message;
        ResultIsError = !result.Success;
        ResultIsSuccess = result.Success;
    }

    private void ResetSteps(bool fallback)
    {
        Steps.Clear();
        var clean = (_lastPlan?.InstallType ?? InstallType) == DriverInstallType.Clean;
        var deep = _lastPlan?.DeepClean == true;
        foreach (var (step, title) in StepTitles.Where(s =>
                     (fallback ? s.Step is not (DriverStep.Strip or DriverStep.Validate) : s.Step != DriverStep.Uninstall)
                     && (clean || s.Step is not (DriverStep.RemoveOld or DriverStep.ClearCaches))
                     && (deep ? s.Step <= DriverStep.RestorePoint || s.Step == DriverStep.DeepClean : s.Step != DriverStep.DeepClean)))
            Steps.Add(new DriverStepRow(step, title));
    }

    private static readonly (DriverStep Step, string Title)[] StepTitles =
    [
        (DriverStep.CheckSpace, "Check free space"),
        (DriverStep.Download, "Download from NVIDIA"),
        (DriverStep.Verify, "Check NVIDIA's signature"),
        (DriverStep.Extract, "Extract"),
        (DriverStep.Strip, "Remove unchecked components"),
        (DriverStep.Validate, "Check the slimmed package"),
        (DriverStep.RestorePoint, "Create a restore point"),
        (DriverStep.RemoveOld, "Remove old NVIDIA extras"),
        (DriverStep.Reverify, "Re-check the installer's signature"),
        (DriverStep.Install, "Install"),
        (DriverStep.Uninstall, "Remove unchecked components"),
        (DriverStep.ClearCaches, "Clear shader caches"),
        (DriverStep.DeepClean, "Prepare the deep clean and restart into Safe Mode"),
    ];

    private void OnProgress(DriverStep step, string text)
    {
        if (_ui is not null && SynchronizationContext.Current != _ui) _ui.Post(_ => Apply(step, text), null);
        else Apply(step, text);
    }

    private void Apply(DriverStep step, string text)
    {
        // Download percentages update the row only; everything else also goes to the log.
        if (!(step == DriverStep.Download && text.EndsWith('%')) || text is "0%" or "50%" or "100%") AppendLog(text);
        switch (step)
        {
            case DriverStep.Done:
                foreach (var s in Steps.Where(s => s.State == StepState.Running)) s.State = StepState.Done;
                break;
            case DriverStep.Failed or DriverStep.Cancelled:
                foreach (var s in Steps.Where(s => s.State == StepState.Running))
                    s.State = step == DriverStep.Failed ? StepState.Failed : StepState.Cancelled;
                break;
            default:
                foreach (var s in Steps.Where(s => s.State == StepState.Running && s.Step != step)) s.State = StepState.Done;
                if (Steps.FirstOrDefault(s => s.Step == step) is { } row) { row.State = StepState.Running; row.Detail = text; }
                break;
        }
    }

    private void AppendLog(string line)
    {
        _log.Append(CultureInfo.CurrentCulture, $"[{DateTime.Now:HH:mm:ss}] {line}").AppendLine();
        if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars);
        Log = _log.ToString();
    }

    /// <summary>The install described as a Critical change, so it goes through the same hold-to-confirm dialog as tweaks.</summary>
    private TweakDefinition CriticalTweak(DriverPlan plan, bool fallback)
    {
        if (plan.DeepClean)
            return new TweakDefinition(
                "nvidia.driver.deepclean", $"Deep clean, then install NVIDIA driver {plan.Release.Version}", "NVIDIA", null, [], Tier.Critical,
                Evidence.Reported, Reversibility.NeedsInternet, RestartKind.Reboot,
                "Removes every NVIDIA driver in Safe Mode, then installs NVIDIA's package (slimmed as chosen) in normal Windows.", "", [
                    new BreakItem("Restarts", DeepCleanWorstCase + " Save your work first."),
                    new BreakItem("Roll back", DeepCleanRecovery),
                    new BreakItem("Safe Mode", DeepCleanPreflight.LeaveSafeMode),
                ], [], [], [], new AppliesTo(0, null, null, []),
                "The restore point made first, or ApexRig's Driver tab again. " + DeepCleanPreflight.LeaveSafeMode,
                [], []);

        var removed = Components.Where(c => !c.IsOn).Select(c => c.Title).ToList();
        var how = fallback
            ? "Installs the full NVIDIA package, then removes: "
            : "Installs NVIDIA's package without: ";
        var breaks = new List<BreakItem>
        {
            new("Graphics driver", "Replaces your graphics driver. The screen goes black for a few seconds while it installs; " +
                                   "if the new driver fails, Windows may fall back to a basic display driver."),
        };
        if (plan.InstallType == DriverInstallType.Clean)
        {
            // The same list the pipeline's RemoveOld step works from.
            var installed = InstalledPackages();
            var old = installed is null ? null : DriverBuildPipeline.PackagesToRemove(installed, plan.Keep);
            if (old is null)
                breaks.Add(new BreakItem("Uninstalled first", "Every installed NVIDIA extra you didn't keep (ApexRig couldn't list them just now)."));
            else if (old.Count > 0)
                breaks.Add(new BreakItem("Uninstalled first", string.Join(", ", old.Select(TitleOf)) + "."));
            breaks.Add(new BreakItem("NVIDIA settings", "All NVIDIA 3D/profile settings (yours and ApexRig's) return to NVIDIA's " +
                                                        "defaults, and NVIDIA's shader caches are cleared (games rebuild them)."));
        }
        return new TweakDefinition(
            "nvidia.driver.install", $"Install NVIDIA driver {plan.Release.Version}", "NVIDIA", null, [], Tier.Critical,
            Evidence.Reported, Reversibility.NeedsInternet, RestartKind.None,
            how + (removed.Count == 0 ? "nothing" : string.Join(", ", removed)), "", breaks, [], [], [], new AppliesTo(0, null, null, []),
            "Device Manager → Display adapters → your NVIDIA GPU → Properties → Driver → Roll Back Driver, or restore the point made first.",
            [], []);
    }
}
