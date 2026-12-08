using ApexRig.Core.Amd;
using ApexRig.Core.Catalog;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Amd;

/// <summary>One value under the AMD adapter's UMD key, as the Explore tab shows it.</summary>
public sealed partial class AmdRawRow : ObservableObject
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

    /// <summary>How a raw value reads: numbers in decimal, UTF-16 text as text, other bytes as hex.</summary>
    public static string Text(RegistryValue v) => v.Data switch
    {
        byte[] b => UmdText.Decode(b) ?? Convert.ToHexString(b),
        uint u => u.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ulong l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
        string s => s,
        string[] a => string.Join(", ", a),
        var o => o.ToString() ?? "",
    };
}
