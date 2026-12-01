using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Storage;
using ApexRig.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Pages;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly CatalogState _state;

    public DashboardViewModel(CatalogState state, WindowsInfo windows, UserContext user, DataPaths paths)
    {
        _state = state;
        WindowsText = $"Windows 11 {windows.DisplayVersion} (build {windows.Build}) · {windows.Edition}";
        UserText = user.User?.AccountName ?? "No signed-in user found — per-user tweaks are disabled";
        DataText = paths.IsPortable ? $"Portable — {paths.Root}" : $"Installed — {paths.Root}";
        state.Refreshed += (_, _) => Update();
        Update();
    }

    public string WindowsText { get; }
    public string UserText { get; }
    public string DataText { get; }

    [ObservableProperty] public partial int AppliedSafe { get; private set; }
    [ObservableProperty] public partial int AppliedAdvanced { get; private set; }
    [ObservableProperty] public partial int AppliedCritical { get; private set; }
    [ObservableProperty] public partial int TotalTweaks { get; private set; }
    [ObservableProperty] public partial bool HasIncompleteChanges { get; private set; }

    private void Update()
    {
        int Count(Tier tier) => _state.Catalog.Tweaks.Count(t =>
            t.Tier == tier && _state.Status.TryGetValue(t.Id, out var s) && s.State == TweakState.Applied);
        AppliedSafe = Count(Tier.Safe);
        AppliedAdvanced = Count(Tier.Advanced);
        AppliedCritical = Count(Tier.Critical);
        TotalTweaks = _state.Catalog.Tweaks.Count;
        HasIncompleteChanges = JournalQueries.IncompleteBatches(_state.Journal.Entries).Count > 0;
    }
}
