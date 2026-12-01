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

    public static void VmAdmin()
    {
        Vm();
        Assert.SkipUnless(IsAdmin, "Requires an elevated terminal.");
    }
}
