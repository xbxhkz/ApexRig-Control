using System.Reflection;
using ApexRig.Core.NvidiaDriver.DeepClean;

namespace ApexRig.Core.AmdDriver;

/// <summary>
/// Build switch: ApexRig installing AMD drivers itself (pnputil) and the AMD deep clean stay off until they have been
/// tested on a Radeon card. Until then only AMD's own installer is offered, after ApexRig's checks.
/// </summary>
public static class AmdDriverSwitch
{
    public const string OffMessage =
        "Installing isn't switched on yet: ApexRig hasn't been tested on a Radeon card. Until it is, use AMD's installer below — " +
        "ApexRig has already checked it's AMD's and fits your card.";

    /// <summary>From the MSBuild property AmdDriverInstallEnabled (default false).</summary>
    public static bool InstallEnabled { get; } = string.Equals(
        typeof(AmdDriverSwitch).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ApexRig.AmdDriverInstallEnabled")?.Value, "true", StringComparison.OrdinalIgnoreCase);

    public static bool DeepCleanEnabled => InstallEnabled && DeepCleanPreflight.EnabledInBuild;
}
