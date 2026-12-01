namespace ApexRig.Core.Catalog;

public enum Tier { Safe, Advanced, Critical }
public enum Evidence { Measured, Reported, Disputed, Cosmetic }
public enum Reversibility { Exact, NeedsInternet }
public enum RestartKind { None, Explorer, SignOut, Reboot }
public enum Severity { Info, Medium, High }

/// <summary>User resolves to HKEY_USERS\&lt;interactive user SID&gt;, never HKCU.</summary>
public enum RegHive { Machine, User }
public enum RegKind { String, ExpandString, DWord, QWord, Binary, MultiString }
public enum ServiceStart { Boot, System, Automatic, AutomaticDelayed, Manual, Disabled }
public enum WindowsEdition { Home, Pro, Enterprise, Education, Other }

/// <summary>Data is string (String/ExpandString), uint (DWord), ulong (QWord), byte[] (Binary) or string[] (MultiString).</summary>
public sealed record RegistryValue(RegKind Kind, object Data)
{
    public bool Equals(RegistryValue? other)
    {
        if (other is null || other.Kind != Kind) return false;
        return (Data, other.Data) switch
        {
            (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
            (string[] a, string[] b) => a.SequenceEqual(b, StringComparer.Ordinal),
            _ => Equals(Data, other.Data),
        };
    }

    public override int GetHashCode() => Data switch
    {
        byte[] b => HashCode.Combine(Kind, b.Length),
        string[] s => HashCode.Combine(Kind, s.Length),
        _ => HashCode.Combine(Kind, Data),
    };

    public override string ToString() => Data switch
    {
        byte[] b => $"{Kind}:{Convert.ToHexString(b)}",
        string[] s => $"{Kind}:[{string.Join(", ", s)}]",
        _ => $"{Kind}:{Data}",
    };
}

public sealed record BreakItem(string Feature, string Detail);
public sealed record LiveWarning(string When, Severity Severity, string Message);
public sealed record AppliesTo(int MinBuild, int? MaxBuild, IReadOnlyList<WindowsEdition>? Editions, IReadOnlyList<string> Requires)
{
    public const int DefaultMinBuild = 26100;
}

public sealed record TweakDefinition(
    string Id, string Title, string Category, string? Subcategory, IReadOnlyList<string> Tags,
    Tier Tier, Evidence Evidence, Reversibility Reversibility, RestartKind Restart,
    string Description, string Implications, IReadOnlyList<BreakItem> Breaks,
    IReadOnlyList<string> DependsOn, IReadOnlyList<string> ConflictsWith, IReadOnlyList<string> Affects,
    AppliesTo AppliesTo, string? Recovery, IReadOnlyList<LiveWarning> Warnings, IReadOnlyList<TweakAction> Actions);
