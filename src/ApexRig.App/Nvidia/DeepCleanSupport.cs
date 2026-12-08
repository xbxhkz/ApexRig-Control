using ApexRig.Core.Journal;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.App.Nvidia;

/// <summary>What the Driver tab needs for the deep clean option and for finishing or abandoning an earlier one.</summary>
/// <param name="Enabled">The build shows the deep clean option (<see cref="DeepCleanPreflight.EnabledInBuild"/>). An existing
/// deep-clean state is always shown, finishable and abandonable, whatever this says.</param>
/// <param name="AppExe">ApexRig's running exe.</param>
/// <param name="Portable">Portable build: the service ran from a copy in the work folder and journaled beside it.</param>
/// <param name="Journal">ApexRig's own journal.</param>
/// <param name="Runner">Builds the deep-clean runner for "Finish" (run in this session, in normal Windows).</param>
/// <param name="ServiceRunning">The <c>ApexRigDeepClean</c> service is running now (it must not be finished twice at once).</param>
public sealed record DeepCleanSupport(bool Enabled, string AppExe, bool Portable, IBitLocker BitLocker, ISafeBoot SafeBoot,
    IDeepCleanService Service, IJournal Journal, TimeProvider Time, Func<DeepCleanRunner> Runner, Func<bool> ServiceRunning)
{
    /// <summary>The exe the state may name instead of a copy in the work folder (installed builds only).</summary>
    public string? InstalledExe => Portable ? null : AppExe;
}
