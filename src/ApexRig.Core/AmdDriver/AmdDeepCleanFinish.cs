using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.AmdDriver;

/// <summary>
/// AMD's part of a deep clean: no installer packages to uninstall first (AMD's software goes with its driver packages),
/// and the install is pnputil on the display INF recorded in <see cref="DeepCleanState.Keep"/>[0] (relative to
/// <see cref="DeepCleanState.ExtractedPath"/>), after its catalog is re-checked.
/// </summary>
public sealed class AmdDeepCleanFinish(IAmdSignature signature, IPnpUtil pnputil) : IDeepCleanFinish
{
    public const string BasicDisplayText =
        "Windows is running its basic display driver (low resolution, no games) until an AMD driver is installed: open " +
        "ApexRig's Driver tab to install it again, or use AMD's installer.";

    public DeepCleanVendor Vendor => DeepCleanVendor.Amd;
    public string BasicDisplay => BasicDisplayText;

    public Task RemovePackagesAsync(IReadOnlyList<string> packages, List<string> notRemoved) => Task.CompletedTask;

    public Task<DeepCleanFinishResult> InstallAsync(DeepCleanState state, IReadOnlyList<string> notRemoved, string tail, Action<string> report)
    {
        var version = state.ReleaseVersion;
        DeepCleanFinishResult Failed(string why, string message) =>
            new(false, false, $"AMD driver {version} not installed (deep clean; {why}). {BasicDisplay}", $"{message} {BasicDisplay}{tail}");

        if (Inf(state) is not { } inf)
            return Task.FromResult(Failed("the recorded driver isn't inside the package",
                "The deep clean's record of which driver to install doesn't point inside the package, so nothing was installed."));

        // Re-verify what is about to be installed: it sat on disk across two restarts.
        var cats = Directory.GetFiles(Path.GetDirectoryName(inf)!, "*.cat");
        if (cats.Length == 0 || cats.Any(c => !signature.IsDriverCatalogTrusted(c)))
            return Task.FromResult(Failed("catalog not signed by AMD or Microsoft",
                "The driver's catalog in the working folder isn't validly signed by AMD or Microsoft, so it wasn't installed."));

        int code;
        try { code = pnputil.AddDriver(inf); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Failed($"pnputil couldn't run: {ex.Message}", $"pnputil couldn't run: {ex.Message}."));
        }
        if (code is not (0 or 3010))
            return Task.FromResult(Failed($"pnputil exit code {code}", $"pnputil couldn't install the driver (exit code {code})."));

        return Task.FromResult(new DeepCleanFinishResult(true, code == 3010,
            $"AMD driver {version} installed (deep clean; removed: every AMD display device, driver package and leftover" +
            (notRemoved.Count == 0 ? "" : $"; not removed: {string.Join(", ", notRemoved)}") + "). " + DeepCleanRunner.Recovery,
            $"AMD driver {version} is installed after a deep clean.{tail}" + (code == 3010 ? " Restart Windows to finish." : "")));
    }

    /// <summary>Keep[0] resolved inside the extracted package, an existing .inf; null otherwise.</summary>
    private static string? Inf(DeepCleanState state)
    {
        if (state.Keep.Count != 1 || !DrivePath.TryFull(state.ExtractedPath, out var root)) return null;
        var rootSep = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        string full;
        try { full = Path.GetFullPath(Path.Combine(rootSep, state.Keep[0])); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        return full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase) && full.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)
               && File.Exists(full) ? full : null;
    }
}
