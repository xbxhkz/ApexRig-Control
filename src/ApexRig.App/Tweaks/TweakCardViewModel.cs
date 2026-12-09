using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Tweaks;

/// <summary>
/// One tweak card. IsOn shows the current state overlaid with any staged change; setting it stages or
/// unstages a change in the shared ChangeSet. Nothing touches the system from here.
/// </summary>
public sealed partial class TweakCardViewModel : ObservableObject
{
    private readonly ChangeSet _set;

    public TweakCardViewModel(TweakDefinition definition, TweakStatus status, ChangeSet set)
    {
        Definition = definition;
        Status = status;
        _set = set;
    }

    public TweakDefinition Definition { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOn), nameof(IsEnabled), nameof(IsPartial), nameof(NotApplicableText),
        nameof(ActiveWarnings), nameof(HasActiveWarnings), nameof(StateText))]
    public partial TweakStatus Status { get; set; }

    private bool CurrentlyOn => Status.State == TweakState.Applied;

    public bool IsOn
    {
        get => _set.Items.TryGetValue(Definition.Id, out var k) ? k == ChangeKind.Apply : CurrentlyOn;
        set
        {
            if (value == IsOn) return;
            if (value == CurrentlyOn) _set.Remove(Definition.Id);
            else _set.Set(Definition.Id, value ? ChangeKind.Apply : ChangeKind.Revert);
        }
    }

    public bool IsPending => _set.Items.ContainsKey(Definition.Id);
    public bool IsEnabled => Status.State != TweakState.NotApplicable;
    public bool IsPartial => Status.State == TweakState.Partial;
    public IReadOnlyList<LiveWarning> ActiveWarnings => Status.ActiveWarnings;
    public bool HasActiveWarnings => Status.ActiveWarnings.Count > 0;
    public bool NeedsInternetToUndo => Definition.Reversibility == Reversibility.NeedsInternet;

    public string StateText => Status.State switch
    {
        TweakState.Applied => "Applied",
        TweakState.Partial => "Partly applied",
        TweakState.NotApplicable => "Not applicable",
        _ => "",
    };

    public string RestartText => Definition.Restart switch
    {
        RestartKind.Reboot => "Needs a restart",
        RestartKind.SignOut => "Needs sign-out",
        RestartKind.Explorer => "Restarts Explorer",
        _ => "",
    };

    public string? NotApplicableText => Status.Reason switch
    {
        NotApplicableReason.BuildTooOld => $"Requires Windows 11 build {Definition.AppliesTo.MinBuild} or later",
        NotApplicableReason.BuildTooNew => $"Only for Windows 11 builds up to {Definition.AppliesTo.MaxBuild}",
        NotApplicableReason.Edition => $"Only on Windows {string.Join(" / ", Definition.AppliesTo.Editions ?? [])}",
        NotApplicableReason.RequirementUnmet => RequirementText(Definition.AppliesTo.Requires),
        NotApplicableReason.TargetMissing => "Not found on this PC",
        NotApplicableReason.NoInteractiveUser => "No signed-in user found for per-user settings",
        _ => null,
    };

    /// <summary>Called when the ChangeSet changes anywhere (other cards, discard, revert staging).</summary>
    public void OnChangeSetChanged()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(IsPending));
    }

    private static string RequirementText(IReadOnlyList<string> requires) =>
        requires.FirstOrDefault() switch
        {
            KnownConditions.HasWifiAdapter => "Wi-Fi adapter not found",
            KnownConditions.IsLaptop => "Only for laptops and tablets",
            KnownConditions.NvidiaPresent => "NVIDIA graphics not found",
            KnownConditions.AmdPresent => "AMD graphics not found",
            KnownConditions.IntelPresent => "Intel graphics not found",
            KnownConditions.HypervisorPresent => "Hyper-V / virtualization is not in use",
            KnownConditions.BitlockerOn => "BitLocker is not on",
            KnownConditions.CpuIntel => "Only for Intel processors",
            KnownConditions.CpuAmd => "Only for AMD processors",
            KnownConditions.CpuIntelHybrid => "Only for Intel processors with performance and efficiency cores",
            KnownConditions.CpuAmdDualCcdX3d => "Only for AMD Ryzen X3D processors with two CCDs",
            KnownConditions.CpuAmdVcacheDriver => "Needs AMD's 3D V-Cache driver (part of AMD's chipset driver)",
            KnownConditions.CpuRaptorLakeDesktop => "Only for Intel 13th/14th Gen desktop processors",
            _ => "Not applicable to this PC",
        };
}
