using System.Collections.ObjectModel;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;
using ApexRig.Core.Engine;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Tweaks;

public sealed partial class TweaksViewModel : ObservableObject
{
    public const string AllCategories = "All categories";

    private readonly CatalogState _state;
    private readonly ChangeSet _set;
    private readonly SettingsStore _settings;
    private readonly Dictionary<string, TweakCardViewModel> _byId;
    private readonly CheckState? _checks;

    /// <param name="checks">Null: no CPU checks, and the CPU categories are hidden (vendor unknown).</param>
    public TweaksViewModel(CatalogState state, ChangeSet set, SettingsStore settings, CheckState? checks = null)
    {
        _state = state;
        _set = set;
        _settings = settings;
        _checks = checks;

        AllCards = state.BaseCatalog.Tweaks.Select(t => new TweakCardViewModel(t, StatusOf(t.Id), set)).ToList();
        _byId = AllCards.ToDictionary(c => c.Definition.Id);
        Categories = [AllCategories, .. state.BaseCatalog.Categories.Where(c => !IsHiddenCategory(c))];
        Search = "";
        SelectedCategory = AllCategories;

        state.Refreshed += (_, _) =>
        {
            foreach (var c in AllCards) c.Status = StatusOf(c.Definition.Id);
            Filter();
        };
        set.Changed += (_, _) =>
        {
            foreach (var c in AllCards) c.OnChangeSetChanged();
            if (PendingOnly) Filter();
        };
        settings.Changed += (_, _) => Filter();
        if (checks is not null) checks.Changed += (_, _) => Filter();
        Filter();
    }

    public IReadOnlyList<TweakCardViewModel> AllCards { get; }
    public ObservableCollection<TweakCardViewModel> VisibleCards { get; } = [];

    /// <summary>The CPU check cards matching the filters, problems first.</summary>
    public ObservableCollection<CheckCardViewModel> VisibleChecks { get; } = [];
    public IReadOnlyList<string> Categories { get; }
    public IReadOnlyList<string> TierOptions { get; } = ["Any risk", "Safe", "Advanced", "Critical"];
    public IReadOnlyList<string> StateOptions { get; } = ["Any state", "Applied", "Not applied", "Partly applied"];

    [ObservableProperty] public partial string Search { get; set; }
    [ObservableProperty] public partial string SelectedCategory { get; set; }
    [ObservableProperty] public partial string SelectedTier { get; set; } = "Any risk";
    [ObservableProperty] public partial string SelectedState { get; set; } = "Any state";
    [ObservableProperty] public partial bool ShowNotApplicable { get; set; }
    [ObservableProperty] public partial bool PendingOnly { get; set; }

    partial void OnSearchChanged(string value) => Filter();
    partial void OnSelectedCategoryChanged(string value) => Filter();
    partial void OnSelectedTierChanged(string value) => Filter();
    partial void OnSelectedStateChanged(string value) => Filter();
    partial void OnShowNotApplicableChanged(bool value) => Filter();
    partial void OnPendingOnlyChanged(bool value) => Filter();

    /// <summary>
    /// The other vendor's CPU category (or both, when the vendor is unknown) is hidden, never shown disabled. So is this
    /// vendor's when nothing in it is for this CPU (a 9800X3D, a non-hybrid Intel), rather than an empty page.
    /// </summary>
    private bool IsHiddenCategory(string category) => category switch
    {
        _ when CpuCategories.IsHidden(category, _checks?.Vendor ?? CpuVendor.Unknown) => true,
        CpuCategories.Intel or CpuCategories.Amd => !HasAnythingFor(category),
        _ => false,
    };

    private bool HasAnythingFor(string cpuCategory) =>
        _checks!.Visible.Any(v => v.Definition.Category == cpuCategory)
        || AllCards.Any(c => c.Definition.Category == cpuCategory && _checks.CpuConditionsMet(c.Definition.AppliesTo.Requires));

    private TweakStatus StatusOf(string id) =>
        _state.Status.TryGetValue(id, out var s) ? s : new TweakStatus(id, TweakState.NotApplied, NotApplicableReason.None, []);

    private void Filter()
    {
        if (_byId is null || Search is null || SelectedCategory is null) return; // during construction
        var advanced = _settings.Current.AdvancedMode;
        var q = Search.Trim();
        var visible = AllCards.Where(c =>
        {
            var t = c.Definition;
            if (IsHiddenCategory(t.Category)) return false;
            if (!advanced && t.Tier != Tier.Safe) return false;
            if (!ShowNotApplicable && c.Status.State == TweakState.NotApplicable) return false;
            if (PendingOnly && !c.IsPending) return false;
            if (SelectedCategory != AllCategories && t.Category != SelectedCategory) return false;
            if (SelectedTier != TierOptions[0] && t.Tier.ToString() != SelectedTier) return false;
            if (SelectedState != StateOptions[0] && c.Status.State != SelectedState switch
                {
                    "Applied" => TweakState.Applied,
                    "Partly applied" => TweakState.Partial,
                    _ => TweakState.NotApplied,
                }) return false;
            return q.Length == 0
                   || t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                   || t.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                   || t.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                   || t.Tags.Any(tag => tag.Contains(q, StringComparison.OrdinalIgnoreCase));
        }).ToList();

        VisibleCards.Clear();
        foreach (var c in visible) VisibleCards.Add(c);

        // Checks have nothing to apply: never "pending", and the tier/state filters don't apply to them.
        var checks = PendingOnly || _checks is null ? []
            : CheckCardViewModel.Order(_checks.Visible.Select(v => new CheckCardViewModel(v.Definition, v.Result))
                .Where(c => (SelectedCategory == AllCategories || c.Category == SelectedCategory) && c.Matches(q)));
        VisibleChecks.Clear();
        foreach (var c in checks) VisibleChecks.Add(c);
    }
}
