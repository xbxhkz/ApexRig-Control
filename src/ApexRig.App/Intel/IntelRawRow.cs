using ApexRig.App.Amd;
using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Intel;

/// <summary>One top-level value in the Intel adapter's class key, as the Explore tab shows it.</summary>
public sealed partial class IntelRawRow : ObservableObject
{
    public required string Name { get; init; }
    /// <summary>ApexRig's description for a known name, else empty.</summary>
    public required string Title { get; init; }
    public required RegistryValue Value { get; init; }
    public required string CurrentText { get; init; }
    public required string DefaultText { get; init; }
    public required bool IsChanged { get; init; }
    public required bool IsEditable { get; init; }
    public required bool SetByApexRig { get; init; }
    public string KindText => Value.Kind switch
    {
        RegKind.Binary when UmdText.Decode((byte[])Value.Data) is not null => "Text (binary)",
        RegKind.Binary => "Binary",
        RegKind.DWord => "Number",
        RegKind.String => "Text",
        var k => k.ToString(),
    };

    [ObservableProperty] public partial string TargetText { get; set; } = "";
    [ObservableProperty] public partial bool IsPending { get; set; }

    /// <summary>Numbers in decimal, UTF-16 text as text, other bytes as hex (the same as the AMD page).</summary>
    public static string Text(RegistryValue v) => AmdRawRow.Text(v);
}
