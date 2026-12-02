using ApexRig.App.Services;
using ApexRig.Core.Dynamic;
using ApexRig.Core.Presets;
using ApexRig.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace ApexRig.App;

/// <summary>
/// Packaging smoke check (<c>--selftest</c>): proves the published single-file exe can build its whole UI, load every
/// embedded reference and start an ETW session. Applies nothing; refuses to run unless data is portable, so a run
/// can never touch the real %ProgramData% data. Exit codes: 0 pass, 2 a step failed, 3 not portable.
/// </summary>
public static class SelfTest
{
    public const string Switch = "--selftest";
    public const int Pass = 0, StepFailed = 2, NotPortable = 3;

    /// <param name="etwProbe">Runs the DPC/ISR sampler for the given time; returns null when it worked, else the reason.</param>
    public static int Run(IServiceProvider services, DataPaths paths, IReadOnlyList<Type> uiTypes,
        Func<TimeSpan, string?> etwProbe, Action<string> log)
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
            : null));
        steps.Add(("etw", () => etwProbe(TimeSpan.FromSeconds(1))));

        foreach (var (name, check) in steps)
        {
            string? failure;
            try { failure = check(); }
            catch (Exception ex) { failure = $"{ex.GetType().Name}: {ex.Message}"; }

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
