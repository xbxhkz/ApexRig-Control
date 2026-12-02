using System.Globalization;
using System.Text.RegularExpressions;

namespace ApexRig.Core.Updates;

/// <summary>A release version: <c>major.minor.patch</c> with an optional pre-release suffix (tags may add a leading "v").</summary>
public sealed partial record ReleaseVersion(int Major, int Minor, int Patch, string? Suffix) : IComparable<ReleaseVersion>
{
    // \z, not $: "$" also matches before a trailing newline. Same pattern is used by tools/Build-Release.ps1 and release.yml.
    [GeneratedRegex(@"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z.-]+))?\z")]
    private static partial Regex Pattern();

    public bool IsPreRelease => Suffix is not null;

    public static bool TryParse(string? text, out ReleaseVersion? version)
    {
        version = null;
        if (text is null) return false;
        var m = Pattern().Match(text);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;
        version = new ReleaseVersion(major, minor, patch, m.Groups[4].Success ? m.Groups[4].Value : null);
        return true;
    }

    /// <summary>Numeric major/minor/patch; a pre-release sorts below the same version without a suffix.</summary>
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        var c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        return (Suffix, other.Suffix) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            var (a, b) => string.CompareOrdinal(a, b),
        };
    }

    public override string ToString() => Suffix is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Suffix}";
}
