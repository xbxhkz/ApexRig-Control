using ApexRig.Core.Journal;

namespace ApexRig.Core.NvidiaDriver.DeepClean;

/// <param name="Note">The journal Note recording the outcome.</param>
/// <param name="Message">What the Driver tab shows afterwards.</param>
public sealed record DeepCleanFinishResult(bool Ok, bool Reboot, string Note, string Message);

/// <summary>
/// A vendor's part of a deep clean, chosen by <see cref="DeepCleanState.Vendor"/>: removing its installer packages before
/// the shared removal steps, and installing its driver in normal Windows afterwards.
/// </summary>
public interface IDeepCleanFinish
{
    DeepCleanVendor Vendor { get; }

    /// <summary>Appended to failure messages: the PC is on Windows' basic display driver until this vendor's is installed.</summary>
    string BasicDisplay { get; }

    /// <summary>The vendor's installer packages, from the inventory (NVIDIA's uninstall entries; nothing for AMD).</summary>
    Task RemovePackagesAsync(IReadOnlyList<string> packages, List<string> notRemoved);

    /// <summary>Re-checks what is about to run (it sat on disk across two restarts), then installs. Never cancelled half-way.</summary>
    /// <param name="tail">Appended to the message: what couldn't be removed, and how to leave Safe Mode if it's still on.</param>
    /// <param name="report">Diagnostics for the service log.</param>
    Task<DeepCleanFinishResult> InstallAsync(DeepCleanState state, IReadOnlyList<string> notRemoved, string tail, Action<string> report);
}

/// <summary>NVIDIA: the deep clean's install step as it has been since Phase 8 (texts unchanged).</summary>
public sealed class NvidiaFinish(IDriverInstaller installer, INvidiaSignature signature, IShaderCaches caches, IJournal journal,
    TimeProvider time) : IDeepCleanFinish
{
    public DeepCleanVendor Vendor => DeepCleanVendor.Nvidia;
    public string BasicDisplay => DeepCleanRunner.BasicDisplay;

    public async Task RemovePackagesAsync(IReadOnlyList<string> packages, List<string> notRemoved)
    {
        foreach (var p in packages)
            if (!await installer.UninstallAsync(p, CancellationToken.None)) notRemoved.Add($"NVIDIA package {p}");
    }

    public async Task<DeepCleanFinishResult> InstallAsync(DeepCleanState state, IReadOnlyList<string> notRemoved, string tail,
        Action<string> report)
    {
        var extracted = state.ExtractedPath;
        var version = state.ReleaseVersion;

        // NVIDIA's settings were deleted with everything else: History must not write old values over the new driver.
        try { NvidiaHistory.ClearProfileChanges(journal, time); }
        catch (Exception ex) { report($"Deep clean: clearing History's NVIDIA changes failed: {ex.Message}"); }

        // Re-verify what is about to run: it sat on disk across two restarts.
        if (DriverBuildPipeline.UnsignedInstallerFile(signature, extracted) is { } unsigned)
            return new(false, false,
                $"NVIDIA driver {version} not installed (deep clean; {unsigned} not signed by NVIDIA). {BasicDisplay}",
                $"{unsigned} in the working folder isn't validly signed by NVIDIA, so it wasn't run. {BasicDisplay}{tail}");

        // Not cancellable: NVIDIA's installer must never be stopped half-way.
        var code = await installer.InstallAsync(extracted, true, CancellationToken.None);
        if (code is not (0 or 1))
        {
            report($"NVIDIA's installer stopped with code {code} on the clean install; trying again without -clean.");
            code = await installer.InstallAsync(extracted, false, CancellationToken.None);   // nothing is left to reset anyway
        }
        if (code is not (0 or 1))
            return new(false, false,
                $"NVIDIA driver {version} not installed (deep clean; NVIDIA installer exit code {code}). {BasicDisplay}",
                $"NVIDIA's installer stopped with code {code}. Its logs are in {installer.LogFolder}. {BasicDisplay}{tail}");

        var cacheMsg = "";
        try
        {
            var r = caches.Clear(allUsers: true);
            if (r.Skipped.Count > 0) cacheMsg = $" {r.Skipped.Count} shader cache item{(r.Skipped.Count == 1 ? "" : "s")} couldn't be removed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            cacheMsg = " NVIDIA's shader caches couldn't be cleared (games rebuild them anyway).";
        }

        return new(true, code == 1,
            $"NVIDIA driver {version} installed (deep clean; removed: every NVIDIA package, device, driver package and leftover" +
            (notRemoved.Count == 0 ? "" : $"; not removed: {string.Join(", ", notRemoved)}") + $"; NVIDIA settings reset to defaults). " +
            DeepCleanRunner.Recovery,
            $"NVIDIA driver {version} is installed after a deep clean. NVIDIA settings are back at their defaults.{tail}{cacheMsg}" +
            (code == 1 ? " Restart Windows to finish." : ""));
    }
}
