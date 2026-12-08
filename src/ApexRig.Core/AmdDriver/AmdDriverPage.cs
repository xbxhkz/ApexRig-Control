using System.Text.RegularExpressions;

namespace ApexRig.Core.AmdDriver;

/// <summary>An Adrenalin full-package download found on AMD's drivers page.</summary>
public sealed record AmdRelease(string Version, Uri Url);

/// <summary>Finds the newest Adrenalin full package linked from AMD's drivers page.</summary>
public static partial class AmdDriverPage
{
    private const string Host = "drivers.amd.com";

    /// <summary>The highest-versioned https://drivers.amd.com/drivers/…adrenalin….exe link, skipping minimal-setup stubs; null when the page has none.</summary>
    public static AmdRelease? Parse(string html)
    {
        AmdRelease? best = null;
        Version? bestVersion = null;
        foreach (Match m in Link().Matches(html))
        {
            var url = m.Groups["url"].Value;
            if (url.Contains("minimalsetup", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || !uri.Host.Equals(Host, StringComparison.OrdinalIgnoreCase)) continue;
            var file = uri.Segments[^1];
            var v = VersionInName().Match(file);
            if (!v.Success || !System.Version.TryParse(v.Value, out var version)) continue;
            if (bestVersion is null || version > bestVersion)
            {
                bestVersion = version;
                best = new AmdRelease(v.Value, uri);
            }
        }
        return best;
    }

    [GeneratedRegex(@"href\s*=\s*[""'](?<url>https?://[^""'\s]+/drivers/[^""'\s]*adrenalin[^""'\s]*\.exe)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionInName();
}
