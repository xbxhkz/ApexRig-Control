using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.NvidiaDriver;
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
    private readonly NvidiaGpu? _gpu;
    private readonly Dictionary<string, ComponentInfo> _reference;
    private readonly HashSet<string> _wanted = new(StringComparer.Ordinal);
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;
    private DriverPlan? _lastPlan;
    private SynchronizationContext? _ui;

    public DriverViewModel(CatalogState state, IGpuInfo gpu, IDriverCatalog catalog, IDriverBuildPipeline pipeline,
        IDeviceInventory devices, ILiveConditions conditions, IDiskSpace disk, SettingsStore settings, IDialogService dialogs,
        IFileDialogs files)
    {
        _state = state;
        _catalog = catalog;
        _pipeline = pipeline;
        _disk = disk;
        _dialogs = dialogs;
        _files = files;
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
    }

    [ObservableProperty] public partial bool IsAdvanced { get; private set; }
    [ObservableProperty] public partial bool ResultIsSuccess { get; private set; }

    partial void OnIsAdvancedChanged(bool value) => UpdateCanBuild();

    private void UpdateCanBuild() => CanBuild = IsAdvanced && IsAvailable && SelectedRelease is not null && HasEnoughSpace && !IsRunning;

    partial void OnIsRunningChanged(bool value) => UpdateCanBuild();

    [RelayCommand]
    private async Task Build()
    {
        if (!CanBuild || SelectedRelease is null) return;
        var plan = new DriverPlan(SelectedRelease.Release, Keep, Path.Combine(WorkFolder, SelectedRelease.Version), RestorePointChoice.Default,
            InstallType);
        CanFallback = false;
        await Run(plan, fallback: false);
    }

    [RelayCommand]
    private async Task Fallback()
    {
        if (!CanFallback || _lastPlan is null || IsRunning) return;
        CanFallback = false;
        await Run(_lastPlan with { RestorePoint = RestorePointChoice.Default }, fallback: true);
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
        }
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
        foreach (var (step, title) in StepTitles.Where(s =>
                     (fallback ? s.Step is not (DriverStep.Strip or DriverStep.Validate) : s.Step != DriverStep.Uninstall)
                     && (clean || s.Step is not (DriverStep.RemoveOld or DriverStep.ClearCaches))))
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
        var removed = Components.Where(c => !c.IsOn).Select(c => c.Title).ToList();
        var how = fallback
            ? "Installs the full NVIDIA package, then removes: "
            : "Installs NVIDIA's package without: ";
        return new TweakDefinition(
            "nvidia.driver.install", $"Install NVIDIA driver {plan.Release.Version}", "NVIDIA", null, [], Tier.Critical,
            Evidence.Reported, Reversibility.NeedsInternet, RestartKind.None,
            how + (removed.Count == 0 ? "nothing" : string.Join(", ", removed)), "", [
                new BreakItem("Graphics driver", "Replaces your graphics driver. The screen goes black for a few seconds while it installs; " +
                                                 "if the new driver fails, Windows may fall back to a basic display driver."),
            ], [], [], [], new AppliesTo(0, null, null, []),
            "Device Manager → Display adapters → your NVIDIA GPU → Properties → Driver → Roll Back Driver, or restore the point made first.",
            [], []);
    }
}
