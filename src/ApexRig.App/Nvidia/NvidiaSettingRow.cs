using System.Globalization;
using ApexRig.Core.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Nvidia;

public sealed record ValueOption(uint Value, string Label);

/// <summary>One NVIDIA setting on one profile, as the Explore / Curated lists show it.</summary>
public sealed partial class NvidiaSettingRow : ObservableObject
{
    private uint? _targetValue;
    private string _targetText = "";

    public required uint Id { get; init; }
    public string IdHex => $"0x{Id:X8}";
    public required string Name { get; init; }
    /// <summary>"curated", "driver", "table" (Profile Inspector / SDK) or "unknown".</summary>
    public required string NameSource { get; init; }
    public required NvidiaSettingType Type { get; init; }
    public required string CurrentText { get; init; }
    public required string DefaultText { get; init; }
    public required bool IsSet { get; init; }
    public required bool IsChanged { get; init; }
    public required bool SetByApexRig { get; init; }
    public required IReadOnlyList<ValueOption> Options { get; init; }
    public required bool IsEditable { get; init; }
    /// <summary>One or two plain-language sentences shown under the name in Explore.</summary>
    public required string Summary { get; init; }
    public string? Description { get; init; }
    public string? Implications { get; init; }
    public string? RecommendedText { get; init; }
    public string? TierText { get; init; }
    public bool HasOptions => Options.Count > 0;

    [ObservableProperty] public partial bool IsPending { get; set; }

    /// <summary>The value to stage. Set directly (value picker) or via <see cref="TargetText"/> (typed hex/decimal).</summary>
    public uint? TargetValue
    {
        get => _targetValue;
        set
        {
            if (!SetProperty(ref _targetValue, value)) return;
            _targetText = value is { } v ? $"0x{v:X8}" : "";
            OnPropertyChanged(nameof(TargetText));
            OnPropertyChanged(nameof(TargetOption));
        }
    }

    public string TargetText
    {
        get => _targetText;
        set
        {
            if (!SetProperty(ref _targetText, value)) return;
            _targetValue = Parse(value);
            OnPropertyChanged(nameof(TargetValue));
            OnPropertyChanged(nameof(TargetOption));
        }
    }

    public ValueOption? TargetOption
    {
        get => Options.FirstOrDefault(o => o.Value == _targetValue);
        set => TargetValue = value?.Value;
    }

    /// <summary>"0x3C" (hex) or "60" (decimal); anything else is no value.</summary>
    public static uint? Parse(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(t.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        return uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
