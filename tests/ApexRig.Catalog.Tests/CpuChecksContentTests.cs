using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.Catalog.Tests;

public class CpuChecksContentTests
{
    private static readonly IReadOnlyList<CheckDefinition> Checks = CheckCatalog.LoadEmbedded();

    [Fact]
    public void Embedded_checks_validate() =>
        CheckCatalog.Validate(Checks, CpuChecks.Ids, KnownConditions.All).Select(e => $"{e.TweakId} {e.Rule}: {e.Message}").ShouldBeEmpty();

    [Fact]
    public void Vmin_check_shows_only_on_raptor_lake_desktop()
    {
        var c = Checks.Single(c => c.Id == CpuChecks.RaptorLakeVmin);
        c.Requires.ShouldBe([KnownConditions.CpuRaptorLakeDesktop]);
        c.Severity.ShouldBe(Severity.High);
        c.Fix.ShouldContain("BIOS");
        c.Fix.ShouldContain("Intel Default Settings");
        c.Sources.ShouldContain(s => s.StartsWith("https://www.intel.com/", StringComparison.Ordinal));
    }

    [Fact]
    public void Vcache_check_shows_only_on_dual_ccd_x3d()
    {
        var c = Checks.Single(c => c.Id == CpuChecks.AmdVcacheDriver);
        c.Requires.ShouldBe([KnownConditions.CpuAmdDualCcdX3d]);
        c.Severity.ShouldBe(Severity.Medium);
        c.Fix.ShouldContain("chipset driver");
    }
}
