using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Amd;

/// <summary>One per-game setting (a feature field with a known ADL profile property) on the Games tab.</summary>
public sealed partial class AmdGameRow : ObservableObject
{
    public required AmdFeature Feature { get; init; }
    public required string Field { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<AmdValueOption> Options { get; init; }
    /// <summary>The game's own value, or "Driver default" when its profile doesn't set it.</summary>
    public required string CurrentText { get; init; }
    public required bool IsEditable { get; init; }

    [ObservableProperty] public partial AmdValueOption? Target { get; set; }
    [ObservableProperty] public partial bool IsPending { get; set; }
}
