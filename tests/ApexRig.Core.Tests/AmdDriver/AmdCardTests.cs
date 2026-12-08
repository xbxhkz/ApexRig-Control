using ApexRig.Core.AmdDriver;

namespace ApexRig.Core.Tests.AmdDriver;

public sealed class AmdCardTests
{
    [Theory]
    [InlineData(@"PCI\VEN_1002&DEV_7550&SUBSYS_24111002&REV_C0\4&2A1B3C&0&0008", @"PCI\VEN_1002&DEV_7550")]
    [InlineData(@"pci\ven_1002&dev_164e&subsys_88771043&rev_c9\3&11583659&0&41", @"PCI\VEN_1002&DEV_164E")]
    public void Hardware_id_from_pnp_id(string pnp, string expected) => AmdCards.HardwareIdFrom(pnp).ShouldBe(expected);

    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2C58&SUBSYS_1\4&1")]
    [InlineData(@"PCI\VEN_8086&DEV_A7A0\VEN_1002&1")]   // VEN_1002 only in the instance suffix
    [InlineData(@"ROOT\BasicDisplay\0000")]
    [InlineData("")]
    public void Non_amd_is_null(string pnp) => AmdCards.HardwareIdFrom(pnp).ShouldBeNull();

    [Fact]
    public void Choose_prefers_adlx_name_else_first()
    {
        var igpu = new AmdCard("AMD Radeon(TM) Graphics", @"PCI\VEN_1002&DEV_164E", "32.0.21001.9");
        var dgpu = new AmdCard("AMD Radeon RX 9070 XT", @"PCI\VEN_1002&DEV_7550", "32.0.21001.9");
        AmdCards.Choose([igpu, dgpu], " amd radeon rx 9070 xt ").ShouldBe(dgpu);
        AmdCards.Choose([igpu, dgpu], null).ShouldBe(igpu);
        AmdCards.Choose([igpu, dgpu], "Something else").ShouldBe(igpu);
        AmdCards.Choose([], "x").ShouldBeNull();
    }
}
