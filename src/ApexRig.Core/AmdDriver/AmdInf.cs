using System.Text.RegularExpressions;

namespace ApexRig.Core.AmdDriver;

/// <summary>How a driver package's version relates to the one installed.</summary>
public enum DriverComparison { Newer, Same, Older, Unknown }

/// <summary>Reads what an AMD display INF supports and which version it is.</summary>
public static partial class AmdInf
{
    public const string WrongCard =
        "This driver doesn't support your card — AMD publishes a separate driver for it. Download it from AMD and use 'Use a file I downloaded'.";

    /// <summary>Every PCI\VEN_1002&amp;DEV_xxxx named on a model line (one with '='), upper-case, SUBSYS/REV stripped; ';' comments ignored.</summary>
    public static IReadOnlySet<string> SupportedIds(string infText)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in infText.Split('\n'))
        {
            var line = StripComment(raw);
            if (!line.Contains('=')) continue;
            foreach (Match m in DeviceId().Matches(line))
                ids.Add(m.Value.ToUpperInvariant());
        }
        return ids;
    }

    /// <summary>The version from "DriverVer = mm/dd/yyyy,a.b.c.d"; null when missing or malformed.</summary>
    public static Version? DriverVer(string infText)
    {
        foreach (var raw in infText.Split('\n'))
        {
            var m = DriverVerLine().Match(StripComment(raw));
            if (m.Success) return Version.TryParse(m.Groups["v"].Value, out var v) ? v : null;
        }
        return null;
    }

    public static bool Supports(IReadOnlySet<string> ids, string hardwareId) =>
        ids.Contains(hardwareId) || ids.Any(i => i.Equals(hardwareId, StringComparison.OrdinalIgnoreCase));

    public static DriverComparison Compare(Version? package, string? installed)
    {
        if (package is null || installed is null || !Version.TryParse(installed.Trim(), out var have)) return DriverComparison.Unknown;
        var c = package.CompareTo(have);
        return c > 0 ? DriverComparison.Newer : c == 0 ? DriverComparison.Same : DriverComparison.Older;
    }

    // ';' starts a comment unless it sits inside a quoted string (device names can't contain one in practice, but be safe).
    private static string StripComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ';' && !quoted) return line[..i];
        }
        return line;
    }

    [GeneratedRegex(@"PCI\\VEN_1002&DEV_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceId();

    [GeneratedRegex(@"^\s*DriverVer\s*=\s*[^,]*,\s*(?<v>[0-9.]+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DriverVerLine();
}
