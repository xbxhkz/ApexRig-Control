using System.Collections.ObjectModel;
using System.ComponentModel;
using ApexRig.App.Presets;
using ApexRig.App.Services;
using ApexRig.Core.Catalog;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexRig.App.Power;

/// <summary>One power plan as a card.</summary>
public sealed record PlanCard(Guid Id, string Name, bool IsActive, bool IsBuiltIn)
{
    public bool CanDelete => !IsActive && !IsBuiltIn;
}

/// <summary>One curated setting on the selected plan: what it is now and what the user wants it to be.</summary>
public sealed partial class PowerSettingRow : ObservableObject
{
    public PowerSettingRow(PowerSettingRef reference, uint ac, uint dc, bool? hidden, bool pending)
    {
        Ref = reference;
        CurrentAc = ac;
        CurrentDc = dc;
        TargetAc = ac;
        TargetDc = dc;
        IsHiddenInWindows = hidden == true;
        IsPending = pending;
    }

    public PowerSettingRef Ref { get; }
    public string Key => Ref.Key;
    public string Title => Ref.Title;
    public bool IsAdvanced => Ref.Tier != Tier.Safe;
    public bool IsPercent => Ref.Kind == PowerValueKind.Percent;
    public bool IsChoice => Ref.Kind == PowerValueKind.Choice;
    public bool IsSeconds => Ref.Kind == PowerValueKind.Seconds;
    public IReadOnlyList<ChoiceOption> Choices => Ref.Choices.Select(c => new ChoiceOption(c.Value, c.Label)).ToList();
    public uint CurrentAc { get; }
    public uint CurrentDc { get; }
    public string CurrentText => $"Plugged in {PowerTweakSource.ValueText(Ref, CurrentAc)} · Battery {PowerTweakSource.ValueText(Ref, CurrentDc)}";
    public string? RecommendedText => Ref.ApexRecommendedAc is { } ac && Ref.ApexRecommendedDc is { } dc
        ? $"ApexRig suggests: plugged in {PowerTweakSource.ValueText(Ref, ac)} · battery {PowerTweakSource.ValueText(Ref, dc)}" : null;

    [ObservableProperty] public partial uint TargetAc { get; set; }
    [ObservableProperty] public partial uint TargetDc { get; set; }
    [ObservableProperty] public partial bool IsHiddenInWindows { get; set; }
    [ObservableProperty] public partial bool IsPending { get; set; }

    /// <summary>Seconds settings are edited in minutes.</summary>
    public double TargetAcMinutes
    {
        get => TargetAc / 60.0;
        set => TargetAc = (uint)Math.Round(Math.Clamp(value, 0, 71_582) * 60);
    }

    public double TargetDcMinutes
    {
        get => TargetDc / 60.0;
        set => TargetDc = (uint)Math.Round(Math.Clamp(value, 0, 71_582) * 60);
    }

    partial void OnTargetAcChanged(uint value) => OnPropertyChanged(nameof(TargetAcMinutes));
    partial void OnTargetDcChanged(uint value) => OnPropertyChanged(nameof(TargetDcMinutes));
}

public sealed record ChoiceOption(uint Value, string Label);

/// <summary>
/// Power page. Plan management (activate, duplicate, rename, delete) acts directly, like Windows' own Power Options;
/// setting changes become dynamic tweaks staged into Pending so they get preview, restore point, journal and revert.
/// </summary>
public sealed partial class PowerViewModel : ObservableObject
{
    public const string ApexPlanName = "ApexRig High Performance";
    public const int MaxPlanName = 100;

