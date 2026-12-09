using System.Globalization;
using System.Text;
using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.Catalog;
using ApexRig.Core.IntelDriver;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Intel;

/// <summary>
/// Intel page → Driver tab. intel.com can't be read by ApexRig, so the tab opens the right Intel download page in the
/// browser; the user's downloaded file is then checked (Intel's signature, fits the GPU, version) and Intel's own
/// installer opened — or, once the build switch is on, the driver installed with pnputil. Every change goes through the
/// same Critical confirmation and restore-point handling as tweaks.
/// </summary>
public sealed partial class IntelDriverViewModel : ObservableObject
{
    public const string FolderName = "ApexRig-IntelDriver";
    private const int MaxLogChars = 64 * 1024;

    private readonly IIntelDriverPipeline _pipeline;
    private readonly IDiskSpace _disk;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _files;
    private readonly CatalogState _state;
    private readonly Action<Uri> _openPage;
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;

    /// <param name="isArc">Whether a hardware id is an Arc discrete GPU (<c>IntelArcDevices.IsArc</c>).</param>
    /// <param name="openPage">Opens a page in the user's browser (<see cref="BrowserLauncher.Open"/>).</param>
    public IntelDriverViewModel(IIntelGpuInfo gpus, IIntelSettings intel, Func<string, bool> isArc, string cpuName,
        IIntelDriverPipeline pipeline, IDiskSpace disk, IDialogService dialogs, IFileDialogs files, CatalogState state,
        Action<Uri> openPage, bool? installEnabled = null)
    {
        _pipeline = pipeline;
        _disk = disk;
        _dialogs = dialogs;
        _files = files;
        _state = state;
        _openPage = openPage;
        IReadOnlyList<IntelGpu> all;
        try { all = gpus.All(); }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException) { all = []; }
        Gpu = IntelGpus.Choose(all, intel.IsAvailable ? intel.AdapterName : null);
        IsAvailable = Gpu is not null;
        GpuName = Gpu?.Name ?? "No Intel graphics found";
        InstalledVersion = Gpu?.DriverVersion ?? "unknown";
        Family = IntelDriverPages.Family(Gpu is not null && isArc(Gpu.HardwareId), cpuName);
        FamilyText = IntelDriverPages.Describe(Family);
        InstallEnabled = installEnabled ?? IntelDriverSwitch.InstallEnabled;
        InstallWarning = InstallEnabled ? null : IntelDriverSwitch.OffMessage;
        WorkFolder = DefaultWorkFolder();
        pipeline.Progress += (step, text) => AppendLog($"{step}: {text}");
    }

    // ---- GPU and Intel's page ----
    public IntelGpu? Gpu { get; }
    public bool IsAvailable { get; }
    public string GpuName { get; }
    public string InstalledVersion { get; }
    public IntelDriverFamily Family { get; }
    public string FamilyText { get; }

    [RelayCommand]
    private void OpenDownloadPage()
    {
        var page = IntelDriverPages.Page(Family);
        try
        {
            _openPage(page);
            AppendLog($"Opened {page} in your browser. Download the driver, then use 'Use a file I downloaded'.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            AppendLog($"Couldn't open the browser ({ex.Message}). The page is {page}");
        }
    }

    // ---- Working folder ----
    [ObservableProperty] public partial string WorkFolder { get; set; } = "";
    [ObservableProperty] public partial string FreeSpaceText { get; private set; } = "";

    partial void OnWorkFolderChanged(string value)
    {
        long free;
        try { free = _disk.FreeBytes(value); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { free = 0; }
        FreeSpaceText = $"{free / (1024.0 * 1024 * 1024):0.0} GB free" + (free >= IntelDriverPipeline.MinFreeBytes ? "" : " — at least 4 GB is needed");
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
        var picked = await _files.PickFolder("Folder for checking the driver (needs about 4 GB)", WorkFolder);
        if (picked is null) return;
        // Always a dedicated subfolder: it is made admin-only.
        WorkFolder = Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar)).Equals(FolderName, StringComparison.OrdinalIgnoreCase)
            ? picked
            : Path.Combine(picked, FolderName);
    }

    // ---- Prepare ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseLocalFileCommand), nameof(OpenIntelInstallerCommand), nameof(InstallDriverOnlyCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenIntelInstallerCommand), nameof(InstallDriverOnlyCommand))]
    public partial IntelPrepared? Prepared { get; private set; }

    [ObservableProperty] public partial string ComparisonText { get; private set; } = "";
    [ObservableProperty] public partial string Log { get; private set; } = "";
    [ObservableProperty] public partial string ResultText { get; private set; } = "";
    [ObservableProperty] public partial bool ResultIsError { get; private set; }
    [ObservableProperty] public partial bool ResultIsSuccess { get; private set; }

    public bool InstallEnabled { get; }
    /// <summary>The exact warning shown above the disabled install button while the build switch is off; null when on.</summary>
    public string? InstallWarning { get; }

    private bool CanUseLocal() => IsAvailable && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanUseLocal))]
    private async Task UseLocalFile()
    {
        if (await _files.OpenExe() is not { } file) return;
        await PrepareFrom(file, Path.Combine(WorkFolder, "local"));
    }

    private async Task PrepareFrom(string file, string workFolder)
    {
        if (Gpu is null || IsRunning) return;
        Prepared = null;
        ComparisonText = "";
        SetResult("", false);
        IsRunning = true;
        _cts = new CancellationTokenSource();
        try
        {
            var gpu = Gpu;
            var token = _cts.Token;
            var p = await Task.Run(() => _pipeline.PrepareAsync(file, gpu, workFolder, token));
            Prepared = p;
            ComparisonText = p.Comparison switch
            {
                DriverComparison.Newer => "Newer than yours",
                DriverComparison.Same => "Same as yours",
                DriverComparison.Older => "Older than yours",
                _ => "Couldn't compare it with yours",
            };
            SetResult($"Ready: Intel driver {p.PackageVersion?.ToString() ?? "(unknown version)"} is Intel's and supports {gpu.Name}.", false);
        }
        catch (OperationCanceledException) { SetResult("Cancelled. Your current driver hasn't been changed.", true); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetResult(ex.Message, true);
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
            _runFolder = workFolder;
            CanDeleteWorkFolder = true;   // even after a failure the copy can be removed (a missing folder is fine)
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    // ---- Deleting the working folder (it's admin-only, so the user can't easily remove it themselves) ----
    private string? _runFolder;
    [ObservableProperty] public partial bool CanDeleteWorkFolder { get; private set; }

    [RelayCommand]
    private async Task DeleteWorkFolder()
    {
        if (_runFolder is not { } folder || IsRunning) return;
        if (!await _files.Confirm("Delete the checked driver files?", $"This deletes {folder} (ApexRig's copy of the package and its extracted files). " +
                                                                      "The file you downloaded is kept.")) return;
        try
        {
            await Task.Run(() => { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); });
            Prepared = null;
            ComparisonText = "";
            CanDeleteWorkFolder = false;
            _runFolder = null;
            AppendLog($"Deleted {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog($"Couldn't delete {folder}: {ex.Message}"); }
    }

    // ---- Changes ----
    private bool CanOpen() => Prepared is not null && !IsRunning;
    private bool CanInstall() => InstallEnabled && Prepared is not null && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenIntelInstaller() => Change("intel.driver.installer", "Open Intel's installer",
        "Runs Intel's own installer from the checked package; you pick its options.",
        (p, rp, ct) => _pipeline.OpenIntelInstallerAsync(p, rp, ct));

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallDriverOnly()
    {
        // The switch is checked here as well as in CanExecute: a command executed directly still changes nothing.
        if (!InstallEnabled)
        {
            SetResult(InstallWarning!, true);
            return;
        }
        await Change("intel.driver.install", "Install the Intel driver only",
            "Installs only the display driver from the package with Windows' pnputil (no Intel Graphics Software).",
            (p, rp, ct) => _pipeline.InstallAsync(p, rp, ct));
    }

    private async Task Change(string id, string title, string summary,
        Func<IntelPrepared, RestorePointChoice, CancellationToken, Task<IntelDriverResult>> run)
    {
        if (Prepared is not { } p || IsRunning) return;
        if (!await _dialogs.ConfirmCritical([Critical(id, $"{title} {p.PackageVersion}", summary)])) return;
        IsRunning = true;
        SetResult("", false);
        try
        {
            var rp = RestorePointChoice.Default;
            while (true)
            {
                var choice = rp;
                var r = await Task.Run(() => run(p, choice, CancellationToken.None));
                if (r.RestorePointBlocked is { } blocked)
                {
                    if (await _dialogs.ResolveRestorePointBlocked(blocked) is not { } next) { SetResult(r.Message, true); return; }
                    rp = next;
                    continue;
                }
                SetResult(r.Message, !r.Success);
                if (r.Success) await _state.RefreshAsync();   // History shows the change
                return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            SetResult(ex.Message, true);
        }
        finally { IsRunning = false; }
    }

    private static TweakDefinition Critical(string id, string title, string summary) =>
        new(id, title, "Intel", null, [], Tier.Critical, Evidence.Reported, Reversibility.NeedsInternet, RestartKind.None, summary, "",
            [
                new BreakItem("Graphics driver", "Changes your graphics driver. The screen goes black for a few seconds; if the new driver " +
                                                 "fails, Windows falls back to its basic display driver."),
            ], [], [], [], new AppliesTo(0, null, null, []), IntelDriverPipeline.Recovery, [], []);

    private void SetResult(string text, bool error)
    {
        ResultText = text;
        ResultIsError = error;
        ResultIsSuccess = text.Length > 0 && !error;
        if (text.Length > 0) AppendLog(text);
    }

    private void AppendLog(string line)
    {
        _log.Append(CultureInfo.CurrentCulture, $"[{DateTime.Now:HH:mm:ss}] {line}").AppendLine();
        if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars);
        Log = _log.ToString();
    }
}
