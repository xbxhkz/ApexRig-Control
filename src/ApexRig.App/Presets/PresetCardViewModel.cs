using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Presets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Presets;

public sealed record PresetItem(string Title, TweakState State)
{
    public bool IsApplied => State == TweakState.Applied;
    public string StateText => State switch
    {
        TweakState.Applied => "Applied",
        TweakState.Partial => "Partly applied",
        TweakState.NotApplicable => "Not applicable here",
        _ => "Not applied",
    };
}

/// <summary>One preset card: progress, contents, and its commands (wired by <see cref="PresetsViewModel"/>).</summary>
public sealed partial class PresetCardViewModel : ObservableObject
{
    private readonly Func<PresetCardViewModel, Task> _apply;

    public PresetCardViewModel(PresetDefinition preset, Func<PresetCardViewModel, Task> apply,
        Func<PresetCardViewModel, Task>? export = null, Func<PresetCardViewModel, Task>? delete = null)
    {
        Preset = preset;
        _apply = apply;
        ApplyCommand = new AsyncRelayCommand(() => _apply(this), () => !IsFullyApplied && Progress.Total > Progress.NotApplicable);
        ExportCommand = new AsyncRelayCommand(() => export?.Invoke(this) ?? Task.CompletedTask);
        DeleteCommand = new AsyncRelayCommand(() => delete?.Invoke(this) ?? Task.CompletedTask);
        Progress = new PresetProgress(0, 0, 0, Tier.Safe, RestartKind.None);
    }

    public PresetDefinition Preset { get; }
    public bool IsUser => !Preset.BuiltIn;

    public IAsyncRelayCommand ApplyCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFullyApplied), nameof(ProgressText), nameof(ProgressFraction), nameof(TierText),
        nameof(Tier), nameof(NeedsRestart))]
    public partial PresetProgress Progress { get; private set; }

    [ObservableProperty] public partial IReadOnlyList<PresetItem> Contents { get; private set; } = [];
    [ObservableProperty] public partial bool IsExpanded { get; set; }

    public bool IsFullyApplied => Progress.IsFullyApplied;
    public Tier Tier => Progress.HighestTier;
    public string TierText => Progress.HighestTier.ToString();
    public bool NeedsRestart => Progress.Restart is RestartKind.Reboot or RestartKind.SignOut;
    public double ProgressFraction => Progress.Total == 0 ? 0 : (double)Progress.Applied / Progress.Total;
    public string ProgressText => IsFullyApplied ? "Fully applied ✓" : $"{Progress.Applied} of {Progress.Total} applied";
    public string CountText => $"{Preset.TweakIds.Count} tweak{(Preset.TweakIds.Count == 1 ? "" : "s")}";

    public void Update(TweakCatalog catalog, IReadOnlyDictionary<string, TweakStatus> status)
    {
        Progress = PresetStaging.Progress(Preset, catalog, status);
        Contents = Preset.TweakIds.Select(catalog.Find).OfType<TweakDefinition>()
            .Select(t => new PresetItem(t.Title, status.TryGetValue(t.Id, out var s) ? s.State : TweakState.NotApplied))
            .ToList();
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
