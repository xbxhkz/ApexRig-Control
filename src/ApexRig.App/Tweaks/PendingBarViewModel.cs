using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Tweaks;

/// <summary>The "Pending changes" bar: what Apply would do, before anything touches the system.</summary>
public sealed partial class PendingBarViewModel : ObservableObject
{
    private readonly CatalogState _state;
    private readonly ChangeSet _set;
    private readonly SettingsStore _settings;

    public PendingBarViewModel(CatalogState state, ChangeSet set, SettingsStore settings, Func<Task> runApply)
    {
        _state = state;
        _set = set;
        _settings = settings;
        ApplyCommand = new AsyncRelayCommand(runApply, () => CanApply);
        DiscardCommand = new RelayCommand(set.Clear);
        ReviewCommand = new RelayCommand(() => ReviewRequested?.Invoke(this, EventArgs.Empty));
        set.Changed += (_, _) => Update();
        state.Refreshed += (_, _) => Update();
        settings.Changed += (_, _) => Update();
        Update();
    }

    public IAsyncRelayCommand ApplyCommand { get; }
    public IRelayCommand DiscardCommand { get; }
    public IRelayCommand ReviewCommand { get; }

    /// <summary>Raised by Review; the shell shows the Tweaks page filtered to pending changes.</summary>
    public event EventHandler? ReviewRequested;

    [ObservableProperty] public partial int Count { get; private set; }
    [ObservableProperty] public partial Tier HighestTier { get; private set; }
    [ObservableProperty] public partial RestartKind Restart { get; private set; }
    [ObservableProperty] public partial bool IsVisible { get; private set; }
    [ObservableProperty] public partial bool CanApply { get; private set; }
    [ObservableProperty] public partial int HiddenAdvancedCount { get; private set; }
    [ObservableProperty] public partial string HiddenText { get; private set; } = "";
    [ObservableProperty] public partial string BlockingText { get; private set; } = "";
    [ObservableProperty] public partial string SummaryText { get; private set; } = "";

    private void Update()
    {
        var plan = _state.CreatePlanner().Plan(_set);
        Count = _set.Items.Count;
        IsVisible = Count > 0;
        HighestTier = plan.HighestTier;
        Restart = plan.Restart;
        CanApply = plan.CanExecute;
        BlockingText = string.Join(" · ", plan.Blocking.Select(b => b.Message));

        HiddenAdvancedCount = _settings.Current.AdvancedMode ? 0
            : _set.Items.Keys.Count(id => _state.Catalog.Find(id) is { Tier: not Tier.Safe });
        HiddenText = HiddenAdvancedCount switch
        {
            0 => "",
            1 => "+1 hidden advanced change",
            var n => $"+{n} hidden advanced changes",
        };

        var added = plan.Changes.Count(c => c.AddedAsDependency);
        SummaryText = $"{Count} pending change{(Count == 1 ? "" : "s")}"
                      + (added > 0 ? $" (+{added} required)" : "")
                      + Restart switch
                      {
                          RestartKind.Reboot => " · restart needed",
                          RestartKind.SignOut => " · sign-out needed",
                          RestartKind.Explorer => " · Explorer will restart",
                          _ => "",
                      };
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
