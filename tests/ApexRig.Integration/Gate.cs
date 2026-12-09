using System.Security.Principal;

namespace ApexRig.Integration;

/// <summary>
/// Integration tests touch the real machine. They only run when APEXRIG_VM=1 (set it in a disposable VM),
/// and tests that need elevation additionally skip when not running as administrator.
/// </summary>
internal static class Gate
{
    public static bool IsVm => Environment.GetEnvironmentVariable("APEXRIG_VM") == "1";

    public static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static void Vm() => Assert.SkipUnless(IsVm, "Set APEXRIG_VM=1 (disposable VM only) to run integration tests.");

    /// <summary>Intel tests read IGCL on a PC that has it (the owner's laptop); elsewhere they skip.</summary>
    public static void Intel()
    {
        using var s = ApexRig.Windows.Intel.IgclSettings.Create();
        Assert.SkipUnless(s.IsAvailable, $"Needs Intel graphics with IGCL ({s.UnavailableReason}).");
    }

    /// <summary>Intel write tests change a driver setting and restore it in the same test: opt in with APEXRIG_INTEL=1.</summary>
    public static void IntelWrite()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("APEXRIG_INTEL") == "1", "Set APEXRIG_INTEL=1 to run Intel write tests.");
        Intel();
    }

    public static void VmAdmin()
    {
        Vm();
        Assert.SkipUnless(IsAdmin, "Requires an elevated terminal.");
    }
}
