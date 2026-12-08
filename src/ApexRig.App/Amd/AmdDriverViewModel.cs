using System.Globalization;
using System.Net.Http;
using System.Text;
using ApexRig.App.Apply;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.AmdDriver;
using ApexRig.Core.Catalog;
using ApexRig.Core.NvidiaDriver;
using ApexRig.Core.NvidiaDriver.DeepClean;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Amd;

/// <summary>
/// AMD page → Driver tab: find AMD's newest package (or use one the user downloaded), check it's AMD's and fits the card,
/// then open AMD's own installer — or, once the build switch is on, install the driver with pnputil (driver only, clean,
/// or deep clean). Every change goes through the same Critical confirmation and restore-point handling as tweaks.
/// </summary>
public sealed partial class AmdDriverViewModel : ObservableObject
{
    public const string FolderName = "ApexRig-AmdDriver";
    public const string NotFound = "Couldn't find the driver on AMD's site. Download it from amd.com and use 'Use a file I downloaded'.";
    public const string AdlxMissing =
        "This package doesn't include AMD's settings library (ADLX). After a driver-only install ApexRig's Curated AMD settings stay " +
        "unavailable until AMD Software is installed; AMD's installer includes it.";
    private const int MaxLogChars = 64 * 1024;

    private readonly IAmdDriverLookup _lookup;
    private readonly IAmdDriverPipeline _pipeline;
    private readonly IDiskSpace _disk;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _files;
    private readonly CatalogState _state;
    private readonly DeepCleanLaunch? _deepClean;
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cts;
    private bool _lookedUp;

