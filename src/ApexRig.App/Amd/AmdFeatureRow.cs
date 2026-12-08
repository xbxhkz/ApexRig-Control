using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Amd;

public sealed record AmdValueOption(int Value, string Label);

/// <summary>One field of an AMD feature (e.g. Chill's max FPS), edited with a picker when it has choices, else a number.</summary>
public sealed partial class AmdFieldEditor : ObservableObject
{
    public required string Field { get; init; }
    public required string Label { get; init; }
    public required AmdFieldRange Range { get; init; }
    public required IReadOnlyList<AmdValueOption> Options { get; init; }
    public required int Current { get; init; }
    public bool HasOptions => Options.Count > 0;
    public string RangeText => Range.Choices is null ? $"{Range.Min}–{Range.Max}" : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedOption))]
    public partial int Value { get; set; }

    public AmdValueOption? SelectedOption
    {
        get => Options.FirstOrDefault(o => o.Value == Value);
        set { if (value is not null) Value = value.Value; }
    }

    public string Text(int v) => Options.FirstOrDefault(o => o.Value == v)?.Label ?? v.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <returns>null when <see cref="Value"/> is allowed, else why not.</returns>
    public string? Problem()
    {
        if (Range.Choices is { } c) return c.Contains(Value) ? null : $"{Label}: pick one of the listed values.";
        if (Value < Range.Min || Value > Range.Max) return $"{Label} must be between {Range.Min} and {Range.Max}.";
        if (Range.Step > 1 && (Value - Range.Min) % Range.Step != 0) return $"{Label} must go up in steps of {Range.Step}.";
        return null;
    }

    public static string LabelFor(string field) => field switch
    {
        "enabled" => "Enabled",
        "minFps" => "Minimum FPS",
        "maxFps" => "Maximum FPS",
        "resolution" => "Minimum resolution (%)",
        "sharpness" => "Sharpness",
        "mode" => "Mode",
        "fps" => "Target FPS",
        "method" => "Method",
        "level" => "Level",
        _ => field,
    };
}

/// <summary>One ADLX feature on the Curated tab.</summary>
public sealed partial class AmdFeatureRow : ObservableObject
{
    public required AmdFeature Feature { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Implications { get; init; }
    public string? TierText { get; init; }
    public string? EvidenceText { get; init; }
    public string? RecommendedText { get; init; }
    public required IReadOnlyList<AmdFieldEditor> Fields { get; init; }
    public required bool IsEditable { get; init; }
    public required bool SetByApexRig { get; init; }
    public string CurrentText => string.Join(" · ", Fields.Select(f => Fields.Count == 1 ? f.Text(f.Current) : $"{f.Label} {f.Text(f.Current)}"));

    [ObservableProperty] public partial bool IsPending { get; set; }
}
