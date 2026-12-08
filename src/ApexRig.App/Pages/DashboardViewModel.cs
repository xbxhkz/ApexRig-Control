using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Journal;
using ApexRig.Core.Storage;
using ApexRig.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Pages;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly CatalogState _state;

    private readonly CheckState _checks;

    public DashboardViewModel(CatalogState state, WindowsInfo windows, UserContext user, DataPaths paths, UpdateService updates,
        CheckState checks)
    {
        _checks = checks;
        checks.Changed += (_, _) => UpdateCheckNote();
        Updates = updates;
        _state = state;
        WindowsText = $"Windows 11 {windows.DisplayVersion} (build {windows.Build}) · {windows.Edition}";
        UserText = user.User?.AccountName ?? "No signed-in user found — per-user tweaks are disabled";
        Greeting = GreetingFor(user.User?.AccountName);
        DataText = paths.IsPortable ? $"Portable — {paths.Root}" : $"Installed — {paths.Root}";
        state.Refreshed += (_, _) => Update();
        Update();
        UpdateCheckNote();
    }

    /// <summary>Raised by "Open" on the CPU check note: the shell opens Tweaks on that category.</summary>
    public event EventHandler<string>? OpenCategoryRequested;

    [ObservableProperty] public partial string? CheckNoteText { get; private set; }
    [ObservableProperty] public partial string? CheckNoteCategory { get; private set; }
    public bool HasCheckNote => CheckNoteText is not null;

    [RelayCommand]
    private void OpenCheck()
    {
        if (CheckNoteCategory is { } c) OpenCategoryRequested?.Invoke(this, c);
    }

    private void UpdateCheckNote()
    {
        var note = CheckNote.From(_checks.Visible);
        CheckNoteText = note?.Text;
        CheckNoteCategory = note?.Category;
        OnPropertyChanged(nameof(HasCheckNote));
    }

    /// <summary>"Hello, alex" from "PClex" or "alex@contoso.com"; "Hello" when unknown.</summary>
    public static string GreetingFor(string? account)
    {
        if (string.IsNullOrWhiteSpace(account)) return "Hello";
        var name = account[(account.LastIndexOf('\\') + 1)..];
        var at = name.IndexOf('@');
        if (at > 0) name = name[..at];
        return $"Hello, {name}";
    }

    public UpdateService Updates { get; }
    public string Greeting { get; }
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
        int Count(Tier tier) => _state.BaseCatalog.Tweaks.Count(t =>
            t.Tier == tier && _state.Status.TryGetValue(t.Id, out var s) && s.State == TweakState.Applied);
        AppliedSafe = Count(Tier.Safe);
        AppliedAdvanced = Count(Tier.Advanced);
        AppliedCritical = Count(Tier.Critical);
        TotalTweaks = _state.BaseCatalog.Tweaks.Count;
        HasIncompleteChanges = JournalQueries.IncompleteBatches(_state.Journal.Entries).Count > 0;
    }
}