    public AmdDriverViewModel(IAmdCardInfo cards, IAmdSettings amd, IAmdDriverLookup lookup, IAmdDriverPipeline pipeline, IDiskSpace disk,
        IDialogService dialogs, IFileDialogs files, CatalogState state, bool? installEnabled = null, DeepCleanLaunch? deepClean = null)
    {
        _lookup = lookup;
        _pipeline = pipeline;
        _disk = disk;
        _dialogs = dialogs;
        _files = files;
        _state = state;
        _deepClean = deepClean;
        AllCards = Safe(cards.All);
        Card = AmdCards.Choose(AllCards, amd.IsAvailable ? amd.GpuName : null);
        IsAvailable = Card is not null;
        CardName = Card?.Name ?? "No AMD graphics card found";
        InstalledVersion = Card?.DriverVersion ?? "unknown";
        InstallEnabled = installEnabled ?? AmdDriverSwitch.InstallEnabled;
        InstallWarning = InstallEnabled ? null : AmdDriverSwitch.OffMessage;
        DeepCleanAvailable = InstallEnabled && deepClean is not null && (installEnabled is not null || AmdDriverSwitch.DeepCleanEnabled);
        WorkFolder = DefaultWorkFolder();
        pipeline.Progress += (step, text) => AppendLog($"{step}: {text}");

        static IReadOnlyList<AmdCard> Safe(Func<IReadOnlyList<AmdCard>> all)
        {
            try { return all(); }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException) { return []; }
        }
    }

    /// <summary>The Driver tab was opened: AMD's site is asked once per session (like NVIDIA's lookup).</summary>
    public void TabOpened()
    {
        if (_lookedUp || !IsAvailable || IsLoading) return;
        FindNewestCommand.Execute(null);
    }

    // ---- Card and release ----
    public IReadOnlyList<AmdCard> AllCards { get; }
    public AmdCard? Card { get; }
    public bool IsAvailable { get; }
    public string CardName { get; }
    public string InstalledVersion { get; }

    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PrepareCommand))] public partial AmdRelease? Release { get; private set; }
    [ObservableProperty] public partial string ReleaseStatus { get; private set; } = "";

    [RelayCommand]
    private async Task FindNewest()
    {
        if (!IsAvailable || IsLoading) return;
        _lookedUp = true;
        IsLoading = true;
        ReleaseStatus = "Asking AMD's site for the newest driver…";
        try
        {
            Release = await _lookup.NewestAsync(CancellationToken.None);
            ReleaseStatus = Release is null ? NotFound : $"AMD Software: Adrenalin Edition {Release.Version}";
        }
        finally { IsLoading = false; }
    }

    // ---- Working folder ----
    [ObservableProperty] public partial string WorkFolder { get; set; } = "";
    [ObservableProperty] public partial string FreeSpaceText { get; private set; } = "";

    partial void OnWorkFolderChanged(string value)
    {
        long free;
        try { free = _disk.FreeBytes(value); }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { free = 0; }
        FreeSpaceText = $"{free / (1024.0 * 1024 * 1024):0.0} GB free" + (free >= AmdDriverPipeline.MinFreeBytes ? "" : " — at least 6 GB is needed");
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
        // Always a dedicated subfolder: it is made admin-only.
        WorkFolder = Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar)).Equals(FolderName, StringComparison.OrdinalIgnoreCase)
            ? picked
            : Path.Combine(picked, FolderName);
    }

    // ---- Prepare ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand), nameof(UseLocalFileCommand), nameof(OpenAmdInstallerCommand),
        nameof(InstallDriverOnlyCommand), nameof(InstallCleanCommand), nameof(DeepCleanCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenAmdInstallerCommand), nameof(InstallDriverOnlyCommand), nameof(InstallCleanCommand),
        nameof(DeepCleanCommand))]
    public partial AmdPrepared? Prepared { get; private set; }

    [ObservableProperty] public partial string ComparisonText { get; private set; } = "";
    [ObservableProperty] public partial string? DriverOnlyAdlxWarning { get; private set; }
    [ObservableProperty] public partial string Log { get; private set; } = "";
    [ObservableProperty] public partial string ResultText { get; private set; } = "";
    [ObservableProperty] public partial bool ResultIsError { get; private set; }
    [ObservableProperty] public partial bool ResultIsSuccess { get; private set; }

    public bool InstallEnabled { get; }
    /// <summary>The exact warning shown above the disabled install buttons while the build switch is off; null when on.</summary>
    public string? InstallWarning { get; }
    public bool DeepCleanAvailable { get; }

    private bool CanPrepare() => IsAvailable && Release is not null && !IsRunning;
    private bool CanUseLocal() => IsAvailable && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanPrepare))]
    private Task Prepare() => Release is { } r ? PrepareFrom(r, null, Path.Combine(WorkFolder, r.Version)) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanUseLocal))]
    private async Task UseLocalFile()
    {
        if (await _files.OpenExe() is not { } file) return;
        await PrepareFrom(null, file, Path.Combine(WorkFolder, "local"));
    }

    private async Task PrepareFrom(AmdRelease? release, string? file, string workFolder)
    {
        if (Card is null || IsRunning) return;
        Prepared = null;
        ComparisonText = "";
        DriverOnlyAdlxWarning = null;
        SetResult("", false);
        IsRunning = true;
        _cts = new CancellationTokenSource();
        try
        {
            var card = Card;
            var token = _cts.Token;
            var p = await Task.Run(() => _pipeline.PrepareAsync(release, file, card, workFolder, token));
            Prepared = p;
            ComparisonText = p.Comparison switch
            {
                DriverComparison.Newer => "Newer than yours",
                DriverComparison.Same => "Same as yours",
                DriverComparison.Older => "Older than yours",
                _ => "Couldn't compare it with yours",
            };
            DriverOnlyAdlxWarning = p.HasAdlx ? null : AdlxMissing;
            SetResult($"Ready: AMD driver {p.PackageVersion?.ToString() ?? "(unknown version)"} is AMD's and supports {card.Name}.", false);
        }
        catch (OperationCanceledException) { SetResult("Cancelled. Your current driver hasn't been changed.", true); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException
                                       or ArgumentException)
        {
            SetResult(ex.Message, true);
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
            _runFolder = workFolder;
            CanDeleteWorkFolder = true;   // even after a failure the download can be removed (a missing folder is fine)
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    // ---- Deleting the download (it's admin-only, so the user can't easily remove it themselves) ----
    private string? _runFolder;
    [ObservableProperty] public partial bool CanDeleteWorkFolder { get; private set; }

    [RelayCommand]
    private async Task DeleteWorkFolder()
    {
        if (_runFolder is not { } folder || IsRunning) return;
        if (File.Exists(Path.Combine(folder, DeepCleanStateFile.FileName)))
        {
            AppendLog($"Kept {folder}: a deep clean is using it.");
            return;
        }
        if (!await _files.Confirm("Delete the driver download?", $"This deletes {folder} (the downloaded package and its extracted files).")) return;
        try
        {
            await Task.Run(() => { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); });
            Prepared = null;
            ComparisonText = "";
            DriverOnlyAdlxWarning = null;
            CanDeleteWorkFolder = false;
            _runFolder = null;
            AppendLog($"Deleted {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog($"Couldn't delete {folder}: {ex.Message}"); }
    }

    // ---- Changes ----
    private bool CanOpen() => Prepared is { SetupExe.Length: > 0 } && !IsRunning;
    private bool CanInstall() => InstallEnabled && Prepared is not null && !IsRunning;
    private bool CanDeepClean() => CanInstall() && DeepCleanAvailable;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAmdInstaller() => Change("amd.driver.installer", "Open AMD's installer",
        "Runs AMD's own installer from the checked package; you pick its options.", RestartKind.None,
        (p, rp, ct) => _pipeline.OpenAmdInstallerAsync(p, rp, ct));

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task InstallDriverOnly() => Guarded(() => Change("amd.driver.install", "Install the AMD driver only",
        "Installs only the display driver from the package with Windows' pnputil (no AMD Software).", RestartKind.None,
        (p, rp, ct) => _pipeline.InstallAsync(p, clean: false, rp, ct)));

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task InstallClean() => Guarded(() => Change("amd.driver.install.clean", "Clean install of the AMD driver",
        "Removes this card's old AMD driver packages, then installs the display driver with pnputil.", RestartKind.None,
        (p, rp, ct) => _pipeline.InstallAsync(p, clean: true, rp, ct)));

    [RelayCommand(CanExecute = nameof(CanDeepClean))]
    private Task DeepClean() => Guarded(async () =>
    {
        if (_deepClean is null) return;
        var suspend = await _dialogs.Ask("Suspend BitLocker if it's on?",
            "The deep clean restarts twice (once into Safe Mode). If BitLocker protects Windows' drive it is suspended for those " +
            "restarts and turns itself back on afterwards. " + DeepCleanPreflight.LeaveSafeMode, "Continue");
        if (!suspend) return;
        await Change("amd.driver.deepclean", "Deep clean, then install the AMD driver",
            "Removes every AMD display driver in Safe Mode, then installs the package's display driver in normal Windows.", RestartKind.Reboot,
            (p, rp, ct) => _pipeline.DeepCleanAsync(p, AllCards, _deepClean, rp, suspend, ct));
    });

    /// <summary>The switch is checked here as well as in CanExecute: a command executed directly still changes nothing.</summary>
    private async Task Guarded(Func<Task> run)
    {
        if (!InstallEnabled)
        {
            SetResult(InstallWarning!, true);
            return;
        }
        await run();
    }

    private async Task Change(string id, string title, string summary, RestartKind restart,
        Func<AmdPrepared, RestorePointChoice, CancellationToken, Task<AmdDriverResult>> run)
    {
        if (Prepared is not { } p || IsRunning) return;
        if (!await _dialogs.ConfirmCritical([Critical(id, $"{title} {p.PackageVersion}", summary, restart)])) return;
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

    private static TweakDefinition Critical(string id, string title, string summary, RestartKind restart) =>
        new(id, title, "AMD", null, [], Tier.Critical, Evidence.Reported, Reversibility.NeedsInternet, restart, summary, "",
            [
                new BreakItem("Graphics driver", "Changes your graphics driver. The screen goes black for a few seconds; if the new driver " +
                                                 "fails, Windows falls back to its basic display driver."),
            ], [], [], [], new AppliesTo(0, null, null, []), AmdDriverPipeline.Recovery, [], []);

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
