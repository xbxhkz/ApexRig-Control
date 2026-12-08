using ApexRig.Core.Catalog;
using ApexRig.Core.Cpu;

namespace ApexRig.Core.Tests.Cpu;

public class CpuConditionsTests
{
    private static readonly CpuReference Reference = new(0x12F, new HashSet<string>(["7950X3D", "9950X3D"], StringComparer.OrdinalIgnoreCase));
    private static readonly CpuFacts Owner = new(CpuVendor.Intel, "Intel(R) Core(TM) Ultra 9 275HX", 0x11A, IsHybrid: true, null);
    private static readonly CpuFacts Ryzen9950X3D = new(CpuVendor.Amd, "AMD Ryzen 9 9950X3D 16-Core Processor", null, false, true);

    private static bool Eval(string id, CpuFacts f) => CpuConditions.Evaluate(id, f, Reference);

    [Fact]
    public void Owners_pc()
    {
        Eval(KnownConditions.CpuIntel, Owner).ShouldBeTrue();
        Eval(KnownConditions.CpuIntelHybrid, Owner).ShouldBeTrue();
        Eval(KnownConditions.CpuRaptorLakeDesktop, Owner).ShouldBeFalse();
        Eval(KnownConditions.CpuAmd, Owner).ShouldBeFalse();
        Eval(KnownConditions.CpuAmdDualCcdX3d, Owner).ShouldBeFalse();
    }

    [Fact]
    public void Dual_ccd_x3d()
    {
        Eval(KnownConditions.CpuAmd, Ryzen9950X3D).ShouldBeTrue();
        Eval(KnownConditions.CpuAmdDualCcdX3d, Ryzen9950X3D).ShouldBeTrue();
        Eval(KnownConditions.CpuIntel, Ryzen9950X3D).ShouldBeFalse();
        Eval(KnownConditions.CpuIntelHybrid, Ryzen9950X3D).ShouldBeFalse();
    }

    [Fact]
    public void Vcache_driver_needs_amd_and_the_installed_service()
    {
        Eval(KnownConditions.CpuAmdVcacheDriver, Ryzen9950X3D).ShouldBeTrue();
        Eval(KnownConditions.CpuAmdVcacheDriver, Ryzen9950X3D with { AmdVcacheServiceInstalled = false }).ShouldBeFalse();
        Eval(KnownConditions.CpuAmdVcacheDriver, Ryzen9950X3D with { AmdVcacheServiceInstalled = null }).ShouldBeFalse();
        Eval(KnownConditions.CpuAmdVcacheDriver, Owner).ShouldBeFalse();
    }

    [Fact]
    public void Single_ccd_x3d_is_not_dual() =>
        Eval(KnownConditions.CpuAmdDualCcdX3d, Ryzen9950X3D with { Name = "AMD Ryzen 7 9800X3D 8-Core Processor" }).ShouldBeFalse();

    [Fact]
    public void Raptor_lake_desktop() =>
        Eval(KnownConditions.CpuRaptorLakeDesktop, Owner with { Name = "14th Gen Intel(R) Core(TM) i9-14900K", IsHybrid = true }).ShouldBeTrue();

    [Fact]
    public void Unknown_cpu_meets_no_condition()
    {
        foreach (var id in KnownConditions.Cpu) Eval(id, CpuFacts.Unknown).ShouldBeFalse(id);
    }

    [Fact]
    public void Hybrid_flag_on_an_amd_cpu_is_not_intel_hybrid() =>
        Eval(KnownConditions.CpuIntelHybrid, Ryzen9950X3D with { IsHybrid = true }).ShouldBeFalse();

    [Fact]
    public void Non_cpu_condition_throws() =>
        Should.Throw<ArgumentException>(() => Eval(KnownConditions.OnBattery, Owner));
}