    public static readonly Guid PowerSaver = Guid.Parse("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid Balanced = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid UltimatePerformance = Guid.Parse("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly HashSet<Guid> BuiltIn = [PowerSaver, Balanced, HighPerformance, UltimatePerformance];

    private readonly CatalogState _state;
    private readonly IPowerAccess _power;
    private readonly PowerTweakSource _source;
    private readonly ChangeSet _pending;
    private readonly IFileDialogs _dialogs;

    public PowerViewModel(CatalogState state, IPowerAccess power, PowerTweakSource source, ChangeSet pending,
        IFileDialogs dialogs, ILiveConditions conditions)
    {
        _state = state;
        _power = power;
        _source = source;
        _pending = pending;
        _dialogs = dialogs;
        IsLaptop = conditions.IsTrue(KnownConditions.IsLaptop);

        LoadPlans();
        state.Refreshed += (_, _) => OnRefreshed();
        pending.Changed += (_, _) => UpdatePendingFlags();
    }

    public ObservableCollection<PlanCard> Plans { get; } = [];
    [ObservableProperty] public partial PlanCard? SelectedPlan { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PowerSettingRow> Settings { get; private set; } = [];
    [ObservableProperty] public partial string? Warning { get; private set; }
    public bool IsLaptop { get; }

    partial void OnSelectedPlanChanged(PlanCard? value) => LoadSettings();

    [RelayCommand]
    private Task Activate(PlanCard? plan) => plan is null ? Task.CompletedTask : PlanAction(() => { _power.Activate(plan.Id); return plan.Id; });

    [RelayCommand]
    private Task Duplicate(PlanCard? plan) => plan is null ? Task.CompletedTask : PlanAction(() => _power.Duplicate(plan.Id, $"{plan.Name} (copy)"));

    [RelayCommand]
    private async Task Rename(PlanCard? plan)
    {
        if (plan is null) return;
        Warning = null;
        var name = (await _dialogs.PromptText("Rename power plan", "Plan name"))?.Trim();
        if (name is null) return;
        if (name.Length == 0) { Warning = "A plan needs a name."; return; }
        if (name.Length > MaxPlanName) { Warning = $"Plan names can be at most {MaxPlanName} characters."; return; }
        await PlanAction(() => { _power.Rename(plan.Id, name); return plan.Id; });
    }

    [RelayCommand]
    private async Task Delete(PlanCard? plan)
    {
        if (plan is null) return;
        Warning = null;
        if (plan.IsActive) { Warning = $"\"{plan.Name}\" is the active plan. Activate another plan before deleting it."; return; }
        if (plan.IsBuiltIn) { Warning = $"\"{plan.Name}\" is built into Windows and can't be deleted here."; return; }
        if (!await _dialogs.Confirm("Delete power plan",
                $"Delete \"{plan.Name}\"? This can't be undone, and any of its changes waiting in Pending are dropped."))
            return;
        await PlanAction(() => { _power.Delete(plan.Id); return null; });
    }

    [RelayCommand]
    private Task CreateApexPlan() => PlanAction(() =>
    {
        // Ultimate Performance is missing on many editions; High performance is the fallback template.
        try { return _power.Duplicate(UltimatePerformance, ApexPlanName); }
        catch (Exception ex) when (IsPowerError(ex)) { return _power.Duplicate(HighPerformance, ApexPlanName); }
    });

    [RelayCommand]
    private void StageRecommended()
    {
        if (SelectedPlan is not { } plan) return;
        Warning = null;
        try { _source.RequestRecommended(plan.Id); }
        catch (Exception ex) when (IsPowerError(ex)) { Warning = $"Couldn't read this plan: {ex.Message}"; return; }
        _state.Refresh();
        foreach (var r in _source.Reference.Where(r => r.ApexRecommendedAc is not null))
            Stage(PowerTweakSource.IdFor(plan.Id, r.Key));
    }

    [RelayCommand]
    private void StageEdit(PowerSettingRow? row)
    {
        if (row is null || SelectedPlan is not { } plan) return;
        Warning = null;
        try { _source.Request(plan.Id, row.Key, row.TargetAc, row.TargetDc); }
        catch (ArgumentException) { Warning = $"That value isn't valid for {row.Title}."; return; }
        catch (InvalidOperationException ex) { Warning = ex.Message; return; }
        _state.Refresh();
        Stage(PowerTweakSource.IdFor(plan.Id, row.Key));
    }

    [RelayCommand]
    private async Task ShowInWindows(PowerSettingRow? row)
    {
        if (row is null) return;
        Warning = null;
        if (!await _dialogs.Confirm("Show in Windows Power Options",
                $"Make \"{row.Title}\" visible in Windows' Advanced power settings? It only changes what Windows shows, " +
                "and you can hide it again from Windows or a reset."))
            return;
        try { _power.SetHidden(row.Ref.Subgroup, row.Ref.Setting, false); }
        catch (Exception ex) when (IsPowerError(ex)) { Warning = $"Couldn't change that: {ex.Message}"; return; }
        LoadSettings();
    }

    /// <summary>Runs a plan operation, reloads the plans, refreshes the catalog, and selects the returned plan (null = keep/active).</summary>
    private Task PlanAction(Func<Guid?> action)
    {
        Warning = null;
        Guid? select;
        try { select = action(); }
        catch (Exception ex) when (IsPowerError(ex)) { Warning = $"Windows refused that: {ex.Message}"; return Task.CompletedTask; }
        LoadPlans(select);
        _state.Refresh();
        return Task.CompletedTask;
    }

    private void Stage(string id)
    {
        if (_state.Catalog.Find(id) is null) { _pending.Remove(id); return; }  // request matched the plan's value: nothing to do
        if (_state.Status.TryGetValue(id, out var s) && s.State == TweakState.Applied)
        {
            Warning = "The plan already has that value, so nothing was staged.";
            _pending.Remove(id);
            return;
        }
        _pending.Set(id, ChangeKind.Apply);
    }

    private void OnRefreshed()
    {
        // A plan deleted (here or in Windows) takes its generated tweaks with it; staged applies for them can't run.
        var vanished = _pending.Items.Keys
            .Where(id => id.StartsWith("power.", StringComparison.Ordinal) && _state.Catalog.Find(id) is null)
            .ToList();
        foreach (var id in vanished) _pending.Remove(id);
        LoadSettings();
    }

    private void LoadPlans(Guid? select = null)
    {
        var keep = select ?? SelectedPlan?.Id;
        IReadOnlyList<PowerScheme> schemes;
        try { schemes = _power.Schemes(); }
        catch (Exception ex) when (IsPowerError(ex)) { Warning = $"Couldn't read power plans: {ex.Message}"; schemes = []; }

        Plans.Clear();
        foreach (var s in schemes) Plans.Add(new PlanCard(s.Id, s.Name, s.IsActive, BuiltIn.Contains(s.Id)));
        SelectedPlan = Plans.FirstOrDefault(p => p.Id == keep) ?? Plans.FirstOrDefault(p => p.IsActive) ?? Plans.FirstOrDefault();
        LoadSettings();
    }

    private void LoadSettings()
    {
        if (SelectedPlan is not { } plan) { Settings = []; return; }
        var rows = new List<PowerSettingRow>();
        foreach (var r in _source.Reference)
        {
            (uint Ac, uint Dc)? v;
            bool? hidden;
            try { v = _power.Read(plan.Id, r.Subgroup, r.Setting); hidden = _power.IsHidden(r.Subgroup, r.Setting); }
            catch (Exception ex) when (IsPowerError(ex)) { continue; }
            if (v is not { } cur) continue;
            rows.Add(new PowerSettingRow(r, cur.Ac, cur.Dc, hidden, _pending.Items.ContainsKey(PowerTweakSource.IdFor(plan.Id, r.Key))));
        }
        Settings = rows;
    }

    private void UpdatePendingFlags()
    {
        if (SelectedPlan is not { } plan) return;
        foreach (var row in Settings) row.IsPending = _pending.Items.ContainsKey(PowerTweakSource.IdFor(plan.Id, row.Key));
    }

    private static bool IsPowerError(Exception ex) => ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException;
}
