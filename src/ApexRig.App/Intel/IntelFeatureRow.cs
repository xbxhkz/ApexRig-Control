using System.Globalization;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Intel;

public sealed record IntelValueOption(int Value, string Label);

/// <summary>How a feature is edited: on/off, one of a list, a number in a range, or a set of flags.</summary>
public enum IntelEditorKind { Toggle, Choice, Range, Flags }

/// <summary>One flag of a bitmask feature, shown as a checkbox.</summary>
public sealed partial class IntelFlagOption : ObservableObject
{
    public required int Value { get; init; }
    public required string Label { get; init; }
    [ObservableProperty] public partial bool IsChecked { get; set; }
}

/// <summary>One IGCL feature on the Curated tab.</summary>
public sealed partial class IntelFeatureRow : ObservableObject
{
    public required IntelFeature Feature { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Implications { get; init; }
    public string? TierText { get; init; }
    public string? EvidenceText { get; init; }
    /// <summary>Set once while the row is built (it needs the row's labels).</summary>
    public string? RecommendedText { get; set; }
    public required IntelFeatureInfo Info { get; init; }
    public required IReadOnlyList<IntelValueOption> Options { get; init; }
    public required IReadOnlyList<IntelFlagOption> Flags { get; init; }
    public required int Current { get; init; }
    public required bool IsEditable { get; init; }
    public required bool SetByApexRig { get; init; }

    public IntelEditorKind Kind => KindOf(Info);
    public bool IsToggle => Kind == IntelEditorKind.Toggle;
    public bool IsChoice => Kind == IntelEditorKind.Choice;
    public bool IsRange => Kind == IntelEditorKind.Range;
    public bool IsFlags => Kind == IntelEditorKind.Flags;
    public string RangeText => $"{Info.Min}–{Info.Max}";
    public string CurrentText => Text(Current);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedOption), nameof(IsOn))]
    public partial int Value { get; set; }

    [ObservableProperty] public partial bool IsPending { get; set; }

    public IntelValueOption? SelectedOption
    {
        get => Options.FirstOrDefault(o => o.Value == Value);
        set { if (value is not null) Value = value.Value; }
    }

    public bool IsOn
    {
        get => Value != 0;
        set => Value = value ? 1 : 0;
    }

    /// <summary>The value to stage: the checked flags for a bitmask feature, else <see cref="Value"/>.</summary>
    public int Target => IsFlags ? Flags.Where(f => f.IsChecked).Aggregate(0, (a, f) => a | f.Value) : Value;

    public static IntelEditorKind KindOf(IntelFeatureInfo i) => i.Choices switch
    {
        null => IntelEditorKind.Range,
        _ when i.IsFlags => IntelEditorKind.Flags,
        [0, 1] or [1, 0] => IntelEditorKind.Toggle,
        _ => IntelEditorKind.Choice,
    };

    /// <returns>null when <see cref="Target"/> is allowed, else why not.</returns>
    public string? Problem() => Kind switch
    {
        IntelEditorKind.Range when Target < Info.Min || Target > Info.Max => $"{Title} must be between {Info.Min} and {Info.Max}.",
        IntelEditorKind.Choice or IntelEditorKind.Toggle when !Info.Choices!.Contains(Target) => $"{Title}: pick one of the listed values.",
        _ => null,
    };

    public string Text(int v)
    {
        if (IsFlags)
        {
            var on = Flags.Where(f => (v & f.Value) != 0).Select(f => f.Label).ToList();
            return on.Count > 0 ? string.Join(", ", on) : Options.FirstOrDefault(o => o.Value == v)?.Label ?? "None";
        }
        if (Options.FirstOrDefault(o => o.Value == v) is { } o) return o.Label;
        return IsToggle ? (v != 0 ? "On" : "Off") : v.ToString(CultureInfo.CurrentCulture);
    }
}
