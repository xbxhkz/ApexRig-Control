using ApexRig.Core.Cpu;

namespace ApexRig.Core.Tests.Cpu;

public class CpuModelTests
{
    // Recorded on the owner's PC (2026-12-08): ProcessorNameString and Update Revision (REG_BINARY 1A010000).
    private const string OwnersCpu = "Intel(R) Core(TM) Ultra 9 275HX";
    private static readonly byte[] OwnersUpdateRevision = [0x1A, 0x01, 0x00, 0x00];

    [Fact]
    public void Owners_core_ultra_is_intel_not_raptor_lake()
    {
        CpuModel.IntelCoreModel(OwnersCpu).ShouldBeNull();
        CpuModel.IsRaptorLakeDesktop(OwnersCpu).ShouldBeFalse();
        CpuModel.VminClass(OwnersCpu).ShouldBe(RaptorLakeVmin.NotRaptorLakeDesktop);
    }

    [Theory]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13900K", true)]
    [InlineData("14th Gen Intel(R) Core(TM) i7-14700", true)]
    [InlineData("14th Gen Intel(R) Core(TM) i5-14600KF", true)]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13900KS", true)]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13980HX", false)]
    [InlineData("13th Gen Intel(R) Core(TM) i7-1365U", false)]
    [InlineData("13th Gen Intel(R) Core(TM) i7-13700H", false)]
    [InlineData("12th Gen Intel(R) Core(TM) i9-12900K", false)]
    [InlineData("AMD Ryzen 9 9950X3D 16-Core Processor", false)]
    public void Raptor_lake_desktop_names(string name, bool desktop) => CpuModel.IsRaptorLakeDesktop(name).ShouldBe(desktop);

    [Theory]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13900K", RaptorLakeVmin.Affected)]
    [InlineData("14th Gen Intel(R) Core(TM) i7-14700", RaptorLakeVmin.Affected)]
    [InlineData("14th Gen Intel(R) Core(TM) i5-14600KF", RaptorLakeVmin.Affected)]
    [InlineData("13th Gen Intel(R) Core(TM) i5-13400", RaptorLakeVmin.Unaffected)]
    [InlineData("14th Gen Intel(R) Core(TM) i5-14400F", RaptorLakeVmin.Unaffected)]
    [InlineData("13th Gen Intel(R) Core(TM) i3-13100", RaptorLakeVmin.Unaffected)]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13980HX", RaptorLakeVmin.NotRaptorLakeDesktop)]
    public void Vmin_class_follows_intels_rules(string name, RaptorLakeVmin expected) => CpuModel.VminClass(name).ShouldBe(expected);

    [Fact]
    public void Intel_core_model()
    {
        CpuModel.IntelCoreModel("14th Gen Intel(R) Core(TM) i9-14900K").ShouldBe("14900K");
        CpuModel.IntelCoreModel("13th Gen Intel(R) Core(TM) i9-13980HX").ShouldBe("13980HX");
    }

    [Fact]
    public void Amd_model()
    {
        CpuModel.AmdModel("AMD Ryzen 9 9950X3D 16-Core Processor").ShouldBe("9950X3D");
        CpuModel.AmdModel("AMD Ryzen 7 9800X3D 8-Core Processor").ShouldBe("9800X3D");
        CpuModel.AmdModel(OwnersCpu).ShouldBeNull();
    }

    [Fact]
    public void Microcode_from_update_revision()
    {
        CpuModel.MicrocodeFrom(OwnersUpdateRevision).ShouldBe(0x11Au);
        CpuModel.MicrocodeFrom([0, 0, 0, 0, 0x2F, 0x01, 0, 0]).ShouldBe(0x12Fu);   // older 8-byte layout: high DWORD
        CpuModel.MicrocodeFrom(null).ShouldBeNull();
        CpuModel.MicrocodeFrom([]).ShouldBeNull();
        CpuModel.MicrocodeFrom([1, 2, 3]).ShouldBeNull();
        CpuModel.MicrocodeFrom([0, 0, 0, 0]).ShouldBeNull();   // zero means "no revision recorded"
    }

    [Theory]
    [InlineData("GenuineIntel", CpuVendor.Intel)]
    [InlineData("AuthenticAMD", CpuVendor.Amd)]
    [InlineData("Other", CpuVendor.Unknown)]
    [InlineData(null, CpuVendor.Unknown)]
    public void Vendor_from_identifier(string? id, CpuVendor vendor) => CpuModel.VendorFrom(id).ShouldBe(vendor);
}
