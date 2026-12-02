using System.Reflection;

namespace ApexRig.Core.Updates;

/// <summary>Where releases are published, and whether this build shows the update check at all.</summary>
public static class ReleaseInfo
{
    public const string Owner = "xbxhkz";
    public const string Repo = "ApexRig-Control";

    public static string LatestApi => $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

    /// <summary>The only kind of address the update check will ever hand to the browser.</summary>
    public static string ReleasesPrefix => $"https://github.com/{Owner}/{Repo}/releases/";

    /// <summary>From the MSBuild property UpdateCheckEnabled (default false while the repo is private).</summary>
    public static bool UpdateCheckEnabled { get; } = string.Equals(
        typeof(ReleaseInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ApexRig.UpdateCheckEnabled")?.Value, "true", StringComparison.OrdinalIgnoreCase);
}
