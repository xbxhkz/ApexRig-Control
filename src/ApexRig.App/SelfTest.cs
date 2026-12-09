using ApexRig.App.Services;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Presets;
using ApexRig.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace ApexRig.App;

/// <param name="Failure">null when the ETW session worked.</param>
/// <param name="Environmental">true when this machine refuses kernel tracing (not elevated, blocked, in use) rather than the
/// package being broken; reported as SKIP, because the natives step already proves the DLLs are packaged.</param>
public sealed record EtwProbeResult(string? Failure, bool Environmental);

/// <param name="Available">false on PCs without an NVIDIA GPU/driver (reported as SKIP).</param>
/// <param name="Failure">set when the driver is there but reading it failed.</param>
public sealed record NvidiaProbeResult(bool Available, string? Failure);

/// <summary>
/// Packaging smoke check (<c>--selftest</c>): proves the published single-file exe can build its whole UI, load every
/// embedded reference and start an ETW session. Applies nothing; refuses to run unless data is portable, so a run
/// can never touch the real %ProgramData% data. Exit codes: 0 pass, 2 a step failed, 3 not portable.
/// </summary>
public static class SelfTest
{
    public const string Switch = "--selftest";
    public const int Pass = 0, StepFailed = 2, NotPortable = 3;
    private static readonly string Skipped = new("skip");

    // Machine refusals that say nothing about the package: not elevated, events dropped, or the kernel session
    // blocked/denied/already taken (0x80071069 is what GitHub's hosted runners return).
    private static readonly string[] EnvironmentalMarkers =
        ["needs administrator rights", "trace events, so the timings", "0x80071069", "0x80070005", "0x800700B7"];

    /// <summary>Allowlist: only known machine refusals are environmental; any other reason is a packaging failure.</summary>
    public static EtwProbeResult ClassifyEtw(string? reason) => new(reason,
        reason is not null && EnvironmentalMarkers.Any(m => reason.Contains(m, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The bundled 7za.exe (driver builder) is in the package and matches its pinned hash.</summary>
    internal static string? SevenZipProbe(string dataRoot)
    {
        var dir = Path.Combine(dataRoot, "selftest-7za");
        try
        {
            var exe = ApexRig.Windows.NvidiaDriver.SevenZip.WriteTo(dir);
            var hash = ApexRig.Windows.NvidiaDriver.SevenZip.Sha256Of(exe);
            return hash == ApexRig.Windows.NvidiaDriver.SevenZip.ExpectedSha256 ? null : $"7za.exe hash {hash} doesn't match the pinned one";
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <param name="nativeProbe">Checks TraceEvent's native DLLs are in the bundle and load; null = ok, else the reason.</param>
    /// <param name="etwProbe">Runs the DPC/ISR sampler for the given time.</param>
    public static int Run(IServiceProvider services, DataPaths paths, IReadOnlyList<Type> uiTypes,
        Func<string?> nativeProbe, Func<TimeSpan, EtwProbeResult> etwProbe, Func<NvidiaProbeResult> nvidiaProbe,
        Action<string> log)
    {
        if (!paths.IsPortable)
        {
            log("FAIL portable: run --selftest from a folder that has portable.flag beside the exe");
            return NotPortable;
        }

        var steps = new List<(string Name, Func<string?> Check)>();
        foreach (var t in uiTypes.Concat([typeof(CatalogState), typeof(PowerTweakSource), typeof(MsiTweakSource)]))
            steps.Add(($"resolve {t.Name}", () => { services.GetRequiredService(t); return null; }));
        steps.Add(("references", () =>
            PresetLoader.LoadEmbedded().Count == 0 ? "no built-in presets"
            : PowerSettingsReference.LoadEmbedded().Count == 0 ? "no power settings reference"
            : MsiReference.LoadEmbedded().Count == 0 ? "no MSI reference"
            : ApexRig.Core.NvidiaDriver.ComponentReference.LoadEmbedded().Count == 0 ? "no NVIDIA driver component reference"
            : ApexRig.Core.Nvidia.NvidiaSettingHelp.LoadEmbedded().Count == 0 ? "no NVIDIA setting help"
            : ApexRig.Core.Cpu.CpuReferences.LoadEmbedded().AmdDualCcdX3d.Count == 0 ? "no CPU reference"
            : ApexRig.Core.Amd.AmdCatalog.LoadCurated().Count == 0 ? "no AMD settings"
            : ApexRig.Core.Amd.AmdCatalog.LoadUmdNames().Count == 0 ? "no AMD UMD names"
            : ApexRig.Core.Amd.AmdCatalog.LoadProfileProperties() is null ? "no AMD profile properties"
            : ApexRig.Core.Intel.IntelCatalog.LoadCurated().Count == 0 ? "no Intel settings"
            : ApexRig.Core.Intel.IntelCatalog.LoadRawNames() is null ? "no Intel raw names"
            : ApexRig.Core.Intel.IntelCatalog.LoadArcDevices().DeviceIds.Count == 0 ? "no Intel Arc devices"
            : ApexRig.Core.Cpu.CheckCatalog.LoadEmbedded().Count == 0 ? "no CPU checks"
            : null));
        steps.Add(("natives", nativeProbe));
        steps.Add(("7za", () => SevenZipProbe(paths.Root)));
        steps.Add(("nvidia", () =>
        {
            var r = nvidiaProbe();
            if (!r.Available) { log($"SKIP nvidia: {r.Failure ?? "not available"}"); return Skipped; }
            return r.Failure;
        }));
        steps.Add(("etw", () =>
        {
            var r = etwProbe(TimeSpan.FromSeconds(1));
            if (r.Failure is not null && r.Environmental) { log($"SKIP etw: {r.Failure}"); return Skipped; }
            return r.Failure;
        }));

        foreach (var (name, check) in steps)
        {
            string? failure;
            try { failure = check(); }
            catch (Exception ex) { failure = $"{ex.GetType().Name}: {ex.Message}"; }

            if (ReferenceEquals(failure, Skipped)) continue;
            if (failure is not null)
            {
                log($"FAIL {name}: {failure}");
                return StepFailed;
            }
            log($"PASS {name}");
        }
        return Pass;
    }
}
